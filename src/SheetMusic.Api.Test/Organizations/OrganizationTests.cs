using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Users.Authorization;
using System;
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

namespace SheetMusic.Api.Test.Organizations;

/// <summary>
/// /organizations endpoints (#505): members read the profile, Admins in the organization change it, other
/// organizations are 404, and a platform admin can create organizations without reaching their data.
/// </summary>
public class OrganizationTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>, IAsyncLifetime
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D];

    private Organization organization = null!;
    private Organization otherOrganization = null!;

    public async Task InitializeAsync()
    {
        organization = NewOrganization();
        otherOrganization = NewOrganization();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Organizations.AddRange(organization, otherOrganization);
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData(Roles.Admin, false)]
    [InlineData(Roles.Arkivleser, false)]
    [InlineData(Roles.Musikant, true)]
    public async Task GetOrganization_ShouldReturnProfile_ForMembers(string role, bool bandMembership)
    {
        var client = await CreateClientAsync(organization, role, bandMembership);

        var response = await client.GetAsync($"organizations/{organization.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("name").GetString().Should().Be(organization.Name);
        body.GetProperty("shortName").GetString().Should().Be(organization.ShortName);
    }

    [Fact]
    public async Task OrganizationEndpoints_ShouldReturn404_ForOtherOrganization()
    {
        var client = await CreateClientAsync(organization, Roles.Admin);
        var url = $"organizations/{otherOrganization.Id}";

        (await client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PutAsJsonAsync(url, new { Name = "Hijacked", ShortName = "H" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PutAsync($"{url}/logo", LogoContent(Png))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"{url}/logo")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.DeleteAsync($"{url}/logo")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"organizations/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        OrganizationName(otherOrganization.Id).Should().Be(otherOrganization.Name);
    }

    [Fact]
    public async Task UpdateOrganization_ShouldUpdateNameAndShortName_ForAdmin()
    {
        var client = await CreateClientAsync(organization, Roles.Admin);

        var response = await client.PutAsJsonAsync($"organizations/{organization.Id}", new { Name = "Renamed band", ShortName = "RB" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        OrganizationName(organization.Id).Should().Be("Renamed band");
    }

    [Theory]
    [InlineData(Roles.Noteansvarlig, false)]
    [InlineData(Roles.Arkivleser, false)]
    [InlineData(Roles.Musikant, true)]
    public async Task UpdateOrganization_ShouldReturn403_ForSameOrganizationNonAdmin(string role, bool bandMembership)
    {
        var client = await CreateClientAsync(organization, role, bandMembership);

        (await client.PutAsJsonAsync($"organizations/{organization.Id}", new { Name = "Renamed", ShortName = "R" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PutAsync($"organizations/{organization.Id}/logo", LogoContent(Png)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        OrganizationName(organization.Id).Should().Be(organization.Name);
    }

    [Fact]
    public async Task Logo_ShouldBeStoredUnderOrganizationPrefix_AndBeReadableByMembers()
    {
        var admin = await CreateClientAsync(organization, Roles.Admin);
        string? uploadedBlobName = null;
        factory.BlobMock
            .Setup(b => b.AddOrganizationLogoAsync(It.Is<string>(name => name.StartsWith($"{organization.Id}/logo/")), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Callback((string name, Stream _, CancellationToken _) => uploadedBlobName = name)
            .Returns(Task.CompletedTask);
        factory.BlobMock
            .Setup(b => b.GetOrganizationLogoAsync(It.Is<string>(name => name.StartsWith($"{organization.Id}/logo/")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Png));

        var upload = await admin.PutAsync($"organizations/{organization.Id}/logo", LogoContent(Png));

        upload.StatusCode.Should().Be(HttpStatusCode.OK);
        uploadedBlobName.Should().MatchRegex($"^{organization.Id}/logo/[0-9a-f]{{32}}\\.png$");
        LogoBlobName(organization.Id).Should().Be(uploadedBlobName);
        (await upload.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("logoUrl").GetString().Should().StartWith($"organizations/{organization.Id}/logo?v=");

        var member = await CreateClientAsync(organization, Roles.Musikant, bandMembership: true);
        var download = await member.GetAsync($"organizations/{organization.Id}/logo");

        download.StatusCode.Should().Be(HttpStatusCode.OK);
        download.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        (await download.Content.ReadAsByteArrayAsync()).Should().Equal(Png);

        (await admin.DeleteAsync($"organizations/{organization.Id}/logo")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        LogoBlobName(organization.Id).Should().BeNull();
        factory.BlobMock.Verify(b => b.DeleteOrganizationLogoAsync(uploadedBlobName!, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UploadLogo_ShouldReturn400_ForUnsupportedFile()
    {
        var client = await CreateClientAsync(organization, Roles.Admin);

        var response = await client.PutAsync($"organizations/{organization.Id}/logo", LogoContent("<svg/>"u8.ToArray()));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        LogoBlobName(organization.Id).Should().BeNull();
    }

    [Fact]
    public async Task CreateOrganization_ShouldReturn403_ForOrganizationAdmin()
    {
        var client = await CreateClientAsync(organization, Roles.Admin);

        var response = await client.PostAsJsonAsync("organizations", new { Name = "New", ShortName = "N", Slug = $"new-{Guid.NewGuid():N}" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task CreateOrganization_ShouldReturn409_ForDuplicateSlug()
    {
        var client = await CreatePlatformAdminClientAsync();

        var response = await client.PostAsJsonAsync("organizations", new { Name = "Duplicate", ShortName = "D", organization.Slug });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task PlatformAdmin_ShouldCreateOrganization_ButNotReadItsSetsPartsOrProjects()
    {
        var platformAdmin = await CreateUserAsync(null, Roles.PlatformAdmin);
        var client = OrganizationsClient(platformAdmin);
        var slug = $"created-{Guid.NewGuid():N}";

        var response = await client.PostAsJsonAsync("organizations", new { Name = "Created band", ShortName = "CB", Slug = slug });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var createdId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var band = new Band { Id = Guid.NewGuid(), Name = "Created band", ShortName = "CB", OrganizationId = createdId };
        var set = new SheetMusicSet(Random.Shared.Next(100_000, 900_000), $"Created set {slug}") { OrganizationId = createdId };
        var part = new MusicPart { Id = Guid.NewGuid(), Name = $"Created part {slug}", SortOrder = 1, Indexable = true, OrganizationId = createdId };
        var project = new Project { Id = Guid.NewGuid(), Name = $"Created project {slug}", StartDate = DateTime.UtcNow.AddDays(-1), EndDate = DateTime.UtcNow.AddDays(1), BandId = band.Id };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Organizations.Single(o => o.Id == createdId).Slug.Should().Be(slug);
            db.Memberships.Any(m => m.OrganizationId == createdId).Should().BeFalse("creating an organization grants no membership");
            db.Bands.Add(band);
            db.SheetMusicSets.Add(set);
            db.MusicParts.Add(part);
            db.Projects.Add(project);
            await db.SaveChangesAsync();
        }

        (await client.GetAsync($"organizations/{createdId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // The catalogue endpoints are API version 1.0 (default) or both, so use a client without the 2.0 header.
        client = factory.CreateClientWithTestToken(platformAdmin);
        (await client.GetAsync($"sheetmusic/sets/{set.Id}")).StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
        (await client.GetAsync($"parts/{part.Id}")).StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
        (await client.GetAsync($"projects/{project.Id}")).StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);

        (await client.GetAsync($"sheetmusic/sets/{set.Id}/parts")).StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);

        // The set list deliberately shows archive metadata to every authenticated user; until the global query
        // filters (#498) hide other organizations' rows, assert that it at least exposes no content links.
        var listedSet = (await client.GetFromJsonAsync<JsonElement>("sheetmusic/sets")).EnumerateArray()
            .SingleOrDefault(s => s.GetProperty("id").GetGuid() == set.Id);
        if (listedSet.ValueKind != JsonValueKind.Undefined)
        {
            listedSet.GetProperty("zipDownloadUrl").GetString().Should().BeEmpty();
            listedSet.GetProperty("partsUrl").GetString().Should().BeEmpty();
        }
        await ShouldNotList(client, "parts", part.Id);
        await ShouldNotList(client, "projects", project.Id);
    }

    [Fact]
    public async Task NewOrganization_ShouldBeSetUpThroughTheApi_WithoutGivingThePlatformAdminAccessToItsData()
    {
        var platformUser = await CreateUserAsync(null, Roles.PlatformAdmin);
        var platformAdmin = OrganizationsClient(platformUser);
        var firstAdminUser = await CreateUserAsync(null, null);
        var existingUser = await CreateUserAsync(null, null);
        var suffix = Guid.NewGuid().ToString("N");

        var organizationId = await CreatedIdAsync(await platformAdmin.PostAsJsonAsync("organizations", new { Name = "Onboarded", ShortName = "ON", Slug = $"onboarded-{suffix}" }));
        var appointed = await platformAdmin.PostAsJsonAsync($"organizations/{organizationId}/admins", new { UserId = firstAdminUser.Identifier });
        appointed.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var admin = OrganizationsClient(firstAdminUser);
        var bandId = await CreatedIdAsync(await admin.PostAsJsonAsync($"organizations/{organizationId}/bands", new { Name = "First band", ShortName = "FB", AllowSelfRegistration = true }));
        (await admin.PostAsJsonAsync("users/memberships", new { existingUser.Email, BandId = bandId })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var newUserId = Guid.NewGuid();
        var registered = await AnonymousClient().PostAsJsonAsync("users/register",
            new { Id = newUserId, Name = "New member", Email = $"new-{suffix}@user.com", Password = "IntgTest123!", BandId = bandId });
        registered.StatusCode.Should().Be(HttpStatusCode.Created);
        (await admin.PutAsync($"users/{newUserId}/activate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync($"users/{existingUser.Identifier}/roles", new { RoleName = Roles.Noteansvarlig, OrganizationId = organizationId }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var members = (await admin.GetFromJsonAsync<JsonElement>("users")).EnumerateArray().Select(u => u.GetProperty("id").GetGuid());
        members.Should().BeEquivalentTo([firstAdminUser.Identifier, existingUser.Identifier, newUserId]);

        // Parts and projects only exist in API version 1.0, the default.
        var adminV1 = factory.CreateClientWithTestToken(firstAdminUser);
        var setId = await CreatedIdAsync(await admin.PostAsJsonAsync("sheetmusic/sets", new { Title = $"Onboarded set {suffix}" }));
        var partId = await CreatedIdAsync(await adminV1.PostAsJsonAsync("parts", new { Name = $"Onboarded part {suffix}", SortOrder = 1, Indexable = true }));
        var projectId = await CreatedIdAsync(await adminV1.PostAsJsonAsync("projects",
            new { Name = $"Onboarded project {suffix}", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(7) }));

        var platformV1 = factory.CreateClientWithTestToken(platformUser);
        var urls = new[]
        {
            (Owner: admin, Platform: platformAdmin, Url: $"sheetmusic/sets/{setId}"),
            (Owner: admin, Platform: platformAdmin, Url: $"sheetmusic/sets/{setId}/parts"),
            (Owner: adminV1, Platform: platformV1, Url: $"projects/{projectId}")
        };
        foreach (var (owner, platform, url) in urls)
        {
            (await owner.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.OK, url);
            (await platform.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.NotFound, url);
        }

        // Without any role, the parts endpoint gate refuses before looking up the part, so an existing and an unknown
        // part look the same. With a role in another organization, the platform admin gets past the gate and sees 404.
        (await adminV1.GetAsync($"parts/{partId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await platformV1.GetAsync($"parts/{partId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await platformV1.GetAsync($"parts/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var ownId = await CreatedIdAsync(await platformAdmin.PostAsJsonAsync("organizations", new { Name = "Platform admin's own", ShortName = "PA", Slug = $"own-{suffix}" }));
        (await platformAdmin.PostAsJsonAsync($"organizations/{ownId}/admins", new { UserId = platformUser.Identifier })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        foreach (var (_, platform, url) in urls.Append((adminV1, platformV1, $"parts/{partId}")))
            (await platform.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.NotFound, url);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(Roles.Noteansvarlig, false)]
    [InlineData(Roles.Arkivleser, false)]
    [InlineData(Roles.Musikant, true)]
    public async Task AppointFirstAdmin_ShouldReturn403_ForNonPlatformAdmin(string? role, bool bandMembership)
    {
        var user = await CreateUserAsync(role is null ? null : organization, role, bandMembership);
        var otherOrganizationAdmin = await CreateClientAsync(otherOrganization, Roles.Admin);
        var url = $"organizations/{organization.Id}/admins";

        (await OrganizationsClient(user).PostAsJsonAsync(url, new { UserId = user.Identifier })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await otherOrganizationAdmin.PostAsJsonAsync(url, new { UserId = user.Identifier })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await AnonymousClient().PostAsJsonAsync(url, new { UserId = user.Identifier })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        AdminIds(organization.Id).Should().BeEmpty();
    }

    [Fact]
    public async Task AppointFirstAdmin_ShouldReturn409_OnceTheOrganizationHasAnAdmin()
    {
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var first = await CreateUserAsync(null, null);
        var second = await CreateUserAsync(null, null);
        var url = $"organizations/{organization.Id}/admins";

        (await platformAdmin.PostAsJsonAsync(url, new { first.Email })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await platformAdmin.PostAsJsonAsync(url, new { UserId = second.Identifier })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await platformAdmin.PostAsJsonAsync(url, new { UserId = first.Identifier })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        AdminIds(organization.Id).Should().Equal(first.Identifier);
    }

    [Fact]
    public async Task AppointFirstAdmin_ShouldRejectUnknownTargets_InactiveUsers_AndInvalidRequests()
    {
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var user = await CreateUserAsync(null, null);
        var inactive = await CreateUserAsync(null, null);
        Query(db =>
        {
            db.Users.Single(u => u.Id == inactive.Identifier).Inactive = true;
            return db.SaveChanges();
        });
        var url = $"organizations/{organization.Id}/admins";

        async Task ShouldReturnAsync(HttpStatusCode expected, string target, object body) =>
            (await platformAdmin.PostAsJsonAsync(target, body)).StatusCode.Should().Be(expected, JsonSerializer.Serialize(body));

        await ShouldReturnAsync(HttpStatusCode.NotFound, $"organizations/{Guid.NewGuid()}/admins", new { UserId = user.Identifier });
        await ShouldReturnAsync(HttpStatusCode.NotFound, url, new { UserId = Guid.NewGuid() });
        await ShouldReturnAsync(HttpStatusCode.NotFound, url, new { Email = "nobody@user.com" });
        await ShouldReturnAsync(HttpStatusCode.Conflict, url, new { UserId = inactive.Identifier });
        await ShouldReturnAsync(HttpStatusCode.BadRequest, url, new { });
        await ShouldReturnAsync(HttpStatusCode.BadRequest, url, new { UserId = user.Identifier, user.Email });

        AdminIds(organization.Id).Should().BeEmpty();
    }

    private Guid[] AdminIds(Guid organizationId) => Query(db => db.Memberships
        .Where(m => m.OrganizationId == organizationId && m.Role == Roles.Admin)
        .Select(m => m.UserId)
        .ToArray());

    private static async Task<Guid> CreatedIdAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);
        return JsonSerializer.Deserialize<JsonElement>(body).GetProperty("id").GetGuid();
    }

    private static async Task ShouldNotList(HttpClient client, string url, Guid id)
    {
        var response = await client.GetAsync(url);
        if (response.IsSuccessStatusCode)
            (await response.Content.ReadAsStringAsync()).Should().NotContain(id.ToString(), url);
    }

    [Fact]
    public async Task GetPublicOrganization_ShouldReturnOnlyPublicProfile_ForAnonymousCaller()
    {
        SetLogoBlobName(organization.Id, $"{organization.Id}/logo/{Guid.NewGuid():N}.png");
        var client = AnonymousClient();

        var response = await client.GetAsync($"organizations/by-slug/{organization.Slug}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("name", "shortName", "slug", "logoUrl");
        body.GetProperty("name").GetString().Should().Be(organization.Name);
        body.GetProperty("shortName").GetString().Should().Be(organization.ShortName);
        body.GetProperty("slug").GetString().Should().Be(organization.Slug);
        body.GetProperty("logoUrl").GetString().Should().MatchRegex($"^organizations/by-slug/{organization.Slug}/logo\\?v=[0-9a-f]{{32}}$");
    }

    [Fact]
    public async Task GetPublicOrganization_ShouldReturnIdenticalNotFound_ForUnknownAndInactiveSlugs()
    {
        Query(db =>
        {
            db.Organizations.Single(o => o.Id == otherOrganization.Id).Inactive = true;
            return db.SaveChanges();
        });
        var client = AnonymousClient();

        foreach (var suffix in new[] { "", "/logo" })
        {
            var unknown = await client.GetAsync($"organizations/by-slug/no-such-{Guid.NewGuid():N}{suffix}");
            var inactive = await client.GetAsync($"organizations/by-slug/{otherOrganization.Slug}{suffix}");

            unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
            inactive.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await inactive.Content.ReadAsStringAsync()).Should().Be(await unknown.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task GetPublicLogo_ShouldDownloadLogoAnonymously_FromTheOrganizationsBlobOnly()
    {
        var blobName = $"{organization.Id}/logo/{Guid.NewGuid():N}.png";
        SetLogoBlobName(organization.Id, blobName);
        factory.BlobMock
            .Setup(b => b.GetOrganizationLogoAsync(blobName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Png));
        var client = AnonymousClient();
        var logoUrl = (await client.GetFromJsonAsync<JsonElement>($"organizations/by-slug/{organization.Slug}")).GetProperty("logoUrl").GetString();

        var download = await client.GetAsync(logoUrl);

        download.StatusCode.Should().Be(HttpStatusCode.OK);
        download.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        download.Headers.CacheControl!.Public.Should().BeTrue();
        download.Headers.ETag.Should().NotBeNull();
        (await download.Content.ReadAsByteArrayAsync()).Should().Equal(Png);
        factory.BlobMock.Verify(b => b.GetOrganizationLogoAsync(blobName, It.IsAny<CancellationToken>()), Times.Once);

        (await client.GetAsync($"organizations/by-slug/{otherOrganization.Slug}/logo")).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "an organization without a logo exposes no blob");
    }

    [Fact]
    public async Task GetPublicOrganization_ShouldReturn429_WhenRateLimitExceeded()
    {
        using var limitedFactory = new SheetMusicWebAppFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:PublicOrganization:PermitLimit", "2");
            builder.UseSetting("RateLimiting:PublicOrganization:WindowSeconds", "60");
        });
        var client = limitedFactory.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        await client.GetAsync("organizations/by-slug/rate-limit-test");
        await client.GetAsync("organizations/by-slug/rate-limit-test/logo");
        var response = await client.GetAsync("organizations/by-slug/rate-limit-test");

        response.StatusCode.Should().Be((HttpStatusCode)429);
    }

    private HttpClient AnonymousClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    private void SetLogoBlobName(Guid id, string blobName) => Query(db =>
    {
        db.Organizations.Single(o => o.Id == id).LogoBlobName = blobName;
        return db.SaveChanges();
    });

    private static Organization NewOrganization()
    {
        var suffix = Guid.NewGuid().ToString("N");
        return new Organization
        {
            Id = Guid.NewGuid(),
            Name = $"Organization {suffix}",
            ShortName = suffix[..8],
            Slug = $"org-{suffix}",
            Bands = [new Band { Id = Guid.NewGuid(), Name = $"Band {suffix}", ShortName = suffix[..8] }]
        };
    }

    private static MultipartFormDataContent LogoContent(byte[] bytes)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return new MultipartFormDataContent { { file, "File", "logo.png" } };
    }

    private string? OrganizationName(Guid id) => Query(db => db.Organizations.Single(o => o.Id == id).Name);

    private string? LogoBlobName(Guid id) => Query(db => db.Organizations.Single(o => o.Id == id).LogoBlobName);

    private T Query<T>(Func<SheetMusicContext, T> query)
    {
        using var scope = factory.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<SheetMusicContext>());
    }

    private Task<HttpClient> CreatePlatformAdminClientAsync() => CreateClientAsync(null, Roles.PlatformAdmin);

    private async Task<HttpClient> CreateClientAsync(Organization? target, string role, bool bandMembership = false) =>
        OrganizationsClient(await CreateUserAsync(target, role, bandMembership));

    /// <summary>The /organizations endpoints are API version 2.0 only.</summary>
    private HttpClient OrganizationsClient(TestUser user)
    {
        var client = factory.CreateClientWithTestToken(user);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    /// <summary>
    /// A user with one membership in <paramref name="target"/> (organization-wide, or in its band), or, without a
    /// target, only the plain Identity <paramref name="role"/> (<see cref="Roles.PlatformAdmin"/>) or nothing.
    /// </summary>
    private async Task<TestUser> CreateUserAsync(Organization? target, string? role, bool bandMembership = false)
    {
        var testUser = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Organization test user",
            Email = $"organization-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!"
        };

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = testUser.AsApplicationUser();
        (await userManager.CreateAsync(appUser, testUser.Password)).Succeeded.Should().BeTrue();

        if (target is null)
        {
            if (role is not null)
                (await userManager.AddToRoleAsync(appUser, role)).Succeeded.Should().BeTrue();
        }
        else
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Memberships.Add(new Membership
            {
                Id = Guid.NewGuid(),
                UserId = testUser.Identifier,
                OrganizationId = target.Id,
                BandId = bandMembership ? target.Bands.Single().Id : null,
                Role = role!
            });
            await db.SaveChangesAsync();
        }

        return testUser;
    }
}
