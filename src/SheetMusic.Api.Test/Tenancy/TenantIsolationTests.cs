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
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Tenancy;

/// <summary>
/// Tenant query filters (#498): two organizations with the same kind of data, and users that are members of only
/// one of them. Ids from the other organization are not found (404, not 403) and lists never include its rows.
/// </summary>
public class TenantIsolationTests : IClassFixture<SheetMusicWebAppFactory>, IAsyncLifetime
{
    private readonly SheetMusicWebAppFactory factory;
    private readonly TenantData orgA;
    private readonly TenantData orgB;

    /// <summary>An organization admin in org B only (global Admin role, so only the tenant filter tells A from B).</summary>
    private readonly TestUser orgBAdmin;

    public TenantIsolationTests(SheetMusicWebAppFactory factory)
    {
        this.factory = factory;

        // The fixture is shared by the tests in this class, so every test gets its own names; both organizations
        // use the same archive numbers.
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var archiveNumber = Random.Shared.Next(10_000, 1_000_000);
        orgA = TenantData.Create($"A-{suffix}", TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbBandId, archiveNumber);
        orgB = TenantData.Create($"B-{suffix}", Guid.NewGuid(), Guid.NewGuid(), archiveNumber);
        orgBAdmin = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Bodil Org B",
            Email = $"orgb-{suffix}@user.com",
            Password = "IntgTest123!",
            IsAdministrator = true
        };
    }

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        db.Organizations.Add(new Organization
        {
            Id = orgB.OrganizationId,
            Name = "Other Brass Band",
            ShortName = "OBB",
            Slug = $"obb-{orgB.OrganizationId:N}",
            Bands = [new Band { Id = orgB.BandId, Name = "Other Brass Band", ShortName = "OBB" }]
        });
        await db.SaveChangesAsync();

        var orgBUser = orgBAdmin.AsApplicationUser();
        (await userManager.CreateAsync(orgBUser, orgBAdmin.Password)).Succeeded.Should().BeTrue();
        (await userManager.AddToRoleAsync(orgBUser, Roles.Admin)).Succeeded.Should().BeTrue();
        db.Memberships.Add(new Membership { Id = Guid.NewGuid(), UserId = orgBUser.Id, OrganizationId = orgB.OrganizationId, Role = Roles.Admin });

        // Org A's musician is the factory's Musikant (SBB through the role fallback); org B's is the org B admin.
        orgA.Seed(db, existingMusicianId: TestUser.Musikant.Identifier, userId: TestUser.Musikant.Identifier);
        orgB.Seed(db, existingMusicianId: null, userId: orgBUser.Id);
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public static TheoryData<string> ResourceRoutes => new()
    {
        "sheetmusic/sets/{set}",
        "sheetmusic/sets/{setTitle}",
        "sheetmusic/sets/{set}/parts",
        "sheetmusic/sets/{set}/parts/{part}",
        "sheetmusic/sets/{set}/categories",
        "sheetmusic/sets/{set}/zip/token",
        "parts/{part}",
        "parts/{partName}",
        "categories/{category}",
        "projects/{project}",
        "projects/{project}/sets",
    };

    [Theory]
    [MemberData(nameof(ResourceRoutes))]
    public async Task OtherOrganizationsIds_ShouldBeNotFound_WhileOwnIdsAreFound(string route)
    {
        var orgAClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var orgBClient = factory.CreateClientWithTestToken(orgBAdmin);

        (await orgAClient.GetAsync(orgA.Route(route))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await orgBClient.GetAsync(orgB.Route(route))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await orgAClient.GetAsync(orgB.Route(route))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgBClient.GetAsync(orgA.Route(route))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("sheetmusic/sets")]
    [InlineData("sheetmusic/sets?$expand=parts,projects")]
    [InlineData("parts")]
    [InlineData("categories")]
    [InlineData("projects")]
    [InlineData("musicians?api-version=2.0")]
    public async Task Lists_ShouldOnlyContainOwnOrganizationsRows(string route)
    {
        var orgAList = await GetStringAsync(factory.CreateClientWithTestToken(TestUser.Administrator), route);
        var orgBList = await GetStringAsync(factory.CreateClientWithTestToken(orgBAdmin), route);

        orgA.AssertListed(orgAList, route);
        orgB.AssertNotListed(orgAList);
        orgB.AssertListed(orgBList, route);
        orgA.AssertNotListed(orgBList);
    }

    [Fact]
    public async Task WritesToOtherOrganizationsIds_ShouldBeNotFound_AndChangeNothing()
    {
        var orgBClient = factory.CreateClientWithTestToken(orgBAdmin);

        (await orgBClient.DeleteAsync($"sheetmusic/sets/{orgA.SetId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgBClient.DeleteAsync($"parts/{orgA.PartId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgBClient.DeleteAsync($"categories/{orgA.CategoryId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgBClient.DeleteAsync($"projects/{orgA.ProjectId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.SheetMusicSets.IgnoreQueryFilters().AnyAsync(s => s.Id == orgA.SetId)).Should().BeTrue();
        (await db.MusicParts.IgnoreQueryFilters().AnyAsync(p => p.Id == orgA.PartId)).Should().BeTrue();
        (await db.Categories.IgnoreQueryFilters().AnyAsync(c => c.Id == orgA.CategoryId)).Should().BeTrue();
        (await db.Projects.IgnoreQueryFilters().AnyAsync(p => p.Id == orgA.ProjectId)).Should().BeTrue();
    }

    [Fact]
    public async Task SameOrganizationForbidden_ShouldStayForbidden_WhileOtherOrganizationIsNotFound()
    {
        // The Musikant plays none of the set's parts and the set is in no project: 403 as before #498.
        var musikantClient = factory.CreateClientWithTestToken(TestUser.Musikant);

        (await musikantClient.GetAsync($"sheetmusic/sets/{orgA.UnplayedSetId}/zip/token")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await musikantClient.GetAsync($"sheetmusic/sets/{orgB.UnplayedSetId}/zip/token")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AnonymousDownload_ShouldBeScopedToTheTokenOwnersOrganizations()
    {
        var orgBClient = factory.CreateClientWithTestToken(orgBAdmin);
        var anonymousClient = factory.CreateClient();

        var token = await GetDownloadTokenAsync(orgBClient, orgB.SetId);
        (await anonymousClient.GetAsync($"sheetmusic/sets/{orgB.SetId}/parts/{orgB.PartId}/pdf?downloadToken={token}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        token = await GetDownloadTokenAsync(orgBClient, orgB.SetId);
        (await anonymousClient.GetAsync($"sheetmusic/sets/{orgB.SetId}/zip?downloadToken={token}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // An org B token never reaches org A's set, even though it has the same archive number.
        token = await GetDownloadTokenAsync(orgBClient, orgB.SetId);
        (await anonymousClient.GetAsync($"sheetmusic/sets/{orgA.SetId}/zip?downloadToken={token}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await anonymousClient.GetAsync($"sheetmusic/sets/{orgB.SetId}/zip"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound, "without a token there is no tenant, so nothing is visible");
    }

    private static async Task<string> GetDownloadTokenAsync(HttpClient client, Guid setId)
    {
        var response = await client.GetAsync($"sheetmusic/sets/{setId}/zip/token");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadAsStringAsync()).Trim('"');
    }

    private static async Task<string> GetStringAsync(HttpClient client, string route)
    {
        var response = await client.GetAsync(route);
        response.StatusCode.Should().Be(HttpStatusCode.OK, route);
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>One organization's archive: sets with a part and a category, a project and a musician.</summary>
    private sealed record TenantData(
        string Label,
        Guid OrganizationId,
        Guid BandId,
        int ArchiveNumber,
        Guid SetId,
        Guid UnplayedSetId,
        Guid PartId,
        Guid CategoryId,
        Guid ProjectId)
    {
        private string SetTitle => $"Isolation set {Label}";
        private string PartName => $"Isolation part {Label}";
        private string AliasName => $"Isolation alias {Label}";

        public static TenantData Create(string label, Guid organizationId, Guid bandId, int archiveNumber) =>
            new(label, organizationId, bandId, archiveNumber, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        public void Seed(SheetMusicContext db, Guid? existingMusicianId, Guid userId)
        {
            db.SheetMusicSets.AddRange(
                new SheetMusicSet(ArchiveNumber, SetTitle) { Id = SetId, OrganizationId = OrganizationId },
                new SheetMusicSet(ArchiveNumber + 1, $"Unplayed set {Label}") { Id = UnplayedSetId, OrganizationId = OrganizationId });
            db.MusicParts.Add(new MusicPart
            {
                Id = PartId,
                Name = PartName,
                Indexable = true,
                OrganizationId = OrganizationId,
                Aliases = [new MusicPartAlias { Id = Guid.NewGuid(), Alias = AliasName, Enabled = true }]
            });
            db.Categories.Add(new Category { Id = CategoryId, Name = $"Isolation category {Label}", OrganizationId = OrganizationId });
            db.SheetMusicParts.Add(new SheetMusicPart { Id = Guid.NewGuid(), SetId = SetId, MusicPartId = PartId });
            db.SheetMusicCategories.Add(new SheetMusicCategory { Id = Guid.NewGuid(), SheetMusicSetId = SetId, CategoryId = CategoryId });
            db.Projects.Add(new Project
            {
                Id = ProjectId,
                Name = $"Isolation project {Label}",
                BandId = BandId,
                StartDate = DateTime.UtcNow.AddDays(-1),
                EndDate = DateTime.UtcNow.AddDays(30),
                SetConnections = [new ProjectSheetMusicSet { Id = Guid.NewGuid(), SheetMusicSetId = SetId }]
            });

            var musicianId = existingMusicianId ?? Guid.NewGuid();
            if (existingMusicianId is null)
                db.Musicians.Add(new Musician { Id = musicianId, Name = $"Isolation musician {Label}", BandId = BandId, ApplicationUserId = userId });
            db.Add(new MusicianMusicPart { Id = Guid.NewGuid(), MusicianId = musicianId, MusicPartId = PartId });
        }

        public string Route(string template) => template
            .Replace("{setTitle}", Uri.EscapeDataString(SetTitle))
            .Replace("{set}", SetId.ToString())
            .Replace("{partName}", Uri.EscapeDataString(PartName))
            .Replace("{part}", PartId.ToString())
            .Replace("{category}", CategoryId.ToString())
            .Replace("{project}", ProjectId.ToString());

        public void AssertListed(string body, string route)
        {
            var expected = route.Split('?')[0] switch
            {
                "sheetmusic/sets" => SetId,
                "parts" => PartId,
                "categories" => CategoryId,
                "projects" => ProjectId,
                _ => PartId, // musicians are listed with their assigned parts
            };
            body.Should().Contain(expected.ToString(), $"org {Label}'s own rows must be listed for {route}");
        }

        public void AssertNotListed(string body)
        {
            foreach (var id in new[] { SetId, UnplayedSetId, PartId, CategoryId, ProjectId })
                body.Should().NotContain(id.ToString(), $"org {Label}'s rows must not leak to the other organization");
            body.Should().NotContain(Label, $"no name, title or alias of org {Label} may leak");
        }
    }
}
