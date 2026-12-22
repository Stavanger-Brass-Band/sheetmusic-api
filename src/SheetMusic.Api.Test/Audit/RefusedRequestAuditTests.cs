using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Utility;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Audit;

/// <summary>Which requests leave a refused audit event, and whose log it lands in (#683).</summary>
public class RefusedRequestAuditTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    private static readonly Guid Sbb = TenantSeed.StavangerBrassBandOrganizationId;

    [Fact]
    public async Task PolicyDenial_ShouldRecordOneRefusedEvent()
    {
        var user = await CreateUserAsync((Roles.Musikant, Sbb, TenantSeed.SbbBandId));
        var partId = Guid.NewGuid();

        var response = await factory.CreateClientWithTestToken(user).DeleteAsync($"parts/{partId}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var audited = (await EventsByAsync(user)).Should().ContainSingle().Subject;
        audited.Should().BeEquivalentTo(new
        {
            Action = "endpoint.parts.deletepart",
            TargetType = "endpoint",
            TargetId = (Guid?)partId,
            OrganizationId = (Guid?)Sbb,
            ActorKind = AuditActorKind.User,
            Outcome = AuditOutcome.Refused,
            ReasonCode = "forbidden",
            RouteIds = (string?)null
        }, options => options.Excluding(e => e.RouteIds));
        audited.TraceId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Forbid_ShouldRecordTheEventInTheOrganizationTheRequestWasAbout()
    {
        var otherOrganizationId = await CreateOrganizationAsync();
        var user = await CreateUserAsync((Roles.Admin, otherOrganizationId, null), (Roles.Musikant, Sbb, TenantSeed.SbbBandId));

        var response = await OrganizationClient(user).PutAsJsonAsync($"organizations/{Sbb}", new { Name = "Changed", ShortName = "CH" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var audited = (await EventsByAsync(user)).Should().ContainSingle().Subject;
        audited.Action.Should().Be("endpoint.organizations.updateorganization");
        audited.OrganizationId.Should().Be(Sbb);
        audited.RouteIds.Should().Be($"organizationId={Sbb}");
    }

    [Fact]
    public async Task DenialOnAPlatformEndpoint_ShouldBeAPlatformEvent_WhicheverOrganizationItNames()
    {
        var otherOrganizationId = await CreateOrganizationAsync();
        var user = await CreateUserAsync((Roles.Admin, Sbb, null));
        var client = OrganizationClient(user);

        var responses = new[]
        {
            await client.GetAsync("platform/audit-events"),
            await client.PutAsync($"organizations/{Sbb}/deactivate", null),
            await client.DeleteAsync($"organizations/{otherOrganizationId}")
        };

        responses.Should().AllSatisfy(response => response.StatusCode.Should().Be(HttpStatusCode.Forbidden));
        var audited = await EventsByAsync(user);
        audited.Should().HaveCount(3).And.OnlyContain(e => e.OrganizationId == null && e.BandId == null);
        audited.Select(e => e.RouteIds).Should().BeEquivalentTo(
            null, $"organizationId={Sbb}", $"organizationId={otherOrganizationId}");

        var platformAdmin = await CreateUserAsync();
        await AddPlatformAdminRoleAsync(platformAdmin);
        (await ReadIdsAsync(platformAdmin, $"platform/audit-events?actorUserId={user.Identifier}"))
            .Should().BeEquivalentTo(audited.Select(e => e.Id));
        (await ReadIdsAsync(user, $"organizations/{Sbb}/audit-events?actorUserId={user.Identifier}"))
            .Should().BeEmpty();
    }

    [Fact]
    public async Task DenialOfACallerInSeveralOrganizations_ShouldNotBeReadableByPlatformOrOrganizationAdmins()
    {
        var otherOrganizationId = await CreateOrganizationAsync();
        var user = await CreateUserAsync((Roles.Musikant, Sbb, TenantSeed.SbbBandId), (Roles.Arkivleser, otherOrganizationId, null));

        var organizationRequest = await factory.CreateClientWithTestToken(user).DeleteAsync($"parts/{Guid.NewGuid()}");
        var platformRequest = await OrganizationClient(user).GetAsync("platform/audit-events");

        organizationRequest.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        platformRequest.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var audited = await EventsByAsync(user);
        audited.Should().HaveCount(2).And.OnlyContain(e => e.OrganizationId == null);
        var platformRefusal = audited.Single(e => e.Action == "endpoint.auditevents.getplatformauditevents");

        var platformAdmin = await CreateUserAsync();
        await AddPlatformAdminRoleAsync(platformAdmin);
        var organizationAdmin = await CreateUserAsync((Roles.Admin, Sbb, null), (Roles.Admin, otherOrganizationId, null));

        (await ReadIdsAsync(platformAdmin, $"platform/audit-events?actorUserId={user.Identifier}"))
            .Should().Equal(platformRefusal.Id);
        foreach (var organizationId in new[] { Sbb, otherOrganizationId })
            (await ReadIdsAsync(organizationAdmin, $"organizations/{organizationId}/audit-events?actorUserId={user.Identifier}"))
                .Should().BeEmpty();
    }

    [Fact]
    public async Task UnauthenticatedAndOtherOrganizationRequests_ShouldRecordNothing()
    {
        var otherOrganizationId = await CreateOrganizationAsync();
        var user = await CreateUserAsync((Roles.Admin, Sbb, null));
        var before = (await EventsAsync()).Count;

        var anonymous = await factory.CreateClient().DeleteAsync($"parts/{Guid.NewGuid()}");
        var otherOrganization = await OrganizationClient(user)
            .PutAsJsonAsync($"organizations/{otherOrganizationId}", new { Name = "Changed", ShortName = "CH" });

        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        otherOrganization.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await EventsAsync()).Should().HaveCount(before);
    }

    [Fact]
    public async Task FailingAuditWrite_ShouldLeaveTheResponseUnchangedAndLogAnError()
    {
        var logger = new RecordingLogger<AuditLog>();
        using var isolatedFactory = new SheetMusicWebAppFactory();
        using var failingFactory = isolatedFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILogger<AuditLog>>(logger);
            services.ConfigureDbContext<SheetMusicContext>(options => options.AddInterceptors(new FailAuditWrites()));
        }));
        var client = failingFactory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", AuthTokenUtilities.WrapAuthToken(TestUser.Musikant));

        var response = await client.DeleteAsync($"parts/{Guid.NewGuid()}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
        logger.Levels.Should().Equal(LogLevel.Error);
    }

    private HttpClient OrganizationClient(TestUser user)
    {
        var client = factory.CreateClientWithTestToken(user);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    private async Task<List<Guid>> ReadIdsAsync(TestUser reader, string url)
    {
        var response = await OrganizationClient(reader).GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK, url);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>();
        return [.. page.GetProperty("items").EnumerateArray().Select(e => e.GetProperty("id").GetGuid())];
    }

    private async Task AddPlatformAdminRoleAsync(TestUser user)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = await userManager.FindByIdAsync(user.Identifier.ToString());
        (await userManager.AddToRoleAsync(appUser!, Roles.PlatformAdmin)).Succeeded.Should().BeTrue();
    }

    private async Task<List<AuditEvent>> EventsByAsync(TestUser user) =>
        (await EventsAsync()).Where(e => e.ActorUserId == user.Identifier).ToList();

    private async Task<List<AuditEvent>> EventsAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        return await db.AuditEvents.IgnoreQueryFilters().ToListAsync();
    }

    private async Task<Guid> CreateOrganizationAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var id = Guid.NewGuid();
        db.Organizations.Add(new Organization { Id = id, Name = "Audit other", ShortName = "AO", Slug = $"audit-{id:N}" });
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

    private sealed class FailAuditWrites : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries<AuditEvent>().Any()
                ? throw new InvalidOperationException("Simulated audit write failure")
                : ValueTask.FromResult(result);
    }
}
