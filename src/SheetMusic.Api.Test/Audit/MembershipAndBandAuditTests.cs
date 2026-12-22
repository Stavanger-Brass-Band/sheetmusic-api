using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Organizations;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Utility;
using SheetMusic.Api.Users;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Audit;

/// <summary>The events left by role, membership, part-assignment and band changes (#688).</summary>
public class MembershipAndBandAuditTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    [Fact]
    public async Task AssignAndRemoveRole_ShouldRecordOnlyActualChanges()
    {
        var tenant = await CreateOrganizationAsync();
        var user = await CreateUserAsync((Roles.Musikant, tenant.OrganizationId, tenant.BandId));
        var client = CreateClient(tenant.Admin);
        var assignment = new { RoleName = Roles.Arkivleser, tenant.OrganizationId };
        // Removal ignores case; the event still holds the canonical name.
        var removal = $"users/{user.Identifier}/roles/arkivleser?organizationId={tenant.OrganizationId}";

        (await client.PutAsJsonAsync($"users/{user.Identifier}/roles", assignment)).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync($"users/{user.Identifier}/roles", assignment)).EnsureSuccessStatusCode();
        (await client.DeleteAsync(removal)).EnsureSuccessStatusCode();
        (await client.DeleteAsync(removal)).EnsureSuccessStatusCode();

        var events = await EventsByAsync(tenant.Admin);
        events.Select(e => e.Action).Should().Equal(MembershipAuditActions.RoleAssigned, MembershipAuditActions.RoleRemoved);
        events.Should().AllSatisfy(e => e.Should().BeEquivalentTo(new
        {
            TargetType = "user",
            TargetId = (Guid?)user.Identifier,
            OrganizationId = (Guid?)tenant.OrganizationId,
            BandId = (Guid?)null,
            RoleName = Roles.Arkivleser,
            Outcome = AuditOutcome.Succeeded
        }));
    }

    [Fact]
    public async Task RemoveRole_ShouldRecordARemovedLegacyRole()
    {
        var sbb = TenantSeed.StavangerBrassBandOrganizationId;
        var admin = await CreateUserAsync((Roles.Admin, sbb, null));
        var user = await CreateUserAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = await userManager.FindByIdAsync(user.Identifier.ToString());
            (await userManager.AddToRoleAsync(account!, Roles.Musikant)).Succeeded.Should().BeTrue();
        }

        var response = await CreateClient(admin)
            .DeleteAsync($"users/{user.Identifier}/roles/{Roles.Musikant}?bandId={TenantSeed.SbbBandId}");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var audited = (await EventsByAsync(admin)).Should().ContainSingle().Subject;
        audited.Action.Should().Be(MembershipAuditActions.RoleRemoved);
        audited.TargetId.Should().Be(user.Identifier);
        audited.BandId.Should().Be(TenantSeed.SbbBandId);
    }

    [Fact]
    public async Task RemoveRole_ShouldRecordARefusal_ForTheLastAdmin()
    {
        var tenant = await CreateOrganizationAsync();

        var response = await CreateClient(tenant.Admin)
            .DeleteAsync($"users/{tenant.Admin.Identifier}/roles/{Roles.Admin}?organizationId={tenant.OrganizationId}");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var audited = (await EventsByAsync(tenant.Admin)).Should().ContainSingle().Subject;
        audited.Should().BeEquivalentTo(new
        {
            Action = MembershipAuditActions.RoleRemoved,
            TargetId = (Guid?)tenant.Admin.Identifier,
            OrganizationId = (Guid?)tenant.OrganizationId,
            RoleName = Roles.Admin,
            Outcome = AuditOutcome.Refused,
            ReasonCode = "last-admin"
        });
    }

    [Fact]
    public async Task AddMember_ShouldRecordOnlyANewMembership()
    {
        var tenant = await CreateOrganizationAsync();
        var user = await CreateUserAsync();
        var client = CreateClient(tenant.Admin);

        (await client.PostAsJsonAsync("users/memberships", new { UserId = Guid.NewGuid(), tenant.BandId })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("users/memberships", new { UserId = user.Identifier, tenant.BandId })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("users/memberships", new { UserId = user.Identifier, tenant.BandId })).EnsureSuccessStatusCode();

        var audited = (await EventsByAsync(tenant.Admin)).Should().ContainSingle().Subject;
        audited.Action.Should().Be(MembershipAuditActions.MemberAdded);
        audited.TargetId.Should().Be(user.Identifier);
        audited.OrganizationId.Should().Be(tenant.OrganizationId);
        audited.BandId.Should().Be(tenant.BandId);
        audited.RoleName.Should().Be(Roles.Musikant);
    }

    [Fact]
    public async Task AssignParts_ShouldRecordOnlyAChangedSetOfParts()
    {
        var tenant = await CreateOrganizationAsync();
        var user = await CreateUserAsync((Roles.Musikant, tenant.OrganizationId, tenant.BandId));
        var partId = Guid.NewGuid();
        await SaveAsync(new MusicPart { Id = partId, Name = $"Part {partId:N}", OrganizationId = tenant.OrganizationId });
        var client = CreateClient(tenant.Admin);
        var url = $"users/{user.Identifier}/parts?bandId={tenant.BandId}";

        (await client.PutAsJsonAsync(url, new { PartIds = new[] { partId } })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(url, new { PartIds = new[] { partId } })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(url, new { PartIds = Array.Empty<Guid>() })).EnsureSuccessStatusCode();

        var events = await EventsByAsync(tenant.Admin);
        events.Should().HaveCount(2).And.AllSatisfy(e => e.Should().BeEquivalentTo(new
        {
            Action = MembershipAuditActions.PartsAssigned,
            TargetId = (Guid?)user.Identifier,
            OrganizationId = (Guid?)tenant.OrganizationId,
            BandId = (Guid?)tenant.BandId,
            Outcome = AuditOutcome.Succeeded
        }));
    }

    [Fact]
    public async Task BandChanges_ShouldRecordWhatChanged()
    {
        var tenant = await CreateOrganizationAsync();
        var client = CreateClient(tenant.Admin);
        var bands = $"organizations/{tenant.OrganizationId}/bands";

        var created = await client.PostAsJsonAsync(bands, Band("Youth", allowSelfRegistration: true));
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var band = $"{bands}/{created.Headers.Location!.OriginalString.Split('/')[^1]}";
        (await client.PutAsJsonAsync(band, Band("Youth", allowSelfRegistration: true))).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(band, Band("Youth", inactive: true))).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(band, Band("Juniors"))).EnsureSuccessStatusCode();
        (await client.DeleteAsync(band)).EnsureSuccessStatusCode();

        var events = await EventsByAsync(tenant.Admin);
        events.Select(e => e.Action).Should().BeEquivalentTo(
            BandAudit.Created, BandAudit.SelfRegistrationEnabled,
            BandAudit.Deactivated, BandAudit.SelfRegistrationDisabled,
            BandAudit.Updated, BandAudit.Activated,
            BandAudit.Deleted);
        events.Should().AllSatisfy(e =>
        {
            e.OrganizationId.Should().Be(tenant.OrganizationId);
            e.BandId.Should().NotBeNull().And.Be(e.TargetId);
            e.Outcome.Should().Be(AuditOutcome.Succeeded);
        });
    }

    [Fact]
    public async Task RefusedBandChanges_ShouldRecordAReasonCode()
    {
        var tenant = await CreateOrganizationAsync();
        await CreateUserAsync((Roles.Musikant, tenant.OrganizationId, tenant.BandId));
        var client = CreateClient(tenant.Admin);

        var duplicate = await client.PostAsJsonAsync($"organizations/{tenant.OrganizationId}/bands", Band("Main"));
        var notEmpty = await client.DeleteAsync($"organizations/{tenant.OrganizationId}/bands/{tenant.BandId}");

        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        notEmpty.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var events = await EventsByAsync(tenant.Admin);
        events.Should().AllSatisfy(e => e.Outcome.Should().Be(AuditOutcome.Refused));
        events.Select(e => (e.Action, e.ReasonCode, e.BandId)).Should().Equal(
            (BandAudit.Created, BandAudit.AlreadyExistsReason, null),
            (BandAudit.Deleted, BandAudit.NotEmptyReason, tenant.BandId));
    }

    [Fact]
    public async Task OrganizationAdmin_ShouldNotSeeAnotherOrganizationsEvents_AboutASharedUser()
    {
        var a = await CreateOrganizationAsync();
        var b = await CreateOrganizationAsync();
        var shared = await CreateUserAsync(
            (Roles.Musikant, a.OrganizationId, a.BandId), (Roles.Musikant, b.OrganizationId, b.BandId));

        foreach (var tenant in new[] { a, b })
        {
            var client = CreateClient(tenant.Admin);
            (await client.PutAsJsonAsync($"users/{shared.Identifier}/roles",
                new { RoleName = Roles.Arkivleser, tenant.OrganizationId })).EnsureSuccessStatusCode();
            (await client.DeleteAsync($"users/{shared.Identifier}/roles/{Roles.Musikant}?bandId={tenant.BandId}"))
                .EnsureSuccessStatusCode();
        }

        using var scope = factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<SheetMusicContext>>();
        await using var db = new SheetMusicContext(options, TestTenant.For(a.OrganizationId));
        var visible = await db.AuditEvents.Where(e => e.TargetId == shared.Identifier).ToListAsync();

        visible.Should().HaveCount(2).And.AllSatisfy(e => e.OrganizationId.Should().Be(a.OrganizationId));
    }

    private HttpClient CreateClient(TestUser user)
    {
        var client = factory.CreateClientWithTestToken(user);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    private static object Band(string name, bool inactive = false, bool allowSelfRegistration = false) =>
        new { Name = name, ShortName = "B", Inactive = inactive, AllowSelfRegistration = allowSelfRegistration };

    private async Task<(Guid OrganizationId, Guid BandId, TestUser Admin)> CreateOrganizationAsync()
    {
        var organizationId = Guid.NewGuid();
        var bandId = Guid.NewGuid();
        await SaveAsync(
            new Organization { Id = organizationId, Name = $"Audit {organizationId:N}", ShortName = "A", Slug = $"audit-{organizationId:N}" },
            new Band { Id = bandId, OrganizationId = organizationId, Name = "Main", ShortName = "M" });

        return (organizationId, bandId, await CreateUserAsync((Roles.Admin, organizationId, null)));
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

        using (var scope = factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            (await userManager.CreateAsync(testUser.AsApplicationUser(), testUser.Password)).Succeeded.Should().BeTrue();
        }

        await SaveAsync([.. memberships.Select(m => new Membership
        {
            Id = Guid.NewGuid(),
            UserId = testUser.Identifier,
            OrganizationId = m.OrganizationId,
            BandId = m.BandId,
            Role = m.Role
        })]);

        return testUser;
    }

    private async Task SaveAsync(params object[] entities)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.AddRange(entities);
        await db.SaveChangesAsync();
    }

    private async Task<List<AuditEvent>> EventsByAsync(TestUser actor)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        return await db.AuditEvents.IgnoreQueryFilters()
            .Where(e => e.ActorUserId == actor.Identifier)
            .OrderBy(e => e.OccurredAt)
            .ToListAsync();
    }
}
