using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Users;

/// <summary>
/// Resource-based authorization (#500): the user's role is checked in the organization or band that owns the resource
/// (sets, parts, categories, projects), not globally. Every user here gets explicit <see cref="Membership"/> rows.
/// </summary>
public class TenantAuthorizationTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>, IAsyncLifetime
{
    private const string Org = "org";
    private const string Sbb = "sbb";
    private const string SbbUng = "sbbung";
    private const string Other = "other";
    private const string OtherBand = "otherband";

    private static readonly Guid SbbOrganizationId = TenantSeed.StavangerBrassBandOrganizationId;

    private Organization otherOrganization = null!;
    private SheetMusicSet set = null!;
    private MusicPart part = null!;
    private Category category = null!;
    private Project sbbProject = null!;
    private Project sbbUngProject = null!;

    public async Task InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        otherOrganization = new Organization
        {
            Id = Guid.NewGuid(),
            Name = $"Other organization {suffix}",
            ShortName = suffix[..8],
            Slug = $"org-{suffix}",
            Bands = [new Band { Id = Guid.NewGuid(), Name = $"Other band {suffix}", ShortName = suffix[..8] }]
        };
        set = new SheetMusicSet(Random.Shared.Next(100_000, 900_000), $"Set {suffix}") { OrganizationId = SbbOrganizationId };
        part = new MusicPart { Id = Guid.NewGuid(), Name = $"Part {suffix}", SortOrder = 1, Indexable = true, OrganizationId = SbbOrganizationId };
        category = new Category { Id = Guid.NewGuid(), Name = $"Category {suffix}", OrganizationId = SbbOrganizationId };
        sbbProject = NewProject($"SBB project {suffix}", TenantSeed.SbbBandId);
        sbbUngProject = NewProject($"SBB Ung project {suffix}", TenantSeed.SbbUngBandId);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Organizations.Add(otherOrganization);
        db.SheetMusicSets.Add(set);
        db.MusicParts.Add(part);
        db.Categories.Add(category);
        db.Projects.AddRange(sbbProject, sbbUngProject);
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData(Roles.Admin, Org, HttpStatusCode.OK)]
    [InlineData(Roles.Noteansvarlig, Org, HttpStatusCode.OK)]
    [InlineData(Roles.Arkivleser, Org, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Prosjektleder, Sbb, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Musikant, Sbb, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Admin, Other, HttpStatusCode.NotFound)]
    [InlineData(Roles.Noteansvarlig, Other, HttpStatusCode.NotFound)]
    public async Task ManageMusic_ShouldDependOnRoleInResourceOrganization(string role, string scope, HttpStatusCode expected)
    {
        var client = await CreateClientAsync((role, scope));

        var setResponse = await client.PutAsJsonAsync($"sheetmusic/sets/{set.Id}", new { set.ArchiveNumber, set.Title });
        var partResponse = await client.PutAsJsonAsync($"parts/{part.Id}", new { part.Name, part.SortOrder, Indexable = true });
        var categoryResponse = await client.PutAsJsonAsync($"categories/{category.Id}", new { category.Name });

        setResponse.StatusCode.Should().Be(expected, "PUT set");
        partResponse.StatusCode.Should().Be(expected, "PUT part");
        categoryResponse.StatusCode.Should().Be(expected, "PUT category");
    }

    [Theory]
    [InlineData(Roles.Admin, Org, HttpStatusCode.OK, HttpStatusCode.OK)]
    [InlineData(Roles.Noteansvarlig, Org, HttpStatusCode.OK, HttpStatusCode.OK)]
    [InlineData(Roles.Arkivleser, Org, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Prosjektleder, Sbb, HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Prosjektleder, SbbUng, HttpStatusCode.Forbidden, HttpStatusCode.OK)]
    [InlineData(Roles.Musikant, Sbb, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Admin, Other, HttpStatusCode.NotFound, HttpStatusCode.NotFound)]
    [InlineData(Roles.Prosjektleder, OtherBand, HttpStatusCode.NotFound, HttpStatusCode.NotFound)]
    public async Task ManageProjects_ShouldDependOnRoleInProjectBandOrOrganization(string role, string scope, HttpStatusCode expectedSbb, HttpStatusCode expectedSbbUng)
    {
        var client = await CreateClientAsync((role, scope));

        var sbbResponse = await UpdateProjectAsync(client, sbbProject);
        var sbbUngResponse = await UpdateProjectAsync(client, sbbUngProject);

        sbbResponse.StatusCode.Should().Be(expectedSbb, "PUT SBB project");
        sbbUngResponse.StatusCode.Should().Be(expectedSbbUng, "PUT SBB Ung project");
    }

    [Theory]
    [InlineData(Roles.Admin, Org, HttpStatusCode.OK)]
    [InlineData(Roles.Noteansvarlig, Org, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Arkivleser, Org, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Prosjektleder, Sbb, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Musikant, Sbb, HttpStatusCode.Forbidden)]
    // An Admin in another organization may list users, but only sees its own organization's users (#517).
    [InlineData(Roles.Admin, Other, HttpStatusCode.OK)]
    public async Task Admin_ShouldRequireAdminInOrganization(string role, string scope, HttpStatusCode expected)
    {
        var client = await CreateClientAsync((role, scope));

        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        var response = await client.GetAsync("users");

        response.StatusCode.Should().Be(expected);
    }

    [Fact]
    public async Task ProsjektlederInSbbUng_ShouldNotDeleteSbbProject()
    {
        var client = await CreateClientAsync((Roles.Prosjektleder, SbbUng));

        var response = await client.DeleteAsync($"projects/{sbbProject.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        ProjectShouldExist(sbbProject.Id);
    }

    [Fact]
    public async Task ProsjektlederInSbbUng_ShouldCreateProjectInSbbUng_SinceThatIsTheirOnlyBand()
    {
        var client = await CreateClientAsync((Roles.Prosjektleder, SbbUng));

        var response = await client.PostAsJsonAsync("projects", new { Name = $"Ung create {Guid.NewGuid():N}", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(1) });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var created = await response.Content.ReadFromJsonAsync<SheetMusic.Api.Projects.ViewModels.ApiProject>();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Projects.IgnoreQueryFilters().Single(p => p.Id == created!.Id).BandId.Should().Be(TenantSeed.SbbUngBandId);
    }

    [Fact]
    public async Task ProsjektlederWithRoleInSbbAndOtherOrganization_ShouldOnlyManageSbbProjects()
    {
        var client = await CreateClientAsync((Roles.Prosjektleder, Sbb), (Roles.Noteansvarlig, Other));

        (await UpdateProjectAsync(client, sbbProject)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PutAsJsonAsync($"sheetmusic/sets/{set.Id}", new { set.ArchiveNumber, set.Title }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "Noteansvarlig in another organization grants nothing in SBB");
    }

    [Fact]
    public async Task CrossOrganizationWriter_ShouldGet404_WhenDeletingSbbResources()
    {
        var client = await CreateClientAsync((Roles.Admin, Other));

        (await client.DeleteAsync($"sheetmusic/sets/{set.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.DeleteAsync($"parts/{part.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.DeleteAsync($"categories/{category.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.DeleteAsync($"projects/{sbbProject.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        ProjectShouldExist(sbbProject.Id);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.SheetMusicSets.Any(s => s.Id == set.Id).Should().BeTrue();
        db.MusicParts.Any(p => p.Id == part.Id).Should().BeTrue();
        db.Categories.Any(c => c.Id == category.Id).Should().BeTrue();
    }

    // --- Role endpoints scoped to band or organization (#507) ---

    [Theory]
    [InlineData(Roles.Musikant, Sbb)]
    [InlineData(Roles.Prosjektleder, Sbb)]
    [InlineData(Roles.Musikant, SbbUng)]
    [InlineData(Roles.Prosjektleder, SbbUng)]
    [InlineData(Roles.Arkivleser, Org)]
    [InlineData(Roles.Noteansvarlig, Org)]
    [InlineData(Roles.Admin, Org)]
    public async Task OrganizationAdmin_ShouldAssignAndRemoveRole_AtTheRolesLevel(string role, string scope)
    {
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var target = await CreateUserAsync((Roles.Musikant, Sbb));
        var (organizationId, bandId) = Resolve(scope);

        (await admin.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(role, scope))).StatusCode.Should().Be(HttpStatusCode.OK);
        MembershipsOf(target.Identifier).Should().ContainSingle(m => m.Role == role && m.OrganizationId == organizationId && m.BandId == bandId);

        (await admin.DeleteAsync($"users/{target.Identifier}/roles/{role}?{RoleQuery(scope)}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        MembershipsOf(target.Identifier).Should().NotContain(m => m.Role == role && m.OrganizationId == organizationId && m.BandId == bandId);
    }

    [Fact]
    public async Task RemoveRole_ShouldOnlyRemoveTheMembershipInTheGivenBand()
    {
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var target = await CreateUserAsync((Roles.Musikant, Sbb), (Roles.Musikant, SbbUng));

        (await admin.DeleteAsync($"users/{target.Identifier}/roles/{Roles.Musikant}?{RoleQuery(SbbUng)}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        MembershipsOf(target.Identifier).Should().ContainSingle().Which.BandId.Should().Be(TenantSeed.SbbBandId);
    }

    [Theory]
    [InlineData(Roles.Musikant, Org)]
    [InlineData(Roles.Prosjektleder, Org)]
    [InlineData(Roles.Arkivleser, Sbb)]
    [InlineData(Roles.Noteansvarlig, Sbb)]
    [InlineData(Roles.Admin, SbbUng)]
    [InlineData(Roles.Admin, "both")]
    [InlineData(Roles.Musikant, "none")]
    [InlineData("Dirigent", Org)]
    public async Task RoleEndpoints_ShouldReturn400_WhenScopeDoesNotMatchTheRolesLevel(string role, string scope)
    {
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var target = await CreateUserAsync((Roles.Musikant, Sbb));

        (await admin.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(role, scope))).StatusCode.Should().Be(HttpStatusCode.BadRequest, "PUT");
        (await admin.DeleteAsync($"users/{target.Identifier}/roles/{role}?{RoleQuery(scope)}")).StatusCode.Should().Be(HttpStatusCode.BadRequest, "DELETE");
        MembershipsOf(target.Identifier).Should().ContainSingle("nothing is written or removed");
    }

    [Theory]
    [InlineData(Roles.Noteansvarlig, Org)]
    [InlineData(Roles.Arkivleser, Org)]
    [InlineData(Roles.Prosjektleder, Sbb)]
    [InlineData(Roles.Musikant, Sbb)]
    public async Task RoleEndpoints_ShouldReturn403_WhenCallerIsNotAdminInTheOrganization(string callerRole, string callerScope)
    {
        var caller = await CreateV2ClientAsync((callerRole, callerScope));
        var target = await CreateUserAsync((Roles.Musikant, Sbb));

        (await caller.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(Roles.Admin, Org))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await caller.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(Roles.Prosjektleder, Sbb))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await caller.DeleteAsync($"users/{target.Identifier}/roles/{Roles.Musikant}?{RoleQuery(Sbb)}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        MembershipsOf(target.Identifier).Should().ContainSingle();
    }

    [Fact]
    public async Task RoleEndpoints_ShouldReturn404_WhenScopeIsInAnotherOrganization()
    {
        // Admin in SBB only; the scope points at the other organization.
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var target = await CreateUserAsync((Roles.Musikant, OtherBand));

        (await admin.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(Roles.Admin, Other))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(Roles.Musikant, OtherBand))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.DeleteAsync($"users/{target.Identifier}/roles/{Roles.Musikant}?{RoleQuery(OtherBand)}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        MembershipsOf(target.Identifier).Should().ContainSingle();
    }

    [Fact]
    public async Task RoleEndpoints_ShouldReturn404_WhenTargetUserIsOnlyInAnotherOrganization()
    {
        // Admin in SBB, valid SBB scope, but the user belongs to the other organization only: granting would pull a
        // foreign user into SBB, and a 403/200 would reveal that the user exists.
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var target = await CreateUserAsync((Roles.Admin, Other));

        (await admin.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(Roles.Admin, Org))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(Roles.Musikant, Sbb))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.DeleteAsync($"users/{target.Identifier}/roles/{Roles.Admin}?{RoleQuery(Org)}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        MembershipsOf(target.Identifier).Should().ContainSingle().Which.OrganizationId.Should().Be(otherOrganization.Id);
    }

    [Fact]
    public async Task CrossOrganizationAdmin_ShouldGet404_ForSbbScopes_AndNotTouchSbbUsers()
    {
        var foreignAdmin = await CreateV2ClientAsync((Roles.Admin, Other));
        var target = await CreateUserAsync((Roles.Musikant, Sbb));

        (await foreignAdmin.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(Roles.Admin, Org))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await foreignAdmin.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(Roles.Prosjektleder, Sbb))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await foreignAdmin.DeleteAsync($"users/{target.Identifier}/roles/{Roles.Musikant}?{RoleQuery(Sbb)}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // Its own organization's scope, but the SBB user isn't a member there.
        (await foreignAdmin.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(Roles.Admin, Other))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        MembershipsOf(target.Identifier).Should().ContainSingle().Which.BandId.Should().Be(TenantSeed.SbbBandId);
    }

    [Fact]
    public async Task RoleEndpoints_ShouldReturn404_WhenBandOrOrganizationDoesNotExist()
    {
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var target = await CreateUserAsync((Roles.Musikant, Sbb));

        (await admin.PutAsJsonAsync($"users/{target.Identifier}/roles", new { RoleName = Roles.Musikant, BandId = Guid.NewGuid() })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.PutAsJsonAsync($"users/{target.Identifier}/roles", new { RoleName = Roles.Admin, OrganizationId = Guid.NewGuid() })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // --- Add an existing account to the caller's organization (#562) ---

    [Fact]
    public async Task AddMember_ShouldAddExistingAccountFromOtherOrganization_WithoutTouchingItsOtherMemberships()
    {
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var target = await CreateUserAsync((Roles.Admin, Other));

        var response = await admin.PostAsJsonAsync("users/memberships", new { target.Email, BandId = TenantSeed.SbbBandId });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty("nothing about the account or its other memberships is returned");
        var memberships = MembershipsOf(target.Identifier);
        memberships.Should().HaveCount(2);
        memberships.Should().ContainSingle(m => m.BandId == TenantSeed.SbbBandId && m.Role == Roles.Musikant && m.OrganizationId == SbbOrganizationId);
        memberships.Should().ContainSingle(m => m.OrganizationId == otherOrganization.Id && m.Role == Roles.Admin);
    }

    [Fact]
    public async Task AddMember_ShouldMakeUserWithoutMembershipsManageableAgain()
    {
        // #561: removing the last membership hides the user (404), so roles can't be granted back by id.
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var target = await CreateUserAsync((Roles.Musikant, Sbb));

        (await admin.DeleteAsync($"users/{target.Identifier}/roles/{Roles.Musikant}?{RoleQuery(Sbb)}")).IsSuccessStatusCode.Should().BeTrue();
        MembershipsOf(target.Identifier).Should().BeEmpty();
        (await admin.GetAsync($"users/{target.Identifier}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(Roles.Prosjektleder, Sbb))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await admin.PostAsJsonAsync("users/memberships", new { target.Email, BandId = TenantSeed.SbbBandId })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await admin.GetAsync($"users/{target.Identifier}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync($"users/{target.Identifier}/roles", RoleBody(Roles.Prosjektleder, Sbb))).IsSuccessStatusCode.Should().BeTrue();
        MembershipsOf(target.Identifier).Should().Contain(m => m.Role == Roles.Prosjektleder && m.BandId == TenantSeed.SbbBandId);
    }

    [Fact]
    public async Task AddMember_ShouldBeIdempotent_WhenAlreadyMemberOfTheBand()
    {
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var target = await CreateUserAsync((Roles.Musikant, Sbb));

        var response = await admin.PostAsJsonAsync("users/memberships", new { Email = target.Email.ToUpperInvariant(), BandId = TenantSeed.SbbBandId });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        MembershipsOf(target.Identifier).Should().ContainSingle();
    }

    [Fact]
    public async Task AddMember_ShouldReturn404_WhenNoAccountHasTheEmail()
    {
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));

        var response = await admin.PostAsJsonAsync("users/memberships", new { Email = $"unknown-{Guid.NewGuid():N}@user.com", BandId = TenantSeed.SbbBandId });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AddMember_ShouldAddExistingAccount_ByUserId()
    {
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var target = await CreateUserAsync((Roles.Admin, Other));

        var response = await admin.PostAsJsonAsync("users/memberships", new { UserId = target.Identifier, BandId = TenantSeed.SbbBandId });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
        MembershipsOf(target.Identifier).Should().ContainSingle(m => m.BandId == TenantSeed.SbbBandId && m.Role == Roles.Musikant);
    }

    [Fact]
    public async Task AddMember_ShouldReturn204WithoutChanges_WhenUserIdIsUnknown()
    {
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var unknownId = Guid.NewGuid();

        var response = await admin.PostAsJsonAsync("users/memberships", new { UserId = unknownId, BandId = TenantSeed.SbbBandId });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
        MembershipsOf(unknownId).Should().BeEmpty();
    }

    [Fact]
    public async Task AddMember_ShouldReturn400_WhenNeitherOrBothOfEmailAndUserIdAreGiven()
    {
        var admin = await CreateV2ClientAsync((Roles.Admin, Org));
        var target = await CreateUserAsync((Roles.Musikant, Other));

        (await admin.PostAsJsonAsync("users/memberships", new { BandId = TenantSeed.SbbBandId })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync("users/memberships", new { target.Email, UserId = target.Identifier, BandId = TenantSeed.SbbBandId })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        MembershipsOf(target.Identifier).Should().ContainSingle();
    }

    [Theory]
    [InlineData(Roles.Noteansvarlig, Org, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Prosjektleder, Sbb, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Musikant, Sbb, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Admin, Other, HttpStatusCode.NotFound)]
    public async Task AddMember_ShouldBeDenied_WhenCallerIsNotAdminInTheBandsOrganization(string callerRole, string callerScope, HttpStatusCode expected)
    {
        var caller = await CreateV2ClientAsync((callerRole, callerScope));
        var target = await CreateUserAsync((Roles.Musikant, OtherBand));

        // The band check runs before the e-mail lookup, so known and unknown e-mails get the same answer.
        (await caller.PostAsJsonAsync("users/memberships", new { target.Email, BandId = TenantSeed.SbbBandId })).StatusCode.Should().Be(expected);
        (await caller.PostAsJsonAsync("users/memberships", new { Email = $"unknown-{Guid.NewGuid():N}@user.com", BandId = TenantSeed.SbbBandId })).StatusCode.Should().Be(expected);
        MembershipsOf(target.Identifier).Should().ContainSingle();
    }

    private async Task<HttpClient> CreateV2ClientAsync(params (string Role, string Scope)[] memberships)
    {
        var client = await CreateClientAsync(memberships);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    private object RoleBody(string role, string scope) => scope switch
    {
        "both" => new { RoleName = role, BandId = TenantSeed.SbbBandId, OrganizationId = SbbOrganizationId },
        "none" => new { RoleName = role },
        _ when Resolve(scope).BandId is { } bandId => new { RoleName = role, BandId = bandId },
        _ => new { RoleName = role, OrganizationId = Resolve(scope).OrganizationId }
    };

    private string RoleQuery(string scope) => scope switch
    {
        "both" => $"bandId={TenantSeed.SbbBandId}&organizationId={SbbOrganizationId}",
        "none" => "",
        _ when Resolve(scope).BandId is { } bandId => $"bandId={bandId}",
        _ => $"organizationId={Resolve(scope).OrganizationId}"
    };

    private Membership[] MembershipsOf(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        return [.. db.Memberships.Where(m => m.UserId == userId)];
    }

    [Theory]
    [InlineData(Roles.Admin, Org, HttpStatusCode.Created, HttpStatusCode.OK)]
    [InlineData(Roles.Noteansvarlig, Org, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Prosjektleder, Sbb, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData(Roles.Admin, Other, HttpStatusCode.NotFound, HttpStatusCode.NotFound)]
    public async Task ManageBands_ShouldRequireAdminInOrganization(string role, string scope, HttpStatusCode expectedPost, HttpStatusCode expectedPut)
    {
        var bandId = await AddBandAsync(SbbOrganizationId, sortOrder: 50, inactive: false);
        var client = await CreateClientAsync((role, scope));
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        var renamed = $"Renamed band {Guid.NewGuid():N}";

        var post = await client.PostAsJsonAsync($"organizations/{SbbOrganizationId}/bands", new { Name = $"New band {Guid.NewGuid():N}", ShortName = "NB", SortOrder = 99 });
        var put = await client.PutAsJsonAsync($"organizations/{SbbOrganizationId}/bands/{bandId}", new { Name = renamed, ShortName = "RN", SortOrder = 51, Inactive = true });

        post.StatusCode.Should().Be(expectedPost, "POST band");
        put.StatusCode.Should().Be(expectedPut, "PUT band");

        using var scope2 = factory.Services.CreateScope();
        var band = scope2.ServiceProvider.GetRequiredService<SheetMusicContext>().Bands.Single(b => b.Id == bandId);
        if (expectedPut == HttpStatusCode.OK)
            (band.Name, band.ShortName, band.SortOrder, band.Inactive).Should().Be((renamed, "RN", 51, true));
        else
            band.Name.Should().NotBe(renamed);
    }

    [Fact]
    public async Task GetBands_ShouldReturnBandsInSortOrderWithInactiveFlagged()
    {
        var organizationId = otherOrganization.Id;
        var second = await AddBandAsync(organizationId, sortOrder: 2, inactive: true);
        var first = await AddBandAsync(organizationId, sortOrder: 1, inactive: false);
        var client = await CreateClientAsync((Roles.Musikant, OtherBand));
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        var bands = (await client.GetFromJsonAsync<BandDto[]>($"organizations/{organizationId}/bands"))!;

        bands.Select(b => b.OrganizationId).Should().AllBeEquivalentTo(organizationId);
        bands.Select(b => b.SortOrder).Should().BeInAscendingOrder();
        bands.Should().ContainSingle(b => b.Id == second).Which.Inactive.Should().BeTrue();
        bands.Should().ContainSingle(b => b.Id == first).Which.Inactive.Should().BeFalse();
    }

    [Fact]
    public async Task CrossOrganizationUser_ShouldGet404_ForBandsInOtherOrganization()
    {
        var bandId = await AddBandAsync(SbbOrganizationId, sortOrder: 60, inactive: false);
        var client = await CreateClientAsync((Roles.Admin, Other));
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        (await client.GetAsync($"organizations/{SbbOrganizationId}/bands")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync($"organizations/{SbbOrganizationId}/bands", new { Name = "X", ShortName = "X" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PutAsJsonAsync($"organizations/{SbbOrganizationId}/bands/{bandId}", new { Name = "X", ShortName = "X" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // A band of another organization addressed through the caller's own organization is not found either.
        (await client.PutAsJsonAsync($"organizations/{otherOrganization.Id}/bands/{bandId}", new { Name = "X", ShortName = "X" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PostBand_WithNameAlreadyUsedInOrganization_ShouldReturn409()
    {
        var existingName = await GetBandNameAsync(await AddBandAsync(SbbOrganizationId, sortOrder: 70, inactive: false));
        var client = await CreateClientAsync((Roles.Admin, Org));
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        var response = await client.PostAsJsonAsync($"organizations/{SbbOrganizationId}/bands", new { Name = $" {existingName.ToUpperInvariant()} ", ShortName = "DUP" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<SheetMusicContext>().Bands.Count(b => b.OrganizationId == SbbOrganizationId && b.Name == existingName).Should().Be(1);
    }

    [Fact]
    public async Task PutBand_WithNameOfAnotherBandInOrganization_ShouldReturn409_ButAllowKeepingOwnName()
    {
        var takenName = await GetBandNameAsync(await AddBandAsync(SbbOrganizationId, sortOrder: 71, inactive: false));
        var bandId = await AddBandAsync(SbbOrganizationId, sortOrder: 72, inactive: false);
        var ownName = await GetBandNameAsync(bandId);
        var client = await CreateClientAsync((Roles.Admin, Org));
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        var duplicate = await client.PutAsJsonAsync($"organizations/{SbbOrganizationId}/bands/{bandId}", new { Name = takenName, ShortName = "DUP" });
        var unchangedName = await client.PutAsJsonAsync($"organizations/{SbbOrganizationId}/bands/{bandId}", new { Name = ownName, ShortName = "OWN", SortOrder = 73 });

        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        unchangedName.StatusCode.Should().Be(HttpStatusCode.OK);
        (await GetBandNameAsync(bandId)).Should().Be(ownName);
    }

    private async Task<string> GetBandNameAsync(Guid bandId)
    {
        using var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<SheetMusicContext>().Bands.Single(b => b.Id == bandId).Name;
    }

    private sealed record BandDto(Guid Id, Guid OrganizationId, string Name, string ShortName, int SortOrder, bool Inactive);

    private async Task<Guid> AddBandAsync(Guid organizationId, int sortOrder, bool inactive)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var band = new Band { Id = Guid.NewGuid(), OrganizationId = organizationId, Name = $"Band {suffix}", ShortName = suffix[..8], SortOrder = sortOrder, Inactive = inactive };
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Bands.Add(band);
        await db.SaveChangesAsync();
        return band.Id;
    }

    private static Project NewProject(string name, Guid bandId) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        StartDate = DateTime.UtcNow.AddMonths(-1),
        EndDate = DateTime.UtcNow.AddMonths(1),
        BandId = bandId
    };

    private static Task<HttpResponseMessage> UpdateProjectAsync(HttpClient client, Project project) =>
        client.PutAsJsonAsync($"projects/{project.Id}", new { project.Name, Comments = "Updated", project.StartDate, project.EndDate });

    private void ProjectShouldExist(Guid projectId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Projects.Any(p => p.Id == projectId).Should().BeTrue();
    }

    private async Task<HttpClient> CreateClientAsync(params (string Role, string Scope)[] memberships)
    {
        var testUser = await CreateUserAsync(memberships);
        return factory.CreateClientWithTestToken(testUser);
    }

    private async Task<TestUser> CreateUserAsync(params (string Role, string Scope)[] memberships)
    {
        var testUser = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Tenant authorization user",
            Email = $"tenant-auth-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!"
        };

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        (await userManager.CreateAsync(testUser.AsApplicationUser(), testUser.Password)).Succeeded.Should().BeTrue();

        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Memberships.AddRange(memberships.Select(m =>
        {
            var (organizationId, bandId) = Resolve(m.Scope);
            return new Membership { Id = Guid.NewGuid(), UserId = testUser.Identifier, OrganizationId = organizationId, BandId = bandId, Role = m.Role };
        }));
        await db.SaveChangesAsync();

        return testUser;
    }

    private (Guid OrganizationId, Guid? BandId) Resolve(string scope) => scope switch
    {
        Org => (SbbOrganizationId, null),
        Sbb => (SbbOrganizationId, TenantSeed.SbbBandId),
        SbbUng => (SbbOrganizationId, TenantSeed.SbbUngBandId),
        Other => (otherOrganization.Id, null),
        OtherBand => (otherOrganization.Id, otherOrganization.Bands.Single().Id),
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null)
    };
}
