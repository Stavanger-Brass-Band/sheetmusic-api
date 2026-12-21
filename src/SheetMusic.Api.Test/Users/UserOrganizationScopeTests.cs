using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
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
