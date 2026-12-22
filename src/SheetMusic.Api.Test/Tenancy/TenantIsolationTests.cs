using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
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
        "sheetmusic/sets/{set}?api-version=2.0",
        "parts/{part}?api-version=2.0",
        "parts/{partName}?api-version=2.0",
        "categories/{category}?api-version=2.0",
        "projects/{project}?api-version=2.0",
        "projects/{project}/sets?api-version=2.0",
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
    [InlineData("sheetmusic/sets?api-version=2.0")]
    [InlineData("parts?api-version=2.0")]
    [InlineData("categories?api-version=2.0")]
    [InlineData("projects?api-version=2.0")]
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

    [Theory]
    [InlineData("parts/{part}", "organizationId")]
    [InlineData("categories/{category}", "organizationId")]
    [InlineData("sheetmusic/sets/{set}", "organizationId")]
    [InlineData("projects/{project}", "bandId")]
    public async Task V2Responses_ShouldCarryOwnerIds_WhileV1ResponsesAreUnchanged(string route, string ownerProperty)
    {
        var client = factory.CreateClientWithTestToken(orgBAdmin);
        var expectedOwner = ownerProperty == "bandId" ? orgB.BandId : orgB.OrganizationId;

        var v2 = await client.GetFromJsonAsync<System.Text.Json.JsonElement>(orgB.Route(route) + "?api-version=2.0");
        v2.GetProperty(ownerProperty).GetGuid().Should().Be(expectedOwner);

        var v1 = await client.GetFromJsonAsync<System.Text.Json.JsonElement>(orgB.Route(route));
        v1.TryGetProperty(ownerProperty, out _).Should().BeFalse("v1 contracts must stay unchanged");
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

    [Theory]
    [InlineData("set")]
    [InlineData("musician")]
    public async Task DeletePart_ShouldBeConflict_WhenOnlyLinkIsHiddenByTheTenantFilter(string linkedTo)
    {
        var part = new MusicPart { Id = Guid.NewGuid(), Name = $"Linked-{Guid.NewGuid():N}", OrganizationId = orgB.OrganizationId };
        var linkId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.MusicParts.Add(part);
            // A cross-organization link, as could be created before #677, to a row org B's admin can't see.
            if (linkedTo == "set")
            {
                db.SheetMusicParts.Add(new SheetMusicPart { Id = linkId, SetId = orgA.SetId, MusicPartId = part.Id });
            }
            else
            {
                var musicianId = (await db.Musicians.IgnoreQueryFilters()
                    .SingleAsync(m => m.BandId == orgA.BandId && m.ApplicationUserId == TestUser.Musikant.Identifier)).Id;
                db.Add(new MusicianMusicPart { Id = linkId, MusicianId = musicianId, MusicPartId = part.Id });
            }
            await db.SaveChangesAsync();
        }

        var response = await factory.CreateClientWithTestToken(orgBAdmin).DeleteAsync($"parts/{part.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        orgA.AssertNotListed(await response.Content.ReadAsStringAsync(), linkedTo);
        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var linkRemains = linkedTo == "set"
            ? await verifyDb.SheetMusicParts.IgnoreQueryFilters().AnyAsync(l => l.Id == linkId)
            : await verifyDb.Set<MusicianMusicPart>().IgnoreQueryFilters().AnyAsync(l => l.Id == linkId);
        linkRemains.Should().BeTrue();
    }

    [Fact]
    public async Task OrganizationEndpoints_ShouldBeNotFound_ForOtherOrganization_AndChangeNothing()
    {
        var orgAClient = OrganizationsClient(TestUser.Administrator);
        var orgBClient = OrganizationsClient(orgBAdmin);
        var orgAPath = $"organizations/{orgA.OrganizationId}";
        var orgBPath = $"organizations/{orgB.OrganizationId}";

        (await orgAClient.GetAsync(orgAPath)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await orgBClient.GetAsync(orgBPath)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await orgAClient.GetAsync(orgBPath)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgBClient.GetAsync(orgAPath)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgBClient.GetAsync($"{orgAPath}/logo")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgBClient.PutAsJsonAsync(orgAPath, new { Name = "Hijacked", ShortName = "HJ" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        using (var logo = new MultipartFormDataContent { { new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]), "file", "logo.png" } })
            (await orgBClient.PutAsync($"{orgAPath}/logo", logo)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgBClient.DeleteAsync($"{orgAPath}/logo")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.Organizations.SingleAsync(o => o.Id == orgA.OrganizationId)).Name.Should().NotBe("Hijacked");
    }

    [Fact]
    public async Task UpdateOrganization_ShouldBeForbidden_ForSameOrganizationNonAdmin()
    {
        var musikant = OrganizationsClient(TestUser.Musikant);

        (await musikant.GetAsync($"organizations/{orgA.OrganizationId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await musikant.PutAsJsonAsync($"organizations/{orgA.OrganizationId}", new { Name = "Changed", ShortName = "CH" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private HttpClient OrganizationsClient(TestUser user)
    {
        var client = factory.CreateClientWithTestToken(user);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    // Secondary resources in a write's body (follow-up from #500): the primary resource is the caller's own, the
    // referenced one belongs to the other organization and must be not found, not attached.

    [Fact]
    public async Task AssignSetToProject_ShouldBeNotFound_WhenSetBelongsToOtherOrganization()
    {
        var orgBClient = factory.CreateClientWithTestToken(orgBAdmin);

        foreach (var setIdentifier in new[] { orgA.SetId.ToString(), orgA.SetTitle })
        {
            var response = await orgBClient.PostAsJsonAsync($"projects/{orgB.ProjectId}/sets", new { SetIdentifiers = new[] { setIdentifier } });

            response.StatusCode.Should().Be(HttpStatusCode.NotFound, setIdentifier);
            orgA.AssertNotListed(await response.Content.ReadAsStringAsync(), setIdentifier);
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.ProjectSheetMusicSets.IgnoreQueryFilters().Where(c => c.ProjectId == orgB.ProjectId).Select(c => c.SheetMusicSetId).ToListAsync())
            .Should().Equal(orgB.SetId);
    }

    [Fact]
    public async Task AssignCategoryToSet_ShouldBeNotFound_WhenCategoryBelongsToOtherOrganization()
    {
        var orgBClient = factory.CreateClientWithTestToken(orgBAdmin);

        foreach (var categoryIdentifier in new[] { orgA.CategoryId.ToString(), orgA.CategoryName })
        {
            var response = await orgBClient.PostAsJsonAsync($"sheetmusic/sets/{orgB.SetId}/categories", new { CategoryIdentifier = categoryIdentifier });

            response.StatusCode.Should().Be(HttpStatusCode.NotFound, categoryIdentifier);
            orgA.AssertNotListed(await response.Content.ReadAsStringAsync(), categoryIdentifier);
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.SheetMusicCategories.IgnoreQueryFilters().Where(c => c.SheetMusicSetId == orgB.SetId).Select(c => c.CategoryId).ToListAsync())
            .Should().Equal(orgB.CategoryId);
    }

    [Fact]
    public async Task ChangePart_ShouldBeNotFound_WhenReplacementPartBelongsToOtherOrganization()
    {
        var orgBClient = factory.CreateClientWithTestToken(orgBAdmin);

        foreach (var partIdentifier in new[] { orgA.PartId.ToString(), orgA.PartName, orgA.AliasName })
        {
            var response = await orgBClient.PutAsJsonAsync($"sheetmusic/sets/{orgB.SetId}/parts/{orgB.PartId}?api-version=2.0", new { PartIdentifier = partIdentifier });

            response.StatusCode.Should().Be(HttpStatusCode.NotFound, partIdentifier);
            orgA.AssertNotListed(await response.Content.ReadAsStringAsync(), partIdentifier);
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.SheetMusicParts.IgnoreQueryFilters().Where(p => p.SetId == orgB.SetId).Select(p => p.MusicPartId).ToListAsync())
            .Should().Equal(orgB.PartId);
    }

    // Per-organization rules in commands (#503).

    [Fact]
    public async Task TwoOrganizations_ShouldEachGetArchiveNumberOne_AndAPartNamedKornett1()
    {
        var first = await CreateOrganizationWithAdminAsync();
        var second = await CreateOrganizationWithAdminAsync();

        foreach (var (organizationId, admin) in new[] { first, second })
        {
            var client = factory.CreateClientWithTestToken(admin);

            (await client.PostAsJsonAsync("sheetmusic/sets", new { Title = $"Set {organizationId:N}" })).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.PostAsJsonAsync("parts", new { Name = "Kornett 1", SortOrder = 1, Indexable = true })).IsSuccessStatusCode.Should().BeTrue();
            (await client.PostAsJsonAsync("parts", new { Name = "Kornett 1", SortOrder = 1, Indexable = true })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        foreach (var organizationId in new[] { first.OrganizationId, second.OrganizationId })
        {
            (await db.SheetMusicSets.IgnoreQueryFilters().Where(s => s.OrganizationId == organizationId).Select(s => s.ArchiveNumber).ToListAsync())
                .Should().Equal(1);
            (await db.MusicParts.IgnoreQueryFilters().Where(p => p.OrganizationId == organizationId).Select(p => p.Name).ToListAsync())
                .Should().Equal("Kornett 1");
        }
    }

    [Fact]
    public async Task AssignSetToProject_ShouldBeNotFound_WhenSetIsFromOtherOrganizationTheCallerCanAlsoSee()
    {
        var client = factory.CreateClientWithTestToken(await CreateAdminInBothOrganizationsAsync());

        var response = await client.PostAsJsonAsync($"projects/{orgA.ProjectId}/sets", new { SetIdentifiers = new[] { orgB.SetId.ToString() } });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.ProjectSheetMusicSets.IgnoreQueryFilters().Where(c => c.ProjectId == orgA.ProjectId).Select(c => c.SheetMusicSetId).ToListAsync())
            .Should().Equal(orgA.SetId);
    }

    [Fact]
    public async Task AssignPartsToMusician_ShouldBeNotFound_WhenPartIsFromOtherOrganizationTheCallerCanAlsoSee()
    {
        var client = factory.CreateClientWithTestToken(await CreateAdminInBothOrganizationsAsync());

        var request = new HttpRequestMessage(HttpMethod.Put, $"users/{TestUser.Musikant.Identifier}/parts?api-version=2.0")
        {
            Content = JsonContent.Create(new { PartIds = new[] { orgB.PartId } })
        };
        request.Headers.Add(ActiveBandScope.HeaderName, orgA.BandId.ToString());
        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.Set<MusicianMusicPart>().IgnoreQueryFilters().AnyAsync(mp => mp.MusicPartId == orgB.PartId && mp.Musician.ApplicationUserId == TestUser.Musikant.Identifier))
            .Should().BeFalse();
    }

    [Fact]
    public async Task AssignPartsToMusician_ShouldRequireHeader_WhenCallerAdministersSeveralOrganizations()
    {
        var client = factory.CreateClientWithTestToken(await CreateAdminInBothOrganizationsAsync());

        var response = await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}/parts?api-version=2.0", new { PartIds = new[] { orgA.PartId } });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AssignPartsToMusician_ShouldUseOrgBBand_ForOrgBAdminAndOrgBUser_ButNotReachOrgAUsers()
    {
        var orgBUser = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Musikant Org B",
            Email = $"musikant-orgb-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!"
        };
        using (var setupScope = factory.Services.CreateScope())
        {
            var userManager = setupScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var setupDb = setupScope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            (await userManager.CreateAsync(orgBUser.AsApplicationUser(), orgBUser.Password)).Succeeded.Should().BeTrue();
            setupDb.Memberships.Add(new Membership { Id = Guid.NewGuid(), UserId = orgBUser.Identifier, OrganizationId = orgB.OrganizationId, BandId = orgB.BandId, Role = Roles.Musikant });
            await setupDb.SaveChangesAsync();
        }
        var client = factory.CreateClientWithTestToken(orgBAdmin);

        (await client.PutAsJsonAsync($"users/{orgBUser.Identifier}/parts?api-version=2.0", new { PartIds = new[] { orgB.PartId } }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}/parts?api-version=2.0", new { PartIds = new[] { orgB.PartId } }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound, "an org A user is outside the org B admin's organizations");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var musician = await db.Musicians.IgnoreQueryFilters().SingleAsync(m => m.ApplicationUserId == orgBUser.Identifier);
        musician.BandId.Should().Be(orgB.BandId);
        (await db.Set<MusicianMusicPart>().IgnoreQueryFilters().AnyAsync(mp => mp.MusicianId == musician.Id && mp.MusicPartId == orgB.PartId))
            .Should().BeTrue();
    }

    [Fact]
    public async Task CreateProject_ShouldUseHeaderBand_ForUserInSeveralOrganizations()
    {
        var client = factory.CreateClientWithTestToken(await CreateAdminInBothOrganizationsAsync());

        var request = new HttpRequestMessage(HttpMethod.Post, "projects")
        {
            Content = JsonContent.Create(new { Name = $"Org B project {Guid.NewGuid():N}", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(1) })
        };
        request.Headers.Add(ActiveBandScope.HeaderName, orgB.BandId.ToString());
        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var created = await response.Content.ReadFromJsonAsync<SheetMusic.Api.Projects.ViewModels.ApiProject>();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.Projects.IgnoreQueryFilters().SingleAsync(p => p.Id == created!.Id)).BandId.Should().Be(orgB.BandId);

        (await client.PostAsJsonAsync("projects", new { Name = $"No header {Guid.NewGuid():N}", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(1) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the user reaches bands in several organizations");
    }

    /// <summary>An organization admin in both org A and org B, so only the commands' own checks keep them apart.</summary>
    private async Task<TestUser> CreateAdminInBothOrganizationsAsync()
    {
        var admin = NewAdmin("both");
        using var scope = factory.Services.CreateScope();
        await CreateAdminAsync(scope, admin, orgA.OrganizationId, orgB.OrganizationId);
        return admin;
    }

    private async Task<(Guid OrganizationId, TestUser Admin)> CreateOrganizationWithAdminAsync()
    {
        var organizationId = Guid.NewGuid();
        var admin = NewAdmin("single");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Organizations.Add(new Organization
        {
            Id = organizationId,
            Name = $"Org {organizationId:N}",
            ShortName = "ORG",
            Slug = $"org-{organizationId:N}",
            Bands = [new Band { Id = Guid.NewGuid(), Name = $"Band {organizationId:N}", ShortName = "BND" }]
        });
        await db.SaveChangesAsync();
        await CreateAdminAsync(scope, admin, organizationId);
        return (organizationId, admin);
    }

    private static TestUser NewAdmin(string kind) => new()
    {
        Identifier = Guid.NewGuid(),
        Name = $"Admin {kind}",
        Email = $"admin-{kind}-{Guid.NewGuid():N}@user.com",
        Password = "IntgTest123!",
        IsAdministrator = true
    };

    private static async Task CreateAdminAsync(IServiceScope scope, TestUser admin, params Guid[] organizationIds)
    {
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var user = admin.AsApplicationUser();
        (await userManager.CreateAsync(user, admin.Password)).Succeeded.Should().BeTrue();
        (await userManager.AddToRoleAsync(user, Roles.Admin)).Succeeded.Should().BeTrue();
        foreach (var organizationId in organizationIds)
            db.Memberships.Add(new Membership { Id = Guid.NewGuid(), UserId = user.Id, OrganizationId = organizationId, Role = Roles.Admin });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ProsjektlederInSbbUng_ShouldBeForbidden_ToAssignOrUnassignSetsOnSbbProject()
    {
        // Same organization, other band: the SBB project is visible, so this is 403 rather than 404. Modelled like
        // #500's TenantAuthorizationTests: a band-scoped Membership only, no organization-wide or AspNet role.
        var prosjektleder = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Prosjektleder SBB Ung",
            Email = $"prosjektleder-sbbung-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!"
        };
        using (var setupScope = factory.Services.CreateScope())
        {
            var userManager = setupScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            (await userManager.CreateAsync(prosjektleder.AsApplicationUser(), prosjektleder.Password)).Succeeded.Should().BeTrue();
            var setupDb = setupScope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            setupDb.Memberships.Add(new Membership
            {
                Id = Guid.NewGuid(),
                UserId = prosjektleder.Identifier,
                OrganizationId = TenantSeed.StavangerBrassBandOrganizationId,
                BandId = TenantSeed.SbbUngBandId,
                Role = Roles.Prosjektleder
            });
            await setupDb.SaveChangesAsync();
        }
        var client = factory.CreateClientWithTestToken(prosjektleder);

        (await client.PostAsJsonAsync($"projects/{orgA.ProjectId}/sets", new { SetIdentifiers = new[] { orgA.UnplayedSetId.ToString() } }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var delete = new HttpRequestMessage(HttpMethod.Delete, $"projects/{orgA.ProjectId}/sets")
        {
            Content = JsonContent.Create(new { SetIdentifiers = new[] { orgA.SetId.ToString() } })
        };
        (await client.SendAsync(delete)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.ProjectSheetMusicSets.Where(c => c.ProjectId == orgA.ProjectId).Select(c => c.SheetMusicSetId).ToListAsync())
            .Should().Equal(orgA.SetId);
    }

    [Fact]
    public async Task SameOrganizationForbidden_ShouldStayForbidden_WhileOtherOrganizationIsNotFound()
    {
        // The Musikant plays none of the set's parts and the set is in no project: 403 as before #498.
        var musikantClient = factory.CreateClientWithTestToken(TestUser.Musikant);

        (await musikantClient.GetAsync($"sheetmusic/sets/{orgA.UnplayedSetId}/zip/token")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await musikantClient.GetAsync($"sheetmusic/sets/{orgB.UnplayedSetId}/zip/token")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// Every anonymous endpoint, and why it can't leak another organization's data. A new [AllowAnonymous] action
    /// fails this test until it is reviewed and listed here.
    /// </summary>
    private static readonly string[] IntentionallyAnonymousEndpoints =
    [
        // Identity: no tenant data.
        "UsersController.AuthenticateAsync",
        "UsersController.RegisterAsync",
        "UsersController.GetPasswordRequirementsAsync",
        "UsersController.ForgotPasswordAsync",
        "UsersController.ResetPasswordAsync",
        // Download token scoped to the token owner's organizations (see AnonymousDownload test below).
        "SheetMusicController.GetSinglePartFile",
        "SheetMusicController.GetPartsForSetAzZip",
        // Login page profile (#518): name, short name, slug and logo of an active organization by exact slug only.
        "OrganizationsController.GetPublicOrganization",
        "OrganizationsController.GetPublicLogo",
    ];

    [Fact]
    public void AnonymousEndpoints_ShouldOnlyBeTheIntentionallyAnonymousOnes()
    {
        var anonymous = typeof(Program).Assembly.GetTypes()
            .Where(t => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
                .Where(m => m.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), true)
                    || t.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), true))
                .Select(m => $"{t.Name}.{m.Name}"))
            .ToList();

        anonymous.Should().BeEquivalentTo(IntentionallyAnonymousEndpoints);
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
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "without a token there is no tenant, so nothing is looked up");

        // A signed-in caller gets 404 outside the tenant, whatever the token says.
        (await orgBClient.GetAsync($"sheetmusic/sets/{orgA.SetId}/zip?downloadToken=invalid"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgBClient.GetAsync($"sheetmusic/sets/{orgA.SetId}/parts/{orgA.PartId}/pdf?downloadToken=invalid"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("zip?downloadToken=invalid")]
    [InlineData("parts/{part}/pdf")]
    [InlineData("parts/{part}/pdf?downloadToken=invalid")]
    public async Task AnonymousDownload_ShouldNotRevealWhetherResourceExists_WhenTokenIsBad(string download)
    {
        var anonymousClient = factory.CreateClient();

        async Task<string> GetAsync(Guid setId, Guid partId)
        {
            var response = await anonymousClient.GetAsync($"sheetmusic/sets/{setId}/{download.Replace("{part}", partId.ToString())}");
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            body["detail"]!.GetValue<string>().Should().Be("Download token must be provided and valid");
            body.Remove("traceId"); // Unique per request.
            return body.ToJsonString();
        }

        var existing = await GetAsync(orgB.SetId, orgB.PartId);

        (await GetAsync(Guid.NewGuid(), Guid.NewGuid())).Should().Be(existing);
    }

    [Fact]
    public async Task PartSearch_ShouldOnlyReturnOwnOrganizationsParts()
    {
        var orgAClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var orgBClient = factory.CreateClientWithTestToken(orgBAdmin);

        (await orgAClient.PostAsync("parts/index", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await orgBClient.PostAsync("parts/index", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Every indexed part carries its organization.
        var indexed = factory.FakeIndexAdmin.PartIndexItems.ToList();
        indexed.Should().Contain(p => p.Id == orgA.PartId.ToString() && p.OrganizationId == orgA.OrganizationId.ToString());
        indexed.Should().Contain(p => p.Id == orgB.PartId.ToString() && p.OrganizationId == orgB.OrganizationId.ToString());
        indexed.Should().OnlyContain(p => !string.IsNullOrEmpty(p.OrganizationId));

        // Both organizations' parts match the shared prefix; each caller only gets its own.
        var orgBResult = await GetStringAsync(orgBClient, $"parts/index?searchTerm={Uri.EscapeDataString("Isolation part")}");
        orgBResult.Should().Contain(orgB.PartId.ToString());
        orgA.AssertNotListed(orgBResult);

        var orgAResult = await GetStringAsync(orgAClient, $"parts/index?searchTerm={Uri.EscapeDataString(orgA.AliasName)}");
        orgAResult.Should().Contain(orgA.PartId.ToString());
        orgB.AssertNotListed(orgAResult);

        // Searching for another organization's exact alias finds nothing.
        (await orgAClient.GetAsync($"parts/index?searchTerm={Uri.EscapeDataString(orgB.AliasName)}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgBClient.GetAsync($"parts/index?searchTerm={Uri.EscapeDataString(orgA.AliasName)}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RebuildPartIndex_ShouldRemoveOwnOutdatedDocuments_AndLeaveOtherOrganizationsUnchanged()
    {
        var nonIndexableId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.MusicParts.Add(new MusicPart { Id = nonIndexableId, Name = $"Hidden {Guid.NewGuid():N}", Indexable = false, OrganizationId = orgB.OrganizationId });
            db.MusicPartAliases.Add(new MusicPartAlias { Id = Guid.NewGuid(), Alias = "Disabled alias", Enabled = false, MusicPartId = orgB.PartId });
            await db.SaveChangesAsync();
        }

        static PartIndex Stale(Guid id, Guid? organizationId) =>
            new() { Id = id.ToString(), PartName = "Stale", Aliases = [], OrganizationId = organizationId?.ToString()! };

        var deleted = Stale(Guid.NewGuid(), orgB.OrganizationId);
        var otherDeleted = Stale(Guid.NewGuid(), orgA.OrganizationId);
        var otherCurrent = Stale(orgA.PartId, orgA.OrganizationId);
        // Documents from before #511 have no organizationId.
        var legacyNonIndexable = Stale(nonIndexableId, null);
        var legacyIndexable = Stale(orgB.PartId, null);
        var index = factory.FakeIndexAdmin;
        index.PartIndexItems.AddRange([deleted, otherDeleted, otherCurrent, legacyNonIndexable, legacyIndexable]);

        (await factory.CreateClientWithTestToken(orgBAdmin).PostAsync("parts/index", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        index.PartIndexItems.Should().Contain(otherDeleted).And.Contain(otherCurrent)
            .And.NotContain(deleted).And.NotContain(legacyNonIndexable);
        var rebuilt = index.PartIndexItems.Single(p => p.Id == orgB.PartId.ToString());
        rebuilt.OrganizationId.Should().Be(orgB.OrganizationId.ToString());
        rebuilt.PartName.Should().Be(orgB.PartName);
        rebuilt.Aliases.Should().Equal(orgB.AliasName);
        index.RemovedKeys.Should().NotContain([otherDeleted.Id, otherCurrent.Id, orgB.PartId.ToString()]);
    }

    [Fact]
    public async Task RebuildPartIndex_ShouldRequireAdminInTheSelectedOrganization()
    {
        var user = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Noteansvarlig A, Admin B",
            Email = $"mixed-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!"
        };
        await CreateUserAsync(user,
            new Membership { OrganizationId = orgA.OrganizationId, Role = Roles.Noteansvarlig },
            new Membership { OrganizationId = orgB.OrganizationId, Role = Roles.Admin });
        var client = factory.CreateClientWithTestToken(user);

        async Task<HttpStatusCode> RebuildAsync(Guid? bandId)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "parts/index");
            if (bandId is { } id)
                request.Headers.Add(ActiveBandScope.HeaderName, id.ToString());
            return (await client.SendAsync(request)).StatusCode;
        }

        (await RebuildAsync(null)).Should().Be(HttpStatusCode.BadRequest);
        (await RebuildAsync(orgA.BandId)).Should().Be(HttpStatusCode.Forbidden);
        factory.FakeIndexAdmin.UploadedDocuments.Should().NotContain(p => p.Id == orgA.PartId.ToString() || p.Id == orgB.PartId.ToString());

        (await RebuildAsync(orgB.BandId)).Should().Be(HttpStatusCode.NoContent);
        factory.FakeIndexAdmin.UploadedDocuments.Should().Contain(p => p.Id == orgB.PartId.ToString())
            .And.NotContain(p => p.Id == orgA.PartId.ToString());
    }

    [Fact]
    public async Task PartSearch_ExactMatch_ShouldSkipOtherOrganizationsParts()
    {
        var orgAClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var name = $"Shared name {Guid.NewGuid():N}";
        var alias = $"Shared alias {Guid.NewGuid():N}";
        // Org B's part sorts first, so it would win the exact lookup if that were not tenant scoped.
        var orgBPartId = Guid.Parse($"00000000{Guid.NewGuid().ToString()[8..]}");
        var orgAPartId = Guid.Parse($"ffffffff{Guid.NewGuid().ToString()[8..]}");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            foreach (var (id, organizationId) in new[] { (orgBPartId, orgB.OrganizationId), (orgAPartId, orgA.OrganizationId) })
            {
                db.MusicParts.Add(new MusicPart
                {
                    Id = id,
                    Name = name,
                    Indexable = true,
                    OrganizationId = organizationId,
                    Aliases = [new MusicPartAlias { Id = Guid.NewGuid(), Alias = alias, Enabled = true }]
                });
            }
            await db.SaveChangesAsync();
        }

        foreach (var term in new[] { name, alias })
        {
            var body = await GetStringAsync(orgAClient, $"parts/index?searchTerm={Uri.EscapeDataString(term)}");

            body.Should().Contain(orgAPartId.ToString()).And.NotContain(orgBPartId.ToString());
        }
    }

    [Fact]
    public void PartSearchFilter_ShouldRestrictToTheGivenOrganizations_AndFailClosedWithoutAny()
    {
        var a = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var b = Guid.Parse("22222222-2222-2222-2222-222222222222");

        PartSearchFilter.ForOrganizations([b, a, a]).Should()
            .Be("search.in(organizationId, '11111111-1111-1111-1111-111111111111,22222222-2222-2222-2222-222222222222', ',')");
        PartSearchFilter.ForOrganizations([]).Should().BeNull();
    }

    [Fact]
    public async Task PartSearch_ForCallerWithoutOrganizations_ShouldNotQueryTheIndex()
    {
        var indexAdmin = new Moq.Mock<SheetMusic.Api.Search.IIndexAdminService>(Moq.MockBehavior.Strict);
        var tenantContext = new Moq.Mock<ITenantContext>();
        tenantContext.Setup(t => t.OrganizationIds).Returns(new System.Collections.Generic.HashSet<Guid>());
        var handler = new SheetMusic.Api.Parts.Queries.SearchForPart.Handler(indexAdmin.Object, null!, tenantContext.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SheetMusic.Api.Parts.Queries.SearchForPart.Handler>.Instance);

        var result = await handler.Handle(new SheetMusic.Api.Parts.Queries.SearchForPart("Cornet"), default);

        result.Should().BeNull();
        indexAdmin.Verify(i => i.GetQueryClient<PartIndex>(), Moq.Times.Never);
    }

    // X-Band-Id narrows list endpoints (#502); it is not the security boundary.

    public static TheoryData<string> ListRoutes => new()
    {
        "sheetmusic/sets",
        "parts",
        "categories",
        "projects",
        "musicians?api-version=2.0",
    };

    [Theory]
    [MemberData(nameof(ListRoutes))]
    public async Task Lists_ShouldBeNarrowedToHeaderBand_ForUserInSeveralBands(string route)
    {
        var client = factory.CreateClientWithTestToken(await CreateAdminOfBothOrganizationsAsync());

        var orgAList = await GetStringAsync(client, route, orgA.BandId);
        orgA.AssertListed(orgAList, route);
        orgB.AssertNotListed(orgAList);

        var orgBList = await GetStringAsync(client, route, orgB.BandId);
        orgB.AssertListed(orgBList, route);
        orgA.AssertNotListed(orgBList);
    }

    [Theory]
    [MemberData(nameof(ListRoutes))]
    public async Task Lists_ShouldContainEveryReachableBand_WhenHeaderIsMissingAndUserHasSeveralBands(string route)
    {
        var list = await GetStringAsync(factory.CreateClientWithTestToken(await CreateAdminOfBothOrganizationsAsync()), route);

        orgA.AssertListed(list, route);
        orgB.AssertListed(list, route);
    }

    [Theory]
    [MemberData(nameof(ListRoutes))]
    public async Task Lists_ShouldUseTheOnlyBand_WhenHeaderIsMissing(string route)
    {
        // Org B has a single band, so the org B admin reaches exactly one band.
        var list = await GetStringAsync(factory.CreateClientWithTestToken(orgBAdmin), route);

        orgB.AssertListed(list, route);
        orgA.AssertNotListed(list);
    }

    [Theory]
    [MemberData(nameof(ListRoutes))]
    public async Task Lists_ShouldBeNotFound_WhenHeaderBandIsUnreachableUnknownOrMalformed(string route)
    {
        var client = factory.CreateClientWithTestToken(orgBAdmin);

        foreach (var bandId in new[] { orgA.BandId.ToString(), Guid.NewGuid().ToString(), "not-a-guid" })
        {
            var request = new HttpRequestMessage(HttpMethod.Get, route);
            request.Headers.Add(ActiveBandScope.HeaderName, bandId);
            var response = await client.SendAsync(request);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound, $"{route} with {bandId}");
            orgA.AssertNotListed(await response.Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData("sheetmusic/sets")]
    [InlineData("categories")]
    public async Task ArchiveLists_ShouldBeOrganizationLevel_ForUserWithOnlyOrganizationRoles(string route)
    {
        var arkivleser = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Arkivleser Org B",
            Email = $"arkivleser-orgb-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!"
        };
        await CreateUserAsync(arkivleser, new Membership { OrganizationId = orgB.OrganizationId, Role = Roles.Arkivleser });

        var list = await GetStringAsync(factory.CreateClientWithTestToken(arkivleser), route);

        orgB.AssertListed(list, route);
        orgA.AssertNotListed(list);
    }

    [Fact]
    public async Task SingleResourceEndpoints_ShouldIgnoreHeader()
    {
        var client = factory.CreateClientWithTestToken(await CreateAdminOfBothOrganizationsAsync());

        foreach (var header in new[] { orgB.BandId.ToString(), Guid.NewGuid().ToString() })
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"projects/{orgA.ProjectId}");
            request.Headers.Add(ActiveBandScope.HeaderName, header);
            (await client.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.OK, header);
        }
    }

    // Musician membership is per band (#509).

    [Fact]
    public async Task AssignParts_ShouldKeepDifferentPartsPerBand_AndListOnlyTheHeaderBandsMusicians()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        var player = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Two Band Player",
            Email = $"two-bands-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!"
        };
        await CreateUserAsync(player,
            new Membership { OrganizationId = orgA.OrganizationId, BandId = TenantSeed.SbbBandId, Role = Roles.Musikant },
            new Membership { OrganizationId = orgA.OrganizationId, BandId = TenantSeed.SbbUngBandId, Role = Roles.Musikant });
        var ungPartId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.MusicParts.Add(new MusicPart { Id = ungPartId, Name = $"Ung part {Guid.NewGuid():N}", OrganizationId = orgA.OrganizationId });
            await db.SaveChangesAsync();
        }

        (await client.PutAsJsonAsync($"users/{player.Identifier}/parts?api-version=2.0&bandId={TenantSeed.SbbBandId}", new { PartIds = new[] { orgA.PartId } }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var headerRequest = new HttpRequestMessage(HttpMethod.Put, $"users/{player.Identifier}/parts?api-version=2.0") { Content = JsonContent.Create(new { PartIds = new[] { ungPartId } }) };
        headerRequest.Headers.Add(ActiveBandScope.HeaderName, TenantSeed.SbbUngBandId.ToString());
        (await client.SendAsync(headerRequest)).StatusCode.Should().Be(HttpStatusCode.OK);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var musicians = await db.Musicians.IgnoreQueryFilters().Include(m => m.MusicianMusicParts)
                .Where(m => m.ApplicationUserId == player.Identifier).ToListAsync();
            musicians.Should().HaveCount(2);
            musicians.Single(m => m.BandId == TenantSeed.SbbBandId).MusicianMusicParts.Select(p => p.MusicPartId).Should().Equal(orgA.PartId);
            musicians.Single(m => m.BandId == TenantSeed.SbbUngBandId).MusicianMusicParts.Select(p => p.MusicPartId).Should().Equal(ungPartId);
        }

        var sbbList = await GetStringAsync(client, "musicians?api-version=2.0", TenantSeed.SbbBandId);
        sbbList.Should().Contain(orgA.PartId.ToString()).And.NotContain(ungPartId.ToString());
        var ungList = await GetStringAsync(client, "musicians?api-version=2.0", TenantSeed.SbbUngBandId);
        ungList.Should().Contain(ungPartId.ToString()).And.NotContain(orgA.PartId.ToString());
    }

    [Fact]
    public async Task AssignParts_ShouldBeNotFound_ForOtherOrganizationsBandOrPart_AndChangeNothing()
    {
        var orgBClient = factory.CreateClientWithTestToken(orgBAdmin);
        var target = $"users/{orgBAdmin.Identifier}/parts?api-version=2.0";

        (await orgBClient.PutAsJsonAsync($"{target}&bandId={orgA.BandId}", new { PartIds = new[] { orgB.PartId } }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgBClient.PutAsJsonAsync($"{target}&bandId={orgB.BandId}", new { PartIds = new[] { orgA.PartId } }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A part from another organization the caller administers is still not in this band's catalog.
        var bothClient = factory.CreateClientWithTestToken(await CreateAdminOfBothOrganizationsAsync());
        (await bothClient.PutAsJsonAsync($"{target}&bandId={orgB.BandId}", new { PartIds = new[] { orgA.PartId } }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.Musicians.IgnoreQueryFilters().AnyAsync(m => m.ApplicationUserId == orgBAdmin.Identifier && m.BandId == orgA.BandId)).Should().BeFalse();
        (await db.Set<MusicianMusicPart>().IgnoreQueryFilters().Where(p => p.Musician.ApplicationUserId == orgBAdmin.Identifier).Select(p => p.MusicPartId).ToListAsync())
            .Should().Equal(orgB.PartId);
    }

    private async Task<TestUser> CreateAdminOfBothOrganizationsAsync()
    {
        var user = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Admin A and B",
            Email = $"admin-ab-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!",
            IsAdministrator = true
        };
        await CreateUserAsync(user,
            new Membership { OrganizationId = orgA.OrganizationId, Role = Roles.Admin },
            new Membership { OrganizationId = orgB.OrganizationId, Role = Roles.Admin });
        return user;
    }

    private async Task CreateUserAsync(TestUser user, params Membership[] memberships)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();

        (await userManager.CreateAsync(user.AsApplicationUser(), user.Password)).Succeeded.Should().BeTrue();
        if (user.IsAdministrator)
            (await userManager.AddToRoleAsync((await userManager.FindByIdAsync(user.Identifier.ToString()))!, Roles.Admin)).Succeeded.Should().BeTrue();
        foreach (var membership in memberships)
        {
            membership.Id = Guid.NewGuid();
            membership.UserId = user.Identifier;
            db.Memberships.Add(membership);
        }
        await db.SaveChangesAsync();
    }

    private static async Task<string> GetStringAsync(HttpClient client, string route, Guid bandId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, route);
        request.Headers.Add(ActiveBandScope.HeaderName, bandId.ToString());
        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, route);
        return await response.Content.ReadAsStringAsync();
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
        public string SetTitle => $"Isolation set {Label}";
        public string PartName => $"Isolation part {Label}";
        public string AliasName => $"Isolation alias {Label}";
        public string CategoryName => $"Isolation category {Label}";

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
            db.Categories.Add(new Category { Id = CategoryId, Name = CategoryName, OrganizationId = OrganizationId });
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

        /// <param name="body">The response body.</param>
        /// <param name="echoedInput">An identifier the caller sent itself, which error responses may echo back.</param>
        public void AssertNotListed(string body, string? echoedInput = null)
        {
            if (echoedInput is not null)
                body = body.Replace(echoedInput, string.Empty);

            foreach (var id in new[] { SetId, UnplayedSetId, PartId, CategoryId, ProjectId })
                body.Should().NotContain(id.ToString(), $"org {Label}'s rows must not leak to the other organization");
            body.Should().NotContain(Label, $"no name, title or alias of org {Label} may leak");
        }
    }
}
