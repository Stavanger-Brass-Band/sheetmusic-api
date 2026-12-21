using FluentAssertions;
using Microsoft.AspNetCore.Identity;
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
    public async Task ProsjektlederInSbbUng_ShouldNotCreateProject_SinceProjectsAreCreatedInSbb()
    {
        var client = await CreateClientAsync((Roles.Prosjektleder, SbbUng));

        var response = await client.PostAsJsonAsync("projects", new { Name = $"Ung create {Guid.NewGuid():N}", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(1) });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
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

        return factory.CreateClientWithTestToken(testUser);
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
