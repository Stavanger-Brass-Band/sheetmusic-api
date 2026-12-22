using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SheetMusic.Api.Audit.Queries;
using SheetMusic.Api.Audit.RequestModels;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Users;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Audit;

/// <summary>Which audit events changes to user accounts leave, and in whose log (#685).</summary>
public class UserAccountAuditTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    private static readonly Guid Sbb = TenantSeed.StavangerBrassBandOrganizationId;

    [Fact]
    public async Task AccountActions_ShouldRecordOneEventPerChange()
    {
        var admin = await CreateUserAsync((Roles.Admin, Sbb, null));
        var target = await CreateUserAsync((Roles.Musikant, Sbb, TenantSeed.SbbBandId));
        var client = Client(admin);
        var user = $"users/{target.Identifier}";

        await ShouldSucceedAsync(client.PutAsync($"{user}/deactivate", null));
        await ShouldSucceedAsync(client.PutAsync($"{user}/deactivate", null));
        await ShouldSucceedAsync(client.DeleteAsync(user));
        await ShouldSucceedAsync(client.PutAsync($"{user}/activate", null));
        await ShouldSucceedAsync(client.PutAsync($"{user}/activate", null));
        await ShouldSucceedAsync(client.DeleteAsync(user));
        var newEmail = $"changed-{Guid.NewGuid():N}@user.com";
        await ShouldSucceedAsync(client.PutAsJsonAsync(user, new { Name = "Changed name", Email = newEmail, Password = "Changed123!" }));
        await ShouldSucceedAsync(client.PutAsJsonAsync(user, new { Name = "Changed name", Email = newEmail }));
        await ShouldSucceedAsync(client.DeleteAsync($"{user}?hardDelete=true"));

        var events = await EventsAboutAsync(target.Identifier);
        events.Select(e => e.Action).Should().BeEquivalentTo(
            "user.deactivated", "user.activated", "user.soft-deleted",
            "user.name.changed", "user.email.changed", "user.password.changed", "user.deleted");
        events.Should().AllSatisfy(e =>
        {
            e.TargetType.Should().Be("user");
            e.ActorUserId.Should().Be(admin.Identifier);
            e.OrganizationId.Should().Be(Sbb);
            e.Outcome.Should().Be(AuditOutcome.Succeeded);
        });
        // Ids and codes only: the events stay readable after the account is gone, without naming anyone.
        JsonSerializer.Serialize(events).Should().NotContain("Changed").And.NotContain("@user.com");
    }

    [Fact]
    public async Task AdminAction_ShouldRecordTheEventInEveryOrganizationOfTheUser()
    {
        var other = await CreateOrganizationAsync();
        var admin = await CreateUserAsync((Roles.Admin, Sbb, null), (Roles.Admin, other, null));
        var target = await CreateUserAsync((Roles.Musikant, Sbb, TenantSeed.SbbBandId), (Roles.Musikant, other, null));

        await ShouldSucceedAsync(Client(admin).DeleteAsync($"users/{target.Identifier}?hardDelete=true"));

        var events = await EventsAboutAsync(target.Identifier);
        events.Select(e => e.Action).Should().Equal("user.deleted", "user.deleted");
        events.Select(e => e.OrganizationId).Should().BeEquivalentTo(new Guid?[] { Sbb, other });
    }

    [Fact]
    public async Task SelfServiceChange_ShouldRecordAnEventWithoutAnOrganization()
    {
        var user = await CreateUserAsync((Roles.Admin, Sbb, null));

        await ShouldSucceedAsync(Client(user).PutAsJsonAsync($"users/{user.Identifier}", new { Name = "My new name" }));

        var audited = (await EventsAboutAsync(user.Identifier)).Should().ContainSingle().Subject;
        audited.Action.Should().Be("user.name.changed");
        audited.ActorUserId.Should().Be(user.Identifier);
        audited.OrganizationId.Should().BeNull();
    }

    [Fact]
    public async Task RefusedActions_ShouldOnlyBeRecordedInTheCallersOrganizations()
    {
        var other = await CreateOrganizationAsync();
        var admin = await CreateUserAsync((Roles.Admin, Sbb, null));
        var target = await CreateUserAsync((Roles.Musikant, Sbb, TenantSeed.SbbBandId), (Roles.Musikant, other, null));
        var client = Client(admin);
        var user = $"users/{target.Identifier}";

        var responses = new[]
        {
            await client.PutAsync($"{user}/deactivate", null),
            await client.PutAsync($"{user}/activate", null),
            await client.DeleteAsync($"{user}?hardDelete=true"),
            await client.PutAsJsonAsync(user, new { Name = "Changed", Password = "Changed123!" }),
            await client.DeleteAsync($"{user}/profile-picture")
        };

        responses.Should().AllSatisfy(response => response.StatusCode.Should().Be(HttpStatusCode.Forbidden));
        var events = await EventsAboutAsync(target.Identifier);
        events.Select(e => e.Action).Should().BeEquivalentTo("user.deactivated", "user.activated", "user.deleted",
            "user.name.changed", "user.password.changed", "user.profile-picture.removed");
        events.Should().AllSatisfy(e =>
        {
            e.Outcome.Should().Be(AuditOutcome.Refused);
            e.ReasonCode.Should().Be("forbidden");
            e.ActorUserId.Should().Be(admin.Identifier);
            e.OrganizationId.Should().Be(Sbb);
        });
        // The specific event replaces the generic one for the 403.
        (await EventsAsync(e => e.ActorUserId == admin.Identifier)).Should().HaveCount(events.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefusedAction_WhenTheOrganizationLookupFails_ShouldOnlyReachThePlatformLogForACallerWithoutOrganizations(bool callerHasOrganization)
    {
        var callerId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var tenant = new Mock<ITenantContext>();
        tenant.Setup(t => t.OrganizationIds).Returns(callerHasOrganization ? new HashSet<Guid> { Sbb } : []);
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, callerId.ToString())], "test"));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var broken = factory.Services.CreateScope().ServiceProvider.GetRequiredService<SheetMusicContext>();
        await broken.DisposeAsync();
        var access = new UserAdministrationAccess(broken, tenant.Object, scope.ServiceProvider.GetRequiredService<IAuthorizationService>());

        await TestAudit.UserAccounts(scope.ServiceProvider, db, access)
            .RecordRefusedAsync(caller, targetId, UserAccountAudit.ForbiddenReason, UserAccountAudit.Deactivated);

        var audited = (await EventsAboutAsync(targetId)).Should().ContainSingle().Subject;
        audited.OrganizationId.Should().Be(callerHasOrganization ? Guid.Empty : null);
        var platformPage = await new GetPlatformAuditEvents.Handler(db, scope.ServiceProvider.GetRequiredService<IActionDescriptorCollectionProvider>())
            .Handle(new GetPlatformAuditEvents(new AuditEventFilter { TargetId = targetId }), default);
        platformPage.Items.Should().HaveCount(callerHasOrganization ? 0 : 1);
    }

    [Fact]
    public async Task DeletingTheLastAdmin_ShouldRecordARefusedEvent()
    {
        var organization = await CreateOrganizationAsync();
        var admin = await CreateUserAsync((Roles.Admin, organization, null));
        await CreateUserAsync((Roles.Arkivleser, organization, null));

        var response = await Client(admin).DeleteAsync($"users/{admin.Identifier}?hardDelete=true");

        response.IsSuccessStatusCode.Should().BeFalse();
        var audited = (await EventsAboutAsync(admin.Identifier)).Should().ContainSingle().Subject;
        audited.Action.Should().Be("user.deleted");
        audited.Outcome.Should().Be(AuditOutcome.Refused);
        audited.ReasonCode.Should().Be("last-admin");
    }

    [Fact]
    public async Task Registration_ShouldRecordOneEventByTheNewUser_OnlyWhenItSucceeds()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        var id = Guid.NewGuid();
        var email = $"registered-{id:N}@user.com";
        var rejectedId = Guid.NewGuid();

        var rejected = await client.PostAsJsonAsync("users/register",
            new { BandId = TenantSeed.SbbBandId, Id = rejectedId, Name = "Rejected", Email = $"weak-{id:N}@user.com", Password = "short" });
        var registered = await client.PostAsJsonAsync("users/register",
            new { BandId = TenantSeed.SbbBandId, Id = id, Name = "Registered", Email = email, Password = "SecurePassword123!" });

        rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        registered.StatusCode.Should().Be(HttpStatusCode.Created);
        (await EventsAboutAsync(rejectedId)).Should().BeEmpty();
        var audited = (await EventsAboutAsync(id)).Should().ContainSingle().Subject;
        audited.Action.Should().Be("user.registered");
        audited.ActorUserId.Should().Be(id);
        audited.OrganizationId.Should().BeNull();
    }

    private HttpClient Client(TestUser user)
    {
        var client = factory.CreateClientWithTestToken(user);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    private static async Task ShouldSucceedAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        response.IsSuccessStatusCode.Should().BeTrue($"{response.RequestMessage!.Method} {response.RequestMessage.RequestUri} returned {response.StatusCode}");
    }

    private Task<List<AuditEvent>> EventsAboutAsync(Guid userId) => EventsAsync(e => e.TargetType == "user" && e.TargetId == userId);

    private async Task<List<AuditEvent>> EventsAsync(Func<AuditEvent, bool> predicate)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        return (await db.AuditEvents.IgnoreQueryFilters().ToListAsync()).Where(predicate).ToList();
    }

    private async Task<Guid> CreateOrganizationAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var id = Guid.NewGuid();
        db.Organizations.Add(new Organization { Id = id, Name = $"Audit {id:N}", ShortName = "AO", Slug = $"audit-{id:N}" });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<TestUser> CreateUserAsync(params (string Role, Guid OrganizationId, Guid? BandId)[] memberships)
    {
        var testUser = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Audit user",
            Email = $"audit-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!"
        };

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        (await userManager.CreateAsync(testUser.AsApplicationUser(), testUser.Password)).Succeeded.Should().BeTrue();

        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Memberships.AddRange(memberships.Select(m => new Membership
        {
            Id = Guid.NewGuid(),
            UserId = testUser.Identifier,
            OrganizationId = m.OrganizationId,
            BandId = m.BandId,
            Role = m.Role
        }));
        await db.SaveChangesAsync();

        return testUser;
    }
}
