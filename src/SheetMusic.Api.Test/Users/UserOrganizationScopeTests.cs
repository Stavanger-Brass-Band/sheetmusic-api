using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Test.Utility;
using SheetMusic.Api.Users.Authorization;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Users;

/// <summary>
/// User management scoped to the caller's organizations (#517). Org A is Stavanger Brass Band, org B another
/// organization. Users outside the caller's admin organizations are 404; account-level actions on a user who is
/// also a member of another organization are 403.
/// </summary>
public class UserOrganizationScopeTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>, IAsyncLifetime
{
    private const string OrgA = "orgA";
    private const string BandA = "bandA";
    private const string BandAUng = "bandAUng";
    private const string OrgB = "orgB";
    private const string BandB = "bandB";

    private Organization organizationB = null!;

    public async Task InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        organizationB = new Organization
        {
            Id = Guid.NewGuid(),
            Name = $"Org B {suffix}",
            ShortName = suffix[..8],
            Slug = $"org-b-{suffix}",
            Bands = [new Band { Id = Guid.NewGuid(), Name = $"Band B {suffix}", ShortName = suffix[..8] }]
        };

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Organizations.Add(organizationB);
        await db.SaveChangesAsync();

        factory.BlobMock.Setup(client => client.AddProfilePictureAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        factory.BlobMock.Setup(client => client.DeleteProfilePictureAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        factory.BlobMock.Setup(client => client.GetProfilePictureAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult<Stream>(new MemoryStream([1, 2, 3])));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task OrgAAdmin_ShouldGetNotFound_ForUserOnlyInOrgB()
    {
        var admin = await CreateClientAsync((Roles.Admin, OrgA));
        var target = await CreateUserAsync((Roles.Musikant, BandB));
        await SetProfilePictureAsync(target.Identifier);

        var responses = new Dictionary<string, HttpResponseMessage>
        {
            ["GET user"] = await admin.GetAsync($"users/{target.Identifier}"),
            ["PUT user"] = await admin.PutAsJsonAsync($"users/{target.Identifier}", new { Name = "Changed" }),
            ["activate"] = await admin.PutAsync($"users/{target.Identifier}/activate", null),
            ["deactivate"] = await admin.PutAsync($"users/{target.Identifier}/deactivate", null),
            ["soft delete"] = await admin.DeleteAsync($"users/{target.Identifier}"),
            ["hard delete"] = await admin.DeleteAsync($"users/{target.Identifier}?hardDelete=true"),
            ["PUT picture"] = await admin.PutAsync($"users/{target.Identifier}/profile-picture", CreateProfilePictureContent()),
            ["DELETE picture"] = await admin.DeleteAsync($"users/{target.Identifier}/profile-picture"),
            ["GET picture"] = await admin.GetAsync($"users/{target.Identifier}/profile-picture")
        };

        foreach (var (action, response) in responses)
            response.StatusCode.Should().Be(HttpStatusCode.NotFound, action);

        await AccountShouldBeUnchangedAsync(target, expectedMembershipCount: 1);
    }

    [Fact]
    public async Task OrgAAdmin_ShouldOnlySeeOwnOrganizationUsersAndRoles()
    {
        var admin = await CreateClientAsync((Roles.Admin, OrgA));
        var onlyA = await CreateUserAsync((Roles.Musikant, BandA));
        var onlyB = await CreateUserAsync((Roles.Musikant, BandB));
        var both = await CreateUserAsync((Roles.Musikant, BandA), (Roles.Noteansvarlig, OrgB));

        using var list = JsonDocument.Parse(await admin.GetStringAsync("users"));
        var users = list.RootElement.EnumerateArray().ToDictionary(u => u.GetProperty("id").GetGuid(), u => RolesOf(u));

        users.Should().ContainKey(onlyA.Identifier);
        users.Should().ContainKey(both.Identifier);
        users.Should().NotContainKey(onlyB.Identifier);
        users[both.Identifier].Should().BeEquivalentTo([Roles.Musikant]);

        using var single = JsonDocument.Parse(await admin.GetStringAsync($"users/{both.Identifier}"));
        RolesOf(single.RootElement).Should().BeEquivalentTo([Roles.Musikant]);
    }

    // X-Band-Id narrows GET users (#591).

    [Fact]
    public async Task UserList_ShouldBeNarrowedToHeaderBand_WithoutNarrowingRoles()
    {
        var admin = await CreateClientAsync((Roles.Admin, OrgA), (Roles.Admin, OrgB));
        var sbb = await CreateUserAsync((Roles.Musikant, BandA));
        var ung = await CreateUserAsync((Roles.Musikant, BandAUng));
        var bothBands = await CreateUserAsync((Roles.Musikant, BandA), (Roles.Prosjektleder, BandAUng));
        var organizationWide = await CreateUserAsync((Roles.Arkivleser, OrgA));
        var otherOrganization = await CreateUserAsync((Roles.Musikant, BandB));
        // Legacy users have only Identity roles; Musikant maps to the SBB band, Arkivleser to the organization.
        var legacyMusikant = await CreateLegacyUserAsync(Roles.Musikant);
        var legacyArkivleser = await CreateLegacyUserAsync(Roles.Arkivleser);

        var sbbList = await ListUsersAsync(admin, TenantSeed.SbbBandId);
        sbbList.Keys.Should().Contain([sbb.Identifier, bothBands.Identifier, organizationWide.Identifier, legacyMusikant.Identifier, legacyArkivleser.Identifier])
            .And.NotContain([ung.Identifier, otherOrganization.Identifier]);

        var ungList = await ListUsersAsync(admin, TenantSeed.SbbUngBandId);
        ungList.Keys.Should().Contain([ung.Identifier, bothBands.Identifier, organizationWide.Identifier, legacyArkivleser.Identifier])
            .And.NotContain([sbb.Identifier, legacyMusikant.Identifier, otherOrganization.Identifier]);
        ungList[bothBands.Identifier].Should().BeEquivalentTo([Roles.Musikant, Roles.Prosjektleder]);

        var orgBList = await ListUsersAsync(admin, organizationB.Bands.Single().Id);
        orgBList.Keys.Should().Contain(otherOrganization.Identifier)
            .And.NotContain([sbb.Identifier, organizationWide.Identifier, legacyMusikant.Identifier, legacyArkivleser.Identifier]);
    }

    [Fact]
    public async Task UserList_ShouldBeNotFound_WhenHeaderBandIsUnreachableUnknownOrMalformed()
    {
        var admin = await CreateClientAsync((Roles.Admin, OrgA));

        foreach (var header in new[] { organizationB.Bands.Single().Id.ToString(), Guid.NewGuid().ToString(), "not-a-guid" })
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "users");
            request.Headers.Add(ActiveBandScope.HeaderName, header);
            (await admin.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.NotFound, header);
        }
    }

    [Fact]
    public async Task UserList_WithoutHeader_ShouldBeNarrowedToTheCallersOnlyBand()
    {
        // The caller also administers an organization without bands, so org B's band is the only one reachable.
        var suffix = Guid.NewGuid().ToString("N");
        var bandless = new Organization { Id = Guid.NewGuid(), Name = $"Bandless {suffix}", ShortName = suffix[..8], Slug = $"bandless-{suffix}" };
        var caller = await CreateUserAsync((Roles.Admin, OrgB));
        var bandlessMember = await CreateUserAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Organizations.Add(bandless);
            db.Memberships.AddRange(
                new Membership { Id = Guid.NewGuid(), UserId = caller.Identifier, OrganizationId = bandless.Id, Role = Roles.Admin },
                new Membership { Id = Guid.NewGuid(), UserId = bandlessMember.Identifier, OrganizationId = bandless.Id, Role = Roles.Arkivleser });
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClientWithTestToken(caller);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        var users = await ListUsersAsync(client);

        users.Keys.Should().Contain(caller.Identifier).And.NotContain(bandlessMember.Identifier);
    }

    [Fact]
    public async Task UserList_WithoutHeader_ShouldNotBeNarrowed_WhenCallerReachesSeveralBands()
    {
        var admin = await CreateClientAsync((Roles.Admin, OrgA));
        var sbb = await CreateUserAsync((Roles.Musikant, BandA));
        var ung = await CreateUserAsync((Roles.Musikant, BandAUng));

        (await ListUsersAsync(admin)).Keys.Should().Contain([sbb.Identifier, ung.Identifier]);
    }

    [Fact]
    public async Task OrgAAdmin_ShouldGetForbidden_ForAccountLevelActionsOnMultiOrgUser()
    {
        var admin = await CreateClientAsync((Roles.Admin, OrgA));
        var target = await CreateUserAsync((Roles.Musikant, BandA), (Roles.Noteansvarlig, OrgB));
        await SetProfilePictureAsync(target.Identifier);

        (await admin.GetAsync($"users/{target.Identifier}")).StatusCode.Should().Be(HttpStatusCode.OK, "the user is visible in org A");

        var responses = new Dictionary<string, HttpResponseMessage>
        {
            ["activate"] = await admin.PutAsync($"users/{target.Identifier}/activate", null),
            ["deactivate"] = await admin.PutAsync($"users/{target.Identifier}/deactivate", null),
            ["soft delete"] = await admin.DeleteAsync($"users/{target.Identifier}"),
            ["hard delete"] = await admin.DeleteAsync($"users/{target.Identifier}?hardDelete=true"),
            ["change name"] = await admin.PutAsJsonAsync($"users/{target.Identifier}", new { Name = "Changed" }),
            ["change e-mail"] = await admin.PutAsJsonAsync($"users/{target.Identifier}", new { Email = $"changed-{Guid.NewGuid():N}@user.com" }),
            ["change password"] = await admin.PutAsJsonAsync($"users/{target.Identifier}", new { Password = "Changed123!" }),
            ["PUT picture"] = await admin.PutAsync($"users/{target.Identifier}/profile-picture", CreateProfilePictureContent()),
            ["DELETE picture"] = await admin.DeleteAsync($"users/{target.Identifier}/profile-picture")
        };

        foreach (var (action, response) in responses)
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, action);

        await AccountShouldBeUnchangedAsync(target, expectedMembershipCount: 2, expectPicture: true);
    }

    [Fact]
    public async Task OrgAAdmin_ShouldPerformAccountLevelActions_OnUserOnlyInOrgA()
    {
        var admin = await CreateClientAsync((Roles.Admin, OrgA));
        var target = await CreateUserAsync((Roles.Musikant, BandA));
        var newEmail = $"changed-{Guid.NewGuid():N}@user.com";

        (await admin.PutAsJsonAsync($"users/{target.Identifier}", new { Name = "Changed", Email = newEmail, Password = "Changed123!" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.PutAsync($"users/{target.Identifier}/profile-picture", CreateProfilePictureContent()))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.DeleteAsync($"users/{target.Identifier}/profile-picture")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.PutAsync($"users/{target.Identifier}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.PutAsync($"users/{target.Identifier}/activate", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var user = await FindUserAsync(target.Identifier);
        user!.Email.Should().Be(newEmail);
        user.DisplayName.Should().Be("Changed");
        user.Inactive.Should().BeFalse();

        (await admin.DeleteAsync($"users/{target.Identifier}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await FindUserAsync(target.Identifier))!.Inactive.Should().BeTrue();

        (await admin.DeleteAsync($"users/{target.Identifier}?hardDelete=true")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await FindUserAsync(target.Identifier)).Should().BeNull();
    }

    [Fact]
    public async Task OrgAAdmin_ShouldRemoveMultiOrgUserFromOrgA_WithoutTouchingOrgBOrAccount()
    {
        var admin = await CreateClientAsync((Roles.Admin, OrgA));
        var target = await CreateUserAsync((Roles.Musikant, BandA), (Roles.Noteansvarlig, OrgB));

        (await admin.DeleteAsync($"users/{target.Identifier}/roles/{Roles.Musikant}?bandId={TenantSeed.SbbBandId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var memberships = await MembershipsAsync(target.Identifier);
        memberships.Should().ContainSingle().Which.OrganizationId.Should().Be(organizationB.Id);
        (await FindUserAsync(target.Identifier))!.Inactive.Should().BeFalse();
        await ShouldLogInAsync(target);

        var self = factory.CreateClientWithTestToken(target);
        self.DefaultRequestHeaders.Add("x-api-version", "2.0");
        (await self.GetAsync("users/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.GetAsync($"users/{target.Identifier}")).StatusCode.Should().Be(HttpStatusCode.NotFound, "the user has left org A");
    }

    [Fact]
    public async Task RemovingLastMembership_ShouldNotDeleteOrDeactivateAccount()
    {
        var admin = await CreateClientAsync((Roles.Admin, OrgA));
        var target = await CreateUserAsync((Roles.Musikant, BandA));

        (await admin.DeleteAsync($"users/{target.Identifier}/roles/{Roles.Musikant}?bandId={TenantSeed.SbbBandId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await MembershipsAsync(target.Identifier)).Should().BeEmpty();
        (await FindUserAsync(target.Identifier))!.Inactive.Should().BeFalse();
        await ShouldLogInAsync(target);
    }

    [Fact]
    public async Task NonAdminInSameOrganization_ShouldStillGetForbidden()
    {
        var musikant = await CreateClientAsync((Roles.Musikant, BandA));
        var target = await CreateUserAsync((Roles.Musikant, BandA));

        (await musikant.GetAsync($"users/{target.Identifier}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await musikant.PutAsJsonAsync($"users/{target.Identifier}", new { Name = "Changed" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await musikant.PutAsync($"users/{target.Identifier}/profile-picture", CreateProfilePictureContent())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await musikant.DeleteAsync($"users/{target.Identifier}/profile-picture")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await musikant.PutAsync($"users/{target.Identifier}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await musikant.DeleteAsync($"users/{target.Identifier}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ProfilePicture_ShouldOnlyBeVisible_WhenCallerSharesAnOrganization()
    {
        var musikant = await CreateClientAsync((Roles.Musikant, BandA));
        var sameOrganization = await CreateUserAsync((Roles.Musikant, BandA));
        var otherOrganization = await CreateUserAsync((Roles.Musikant, BandB));
        await SetProfilePictureAsync(sameOrganization.Identifier);
        await SetProfilePictureAsync(otherOrganization.Identifier);

        (await musikant.GetAsync($"users/{sameOrganization.Identifier}/profile-picture")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await musikant.GetAsync($"users/{otherOrganization.Identifier}/profile-picture")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SelfService_ShouldWork_ForUserInAnyOrganization()
    {
        var self = await CreateUserAsync((Roles.Musikant, BandB));
        var client = factory.CreateClientWithTestToken(self);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        (await client.GetAsync("users/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync($"users/{self.Identifier}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PutAsJsonAsync($"users/{self.Identifier}", new { Name = "Self changed" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PutAsync($"users/{self.Identifier}/profile-picture", CreateProfilePictureContent())).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync($"users/{self.Identifier}/profile-picture")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.DeleteAsync($"users/{self.Identifier}/profile-picture")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private static IReadOnlyList<string> RolesOf(JsonElement user) =>
        [.. user.GetProperty("roles").EnumerateArray().Select(role => role.GetString()!)];

    private static async Task<Dictionary<Guid, IReadOnlyList<string>>> ListUsersAsync(HttpClient client, Guid? bandId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "users");
        if (bandId is not null)
            request.Headers.Add(ActiveBandScope.HeaderName, bandId.ToString());
        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var list = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return list.RootElement.EnumerateArray().ToDictionary(u => u.GetProperty("id").GetGuid(), u => RolesOf(u));
    }

    private async Task<TestUser> CreateLegacyUserAsync(string role)
    {
        var user = await CreateUserAsync();
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var applicationUser = await userManager.FindByIdAsync(user.Identifier.ToString());
        (await userManager.AddToRoleAsync(applicationUser!, role)).Succeeded.Should().BeTrue();
        return user;
    }

    private async Task AccountShouldBeUnchangedAsync(TestUser target, int expectedMembershipCount, bool expectPicture = true)
    {
        var user = await FindUserAsync(target.Identifier);
        user.Should().NotBeNull();
        user!.Inactive.Should().BeFalse();
        user.Email.Should().Be(target.Email);
        user.DisplayName.Should().Be(target.Name);
        (user.ProfilePictureBlobName is not null).Should().Be(expectPicture);
        (await MembershipsAsync(target.Identifier)).Should().HaveCount(expectedMembershipCount);
        await ShouldLogInAsync(target);
    }

    private async Task ShouldLogInAsync(TestUser user)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        var response = await client.PostAsync("token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "basic",
            ["username"] = user.Email,
            ["password"] = user.Password
        }));
        response.StatusCode.Should().Be(HttpStatusCode.OK, "the account must still be able to log in");
    }

    private async Task<ApplicationUser?> FindUserAsync(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await userManager.FindByIdAsync(id.ToString());
    }

    private async Task<List<Membership>> MembershipsAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        return await db.Memberships.Where(m => m.UserId == userId).ToListAsync();
    }

    private async Task SetProfilePictureAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await userManager.FindByIdAsync(userId.ToString());
        user!.ProfilePictureBlobName = $"profile-pictures/{userId}/picture.webp";
        user.ProfilePictureVersion = Guid.NewGuid();
        (await userManager.UpdateAsync(user)).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task AdminRevokedWhileTheRequestBodyIsSent_ShouldNotBeAbleToReGrantThemselves()
    {
        var user = await CreateUserAsync((Roles.Admin, OrgA), (Roles.Musikant, BandA));
        var client = factory.CreateClientWithTestToken(user);
        var json = JsonSerializer.SerializeToUtf8Bytes(new { roleName = Roles.Admin, organizationId = TenantSeed.StavangerBrassBandOrganizationId });
        // The first read of the body happens in model binding, after the caller's roles have been resolved.
        var body = new SlowRequestBody(json, async () =>
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Memberships.RemoveRange(db.Memberships.Where(m => m.UserId == user.Identifier && m.Role == Roles.Admin));
            await db.SaveChangesAsync();
        });

        var response = await factory.Server.SendAsync(context =>
        {
            context.Request.Method = "PUT";
            context.Request.Path = $"/users/{user.Identifier}/roles";
            context.Request.Headers.Authorization = client.DefaultRequestHeaders.GetValues("Authorization").Single();
            context.Request.Headers["x-api-version"] = "2.0";
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = json.Length;
            context.Request.Body = body;
        });

        body.WasRead.Should().BeTrue();
        response.Response.StatusCode.Should().Be((int)HttpStatusCode.Forbidden);
        using var assertScope = factory.Services.CreateScope();
        (await assertScope.ServiceProvider.GetRequiredService<SheetMusicContext>().Memberships
            .AnyAsync(m => m.UserId == user.Identifier && m.Role == Roles.Admin)).Should().BeFalse();
    }

    /// <summary>Request body that runs a callback before the server receives its first byte.</summary>
    private sealed class SlowRequestBody(byte[] content, Func<Task> beforeFirstRead) : MemoryStream(content)
    {
        public bool WasRead { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!WasRead)
            {
                WasRead = true;
                await beforeFirstRead();
            }

            return Read(buffer.Span);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    private async Task<HttpClient> CreateClientAsync(params (string Role, string Scope)[] memberships)
    {
        var user = await CreateUserAsync(memberships);
        var client = factory.CreateClientWithTestToken(user);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    private async Task<TestUser> CreateUserAsync(params (string Role, string Scope)[] memberships)
    {
        var testUser = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Org scope user",
            Email = $"org-scope-{Guid.NewGuid():N}@user.com",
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
        OrgA => (TenantSeed.StavangerBrassBandOrganizationId, null),
        BandA => (TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbBandId),
        BandAUng => (TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbUngBandId),
        OrgB => (organizationB.Id, null),
        BandB => (organizationB.Id, organizationB.Bands.Single().Id),
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null)
    };

    private static MultipartFormDataContent CreateProfilePictureContent()
    {
        using var image = new Image<Rgba32>(1, 1, new Rgba32(255, 0, 0));
        using var imageContent = new MemoryStream();
        image.SaveAsPng(imageContent);

        var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(imageContent.ToArray()), "file", "picture.png");
        content.Add(new StringContent("0"), "x");
        content.Add(new StringContent("0"), "y");
        content.Add(new StringContent("1"), "size");
        return content;
    }
}

/// <summary>
/// Hard delete of a user with musician records outside the caller's tenant (#634). Runs the API on SQL Server, since
/// the in-memory provider does not enforce the foreign key from musicians to users.
/// </summary>
[Collection(Collections.SqlServer)]
public class UserHardDeleteSqlServerTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();
    private readonly SheetMusicWebAppFactory baseFactory = new();
    private WebApplicationFactory<Program> factory = null!;

    public async Task InitializeAsync()
    {
        await db.Database.MigrateAsync();

        var connectionString = db.Database.GetConnectionString();
        factory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<SheetMusicContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<SheetMusicContext>>();
            services.AddSingleton(new DbContextOptionsBuilder<SheetMusicContext>().UseSqlServer(connectionString).Options);
        }));
    }

    public async Task DisposeAsync()
    {
        await factory.DisposeAsync();
        await baseFactory.DisposeAsync();
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HardDelete_ShouldDeleteMusiciansAndAssignmentsInEveryOrganization(bool callerIsPlatformAdmin)
    {
        var formerOrganization = NewOrganization("former");
        var callerOrganization = NewOrganization("caller");
        var caller = NewUser();
        var target = NewUser();
        var formerMusician = NewMusician(formerOrganization, target);
        db.AddRange(formerOrganization, callerOrganization, caller, target, formerMusician);
        List<Musician> musicians = [formerMusician];
        var bystander = NewUser();
        var bystanderMusician = NewMusician(formerOrganization, bystander);
        var sharedPart = formerMusician.MusicianMusicParts.Single().MusicPart;
        bystanderMusician.MusicianMusicParts = [new MusicianMusicPart { Id = Guid.NewGuid(), MusicPart = sharedPart }];
        db.AddRange(bystander, bystanderMusician);

        if (callerIsPlatformAdmin)
        {
            var role = await db.Roles.SingleAsync(r => r.Name == Roles.PlatformAdmin);
            db.Add(new IdentityUserRole<Guid> { UserId = caller.Id, RoleId = role.Id });
        }
        else
        {
            var callerOrganizationMusician = NewMusician(callerOrganization, target);
            musicians.Add(callerOrganizationMusician);
            db.AddRange(callerOrganizationMusician,
                NewMembership(callerOrganization, caller, Roles.Admin),
                NewMembership(callerOrganization, target, Roles.Musikant));
        }

        await db.SaveChangesAsync();

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", AuthTokenUtilities.WrapAuthToken(new TestUser { Identifier = caller.Id }));
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        var response = await client.DeleteAsync($"users/{target.Id}?hardDelete=true");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await db.Users.AnyAsync(u => u.Id == target.Id)).Should().BeFalse();

        var musicianIds = musicians.Select(m => m.Id).ToList();
        (await db.Musicians.IgnoreQueryFilters().AnyAsync(m => musicianIds.Contains(m.Id))).Should().BeFalse();
        (await db.Set<MusicianMusicPart>().IgnoreQueryFilters().AnyAsync(a => musicianIds.Contains(a.MusicianId)))
            .Should().BeFalse();
        (await db.Musicians.IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.Id == bystanderMusician.Id))
            .ApplicationUserId.Should().Be(bystander.Id);
        (await db.Set<MusicianMusicPart>().IgnoreQueryFilters().CountAsync(a => a.MusicianId == bystanderMusician.Id))
            .Should().Be(1);
        var partIds = musicians.SelectMany(m => m.MusicianMusicParts).Select(a => a.MusicPart.Id).ToList();
        (await db.MusicParts.IgnoreQueryFilters().CountAsync(p => partIds.Contains(p.Id))).Should().Be(musicians.Count);
    }

    private static Organization NewOrganization(string slug) => new()
    {
        Id = Guid.NewGuid(),
        Name = slug,
        ShortName = "O",
        Slug = slug,
        Bands = [new Band { Id = Guid.NewGuid(), Name = slug, ShortName = "B" }]
    };

    private static Musician NewMusician(Organization organization, ApplicationUser user) => new()
    {
        Id = Guid.NewGuid(),
        BandId = organization.Bands.Single().Id,
        ApplicationUserId = user.Id,
        MusicianMusicParts = [new MusicianMusicPart { Id = Guid.NewGuid(), MusicPart = new MusicPart { Id = Guid.NewGuid(), Name = "Cornet", OrganizationId = organization.Id } }]
    };

    private static Membership NewMembership(Organization organization, ApplicationUser user, string role) =>
        new() { Id = Guid.NewGuid(), OrganizationId = organization.Id, UserId = user.Id, Role = role };

    private static ApplicationUser NewUser()
    {
        var id = Guid.NewGuid();
        return new ApplicationUser { Id = id, UserName = $"{id:N}@user.com", Email = $"{id:N}@user.com", DisplayName = "User", Inactive = false };
    }
}
