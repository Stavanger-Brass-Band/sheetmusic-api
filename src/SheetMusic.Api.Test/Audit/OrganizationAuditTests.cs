using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Utility;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Audit;

/// <summary>The audit events of organization administration (#690).</summary>
public class OrganizationAuditTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D];

    [Fact]
    public async Task OrganizationLifecycle_ShouldRecordOneEventPerChange_WhichSurvivesDeletion()
    {
        var platformAdmin = await CreateUserAsync(Roles.PlatformAdmin);
        var client = Client(platformAdmin);
        var slug = $"audit-{Guid.NewGuid():N}";

        var created = await client.PostAsJsonAsync("organizations", new { Name = "Audited", ShortName = "A", Slug = slug });
        var organizationId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var url = $"organizations/{organizationId}";
        var organizationAdmin = await CreateUserAsync();
        await client.PostAsJsonAsync($"{url}/admins", new { UserId = organizationAdmin.Identifier });

        var adminClient = Client(organizationAdmin);
        // The second of each pair changes nothing, so it records nothing.
        await adminClient.PutAsJsonAsync(url, new { Name = "Renamed", ShortName = "R" });
        await adminClient.PutAsJsonAsync(url, new { Name = "Renamed", ShortName = "R" });
        var logo = new ByteArrayContent(Png);
        logo.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        await adminClient.PutAsync($"{url}/logo", new MultipartFormDataContent { { logo, "File", "logo.png" } });
        await adminClient.DeleteAsync($"{url}/logo");
        await client.PutAsync($"{url}/deactivate", null);
        await client.PutAsync($"{url}/deactivate", null);
        await client.PutAsync($"{url}/activate", null);

        (await client.DeleteAsync(url)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        await RemoveMembershipsAsync(organizationId);
        (await client.DeleteAsync(url)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var events = await EventsAsync(e => e.OrganizationId == organizationId);
        events.Select(e => (e.Action, e.ActorUserId, e.Outcome, e.ReasonCode)).Should().Equal(
            ("organization.created", platformAdmin.Identifier, AuditOutcome.Succeeded, null),
            ("organization.admin.appointed", platformAdmin.Identifier, AuditOutcome.Succeeded, null),
            ("organization.updated", organizationAdmin.Identifier, AuditOutcome.Succeeded, null),
            ("organization.logo.uploaded", organizationAdmin.Identifier, AuditOutcome.Succeeded, null),
            ("organization.logo.removed", organizationAdmin.Identifier, AuditOutcome.Succeeded, null),
            ("organization.deactivated", platformAdmin.Identifier, AuditOutcome.Succeeded, null),
            ("organization.activated", platformAdmin.Identifier, AuditOutcome.Succeeded, null),
            ("organization.deleted", platformAdmin.Identifier, AuditOutcome.Refused, "organization-not-empty"),
            ("organization.deleted", platformAdmin.Identifier, AuditOutcome.Succeeded, null));
        events[1].Should().BeEquivalentTo(new
        {
            TargetType = "user",
            TargetId = (Guid?)organizationAdmin.Identifier,
            RoleName = Roles.Admin
        });

        (await VisibleToAsync(organizationId)).Should().HaveCount(events.Count);
        (await VisibleToAsync(TenantSeed.StavangerBrassBandOrganizationId)).Should().NotContain(e => e.OrganizationId == organizationId);
    }

    [Fact]
    public async Task RefusedAppointments_ShouldRecordAReasonCode_AndNeverTheEmail()
    {
        var platformAdmin = await CreateUserAsync(Roles.PlatformAdmin);
        var client = Client(platformAdmin);
        var organizationId = await CreateOrganizationAsync();
        var url = $"organizations/{organizationId}/admins";
        var inactive = await CreateUserAsync(inactive: true);
        var admin = await CreateUserAsync();
        var unknownId = Guid.NewGuid();

        await client.PostAsJsonAsync($"organizations/{unknownId}/admins", new { UserId = admin.Identifier });
        await client.PostAsJsonAsync(url, new { Email = "nobody@example.com" });
        await client.PostAsJsonAsync(url, new { UserId = unknownId });
        await client.PostAsJsonAsync(url, new { UserId = inactive.Identifier });
        await client.PostAsJsonAsync(url, new { UserId = admin.Identifier });
        await client.PostAsJsonAsync(url, new { UserId = inactive.Identifier });

        var events = await EventsAsync(e => e.ActorUserId == platformAdmin.Identifier);
        events.Where(e => e.Outcome == AuditOutcome.Refused)
            .Select(e => (e.Action, e.OrganizationId, e.TargetId, e.ReasonCode)).Should().Equal(
                ("organization.admin.appointed", null, admin.Identifier, "organization-not-found"),
                ("organization.admin.appointed", organizationId, null, "user-not-found"),
                ("organization.admin.appointed", organizationId, unknownId, "user-not-found"),
                ("organization.admin.appointed", organizationId, inactive.Identifier, "user-inactive"),
                ("organization.admin.appointed", organizationId, inactive.Identifier, "organization-has-admin"));
        events.Should().ContainSingle(e => e.Outcome == AuditOutcome.Succeeded);
        JsonSerializer.Serialize(events).Should().NotContain("@");
    }

    [Fact]
    public async Task ReactivatingAnAdmin_ShouldRecordTheActivationAndTheReplacedInvitee()
    {
        var platformAdmin = await CreateUserAsync(Roles.PlatformAdmin);
        var client = Client(platformAdmin);
        var organizationId = await CreateOrganizationAsync();
        var admin = await CreateUserAsync(inactive: true);
        var invitee = await CreateUserAsync(neverActivated: true);
        await AddAdminMembershipsAsync(organizationId, admin.Identifier, invitee.Identifier);
        var url = $"organizations/{organizationId}/admins";

        (await client.PutAsync($"{url}/{Guid.NewGuid()}/activate", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PutAsync($"{url}/{admin.Identifier}/activate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var events = await EventsAsync(e => e.OrganizationId == organizationId);
        events.Where(e => e.Outcome == AuditOutcome.Refused).Should().ContainSingle()
            .Which.ReasonCode.Should().Be("admin-not-found");
        events.Where(e => e.Outcome == AuditOutcome.Succeeded).Select(e => (e.Action, e.TargetId)).Should().BeEquivalentTo(
        [
            ("organization.admin.activated", (Guid?)admin.Identifier),
            ("organization.admin.replaced", (Guid?)invitee.Identifier)
        ]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvitingAFirstAdmin_ShouldRecordTheNewAccountOnce_InTheOrganizationOnlyIfTheCallerIsInIt(bool callerIsMember)
    {
        var platformAdmin = await CreateUserAsync(Roles.PlatformAdmin);
        var organizationId = await CreateOrganizationAsync();
        if (callerIsMember)
            await AddMembershipsAsync(organizationId, Roles.Musikant, platformAdmin.Identifier);
        var client = Client(platformAdmin);
        var request = new { Email = $"invitee-{Guid.NewGuid():N}@user.com", Name = "Invitee" };

        (await client.PostAsJsonAsync($"organizations/{organizationId}/admins", request)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        // Sends the invitation again, without creating another account.
        (await client.PostAsJsonAsync($"organizations/{organizationId}/admins", request)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var accountId = await WithDbAsync(db => db.Users.Where(u => u.Email == request.Email).Select(u => u.Id).SingleAsync());
        var events = await EventsAsync(e => e.TargetId == accountId && e.Action == "user.registered");
        events.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            TargetType = "user",
            ActorUserId = (Guid?)platformAdmin.Identifier,
            OrganizationId = callerIsMember ? organizationId : (Guid?)null,
            Outcome = AuditOutcome.Succeeded
        });
        JsonSerializer.Serialize(events).Should().NotContain("@").And.NotContain("Invitee");
    }

    [Fact]
    public async Task DuplicateSlug_ShouldRecordARefusedCreation()
    {
        var platformAdmin = await CreateUserAsync(Roles.PlatformAdmin);
        var client = Client(platformAdmin);
        var request = new { Name = "Twice", ShortName = "T", Slug = $"twice-{Guid.NewGuid():N}" };

        await client.PostAsJsonAsync("organizations", request);
        (await client.PostAsJsonAsync("organizations", request)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await EventsAsync(e => e.ActorUserId == platformAdmin.Identifier && e.Outcome == AuditOutcome.Refused))
            .Should().ContainSingle().Which.Should().BeEquivalentTo(new
            {
                Action = "organization.created",
                OrganizationId = (Guid?)null,
                ReasonCode = "slug-in-use"
            });
    }

    [Fact]
    public async Task InvalidPartFiles_ShouldRecordListingAndRemoval_InThePartsOrganization()
    {
        var platformAdmin = await CreateUserAsync(Roles.PlatformAdmin);
        var client = Client(platformAdmin);
        var organizationId = await CreateOrganizationAsync();
        var part = await SeedPartAsync(organizationId);
        _ = factory.Server;
        var content = TestPdf.Create();
        factory.BlobMock.Setup(b => b.GetMusicPartContentStreamAsync(It.Is<PartRelatedToSet>(i => i.PartId == part.MusicPartId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(content));
        var url = "sheetmusic/invalid-part-files";

        (await client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.DeleteAsync($"{url}/{part.Id}")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        content = [];
        (await client.DeleteAsync($"{url}/{part.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await EventsAsync(e => e.ActorUserId == platformAdmin.Identifier))
            .Select(e => (e.Action, e.TargetId, e.OrganizationId, e.Outcome, e.ReasonCode)).Should().Equal(
                ("set.invalid-part-files.listed", null, null, AuditOutcome.Succeeded, null),
                ("set.invalid-part-file.deleted", part.Id, organizationId, AuditOutcome.Refused, "valid-file"),
                ("set.invalid-part-file.deleted", part.Id, organizationId, AuditOutcome.Succeeded, null));
    }

    private HttpClient Client(TestUser user)
    {
        var client = factory.CreateClientWithTestToken(user);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    private async Task<T> WithDbAsync<T>(Func<SheetMusicContext, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<SheetMusicContext>());
    }

    private Task<List<AuditEvent>> EventsAsync(System.Linq.Expressions.Expression<Func<AuditEvent, bool>> predicate) =>
        WithDbAsync(db => db.AuditEvents.IgnoreQueryFilters().Where(predicate).OrderBy(e => e.OccurredAt).ToListAsync());

    private async Task<List<AuditEvent>> VisibleToAsync(Guid organizationId)
    {
        using var scope = factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<SheetMusicContext>>();
        await using var db = new SheetMusicContext(options, TestTenant.For(organizationId));
        return await db.AuditEvents.ToListAsync();
    }

    private Task<Guid> CreateOrganizationAsync() => WithDbAsync(async db =>
    {
        var organization = new Organization { Id = Guid.NewGuid(), Name = "Audited", ShortName = "A", Slug = $"audit-{Guid.NewGuid():N}" };
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();
        return organization.Id;
    });

    private Task<int> AddAdminMembershipsAsync(Guid organizationId, params Guid[] userIds) =>
        AddMembershipsAsync(organizationId, Roles.Admin, userIds);

    private Task<int> AddMembershipsAsync(Guid organizationId, string role, params Guid[] userIds) => WithDbAsync(db =>
    {
        db.Memberships.AddRange(userIds.Select(userId => new Membership
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OrganizationId = organizationId,
            Role = role
        }));
        return db.SaveChangesAsync();
    });

    private Task<int> RemoveMembershipsAsync(Guid organizationId) => WithDbAsync(async db =>
    {
        db.Memberships.RemoveRange(await db.Memberships.Where(m => m.OrganizationId == organizationId).ToListAsync());
        return await db.SaveChangesAsync();
    });

    private Task<SheetMusicPart> SeedPartAsync(Guid organizationId) => WithDbAsync(async db =>
    {
        var partOnSet = new SheetMusicPart
        {
            Id = Guid.NewGuid(),
            Set = new SheetMusicSet(Random.Shared.Next(10_000, int.MaxValue), $"Set {Guid.NewGuid():N}") { OrganizationId = organizationId },
            Part = new MusicPart { Id = Guid.NewGuid(), Name = $"Part {Guid.NewGuid():N}", OrganizationId = organizationId }
        };
        db.SheetMusicParts.Add(partOnSet);
        await db.SaveChangesAsync();
        return partOnSet;
    });

    private async Task<TestUser> CreateUserAsync(string? role = null, bool inactive = false, bool neverActivated = false)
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
        var appUser = testUser.AsApplicationUser();
        appUser.Inactive = inactive;
        var result = neverActivated ? await userManager.CreateAsync(appUser) : await userManager.CreateAsync(appUser, testUser.Password);
        result.Succeeded.Should().BeTrue();
        if (role is not null)
            (await userManager.AddToRoleAsync(appUser, role)).Succeeded.Should().BeTrue();

        return testUser;
    }
}
