using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Test.Utility;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Errors;
using SheetMusic.Api.Users.ViewModels;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using Xunit;

namespace SheetMusic.Api.Test.Users;

[CollectionDefinition(Collections.User)]
public class UserTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    // --- V2 (Identity auth) ---

    private HttpClient CreateV2Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    private HttpClient CreateV2ClientWithTestToken(TestUser user)
    {
        var client = factory.CreateClientWithTestToken(user);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    [Fact]
    public async Task V2_GetToken_WithMatchingUserPassword_ShouldBeSuccessful()
    {
        var client = CreateV2Client();

        var collection = new List<KeyValuePair<string?, string?>>
        {
            new("grant_type", "basic"),
            new("username", TestUser.Testesen.Email),
            new("password", TestUser.Testesen.Password)
        };

        var content = new FormUrlEncodedContent(collection);
        var response = await client.PostAsync("token", content);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task V2_GetToken_ShouldAssumeBasicGrantType_WhenGrantTypeIsOmitted()
    {
        var client = CreateV2Client();

        var collection = new List<KeyValuePair<string?, string?>>
        {
            new("username", TestUser.Testesen.Email),
            new("password", TestUser.Testesen.Password)
        };

        var content = new FormUrlEncodedContent(collection);
        var response = await client.PostAsync("token", content);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task V2_GetToken_ShouldAssumeBasicGrantType_WhenGrantTypeIsPassword()
    {
        var client = CreateV2Client();

        var collection = new List<KeyValuePair<string?, string?>>
        {
            new("grant_type", "password"),
            new("username", TestUser.Testesen.Email),
            new("password", TestUser.Testesen.Password)
        };

        var content = new FormUrlEncodedContent(collection);
        var response = await client.PostAsync("token", content);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task OpenApiPasswordFlow_ShouldIssueTokens_WhenUsingAdvertisedTokenUrl()
    {
        var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("openapi/2.0.json"));
        var tokenUrl = document.RootElement
            .GetProperty("components")
            .GetProperty("securitySchemes")
            .GetProperty("oauth2")
            .GetProperty("flows")
            .GetProperty("password")
            .GetProperty("tokenUrl")
            .GetString();

        var response = await client.PostAsync(tokenUrl, new FormUrlEncodedContent(
        [
            new("grant_type", "password"),
            new("username", TestUser.Testesen.Email),
            new("password", TestUser.Testesen.Password)
        ]));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var tokens = await response.Content.ReadFromJsonAsync<ApiAccessTokens>();
        tokens!.access_token.Should().NotBeNullOrWhiteSpace();
        tokens.token_type.Should().Be("bearer");
    }

    [Fact]
    public async Task V2_GetToken_WithWrongPassword_ShouldReturnBadRequest()
    {
        var client = CreateV2Client();

        var collection = new List<KeyValuePair<string?, string?>>
        {
            new("grant_type", "basic"),
            new("username", TestUser.Testesen.Email),
            new("password", "wrong-password")
        };

        var content = new FormUrlEncodedContent(collection);
        var response = await client.PostAsync("token", content);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_GetToken_ShouldReturn429_WhenRateLimitExceeded()
    {
        // Use a brand-new factory (own in-memory database and rate limiter state) with a low
        // limit, so this test doesn't affect the shared factory/database used by other tests.
        using var limitedFactory = new SheetMusicWebAppFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:Token:PermitLimit", "2");
            builder.UseSetting("RateLimiting:Token:WindowSeconds", "60");
        });

        var client = limitedFactory.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        var collection = new List<KeyValuePair<string?, string?>>
        {
            new("grant_type", "basic"),
            new("username", TestUser.Testesen.Email),
            new("password", TestUser.Testesen.Password)
        };

        await client.PostAsync("token", new FormUrlEncodedContent(collection));
        await client.PostAsync("token", new FormUrlEncodedContent(collection));
        var response = await client.PostAsync("token", new FormUrlEncodedContent(collection));

        response.StatusCode.Should().Be((HttpStatusCode)429);
    }

    [Fact]
    public async Task V2_GetToken_WithNonExistentUser_ShouldReturnBadRequest()
    {
        var client = CreateV2Client();

        var collection = new List<KeyValuePair<string?, string?>>
        {
            new("grant_type", "basic"),
            new("username", "nonexistent@user.com"),
            new("password", "anyPassword")
        };

        var content = new FormUrlEncodedContent(collection);
        var response = await client.PostAsync("token", content);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_GetToken_ShouldReturnBadRequest_WhenUserIsInactive()
    {
        var client = CreateV2Client();
        var email = $"inactive-{Guid.NewGuid():N}@user.com";

        await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.NewGuid(),
            Name = "Inactive User",
            Email = email,
            Password = "SecurePassword123!"
        });

        var collection = new List<KeyValuePair<string?, string?>>
        {
            new("grant_type", "basic"),
            new("username", email),
            new("password", "SecurePassword123!")
        };

        var content = new FormUrlEncodedContent(collection);
        var response = await client.PostAsync("token", content);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_RegisterUser_ShouldCreateUser_WhenAnonymous()
    {
        var client = CreateV2Client();

        var response = await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.NewGuid(),
            Name = "New User",
            Email = $"new-{Guid.NewGuid():N}@user.com",
            Password = "SecurePassword123!"
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("lastLoginAt").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task V2_RegisterUser_ShouldReturnBadRequest_WhenPasswordMissing()
    {
        var client = CreateV2Client();

        var response = await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.NewGuid(),
            Name = "No Password User",
            Email = $"no-password-{Guid.NewGuid():N}@user.com"
        });

        await response.ShouldBeValidationProblemForAsync("Password");
    }

    [Theory]
    [InlineData("Name", null)]
    [InlineData("Name", "")]
    [InlineData("Name", "   ")]
    [InlineData("Email", null)]
    [InlineData("Email", "")]
    [InlineData("Email", "   ")]
    public async Task V2_RegisterUser_ShouldReturnBadRequest_AndSaveNothing_WhenNameOrEmailIsBlank(string field, string? value)
    {
        var id = Guid.NewGuid();

        var response = await CreateV2Client().PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = id,
            Name = field == "Name" ? value : "Blank Field User",
            Email = field == "Email" ? value : $"blank-{id:N}@user.com",
            Password = "SecurePassword123!"
        });

        await response.ShouldBeValidationProblemForAsync(field);
        (await GetMembershipsAsync(id)).Should().BeEmpty();
        using var scope = factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(id.ToString())).Should().BeNull();
    }

    [Theory]
    [InlineData(200, HttpStatusCode.Created)]
    [InlineData(201, HttpStatusCode.BadRequest)]
    public async Task V2_RegisterUser_ShouldLimitNameLength(int length, HttpStatusCode expected)
    {
        var client = CreateV2Client();
        var id = Guid.NewGuid();

        var response = await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = id,
            Name = new string('a', length),
            Email = $"long-name-{id:N}@user.com",
            Password = "SecurePassword123!"
        });

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.BadRequest)
            await response.ShouldBeValidationProblemForAsync("Name");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.Users.AnyAsync(user => user.Id == id)).Should().Be(expected == HttpStatusCode.Created);
    }

    [Fact]
    public async Task V2_RegisterUser_ShouldReturnBadRequest_WhenDuplicateEmail()
    {
        var client = CreateV2Client();

        var response = await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.NewGuid(),
            Name = "Duplicate User",
            Email = TestUser.Testesen.Email,
            Password = "SecurePassword123!"
        });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_RegisterUser_ShouldReturnRequirementDetails_WhenWeakPassword()
    {
        var client = CreateV2Client();

        var response = await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.NewGuid(),
            Name = "Weak Password User",
            Email = $"weak-{Guid.NewGuid():N}@user.com",
            Password = "short"
        });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var problem = await response.Content.ReadFromJsonAsync<PasswordProblemResponse>(JsonDefaults.Options);
        problem.Should().NotBeNull();
        problem!.Type.Should().Be(nameof(PasswordRequirementsNotMetError));
        problem.FailedRequirements.Should().Contain("PasswordTooShort");
        problem.Messages.Should().NotBeNullOrEmpty();
        problem.Requirements.Should().NotBeNull();
        problem.Requirements!.MinimumLength.Should().Be(8);
    }

    [Fact]
    public async Task V2_GetPasswordRequirements_ShouldReturnConfiguredValues()
    {
        var client = CreateV2Client();

        var response = await client.GetAsync("users/password-requirements");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var requirements = await response.Content.ReadFromJsonAsync<ApiPasswordRequirements>(JsonDefaults.Options);
        requirements.Should().NotBeNull();
        requirements!.MinimumLength.Should().Be(8);
        requirements.RequireDigit.Should().BeTrue();
        requirements.RequireUppercase.Should().BeTrue();
        requirements.RequireLowercase.Should().BeTrue();
        requirements.RequireNonAlphanumeric.Should().BeFalse();
    }

    private sealed record PasswordProblemResponse(
        int? Status,
        string? Title,
        string? Type,
        string? Detail,
        List<string>? FailedRequirements,
        List<string>? Messages,
        ApiPasswordRequirements? Requirements);

    [Fact]
    public async Task V2_GetAllUsers_ShouldBeSuccessful_WhenAdmin()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);
        var part = new MusicPart { Id = Guid.NewGuid(), Name = "List test part", Indexable = true };

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            await db.MusicParts.AddAsync(part);
            await db.SaveChangesAsync();
        }

        var assignResponse = await client.PutAsJsonAsync($"users/{TestUser.Testesen.Identifier}/parts", new { PartIds = new[] { part.Id } });
        assignResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await client.GetAsync("users");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var testesen = document.RootElement.EnumerateArray()
            .Single(user => user.GetProperty("id").GetGuid() == TestUser.Testesen.Identifier);
        var roles = testesen.GetProperty("roles").EnumerateArray().Select(role => role.GetString());
        roles.Should().BeEquivalentTo([Roles.Musikant, Roles.Arkivleser]);
        testesen.GetProperty("parts").EnumerateArray().Select(part => part.GetProperty("id").GetGuid()).Should().Equal(part.Id);
        testesen.GetProperty("parts")[0].GetProperty("organizationId").GetGuid().Should().Be(TenantSeed.StavangerBrassBandOrganizationId);
    }

    [Fact]
    public async Task V2_GetMusicians_ShouldReturnReducedActiveRoster_WhenAuthenticated()
    {
        var activeUserId = Guid.NewGuid();
        var legacyUserId = Guid.NewGuid();
        var inactiveUserId = Guid.NewGuid();
        var unassignedUserId = Guid.NewGuid();
        var firstPart = new MusicPart { Id = Guid.NewGuid(), Name = "Roster first part", Indexable = true, SortOrder = 1 };
        var secondPart = new MusicPart { Id = Guid.NewGuid(), Name = "Roster second part", Indexable = true, SortOrder = 2 };

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            await db.MusicParts.AddRangeAsync(firstPart, secondPart);

            var activeUser = new ApplicationUser
            {
                Id = activeUserId,
                DisplayName = "Active roster musician",
                UserName = "active-roster@example.com",
                Email = "active-roster@example.com",
                Inactive = false,
                LastLoginAt = DateTimeOffset.UtcNow,
                ProfilePictureVersion = Guid.NewGuid()
            };
            var inactiveUser = new ApplicationUser { Id = inactiveUserId, DisplayName = "Inactive roster musician", UserName = "inactive-roster@example.com", Inactive = true };
            var unassignedUser = new ApplicationUser { Id = unassignedUserId, DisplayName = "Unassigned roster musician", UserName = "unassigned-roster@example.com", Inactive = false };
            var legacyUser = new ApplicationUser { Id = legacyUserId, UserName = "legacy-roster@example.com", Inactive = false };
            var activeMusician = new Musician { Id = Guid.NewGuid(), BandId = TenantSeed.SbbBandId, ApplicationUserId = activeUserId, ApplicationUser = activeUser };
            var inactiveMusician = new Musician { Id = Guid.NewGuid(), BandId = TenantSeed.SbbBandId, ApplicationUserId = inactiveUserId, ApplicationUser = inactiveUser };
            var legacyMusician = new Musician { Id = Guid.NewGuid(), Name = "Legacy roster musician", BandId = TenantSeed.SbbBandId, ApplicationUserId = legacyUserId, ApplicationUser = legacyUser };

            await db.Users.AddRangeAsync(activeUser, legacyUser, inactiveUser, unassignedUser);
            await db.UserRoles.AddAsync(new IdentityUserRole<Guid>
            {
                UserId = activeUserId,
                RoleId = db.Roles.Single(role => role.Name == Roles.Musikant).Id
            });
            await db.UserRoles.AddAsync(new IdentityUserRole<Guid>
            {
                UserId = activeUserId,
                RoleId = db.Roles.Single(role => role.Name == Roles.Arkivleser).Id
            });
            await db.Musicians.AddRangeAsync(activeMusician, legacyMusician, inactiveMusician, new Musician { Id = Guid.NewGuid(), BandId = TenantSeed.SbbBandId, ApplicationUserId = unassignedUserId, ApplicationUser = unassignedUser });
            await db.Set<MusicianMusicPart>().AddRangeAsync(
                new MusicianMusicPart { Id = Guid.NewGuid(), Musician = activeMusician, MusicPart = firstPart },
                new MusicianMusicPart { Id = Guid.NewGuid(), Musician = activeMusician, MusicPart = secondPart },
                new MusicianMusicPart { Id = Guid.NewGuid(), Musician = legacyMusician, MusicPart = firstPart },
                new MusicianMusicPart { Id = Guid.NewGuid(), Musician = inactiveMusician, MusicPart = firstPart });
            await db.SaveChangesAsync();
        }

        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        var response = await client.GetAsync("musicians");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var roster = document.RootElement.EnumerateArray().ToList();
        var activeRosterEntry = roster.Single(musician => musician.GetProperty("id").GetGuid() == activeUserId);
        activeRosterEntry.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(["id", "name", "profilePicture", "parts", "roles"]);
        activeRosterEntry.TryGetProperty("email", out _).Should().BeFalse();
        activeRosterEntry.TryGetProperty("lastLoginAt", out _).Should().BeFalse();
        activeRosterEntry.TryGetProperty("inactive", out _).Should().BeFalse();
        activeRosterEntry.GetProperty("name").GetString().Should().Be("Active roster musician");
        activeRosterEntry.GetProperty("profilePicture").GetProperty("version").ValueKind.Should().Be(JsonValueKind.String);
        activeRosterEntry.GetProperty("parts").EnumerateArray().Select(part => part.GetProperty("id").GetGuid()).Should().Equal(firstPart.Id, secondPart.Id);
        activeRosterEntry.GetProperty("parts")[0].GetProperty("organizationId").GetGuid().Should().Be(TenantSeed.StavangerBrassBandOrganizationId);
        activeRosterEntry.GetProperty("roles").EnumerateArray().Select(role => role.GetString()).Should().BeEquivalentTo([Roles.Musikant, Roles.Arkivleser]);
        var legacyRosterEntry = roster.Single(musician => musician.GetProperty("id").GetGuid() == legacyUserId);
        legacyRosterEntry.GetProperty("name").GetString().Should().Be("Legacy roster musician");
        legacyRosterEntry.GetProperty("roles").EnumerateArray().Should().BeEmpty();
        roster.Should().NotContain(musician => musician.GetProperty("id").GetGuid() == inactiveUserId || musician.GetProperty("id").GetGuid() == unassignedUserId);
    }

    [Fact]
    public async Task V2_GetMusicians_ShouldReturnUnauthorized_WhenAnonymous()
    {
        var client = CreateV2Client();

        var response = await client.GetAsync("musicians");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task V2_GetUsers_ShouldIncludeLastLoginAt_InCollectionDetailAndMeResponses()
    {
        var expectedLastLoginAt = DateTimeOffset.UtcNow.AddMinutes(-1);

        using (var scope = factory.TestServices.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByIdAsync(TestUser.Testesen.Identifier.ToString());
            user!.LastLoginAt = expectedLastLoginAt;
            (await userManager.UpdateAsync(user)).Succeeded.Should().BeTrue();
        }

        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        var collectionResponse = await adminClient.GetAsync("users");
        var detailResponse = await adminClient.GetAsync($"users/{TestUser.Testesen.Identifier}");
        var meClient = CreateV2ClientWithTestToken(TestUser.Testesen);
        var meResponse = await meClient.GetAsync("users/me");

        var collection = JsonDocument.Parse(await collectionResponse.Content.ReadAsStringAsync());
        var collectionUser = collection.RootElement.EnumerateArray().Single(user => user.GetProperty("id").GetGuid() == TestUser.Testesen.Identifier);
        var detail = JsonDocument.Parse(await detailResponse.Content.ReadAsStringAsync());
        var me = JsonDocument.Parse(await meResponse.Content.ReadAsStringAsync());

        collectionUser.GetProperty("lastLoginAt").GetDateTimeOffset().Should().Be(expectedLastLoginAt);
        detail.RootElement.GetProperty("lastLoginAt").GetDateTimeOffset().Should().Be(expectedLastLoginAt);
        me.RootElement.GetProperty("lastLoginAt").GetDateTimeOffset().Should().Be(expectedLastLoginAt);
    }

    [Fact]
    public async Task V2_GetMe_ShouldReturnMembershipsGroupedPerOrganizationAndBand()
    {
        var user = await CreateUserWithMembershipsAsync(
            (TenantSeed.StavangerBrassBandOrganizationId, null, Roles.Noteansvarlig),
            (TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbBandId, Roles.Musikant),
            (TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbBandId, Roles.Prosjektleder),
            (TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbUngBandId, Roles.Musikant));

        var response = await CreateV2ClientWithTestToken(user).GetAsync("users/me");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var me = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        me.GetProperty("id").GetGuid().Should().Be(user.Identifier);
        me.GetProperty("roles").ValueKind.Should().Be(JsonValueKind.Array);
        var memberships = me.GetProperty("memberships").EnumerateArray().ToList();
        memberships.Should().HaveCount(3);
        memberships.Should().OnlyContain(m => m.GetProperty("organization").GetProperty("id").GetGuid() == TenantSeed.StavangerBrassBandOrganizationId
            && !string.IsNullOrEmpty(m.GetProperty("organization").GetProperty("name").GetString())
            && !string.IsNullOrEmpty(m.GetProperty("organization").GetProperty("shortName").GetString()));

        var orgMembership = memberships.Single(m => !m.TryGetProperty("band", out var band) || band.ValueKind == JsonValueKind.Null);
        RolesOf(orgMembership).Should().Equal(Roles.Noteansvarlig);
        var sbb = memberships.Single(m => BandIdOf(m) == TenantSeed.SbbBandId);
        RolesOf(sbb).Should().BeEquivalentTo([Roles.Musikant, Roles.Prosjektleder]);
        sbb.GetProperty("band").GetProperty("name").GetString().Should().NotBeNullOrEmpty();
        sbb.GetProperty("band").GetProperty("shortName").GetString().Should().NotBeNullOrEmpty();
        RolesOf(memberships.Single(m => BandIdOf(m) == TenantSeed.SbbUngBandId)).Should().Equal(Roles.Musikant);
    }

    [Fact]
    public async Task V2_GetUser_ShouldNotExposeMembershipsInOrganizationsTheCallerIsNotMemberOf()
    {
        var otherOrganizationId = Guid.NewGuid();
        var otherBandId = Guid.NewGuid();
        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Organizations.Add(new Organization
            {
                Id = otherOrganizationId,
                Name = "Other Organization",
                ShortName = "OO",
                Slug = $"other-{otherOrganizationId:N}",
                Bands = [new Band { Id = otherBandId, OrganizationId = otherOrganizationId, Name = "Other Band", ShortName = "OB" }]
            });
            await db.SaveChangesAsync();
        }

        var target = await CreateUserWithMembershipsAsync(
            (TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbBandId, Roles.Musikant),
            (otherOrganizationId, null, Roles.Admin),
            (otherOrganizationId, otherBandId, Roles.Musikant));

        var adminResponse = await CreateV2ClientWithTestToken(TestUser.Administrator).GetAsync($"users/{target.Identifier}");
        var meResponse = await CreateV2ClientWithTestToken(target).GetAsync("users/me");

        adminResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        meResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var adminBody = await adminResponse.Content.ReadAsStringAsync();
        adminBody.Should().NotContain(otherOrganizationId.ToString()).And.NotContain(otherBandId.ToString());
        var visible = JsonDocument.Parse(adminBody).RootElement.GetProperty("memberships").EnumerateArray().ToList();
        visible.Should().ContainSingle().Which.GetProperty("organization").GetProperty("id").GetGuid().Should().Be(TenantSeed.StavangerBrassBandOrganizationId);

        var own = JsonDocument.Parse(await meResponse.Content.ReadAsStringAsync()).RootElement.GetProperty("memberships").EnumerateArray();
        own.Select(m => m.GetProperty("organization").GetProperty("id").GetGuid()).Should().Contain(otherOrganizationId);
    }

    [Fact]
    public async Task V2_GetUser_ShouldDeriveMembershipsFromRoles_WhenLegacyUserHasNoMembershipRows()
    {
        var user = await CreateUserWithMembershipsAsync();
        using (var scope = factory.TestServices.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var appUser = await userManager.FindByIdAsync(user.Identifier.ToString());
            (await userManager.AddToRolesAsync(appUser!, [Roles.Musikant, Roles.Noteansvarlig])).Succeeded.Should().BeTrue();
        }

        var meResponse = await CreateV2ClientWithTestToken(user).GetAsync("users/me");
        var adminResponse = await CreateV2ClientWithTestToken(TestUser.Administrator).GetAsync($"users/{user.Identifier}");

        foreach (var response in new[] { meResponse, adminResponse })
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var memberships = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("memberships").EnumerateArray().ToList();
            memberships.Should().HaveCount(2);
            memberships.Should().OnlyContain(m => m.GetProperty("organization").GetProperty("id").GetGuid() == TenantSeed.StavangerBrassBandOrganizationId);
            RolesOf(memberships.Single(m => BandIdOf(m) == null)).Should().Equal(Roles.Noteansvarlig);
            RolesOf(memberships.Single(m => BandIdOf(m) == TenantSeed.SbbBandId)).Should().Equal(Roles.Musikant);
        }
    }

    [Fact]
    public async Task V2_GetUser_ShouldNotExposeLegacyMemberships_WhenCallerIsOnlyInAnotherOrganization()
    {
        using var warmup = CreateV2Client();
        var otherOrganizationId = Guid.NewGuid();
        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Organizations.Add(new Organization { Id = otherOrganizationId, Name = "Other Organization", ShortName = "OO", Slug = $"other-{otherOrganizationId:N}" });
            await db.SaveChangesAsync();
        }

        var legacyUser = await CreateUserWithMembershipsAsync();
        var caller = await CreateUserWithMembershipsAsync((otherOrganizationId, null, Roles.Admin));
        using (var scope = factory.TestServices.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var legacyAppUser = await userManager.FindByIdAsync(legacyUser.Identifier.ToString());
            (await userManager.AddToRolesAsync(legacyAppUser!, [Roles.Musikant, Roles.Noteansvarlig])).Succeeded.Should().BeTrue();
            var callerAppUser = await userManager.FindByIdAsync(caller.Identifier.ToString());
            (await userManager.AddToRoleAsync(callerAppUser!, Roles.Admin)).Succeeded.Should().BeTrue();
        }

        var response = await CreateV2ClientWithTestToken(caller).GetAsync($"users/{legacyUser.Identifier}");

        // #517: a user outside the caller's admin organizations is not visible at all.
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(TenantSeed.StavangerBrassBandOrganizationId.ToString()).And.NotContain(TenantSeed.SbbBandId.ToString());
    }

    [Fact]
    public async Task V2_PlatformAdmin_ShouldListViewAndDeleteUsersWithoutMemberships_WhileOrgAdminCannotSeeThem()
    {
        using var warmup = CreateV2Client();
        var orphan = await CreateUserWithMembershipsAsync();
        var member = await CreateUserWithMembershipsAsync((TenantSeed.StavangerBrassBandOrganizationId, null, Roles.Musikant));
        var platformAdmin = await CreateUserWithMembershipsAsync();
        using (var scope = factory.TestServices.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            (await userManager.AddToRoleAsync((await userManager.FindByIdAsync(platformAdmin.Identifier.ToString()))!, Roles.PlatformAdmin)).Succeeded.Should().BeTrue();
        }

        var orgAdmin = CreateV2ClientWithTestToken(TestUser.Administrator);
        (await orgAdmin.GetAsync("users/without-memberships")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await orgAdmin.GetAsync($"users/{orphan.Identifier}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await orgAdmin.DeleteAsync($"users/{orphan.Identifier}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var client = CreateV2ClientWithTestToken(platformAdmin);
        var list = await client.GetAsync("users/without-memberships");
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var document = JsonDocument.Parse(await list.Content.ReadAsStringAsync()))
        {
            var ids = document.RootElement.EnumerateArray().Select(user => user.GetProperty("id").GetGuid()).ToList();
            ids.Should().Contain(orphan.Identifier).And.NotContain(member.Identifier);
        }

        (await client.GetAsync($"users/{orphan.Identifier}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PutAsync($"users/{orphan.Identifier}/deactivate", null)).IsSuccessStatusCode.Should().BeTrue();
        // Platform admins still cannot reach users inside an organization (#505).
        (await client.GetAsync($"users/{member.Identifier}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.DeleteAsync($"users/{member.Identifier}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await client.DeleteAsync($"users/{orphan.Identifier}?hardDelete=true")).IsSuccessStatusCode.Should().BeTrue();
        (await client.GetAsync($"users/{orphan.Identifier}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("PUT", "deactivate", false)]
    [InlineData("PUT", "activate", true)]
    [InlineData("DELETE", "", false)]
    [InlineData("DELETE", "?hardDelete=true", false)]
    public async Task V2_AccountAction_ShouldBeForbidden_WhenTargetJoinsAnotherOrganizationAfterTheControllerCheck(string method, string action, bool inactive)
    {
        Func<Task> beforeHandler = () => Task.CompletedTask;
        using var hookedFactory = new SheetMusicWebAppFactory();
        using var host = hookedFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<Func<Task>>(() => beforeHandler());
            services.AddTransient(typeof(IPipelineBehavior<,>), typeof(BeforeHandlerBehavior<,>));
        }));
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        client.DefaultRequestHeaders.Add("Authorization", AuthTokenUtilities.WrapAuthToken(TestUser.Administrator));

        var userId = Guid.NewGuid();
        var otherOrganization = new Organization { Id = Guid.NewGuid(), Name = "Other", ShortName = "O", Slug = "other" };
        using (var scope = hookedFactory.TestServices.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var email = $"joins-{userId:N}@example.com";
            (await userManager.CreateAsync(new ApplicationUser { Id = userId, UserName = email, Email = email, DisplayName = "Joins", Inactive = inactive })).Succeeded.Should().BeTrue();
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Add(otherOrganization);
            db.Add(new Membership { Id = Guid.NewGuid(), UserId = userId, OrganizationId = TenantSeed.StavangerBrassBandOrganizationId, BandId = TenantSeed.SbbBandId, Role = Roles.Musikant });
            await db.SaveChangesAsync();
        }

        beforeHandler = async () =>
        {
            using var scope = hookedFactory.TestServices.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Add(new Membership { Id = Guid.NewGuid(), UserId = userId, OrganizationId = otherOrganization.Id, Role = Roles.Musikant });
            await db.SaveChangesAsync();
        };

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), $"users/{userId}/{action}".Replace("/?", "?").TrimEnd('/')));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var assertScope = hookedFactory.TestServices.CreateScope();
        var user = await assertScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId.ToString());
        user.Should().NotBeNull();
        user!.Inactive.Should().Be(inactive);
    }

    private sealed class BeforeHandlerBehavior<TRequest, TResponse>(Func<Task> beforeHandler) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : notnull
    {
        public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            await beforeHandler();
            return await next();
        }
    }

    private static IEnumerable<string?> RolesOf(JsonElement membership) =>
        membership.GetProperty("roles").EnumerateArray().Select(role => role.GetString());

    private static Guid? BandIdOf(JsonElement membership) =>
        membership.TryGetProperty("band", out var band) && band.ValueKind == JsonValueKind.Object ? band.GetProperty("id").GetGuid() : null;

    private async Task<TestUser> CreateUserWithMembershipsAsync(params (Guid OrganizationId, Guid? BandId, string Role)[] memberships)
    {
        var id = Guid.NewGuid();
        var user = new TestUser { Identifier = id, Name = "Membership User", Email = $"memberships-{id:N}@example.com", Password = "IntgTest123!" };

        using var scope = factory.TestServices.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        (await userManager.CreateAsync(user.AsApplicationUser(), user.Password)).Succeeded.Should().BeTrue();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Memberships.AddRange(memberships.Select(m => new Membership { Id = Guid.NewGuid(), UserId = id, OrganizationId = m.OrganizationId, BandId = m.BandId, Role = m.Role }));
        await db.SaveChangesAsync();

        return user;
    }

    [Fact]
    public async Task V2_RolesInClaimsAndResponses_ShouldComeFromMemberships_WhenNoIdentityRoleExists()
    {
        // #560: a role granted only via Membership (no AspNetUserRoles row) must show up everywhere roles are read.
        var user = await CreateUserWithMembershipsAsync(
            (TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbBandId, Roles.Musikant),
            (TenantSeed.StavangerBrassBandOrganizationId, null, Roles.Noteansvarlig));
        using (var scope = factory.TestServices.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            (await userManager.AddToRoleAsync((await userManager.FindByIdAsync(user.Identifier.ToString()))!, Roles.PlatformAdmin)).Succeeded.Should().BeTrue();
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var part = new MusicPart { Id = Guid.NewGuid(), Name = "Membership roster part", Indexable = true, SortOrder = 1 };
            await db.MusicParts.AddAsync(part);
            var musician = new Musician { Id = Guid.NewGuid(), BandId = TenantSeed.SbbBandId, ApplicationUserId = user.Identifier };
            await db.Musicians.AddAsync(musician);
            await db.Set<MusicianMusicPart>().AddAsync(new MusicianMusicPart { Id = Guid.NewGuid(), Musician = musician, MusicPart = part });
            await db.SaveChangesAsync();

            var resolved = await scope.ServiceProvider.GetRequiredService<AuthResolver>().ResolveAsync(user.Identifier);
            resolved!.Roles.Should().BeEquivalentTo([Roles.Musikant, Roles.Noteansvarlig, Roles.PlatformAdmin]);
        }

        var userClient = CreateV2ClientWithTestToken(user);

        // PartsController only exposes API version 1.0 (default); the v2 client would get 400 UnsupportedApiVersion.
        (await factory.CreateClientWithTestToken(user).GetAsync("parts")).StatusCode.Should().Be(HttpStatusCode.OK);

        using var me = JsonDocument.Parse(await (await userClient.GetAsync("users/me")).Content.ReadAsStringAsync());
        me.RootElement.GetProperty("roles").EnumerateArray().Select(role => role.GetString())
            .Should().BeEquivalentTo([Roles.Musikant, Roles.Noteansvarlig, Roles.PlatformAdmin]);

        using var roster = JsonDocument.Parse(await (await userClient.GetAsync("musicians")).Content.ReadAsStringAsync());
        roster.RootElement.EnumerateArray().Single(m => m.GetProperty("id").GetGuid() == user.Identifier)
            .GetProperty("roles").EnumerateArray().Select(role => role.GetString())
            .Should().BeEquivalentTo([Roles.Musikant, Roles.Noteansvarlig, Roles.PlatformAdmin]);

        using var users = JsonDocument.Parse(await (await CreateV2ClientWithTestToken(TestUser.Administrator).GetAsync("users")).Content.ReadAsStringAsync());
        users.RootElement.EnumerateArray().Single(u => u.GetProperty("id").GetGuid() == user.Identifier)
            .GetProperty("roles").EnumerateArray().Select(role => role.GetString())
            .Should().BeEquivalentTo([Roles.Musikant, Roles.Noteansvarlig]);
    }

    [Fact]
    public async Task V2_GetAllUsers_ShouldBeForbidden_WhenMusikant()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);

        var response = await client.GetAsync("users");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_GetAllUsers_ShouldBeForbidden_WhenNoteansvarlig()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Noteansvarlig);

        var response = await client.GetAsync("users");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_AssignRole_ShouldBeForbidden_WhenNoteansvarlig()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Noteansvarlig);

        var response = await client.PutAsJsonAsync($"users/{TestUser.Testesen.Identifier}/roles", OrganizationScope(Roles.Admin));
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_AssignRole_ShouldTakeEffectImmediately_WithoutReauthenticating()
    {
        var anonymousClient = CreateV2Client();
        var (id, email) = await RegisterInactiveUserAsync(anonymousClient, "role-takes-effect");

        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        await adminClient.PutAsJsonAsync($"users/{id}/activate", new { });

        // Roles are resolved per request rather than baked into the token, so the same credentials
        // must go from denied to allowed the moment the role is granted.
        var userClient = factory.CreateClientWithTestToken(new TestUser { Identifier = id, Email = email, Name = "role-takes-effect", Password = "SecurePassword123!" });

        (await userClient.GetAsync("parts")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var assignResponse = await adminClient.PutAsJsonAsync($"users/{id}/roles", OrganizationScope(Roles.Noteansvarlig));
        assignResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        (await userClient.GetAsync("parts")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task V2_GetUser_AsMe_ShouldBeSuccessful_WhenAdmin()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);

        var response = await client.GetAsync("users/me");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task V2_GetUser_AsMe_ShouldBeSuccessful_WhenNonAdministrator()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        var response = await client.GetAsync("users/me");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task V2_GetUser_ById_ShouldBeForbidden_WhenNonAdminRequestsAnotherUser()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        var response = await client.GetAsync($"users/{TestUser.Administrator.Identifier}");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("bullshit")]
    [InlineData("almost-a-guid-9FA3890E-D008-4791-B841-A1AD283BE86F")]
    public async Task V2_GetUser_WithInvalidIdentifier_ShouldGiveBadRequest(string identifier)
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);
        var response = await client.GetAsync($"users/{identifier}");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_GetUser_ById_ShouldBeSuccessful_WhenAdmin()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);

        var response = await client.GetAsync($"users/{TestUser.Administrator.Identifier}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task V2_GetUser_ById_ShouldReturnNotFound_WhenUserDoesNotExist()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);

        var response = await client.GetAsync($"users/{Guid.NewGuid()}");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task V2_GetProfilePicture_ShouldReturnUnauthorized_WhenAnonymous()
    {
        var client = CreateV2Client();

        var response = await client.GetAsync($"users/{TestUser.Testesen.Identifier}/profile-picture");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task V2_UploadProfilePicture_ShouldReturnForbidden_WhenUserUpdatesAnotherUser()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Musikant);

        var response = await client.PutAsync($"users/{TestUser.Testesen.Identifier}/profile-picture", CreateProfilePictureContent());

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_UploadProfilePicture_ShouldReturnBadRequest_WhenImageIsMalformed()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        using var content = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes("not an image")), "file", "picture.png" },
            { new StringContent("0"), "x" },
            { new StringContent("0"), "y" },
            { new StringContent("1"), "size" }
        };

        var response = await client.PutAsync($"users/{TestUser.Testesen.Identifier}/profile-picture", content);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_UploadProfilePicture_ShouldReturnBadRequest_WhenFileIsMissing()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        using var content = new MultipartFormDataContent
        {
            { new StringContent("0"), "x" },
            { new StringContent("0"), "y" },
            { new StringContent("1"), "size" }
        };

        var response = await client.PutAsync($"users/{TestUser.Testesen.Identifier}/profile-picture", content);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_UploadProfilePicture_ShouldExposeNewVersionAndReturnWebp_WhenUserUpdatesOwnPicture()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        var blobs = ConfigureProfilePictureBlobs();

        var upload = await client.PutAsync($"users/{TestUser.Testesen.Identifier}/profile-picture", CreateProfilePictureContent());
        upload.StatusCode.Should().Be(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());
        var uploaded = await upload.Content.ReadFromJsonAsync<ApiProfilePicture>(JsonDefaults.Options);

        using var userDocument = JsonDocument.Parse(await client.GetStringAsync($"users/{TestUser.Testesen.Identifier}"));
        userDocument.RootElement.GetProperty("profilePicture").GetProperty("version").GetGuid().Should().Be(uploaded!.Version);

        var get = await client.GetAsync($"users/{TestUser.Testesen.Identifier}/profile-picture");
        get.StatusCode.Should().Be(HttpStatusCode.OK);
        get.Content.Headers.ContentType!.MediaType.Should().Be("image/webp");
        get.Headers.ETag!.Tag.Should().Be($"\"{uploaded.Version:N}\"");
        blobs.Should().ContainSingle();
    }

    [Fact]
    public async Task V2_UploadProfilePicture_ShouldReplaceVersionAndDeleteSupersededBlob_WhenPictureAlreadyExists()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        var blobs = ConfigureProfilePictureBlobs();

        var first = await client.PutAsync($"users/{TestUser.Testesen.Identifier}/profile-picture", CreateProfilePictureContent());
        var firstPicture = await first.Content.ReadFromJsonAsync<ApiProfilePicture>(JsonDefaults.Options);
        var second = await client.PutAsync($"users/{TestUser.Testesen.Identifier}/profile-picture", CreateProfilePictureContent());
        var secondPicture = await second.Content.ReadFromJsonAsync<ApiProfilePicture>(JsonDefaults.Options);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        secondPicture!.Version.Should().NotBe(firstPicture!.Version);
        blobs.Should().ContainSingle();
        blobs.Keys.Single().Should().Contain(secondPicture.Version.ToString("N"));
    }

    [Fact]
    public async Task V2_UploadProfilePicture_ShouldPersistReplacement_WhenSupersededBlobCleanupFails()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        ConfigureProfilePictureBlobs();
        var first = await client.PutAsync($"users/{TestUser.Testesen.Identifier}/profile-picture", CreateProfilePictureContent());
        var firstPicture = await first.Content.ReadFromJsonAsync<ApiProfilePicture>(JsonDefaults.Options);
        factory.BlobMock.Setup(blobClient => blobClient.DeleteProfilePictureAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Blob storage is unavailable"));

        var second = await client.PutAsync($"users/{TestUser.Testesen.Identifier}/profile-picture", CreateProfilePictureContent());
        var secondPicture = await second.Content.ReadFromJsonAsync<ApiProfilePicture>(JsonDefaults.Options);

        second.StatusCode.Should().Be(HttpStatusCode.OK);
        secondPicture!.Version.Should().NotBe(firstPicture!.Version);
    }

    [Fact]
    public async Task V2_UploadProfilePicture_ShouldKeepOnlyCurrentBlob_WhenUploadsAreConcurrent()
    {
        var firstClient = CreateV2ClientWithTestToken(TestUser.Testesen);
        var secondClient = CreateV2ClientWithTestToken(TestUser.Testesen);
        var blobs = ConfigureProfilePictureBlobs();

        var uploads = await Task.WhenAll(
            firstClient.PutAsync($"users/{TestUser.Testesen.Identifier}/profile-picture", CreateProfilePictureContent()),
            secondClient.PutAsync($"users/{TestUser.Testesen.Identifier}/profile-picture", CreateProfilePictureContent()));
        var responses = await Task.WhenAll(uploads.Select(response => response.Content.ReadAsStringAsync()));

        uploads.Select(response => response.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict], string.Join("; ", responses));
        blobs.Should().ContainSingle();
    }

    [Fact]
    public async Task V2_GetProfilePicture_ShouldReturnNotFound_WhenUserPictureBlobIsMissing()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        ConfigureProfilePictureBlobs();
        using (var scope = factory.TestServices.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByIdAsync(TestUser.Testesen.Identifier.ToString());
            user!.ProfilePictureBlobName = "profile-pictures/missing.webp";
            user.ProfilePictureVersion = Guid.NewGuid();
            (await userManager.UpdateAsync(user)).Succeeded.Should().BeTrue();
        }

        var response = await client.GetAsync($"users/{TestUser.Testesen.Identifier}/profile-picture");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task V2_RemoveProfilePicture_ShouldDeletePictureAndClearUserState_WhenUserRemovesOwnPicture()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        var blobs = ConfigureProfilePictureBlobs();
        await client.PutAsync($"users/{TestUser.Testesen.Identifier}/profile-picture", CreateProfilePictureContent());

        var remove = await client.DeleteAsync($"users/{TestUser.Testesen.Identifier}/profile-picture");
        using var userDocument = JsonDocument.Parse(await client.GetStringAsync($"users/{TestUser.Testesen.Identifier}"));
        var get = await client.GetAsync($"users/{TestUser.Testesen.Identifier}/profile-picture");

        remove.StatusCode.Should().Be(HttpStatusCode.NoContent);
        userDocument.RootElement.GetProperty("profilePicture").ValueKind.Should().Be(JsonValueKind.Null);
        get.StatusCode.Should().Be(HttpStatusCode.NotFound);
        blobs.Should().BeEmpty();
    }

    [Fact]
    public async Task V2_DeleteUser_ShouldDeleteProfilePictureBlob_WhenHardDeletingUser()
    {
        var anonymousClient = CreateV2Client();
        var blobs = ConfigureProfilePictureBlobs();
        const string blobName = "profile-pictures/hard-delete/picture.webp";
        blobs[blobName] = [1, 2, 3];
        var (userId, _) = await RegisterInactiveUserAsync(anonymousClient, "hard-delete-profile-picture");
        using (var scope = factory.TestServices.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByIdAsync(userId.ToString());
            user!.ProfilePictureBlobName = blobName;
            user.ProfilePictureVersion = Guid.NewGuid();
            (await userManager.UpdateAsync(user)).Succeeded.Should().BeTrue();
        }

        var client = CreateV2ClientWithTestToken(TestUser.Administrator);
        var response = await client.DeleteAsync($"users/{userId}?hardDelete=true");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        blobs.Should().BeEmpty();
    }

    [Fact]
    public async Task V2_AssignParts_ShouldBeForbidden_WhenNonAdmin()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Musikant);

        var response = await client.PutAsJsonAsync($"users/{TestUser.Testesen.Identifier}/parts", new { PartIds = Array.Empty<Guid>() });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_AssignParts_ShouldReturnUnauthorized_WhenUnauthenticated()
    {
        var client = CreateV2Client();

        var response = await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}/parts", new { PartIds = Array.Empty<Guid>() });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task V2_AssignParts_ShouldReturnBadRequest_WhenPartIdsAreNull()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);

        var response = await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}/parts", new { PartIds = (Guid[]?)null });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_AssignParts_ShouldReturnNotFound_WhenPartDoesNotExist()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);

        var response = await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}/parts", new { PartIds = new[] { Guid.NewGuid() } });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task V2_AssignParts_ShouldReturnAssignedParts_WhenRetrievingUser()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);
        var parts = new[]
        {
            new MusicPart { Id = Guid.NewGuid(), Name = "Part one", SortOrder = 2, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Part two", SortOrder = 1, Indexable = true }
        };

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            await db.MusicParts.AddRangeAsync(parts);
            await db.SaveChangesAsync();
        }

        var assignResponse = await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}/parts", new { PartIds = parts.Select(part => part.Id) });
        assignResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var user = await client.GetFromJsonAsync<ApiUserDetailModel>($"users/{TestUser.Musikant.Identifier}");
        user!.Parts.Select(part => part.Id).Should().Equal(parts.OrderBy(part => part.SortOrder).Select(part => part.Id));
    }

    [Fact]
    public async Task V2_AssignParts_ShouldReplaceExistingAssignments_WhenCalledAgain()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);
        var parts = new[]
        {
            new MusicPart { Id = Guid.NewGuid(), Name = "Original part", Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Replacement part", Indexable = true }
        };

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            await db.MusicParts.AddRangeAsync(parts);
            await db.SaveChangesAsync();
        }

        (await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}/parts", new { PartIds = new[] { parts[0].Id } })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}/parts", new { PartIds = new[] { parts[1].Id } })).StatusCode.Should().Be(HttpStatusCode.OK);

        var user = await client.GetFromJsonAsync<ApiUserDetailModel>($"users/{TestUser.Musikant.Identifier}");
        user!.Parts.Select(part => part.Id).Should().Equal(parts[1].Id);
    }

    [Fact]
    public async Task V2_AssignParts_ShouldClearExistingAssignments_WhenPartIdsAreEmpty()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);
        var part = new MusicPart { Id = Guid.NewGuid(), Name = "Part to clear", Indexable = true };

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            await db.MusicParts.AddAsync(part);
            await db.SaveChangesAsync();
        }

        (await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}/parts", new { PartIds = new[] { part.Id } })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}/parts", new { PartIds = Array.Empty<Guid>() })).StatusCode.Should().Be(HttpStatusCode.OK);

        var user = await client.GetFromJsonAsync<ApiUserDetailModel>($"users/{TestUser.Musikant.Identifier}");
        user!.Parts.Should().BeEmpty();
    }

    [Fact]
    public async Task V2_AssignParts_ShouldNotReplaceExistingAssignments_WhenPartIdsAreDuplicated()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);
        var (userId, _) = await RegisterInactiveUserAsync(CreateV2Client(), "duplicate-part-ids");
        var parts = new[]
        {
            new MusicPart { Id = Guid.NewGuid(), Name = "Existing part", Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Duplicate part", Indexable = true }
        };

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            await db.MusicParts.AddRangeAsync(parts);
            await db.SaveChangesAsync();
        }

        (await client.PutAsJsonAsync($"users/{userId}/parts", new { PartIds = new[] { parts[0].Id } })).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await client.PutAsJsonAsync($"users/{userId}/parts", new { PartIds = new[] { parts[1].Id, parts[1].Id } });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var user = await client.GetFromJsonAsync<ApiUserDetailModel>($"users/{userId}");
        user!.Parts.Select(part => part.Id).Should().Equal(parts[0].Id);
    }

    [Fact]
    public async Task V2_AssignParts_ShouldOnlyChangeSbbMusician_WhenUserIsMusicianInSeveralBands()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);
        var (userId, _) = await RegisterInactiveUserAsync(CreateV2Client(), "assign-multi-band");
        var sbbPart = new MusicPart { Id = Guid.NewGuid(), Name = "SBB original part", Indexable = true };
        var otherBandPart = new MusicPart { Id = Guid.NewGuid(), Name = "Other band part", Indexable = true };
        var newPart = new MusicPart { Id = Guid.NewGuid(), Name = "SBB new part", Indexable = true };
        var sbbMusician = new Musician { Id = Guid.NewGuid(), Name = "SBB musician", BandId = TenantSeed.SbbBandId, ApplicationUserId = userId };
        var otherBandMusician = new Musician { Id = Guid.NewGuid(), Name = "Other band musician", BandId = TenantSeed.SbbUngBandId, ApplicationUserId = userId };

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            await db.MusicParts.AddRangeAsync(sbbPart, otherBandPart, newPart);
            await db.Musicians.AddRangeAsync(sbbMusician, otherBandMusician);
            await db.Set<MusicianMusicPart>().AddRangeAsync(
                new MusicianMusicPart { Id = Guid.NewGuid(), MusicianId = sbbMusician.Id, MusicPartId = sbbPart.Id },
                new MusicianMusicPart { Id = Guid.NewGuid(), MusicianId = otherBandMusician.Id, MusicPartId = otherBandPart.Id });
            await db.SaveChangesAsync();
        }

        var response = await client.PutAsJsonAsync($"users/{userId}/parts", new { PartIds = new[] { newPart.Id } });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var musicians = await db.Musicians.AsNoTracking()
                .Where(m => m.ApplicationUserId == userId)
                .Select(m => new { m.Id, m.BandId, PartIds = m.MusicianMusicParts.Select(a => a.MusicPartId).ToList() })
                .ToListAsync();

            musicians.Should().BeEquivalentTo(new[]
            {
                new { sbbMusician.Id, BandId = TenantSeed.SbbBandId, PartIds = new List<Guid> { newPart.Id } },
                new { otherBandMusician.Id, BandId = TenantSeed.SbbUngBandId, PartIds = new List<Guid> { otherBandPart.Id } }
            });
        }
    }

    [Fact]
    public async Task V2_AssignParts_ShouldCreateSbbMusician_WhenUserIsOnlyMusicianInAnotherBand()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);
        var (userId, _) = await RegisterInactiveUserAsync(CreateV2Client(), "assign-other-band-only");
        var otherBandPart = new MusicPart { Id = Guid.NewGuid(), Name = "Other band only part", Indexable = true };
        var newPart = new MusicPart { Id = Guid.NewGuid(), Name = "New SBB part", Indexable = true };
        var otherBandMusician = new Musician { Id = Guid.NewGuid(), Name = "Other band only musician", BandId = TenantSeed.SbbUngBandId, ApplicationUserId = userId };

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            await db.MusicParts.AddRangeAsync(otherBandPart, newPart);
            await db.Musicians.AddAsync(otherBandMusician);
            await db.Set<MusicianMusicPart>().AddAsync(new MusicianMusicPart { Id = Guid.NewGuid(), MusicianId = otherBandMusician.Id, MusicPartId = otherBandPart.Id });
            await db.SaveChangesAsync();
        }

        var response = await client.PutAsJsonAsync($"users/{userId}/parts", new { PartIds = new[] { newPart.Id } });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var musicians = await db.Musicians.AsNoTracking()
                .Where(m => m.ApplicationUserId == userId)
                .Select(m => new { m.BandId, PartIds = m.MusicianMusicParts.Select(a => a.MusicPartId).ToList() })
                .ToListAsync();

            musicians.Should().BeEquivalentTo(new[]
            {
                new { BandId = TenantSeed.SbbBandId, PartIds = new List<Guid> { newPart.Id } },
                new { BandId = TenantSeed.SbbUngBandId, PartIds = new List<Guid> { otherBandPart.Id } }
            });
        }
    }

    [Fact]
    public async Task V2_UpdateUser_ShouldBeSuccessful_WhenAdminUpdatesAnother()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);

        var response = await client.PutAsJsonAsync($"users/{TestUser.Administrator.Identifier}", new
        {
            Password = "UpdatedAdmin123!"
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task V2_UpdateUser_ShouldPersistNameAndEmail_WhenProfileFieldsAreProvided()
    {
        var anonymousClient = CreateV2Client();
        var originalEmail = $"update-{Guid.NewGuid():N}@user.com";
        var updatedEmail = $"updated-{Guid.NewGuid():N}@user.com";
        var userId = Guid.NewGuid();

        var registerResponse = await anonymousClient.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = userId,
            Name = "Original User",
            Email = originalEmail,
            Password = "Original123!"
        });
        registerResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        var updateResponse = await adminClient.PutAsJsonAsync($"users/{userId}", new
        {
            Name = "Updated User",
            Email = updatedEmail
        });
        updateResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var getResponse = await adminClient.GetAsync($"users/{userId}");
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var updatedUser = await getResponse.Content.ReadFromJsonAsync<UserResponse>(JsonDefaults.Options);
        updatedUser.Should().NotBeNull();
        updatedUser!.Name.Should().Be("Updated User");
        updatedUser.Email.Should().Be(updatedEmail);

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var identityUser = await userManager.FindByIdAsync(userId.ToString());
        identityUser!.UserName.Should().Be(updatedEmail);
    }

    [Theory]
    [InlineData(200, HttpStatusCode.OK)]
    [InlineData(201, HttpStatusCode.BadRequest)]
    public async Task V2_UpdateUser_ShouldLimitNameLength(int length, HttpStatusCode expected)
    {
        var userId = Guid.NewGuid();
        var originalEmail = $"long-update-{userId:N}@user.com";
        var updatedEmail = $"long-updated-{userId:N}@user.com";
        var name = new string('a', length);

        var registerResponse = await CreateV2Client().PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = userId,
            Name = "Original User",
            Email = originalEmail,
            Password = "Original123!"
        });
        registerResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        var response = await CreateV2ClientWithTestToken(TestUser.Administrator)
            .PutAsJsonAsync($"users/{userId}", new { Name = name, Email = updatedEmail });

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.BadRequest)
            await response.ShouldBeValidationProblemForAsync("Name");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var user = await db.Users.SingleAsync(user => user.Id == userId);
        user.DisplayName.Should().Be(expected == HttpStatusCode.OK ? name : "Original User");
        user.Email.Should().Be(expected == HttpStatusCode.OK ? updatedEmail : originalEmail);
    }

    [Fact]
    public async Task V2_UpdateUser_ShouldReturnBadRequest_WhenEmailIsAlreadyInUse()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);

        var response = await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}", new
        {
            Email = TestUser.Administrator.Email
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_UpdateUser_ShouldReturnBadRequest_WhenEmailIsInvalid()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);

        var response = await client.PutAsJsonAsync($"users/{TestUser.Musikant.Identifier}", new
        {
            Email = "not-an-email"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_UpdateUser_ShouldBeForbidden_WhenNonAdmin()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);

        var response = await client.PutAsJsonAsync($"users/{TestUser.Administrator.Identifier}", new
        {
            Password = "HackerPassword1!"
        });
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_UpdateUser_ShouldReturnBadRequest_WhenWeakPassword()
    {
        var anonymousClient = CreateV2Client();
        var email = $"weakupdate-{Guid.NewGuid():N}@user.com";
        const string originalPassword = "Original123!";

        await anonymousClient.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.NewGuid(),
            Name = "Weak Update User",
            Email = email,
            Password = originalPassword
        });

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = await userManager.FindByEmailAsync(email);
        appUser!.Inactive = false;
        await userManager.UpdateAsync(appUser);

        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        var response = await adminClient.PutAsJsonAsync($"users/{appUser.Id}", new { Password = "weak" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var problem = await response.Content.ReadFromJsonAsync<PasswordProblemResponse>(JsonDefaults.Options);
        problem.Should().NotBeNull();
        problem!.Type.Should().Be(nameof(PasswordRequirementsNotMetError));

        // The bug this guards against: UpdateUser used to discard the IdentityResult and return 200,
        // silently leaving the password unchanged while telling the caller it had been updated.
        var loginResponse = await anonymousClient.PostAsync("token", BuildLoginForm(email, originalPassword));
        loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("""{"name":"","email":""}""", "Name,Email")]
    [InlineData("""{"name":"   ","email":"   "}""", "Name,Email")]
    [InlineData("""{"name":""}""", "Name")]
    [InlineData("""{"email":""}""", "Email")]
    [InlineData("""{"name":"Mixed","email":"  ","password":"Changed123!"}""", "Email")]
    [InlineData("""{"name":"  ","email":"mixed@example.com","password":"Changed123!"}""", "Name")]
    public async Task V2_UpdateUser_ShouldReturnBadRequestAndSaveNothing_WhenNameOrEmailIsBlank(string body, string invalidFields)
    {
        var user = await CreateUserWithMembershipsAsync();
        var before = await FindIdentityUserAsync(user.Identifier);

        var response = await CreateV2ClientWithTestToken(user).PutAsync(
            $"users/{user.Identifier}", new StringContent(body, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errors").EnumerateObject().Select(e => e.Name)
            .Should().BeEquivalentTo(invalidFields.Split(','));
        (await FindIdentityUserAsync(user.Identifier)).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData("{}", null, null)]
    [InlineData("""{"name":null,"email":null}""", null, null)]
    [InlineData("""{"name":"Only Name"}""", "Only Name", null)]
    [InlineData("""{"name":"Only Name","email":null}""", "Only Name", null)]
    [InlineData("""{"email":"only-{id}@example.com"}""", null, "only-{id}@example.com")]
    [InlineData("""{"name":null,"email":"only-{id}@example.com"}""", null, "only-{id}@example.com")]
    public async Task V2_UpdateUser_ShouldLeaveFieldUnchanged_WhenOmittedOrNull(string body, string? newName, string? newEmail)
    {
        var user = await CreateUserWithMembershipsAsync();
        var id = user.Identifier.ToString("N");

        var response = await CreateV2ClientWithTestToken(user).PutAsync(
            $"users/{user.Identifier}", new StringContent(body.Replace("{id}", id), Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var stored = await FindIdentityUserAsync(user.Identifier);
        stored.DisplayName.Should().Be(newName ?? user.Name);
        stored.Email.Should().Be(newEmail?.Replace("{id}", id) ?? user.Email);
    }

    private async Task<ApplicationUser> FindIdentityUserAsync(Guid userId)
    {
        using var scope = factory.TestServices.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await userManager.FindByIdAsync(userId.ToString()))!;
    }

    private record ApiUserDetailModel(IReadOnlyList<ApiPartModel> Parts);

    private Dictionary<string, byte[]> ConfigureProfilePictureBlobs()
    {
        var blobs = new Dictionary<string, byte[]>();
        factory.BlobMock.Setup(client => client.AddProfilePictureAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns<string, Stream, CancellationToken>(async (blobName, content, cancellationToken) =>
            {
                using var copy = new MemoryStream();
                await content.CopyToAsync(copy, cancellationToken);
                blobs.Add(blobName, copy.ToArray());
            });
        factory.BlobMock.Setup(client => client.GetProfilePictureAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, CancellationToken>((blobName, _) => blobs.TryGetValue(blobName, out var content)
                ? Task.FromResult<Stream>(new MemoryStream(content))
                : Task.FromException<Stream>(new FileNotFoundException("Profile picture blob was not found", blobName)));
        factory.BlobMock.Setup(client => client.DeleteProfilePictureAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, CancellationToken>((blobName, _) =>
            {
                blobs.Remove(blobName);
                return Task.CompletedTask;
            });
        return blobs;
    }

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

    private record ApiPartModel(Guid Id);

    // --- User management: activate / deactivate / roles / delete ---

    private static async Task<(Guid Id, string Email)> RegisterInactiveUserAsync(HttpClient client, string namePrefix)
    {
        var id = Guid.NewGuid();
        var email = $"{namePrefix}-{Guid.NewGuid():N}@user.com";

        await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = id,
            Name = namePrefix,
            Email = email,
            Password = "SecurePassword123!"
        });

        return (id, email);
    }

    [Fact]
    public async Task V2_Register_ShouldCreateMusikantMembershipInBand_WithoutIdentityRole()
    {
        var anonymousClient = CreateV2Client();
        var (id, _) = await RegisterInactiveUserAsync(anonymousClient, "default-role");

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await userManager.FindByIdAsync(id.ToString());

        (await userManager.GetRolesAsync(user!)).Should().BeEmpty("Memberships is the source of truth (#507)");
        (await GetMembershipsAsync(id)).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { OrganizationId = TenantSeed.StavangerBrassBandOrganizationId, BandId = (Guid?)TenantSeed.SbbBandId, Role = Roles.Musikant });
    }

    [Fact]
    public async Task V2_Register_ShouldJoinTheGivenBand()
    {
        var id = Guid.NewGuid();
        var response = await CreateV2Client().PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbUngBandId,
            Id = id,
            Name = "Ung",
            Email = $"ung-{Guid.NewGuid():N}@user.com",
            Password = "SecurePassword123!"
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await GetMembershipsAsync(id)).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { OrganizationId = TenantSeed.StavangerBrassBandOrganizationId, BandId = (Guid?)TenantSeed.SbbUngBandId, Role = Roles.Musikant });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task V2_Register_ShouldOnlyJoinBandsOpenForSelfRegistration(bool allowSelfRegistration)
    {
        var organizationId = Guid.NewGuid();
        var bandId = Guid.NewGuid();
        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Organizations.Add(new Organization
            {
                Id = organizationId,
                Name = "Register target",
                ShortName = "RT",
                Slug = $"register-{organizationId:N}",
                Bands = [new Band { Id = bandId, OrganizationId = organizationId, Name = "Target band", ShortName = "TB", AllowSelfRegistration = allowSelfRegistration }]
            });
            await db.SaveChangesAsync();
        }

        var id = Guid.NewGuid();
        var email = $"foreign-band-{Guid.NewGuid():N}@user.com";
        var response = await CreateV2Client().PostAsJsonAsync("users/register", new
        {
            BandId = bandId,
            Id = id,
            Name = "Foreign",
            Email = email,
            Password = "SecurePassword123!"
        });

        if (allowSelfRegistration)
        {
            response.StatusCode.Should().Be(HttpStatusCode.Created);
            (await GetMembershipsAsync(id)).Should().ContainSingle().Which.BandId.Should().Be(bandId);
            return;
        }

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await GetMembershipsAsync(id)).Should().BeEmpty();
        using var verifyScope = factory.Services.CreateScope();
        (await verifyScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email)).Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task V2_Register_ShouldReturnBadRequest_AndCreateNoUser_WhenBandIsMissingOrUnknown(bool unknownBand)
    {
        var email = $"no-band-{Guid.NewGuid():N}@user.com";
        object request = unknownBand
            ? new { BandId = Guid.NewGuid(), Name = "No band", Email = email, Password = "SecurePassword123!" }
            : new { Name = "No band", Email = email, Password = "SecurePassword123!" };

        var response = await CreateV2Client().PostAsJsonAsync("users/register", request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var scope = factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email)).Should().BeNull();
    }

    [Fact]
    public async Task V2_Register_ShouldNotAddMembership_WhenEmailAlreadyExists()
    {
        var (id, email) = await RegisterInactiveUserAsync(CreateV2Client(), "existing-email");

        var response = await CreateV2Client().PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbUngBandId,
            Name = "Again",
            Email = email,
            Password = "SecurePassword123!"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await GetMembershipsAsync(id)).Should().ContainSingle().Which.BandId.Should().Be(TenantSeed.SbbBandId);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task V2_Register_ShouldReturnConflict_AndKeepExistingUser_WhenIdAlreadyExists(bool deactivated, bool sameEmail)
    {
        var (id, email) = await RegisterInactiveUserAsync(CreateV2Client(), "existing-id");
        if (deactivated)
            (await CreateV2ClientWithTestToken(TestUser.Administrator).DeleteAsync($"users/{id}")).EnsureSuccessStatusCode();

        var newEmail = sameEmail ? email : $"taken-id-{Guid.NewGuid():N}@user.com";
        var response = await CreateV2Client().PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbUngBandId,
            Id = id,
            Name = "Intruder",
            Email = newEmail,
            Password = "OtherPassword123!"
        });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("UserIdAlreadyExistsError").And.NotContain(email).And.NotContain("existing-id");

        (await GetMembershipsAsync(id)).Should().ContainSingle().Which.BandId.Should().Be(TenantSeed.SbbBandId);
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await userManager.FindByIdAsync(id.ToString());
        user.Should().BeEquivalentTo(new { Email = email, UserName = email, DisplayName = "existing-id", Inactive = true });
        (await userManager.CheckPasswordAsync(user!, "SecurePassword123!")).Should().BeTrue();
        if (!sameEmail)
            (await userManager.FindByEmailAsync(newEmail)).Should().BeNull();
    }

    [Fact]
    public async Task V2_Register_ShouldReturnBadRequest_AndCreateNoUser_WhenIdIsEmpty()
    {
        var email = $"empty-id-{Guid.NewGuid():N}@user.com";

        var response = await CreateV2Client().PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.Empty,
            Name = "Empty id",
            Email = email,
            Password = "SecurePassword123!"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await GetMembershipsAsync(Guid.Empty)).Should().BeEmpty();
        using var scope = factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email)).Should().BeNull();
    }

    [Theory]
    [InlineData(256, HttpStatusCode.Created)]
    [InlineData(257, HttpStatusCode.BadRequest)]
    public async Task V2_Register_ShouldLimitEmailTo256Characters(int length, HttpStatusCode expected)
    {
        var id = Guid.NewGuid();
        var email = EmailOfLength(length);

        var response = await CreateV2Client().PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = id,
            Name = "Long email",
            Email = email,
            Password = "SecurePassword123!"
        });

        response.StatusCode.Should().Be(expected);
        using var scope = factory.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(id.ToString());
        if (expected == HttpStatusCode.Created)
        {
            user!.Email.Should().Be(email);
            return;
        }

        (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Should().ContainKey("Email");
        user.Should().BeNull();
        (await GetMembershipsAsync(id)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(256, HttpStatusCode.OK)]
    [InlineData(257, HttpStatusCode.BadRequest)]
    public async Task V2_UpdateUser_ShouldLimitEmailTo256Characters(int length, HttpStatusCode expected)
    {
        var (id, originalEmail) = await RegisterInactiveUserAsync(CreateV2Client(), "long-update");
        var email = EmailOfLength(length);

        var response = await CreateV2ClientWithTestToken(TestUser.Administrator)
            .PutAsJsonAsync($"users/{id}", new { Name = "Renamed", Email = email });

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.BadRequest)
            (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Should().ContainKey("Email");

        using var scope = factory.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(id.ToString());
        var saved = expected == HttpStatusCode.OK
            ? new { Email = email, UserName = email, DisplayName = "Renamed" }
            : new { Email = originalEmail, UserName = originalEmail, DisplayName = "long-update" };
        user.Should().BeEquivalentTo(saved);
    }

    private static string EmailOfLength(int length)
    {
        var suffix = $"-{Guid.NewGuid():N}@user.com";
        return new string('a', length - suffix.Length) + suffix;
    }

    private async Task<List<Membership>> GetMembershipsAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        return await db.Memberships.AsNoTracking().Where(m => m.UserId == userId).ToListAsync();
    }

    [Fact]
    public async Task V2_ActivateUser_ShouldAllowLogin_WhenAdmin()
    {
        var anonymousClient = CreateV2Client();
        var (id, email) = await RegisterInactiveUserAsync(anonymousClient, "activate");

        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        var activateResponse = await adminClient.PutAsJsonAsync($"users/{id}/activate", new { });
        activateResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var loginResponse = await anonymousClient.PostAsync("token", BuildLoginForm(email, "SecurePassword123!"));
        loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task V2_ActivateUser_ShouldBeForbidden_WhenNonAdmin()
    {
        var anonymousClient = CreateV2Client();
        var (id, _) = await RegisterInactiveUserAsync(anonymousClient, "activate-forbidden");

        var musikantClient = CreateV2ClientWithTestToken(TestUser.Testesen);
        var response = await musikantClient.PutAsJsonAsync($"users/{id}/activate", new { });
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_ActivateUser_ShouldBeForbidden_WhenNoteansvarlig()
    {
        var anonymousClient = CreateV2Client();
        var (id, _) = await RegisterInactiveUserAsync(anonymousClient, "activate-forbidden-noteansvarlig");

        var noteansvarligClient = CreateV2ClientWithTestToken(TestUser.Noteansvarlig);
        var response = await noteansvarligClient.PutAsJsonAsync($"users/{id}/activate", new { });
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_ActivateUser_ShouldReturnNotFound_WhenUserDoesNotExist()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);
        var response = await client.PutAsJsonAsync($"users/{Guid.NewGuid()}/activate", new { });
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task V2_DeactivateUser_ShouldPreventLogin_WhenAdmin()
    {
        var anonymousClient = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(anonymousClient, password);

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = await userManager.FindByEmailAsync(email);

        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        var deactivateResponse = await adminClient.PutAsJsonAsync($"users/{appUser!.Id}/deactivate", new { });
        deactivateResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var loginResponse = await anonymousClient.PostAsync("token", BuildLoginForm(email, password));
        loginResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_DeactivateUser_ShouldBeForbidden_WhenNonAdmin()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        var response = await client.PutAsJsonAsync($"users/{TestUser.Administrator.Identifier}/deactivate", new { });
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static object OrganizationScope(string roleName) => new { RoleName = roleName, OrganizationId = TenantSeed.StavangerBrassBandOrganizationId };

    private static object ScopeFor(string roleName) => RoleScope.BandRoles.Contains(roleName)
        ? new { RoleName = roleName, BandId = TenantSeed.SbbBandId }
        : OrganizationScope(roleName);

    private static string ScopeQuery(string roleName) => RoleScope.BandRoles.Contains(roleName)
        ? $"bandId={TenantSeed.SbbBandId}"
        : $"organizationId={TenantSeed.StavangerBrassBandOrganizationId}";

    [Theory]
    [InlineData(Roles.Musikant, true)]
    [InlineData(Roles.Prosjektleder, true)]
    [InlineData(Roles.Arkivleser, false)]
    [InlineData(Roles.Noteansvarlig, false)]
    [InlineData(Roles.Admin, false)]
    public async Task V2_AssignAndRemoveRole_ShouldWriteOnlyMemberships(string roleName, bool isBandRole)
    {
        var (id, _) = await RegisterInactiveUserAsync(CreateV2Client(), $"membership-{roleName.ToLowerInvariant()}");
        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);

        (await adminClient.PutAsJsonAsync($"users/{id}/roles", ScopeFor(roleName))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await adminClient.PutAsJsonAsync($"users/{id}/roles", ScopeFor(roleName))).StatusCode.Should().Be(HttpStatusCode.OK, "assigning twice is a no-op");

        (await GetMembershipsAsync(id)).Where(m => m.Role == roleName && m.BandId == (isBandRole ? TenantSeed.SbbBandId : null)).Should().ContainSingle()
            .Which.OrganizationId.Should().Be(TenantSeed.StavangerBrassBandOrganizationId);
        using (var scope = factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            (await userManager.GetRolesAsync((await userManager.FindByIdAsync(id.ToString()))!)).Should().BeEmpty("AspNetUserRoles is no longer written (#507)");
        }

        // Lower-case on purpose: role names match case-insensitively.
        (await adminClient.DeleteAsync($"users/{id}/roles/{roleName.ToLowerInvariant()}?{ScopeQuery(roleName)}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var remaining = await GetMembershipsAsync(id);
        remaining.Should().NotContain(m => m.Role == roleName && m.BandId == (isBandRole ? TenantSeed.SbbBandId : null));
    }

    [Fact]
    public async Task V2_RemoveRole_ShouldAlsoRevokeLegacyIdentityRole_SoTheReadFallbackCannotRestoreIt()
    {
        var (id, email) = await RegisterInactiveUserAsync(CreateV2Client(), "legacy-revoke");
        using (var scope = factory.Services.CreateScope())
        {
            // A pre-#493 user: only AspNetUserRoles, no memberships.
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Memberships.RemoveRange(db.Memberships.Where(m => m.UserId == id));
            await db.SaveChangesAsync();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            (await userManager.AddToRoleAsync((await userManager.FindByIdAsync(id.ToString()))!, Roles.Noteansvarlig)).Succeeded.Should().BeTrue();
        }
        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        await adminClient.PutAsJsonAsync($"users/{id}/activate", new { });
        var userClient = factory.CreateClientWithTestToken(new TestUser { Identifier = id, Email = email, Name = "legacy-revoke", Password = "SecurePassword123!" });
        (await userClient.GetAsync("parts")).StatusCode.Should().Be(HttpStatusCode.OK, "precondition: the fallback grants Noteansvarlig");

        (await adminClient.DeleteAsync($"users/{id}/roles/{Roles.Noteansvarlig}?{ScopeQuery(Roles.Noteansvarlig)}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await userClient.GetAsync("parts")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_AssignRole_ShouldReturnBadRequest_WhenRoleIsNotAKnownRole()
    {
        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        var response = await adminClient.PutAsJsonAsync($"users/{TestUser.Testesen.Identifier}/roles", OrganizationScope("NonExistentRole"));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_AssignRole_ShouldBeForbidden_WhenNonAdmin()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        var response = await client.PutAsJsonAsync($"users/{TestUser.Testesen.Identifier}/roles", OrganizationScope(Roles.Admin));
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_RemoveRole_ShouldBeForbidden_WhenNonAdmin()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        var response = await client.DeleteAsync($"users/{TestUser.Testesen.Identifier}/roles/Musikant?{ScopeQuery(Roles.Musikant)}");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_RemoveRole_ShouldBeForbidden_WhenNoteansvarlig()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Noteansvarlig);
        var response = await client.DeleteAsync($"users/{TestUser.Testesen.Identifier}/roles/Musikant?{ScopeQuery(Roles.Musikant)}");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_DeleteUser_ShouldSoftDelete_ByDefault()
    {
        var anonymousClient = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(anonymousClient, password);

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = await userManager.FindByEmailAsync(email);

        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        var response = await adminClient.DeleteAsync($"users/{appUser!.Id}");
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var loginResponse = await anonymousClient.PostAsync("token", BuildLoginForm(email, password));
        loginResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var stillExists = await userManager.FindByIdAsync(appUser.Id.ToString());
        stillExists.Should().NotBeNull();
    }

    [Fact]
    public async Task V2_DeleteUser_ShouldHardDelete_WhenRequested()
    {
        var anonymousClient = CreateV2Client();
        var (id, _) = await RegisterInactiveUserAsync(anonymousClient, "hard-delete");

        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        var response = await adminClient.DeleteAsync($"users/{id}?hardDelete=true");
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var deletedUser = await userManager.FindByIdAsync(id.ToString());
        deletedUser.Should().BeNull();
    }

    [Fact]
    public async Task V2_DeleteUser_ShouldDetachConnectedMusician_WhenHardDeleting()
    {
        var anonymousClient = CreateV2Client();
        var (id, _) = await RegisterInactiveUserAsync(anonymousClient, "hard-delete-musician");

        Guid musicianId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var musician = new Musician { Id = Guid.NewGuid(), BandId = TenantSeed.SbbBandId, ApplicationUserId = id };
            db.Musicians.Add(musician);
            await db.SaveChangesAsync();
            musicianId = musician.Id;
        }

        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        var response = await adminClient.DeleteAsync($"users/{id}?hardDelete=true");
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var musician = await db.Musicians.SingleAsync(m => m.Id == musicianId);
            musician.ApplicationUserId.Should().BeNull();
        }
    }

    [Fact]
    public async Task V2_DeleteUser_ShouldDetachMusiciansInAllBands_WhenHardDeleting()
    {
        var (id, _) = await RegisterInactiveUserAsync(CreateV2Client(), "hard-delete-multi-band");
        var musicianIds = new[] { Guid.NewGuid(), Guid.NewGuid() };

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Musicians.AddRange(
                new Musician { Id = musicianIds[0], BandId = TenantSeed.SbbBandId, ApplicationUserId = id },
                new Musician { Id = musicianIds[1], BandId = TenantSeed.SbbUngBandId, ApplicationUserId = id });
            await db.SaveChangesAsync();
        }

        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);
        var response = await adminClient.DeleteAsync($"users/{id}?hardDelete=true");
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var musicians = await db.Musicians.AsNoTracking().Where(m => musicianIds.Contains(m.Id)).ToListAsync();
            musicians.Should().HaveCount(2).And.OnlyContain(m => m.ApplicationUserId == null);

            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            (await userManager.FindByIdAsync(id.ToString())).Should().BeNull();
        }
    }

    [Fact]
    public async Task V2_DeleteUser_ShouldBeForbidden_WhenNonAdmin()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Testesen);
        var response = await client.DeleteAsync($"users/{TestUser.Testesen.Identifier}");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task V2_DeleteUser_ShouldReturnNotFound_WhenUserDoesNotExist()
    {
        var client = CreateV2ClientWithTestToken(TestUser.Administrator);
        var response = await client.DeleteAsync($"users/{Guid.NewGuid()}");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // --- Forgot password / Password reset ---

    [Fact]
    public async Task ForgotPassword_ShouldReturn200AndSendEmail_WhenActiveUserExists()
    {
        var client = CreateV2Client();
        factory.FakeEmail.Clear();

        var response = await client.PostAsJsonAsync("users/forgot-password", new { Email = TestUser.Testesen.Email });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        factory.FakeEmail.SentEmails.Should().HaveCount(1);
        factory.FakeEmail.SentEmails[0].ToEmail.Should().Be(TestUser.Testesen.Email);
        factory.FakeEmail.SentEmails[0].ResetToken.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task ForgotPassword_ShouldSendNorwegianEmailWithOrganizationName_WhenUserBelongsToOneOrganization()
    {
        var client = CreateV2Client();
        var email = await CreateActiveUserForPasswordResetAsync(client);
        var organizationName = $"Sølvsmed & Ærfugl Brass {Guid.NewGuid():N}";
        var organization = await CreateOrganizationAsync(organizationName);
        await AddMembershipsAsync(email, (organization.Id, null, Roles.Musikant), (organization.Id, organization.Bands[0].Id, Roles.Musikant));
        factory.FakeEmail.Clear();

        var response = await client.PostAsJsonAsync("users/forgot-password", new { Email = email });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var sent = factory.FakeEmail.SentEmails.Should().ContainSingle().Subject;
        sent.Subject.Should().Be($"Tilbakestill passordet ditt for {organizationName}");
        sent.TextBody.Should().Contain($"Vi har mottatt en forespørsel om å tilbakestille passordet ditt i notearkivet til {organizationName}.");
        sent.TextBody.Should().Contain("Lenken er gyldig i 1 time.");
        sent.HtmlBody.Should().Contain(System.Net.WebUtility.HtmlEncode(organizationName));
        sent.HtmlBody.Should().NotContain(organizationName, "the organization name must be HTML-encoded");
    }

    [Fact]
    public async Task ForgotPassword_ShouldSendNeutralNorwegianEmail_WhenUserHasNoOrganization()
    {
        var client = CreateV2Client();
        var email = await CreateActiveUserForPasswordResetAsync(client);
        factory.FakeEmail.Clear();

        var response = await client.PostAsJsonAsync("users/forgot-password", new { Email = email });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var sent = factory.FakeEmail.SentEmails.Should().ContainSingle().Subject;
        sent.OrganizationName.Should().BeNull();
        sent.Subject.Should().Be("Tilbakestill passordet ditt");
        sent.TextBody.Should().Contain("Vi har mottatt en forespørsel om å tilbakestille passordet ditt i notearkivet.");
    }

    [Fact]
    public async Task ForgotPassword_ShouldSendNeutralNorwegianEmail_WhenUserBelongsToSeveralOrganizations()
    {
        var client = CreateV2Client();
        var email = await CreateActiveUserForPasswordResetAsync(client);
        var first = await CreateOrganizationAsync($"Første Korps {Guid.NewGuid():N}");
        var second = await CreateOrganizationAsync($"Andre Korps {Guid.NewGuid():N}");
        await AddMembershipsAsync(email, (first.Id, null, Roles.Musikant), (second.Id, null, Roles.Musikant));
        factory.FakeEmail.Clear();

        var response = await client.PostAsJsonAsync("users/forgot-password", new { Email = email });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var sent = factory.FakeEmail.SentEmails.Should().ContainSingle().Subject;
        sent.OrganizationName.Should().BeNull();
        sent.Subject.Should().Be("Tilbakestill passordet ditt");
        sent.TextBody.Should().Contain("Vi har mottatt en forespørsel om å tilbakestille passordet ditt i notearkivet.");
        sent.TextBody.Should().NotContain(first.Name).And.NotContain(second.Name);
        sent.HtmlBody.Should().NotContain(first.Name).And.NotContain(second.Name);
    }

    private async Task<string> CreateActiveUserForPasswordResetAsync(HttpClient client)
    {
        var email = $"pw-org-{Guid.NewGuid():N}@user.com";
        await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.NewGuid(),
            Name = "Org Reset User",
            Email = email,
            Password = "Original123!"
        });

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = await userManager.FindByEmailAsync(email);
        appUser!.Inactive = false;
        await userManager.UpdateAsync(appUser);

        // Registration adds a default SBB membership; drop it so each test sets up exactly the organizations it asserts on.
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Memberships.RemoveRange(db.Memberships.Where(m => m.UserId == appUser.Id));
        await db.SaveChangesAsync();
        return email;
    }

    private async Task<Organization> CreateOrganizationAsync(string name)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var organization = new Organization
        {
            Id = Guid.NewGuid(),
            Name = name,
            ShortName = suffix[..8],
            Slug = $"org-{suffix}",
            Bands = [new Band { Id = Guid.NewGuid(), Name = $"{name} band", ShortName = suffix[..8] }]
        };

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();
        return organization;
    }

    private async Task AddMembershipsAsync(string email, params (Guid OrganizationId, Guid? BandId, string Role)[] memberships)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await userManager.FindByEmailAsync(email);
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Memberships.AddRange(memberships.Select(m => new Membership
        {
            Id = Guid.NewGuid(),
            UserId = user!.Id,
            OrganizationId = m.OrganizationId,
            BandId = m.BandId,
            Role = m.Role
        }));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ForgotPassword_ShouldReturn200AndSendNoEmail_WhenEmailDoesNotExist()
    {
        var client = CreateV2Client();
        factory.FakeEmail.Clear();

        var response = await client.PostAsJsonAsync("users/forgot-password", new { Email = "unknown@nobody.com" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        factory.FakeEmail.SentEmails.Should().BeEmpty();
    }

    [Fact]
    public async Task ForgotPassword_ShouldReturn200AndSendNoEmail_WhenUserIsInactive()
    {
        var client = CreateV2Client();
        factory.FakeEmail.Clear();

        // Register an inactive user
        var email = $"inactive-fp-{Guid.NewGuid():N}@user.com";
        await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.NewGuid(),
            Name = "Inactive FP User",
            Email = email,
            Password = "SecurePassword123!"
        });

        var response = await client.PostAsJsonAsync("users/forgot-password", new { Email = email });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        factory.FakeEmail.SentEmails.Should().BeEmpty();
    }

    [Fact]
    public async Task ForgotPassword_ShouldReturn400_WhenEmailIsInvalid()
    {
        var client = CreateV2Client();

        var response = await client.PostAsJsonAsync("users/forgot-password", new { Email = "not-an-email" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ForgotPassword_ShouldReturn429_WhenRateLimitExceeded()
    {
        // Use a brand-new factory (own in-memory database and rate limiter state) with a low
        // limit, so this test doesn't affect the shared factory/database used by other tests.
        using var limitedFactory = new SheetMusicWebAppFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:ForgotPassword:PermitLimit", "2");
            builder.UseSetting("RateLimiting:ForgotPassword:WindowSeconds", "60");
        });

        var client = limitedFactory.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        await client.PostAsJsonAsync("users/forgot-password", new { Email = "rate-limit-test@user.com" });
        await client.PostAsJsonAsync("users/forgot-password", new { Email = "rate-limit-test@user.com" });
        var response = await client.PostAsJsonAsync("users/forgot-password", new { Email = "rate-limit-test@user.com" });

        response.StatusCode.Should().Be((HttpStatusCode)429);
    }

    [Fact]
    public async Task ResetPassword_ShouldReturn200AndUpdatePassword_WhenTokenIsValid()
    {
        var client = CreateV2Client();
        factory.FakeEmail.Clear();

        // Register a dedicated user for this test to avoid mutating shared test users
        var email = $"resetpw-{Guid.NewGuid():N}@user.com";
        const string newPassword = "NewPassword999!";

        await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.NewGuid(),
            Name = "Reset PW User",
            Email = email,
            Password = "Original123!"
        });

        // Activate the user directly through Identity (newly registered users are inactive)
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = await userManager.FindByEmailAsync(email);
        appUser!.Inactive = false;
        await userManager.UpdateAsync(appUser);

        // Request a reset token
        await client.PostAsJsonAsync("users/forgot-password", new { Email = email });
        factory.FakeEmail.SentEmails.Should().HaveCount(1);
        var token = factory.FakeEmail.SentEmails[0].ResetToken;

        // Reset the password
        var resetResponse = await client.PostAsJsonAsync("users/reset-password", new
        {
            Email = email,
            Token = token,
            NewPassword = newPassword
        });

        resetResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // Verify the new password works
        var loginResponse = await client.PostAsync("token", new FormUrlEncodedContent(new List<KeyValuePair<string?, string?>>
        {
            new("grant_type", "basic"),
            new("username", email),
            new("password", newPassword)
        }));
        loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ResetPassword_ShouldReturn400_WhenTokenIsInvalid()
    {
        var client = CreateV2Client();

        var response = await client.PostAsJsonAsync("users/reset-password", new
        {
            Email = TestUser.Testesen.Email,
            Token = "invalid-token-value",
            NewPassword = "NewPassword999!"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_ResetPassword_ShouldReturnPasswordError_WhenWeakPassword()
    {
        var client = CreateV2Client();
        factory.FakeEmail.Clear();

        // Register a dedicated user for this test to avoid mutating shared test users
        var email = $"resetweak-{Guid.NewGuid():N}@user.com";

        await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.NewGuid(),
            Name = "Reset Weak User",
            Email = email,
            Password = "Original123!"
        });

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = await userManager.FindByEmailAsync(email);
        appUser!.Inactive = false;
        await userManager.UpdateAsync(appUser);

        // Request a valid reset token
        await client.PostAsJsonAsync("users/forgot-password", new { Email = email });
        factory.FakeEmail.SentEmails.Should().HaveCount(1);
        var token = factory.FakeEmail.SentEmails[0].ResetToken;

        // A valid token plus a weak password must be reported as a password error, not an expired/invalid link
        var response = await client.PostAsJsonAsync("users/reset-password", new
        {
            Email = email,
            Token = token,
            NewPassword = "weak"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var problem = await response.Content.ReadFromJsonAsync<PasswordProblemResponse>(JsonDefaults.Options);
        problem.Should().NotBeNull();
        problem!.Type.Should().Be(nameof(PasswordRequirementsNotMetError));
        problem.FailedRequirements.Should().Contain("PasswordTooShort");
    }

    [Fact]
    public async Task V2_ResetPassword_ShouldReturnGenericError_WhenUnknownEmail()
    {
        var client = CreateV2Client();

        // Guards the anti-enumeration behaviour: an unknown email must still get the generic
        // invalid-token error, never a password-specific one.
        var response = await client.PostAsJsonAsync("users/reset-password", new
        {
            Email = $"unknown-reset-{Guid.NewGuid():N}@nobody.com",
            Token = "irrelevant-token",
            NewPassword = "StrongPassword123!"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var problem = await response.Content.ReadFromJsonAsync<PasswordProblemResponse>(JsonDefaults.Options);
        problem.Should().NotBeNull();
        problem!.Type.Should().Be(nameof(InvalidPasswordResetTokenError));
        problem.FailedRequirements.Should().BeNull();
    }

    // --- Account lockout ---

    private async Task<string> RegisterAndActivateUserAsync(HttpClient client, string password)
    {
        var email = $"lockout-{Guid.NewGuid():N}@user.com";

        await client.PostAsJsonAsync("users/register", new
        {
            BandId = TenantSeed.SbbBandId,
            Id = Guid.NewGuid(),
            Name = "Lockout Test User",
            Email = email,
            Password = password
        });

        // Activate the user directly through Identity (newly registered users are inactive)
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = await userManager.FindByEmailAsync(email);
        appUser!.Inactive = false;
        await userManager.UpdateAsync(appUser);

        return email;
    }

    private static FormUrlEncodedContent BuildLoginForm(string email, string password) => new(new List<KeyValuePair<string?, string?>>
    {
        new("grant_type", "basic"),
        new("username", email),
        new("password", password)
    });

    [Fact]
    public async Task V2_GetToken_ShouldLockAccount_AfterMaxFailedAttempts()
    {
        var client = CreateV2Client();
        const string correctPassword = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, correctPassword);

        // IdentityOptions.Lockout.MaxFailedAccessAttempts is configured to 5 in Program.cs
        for (var i = 0; i < 5; i++)
        {
            var failedResponse = await client.PostAsync("token", BuildLoginForm(email, "wrong-password"));
            failedResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // Even with the correct password, the account should now be locked out.
        // The response intentionally uses the same generic message as invalid credentials
        // to avoid leaking lockout state to an unauthenticated caller.
        var response = await client.PostAsync("token", BuildLoginForm(email, correctPassword));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_GetToken_ShouldNotLockAccount_BeforeMaxFailedAttemptsReached()
    {
        var client = CreateV2Client();
        const string correctPassword = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, correctPassword);

        for (var i = 0; i < 4; i++)
        {
            await client.PostAsync("token", BuildLoginForm(email, "wrong-password"));
        }

        var response = await client.PostAsync("token", BuildLoginForm(email, correctPassword));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // --- Refresh tokens ---

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PasswordChange_ShouldRevokeAllRefreshTokens_AndAllowLoginWithTheNewPassword(bool forgotPasswordFlow)
    {
        var client = CreateV2Client();
        const string newPassword = "NewPassword999!";
        var email = await RegisterAndActivateUserAsync(client, "SecurePassword123!");
        var firstSession = await LoginAsync(client, email, "SecurePassword123!");
        var secondSession = await LoginAsync(client, email, "SecurePassword123!");

        HttpResponseMessage response;
        if (forgotPasswordFlow)
        {
            factory.FakeEmail.Clear();
            await client.PostAsJsonAsync("users/forgot-password", new { Email = email });
            var token = factory.FakeEmail.SentEmails.Single().ResetToken;
            response = await client.PostAsJsonAsync("users/reset-password", new { Email = email, Token = token, NewPassword = newPassword });
        }
        else
        {
            response = await CreateV2ClientWithTestToken(TestUser.Administrator)
                .PutAsJsonAsync($"users/{await GetUserIdAsync(email)}", new { Password = newPassword });
        }

        response.EnsureSuccessStatusCode();
        foreach (var session in new[] { firstSession, secondSession })
            (await client.PostAsync("token", BuildRefreshForm(session.refresh_token))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var newSession = await LoginAsync(client, email, newPassword);
        (await client.PostAsync("token", BuildRefreshForm(newSession.refresh_token))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ProfileUpdate_ShouldKeepRefreshTokens_WhenThePasswordIsNotChanged()
    {
        var client = CreateV2Client();
        var email = await RegisterAndActivateUserAsync(client, "SecurePassword123!");
        var session = await LoginAsync(client, email, "SecurePassword123!");

        var response = await CreateV2ClientWithTestToken(TestUser.Administrator)
            .PutAsJsonAsync($"users/{await GetUserIdAsync(email)}", new { Name = "Renamed" });

        response.EnsureSuccessStatusCode();
        (await client.PostAsync("token", BuildRefreshForm(session.refresh_token))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("deactivate")]
    [InlineData("soft-delete")]
    [InlineData("deactivated-without-revocation")]
    public async Task Reactivation_ShouldNotReviveRefreshTokens_AndAllowLogin(string deactivation)
    {
        var client = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, password);
        var session = await LoginAsync(client, email, password);
        var userId = await GetUserIdAsync(email);
        var adminClient = CreateV2ClientWithTestToken(TestUser.Administrator);

        if (deactivation == "deactivate")
            (await adminClient.PutAsync($"users/{userId}/deactivate", null)).EnsureSuccessStatusCode();
        else if (deactivation == "soft-delete")
            (await adminClient.DeleteAsync($"users/{userId}")).EnsureSuccessStatusCode();
        else
            await SetInactiveDirectlyAsync(userId); // As left behind before #672.

        (await adminClient.PutAsync($"users/{userId}/activate", null)).EnsureSuccessStatusCode();

        (await client.PostAsync("token", BuildRefreshForm(session.refresh_token))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var newSession = await LoginAsync(client, email, password);
        (await client.PostAsync("token", BuildRefreshForm(newSession.refresh_token))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Activation_ShouldKeepRefreshTokens_WhenTheUserIsAlreadyActive()
    {
        var client = CreateV2Client();
        var email = await RegisterAndActivateUserAsync(client, "SecurePassword123!");
        var session = await LoginAsync(client, email, "SecurePassword123!");

        var response = await CreateV2ClientWithTestToken(TestUser.Administrator)
            .PutAsync($"users/{await GetUserIdAsync(email)}/activate", null);

        response.EnsureSuccessStatusCode();
        (await client.PostAsync("token", BuildRefreshForm(session.refresh_token))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task SetInactiveDirectlyAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.Users.FindAsync(userId))!.Inactive = true;
        await db.SaveChangesAsync();
    }

    private static async Task<ApiAccessTokens> LoginAsync(HttpClient client, string email, string password)
    {
        var response = await client.PostAsync("token", BuildLoginForm(email, password));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<ApiAccessTokens>(JsonDefaults.Options))!;
    }

    private async Task<Guid> GetUserIdAsync(string email)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await userManager.FindByEmailAsync(email))!.Id;
    }

    private static FormUrlEncodedContent BuildRefreshForm(string refreshToken) => new(new List<KeyValuePair<string?, string?>>
    {
        new("grant_type", "refresh_token"),
        new("refresh_token", refreshToken)
    });

    [Fact]
    public async Task V2_GetToken_ShouldReturnRefreshToken_OnSuccessfulLogin()
    {
        var client = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, password);

        var response = await client.PostAsync("token", BuildLoginForm(email, password));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var tokens = await response.Content.ReadFromJsonAsync<ApiAccessTokens>(JsonDefaults.Options);
        tokens.Should().NotBeNull();
        tokens!.access_token.Should().NotBeNullOrWhiteSpace();
        tokens.refresh_token.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task V2_GetToken_ShouldSetLastLoginAt_OnSuccessfulPasswordLogin()
    {
        var client = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, password);

        await client.PostAsync("token", BuildLoginForm(email, password));

        Guid userId;
        using (var scope = factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email);
            user!.LastLoginAt.Should().NotBeNull();
            user.LastLoginAt!.Value.Offset.Should().Be(TimeSpan.Zero);
            userId = user.Id;
        }

        var userResponse = await CreateV2ClientWithTestToken(TestUser.Administrator).GetAsync($"users/{userId}");
        using var userDocument = JsonDocument.Parse(await userResponse.Content.ReadAsStringAsync());
        userDocument.RootElement.GetProperty("lastLoginAt").GetString().Should().EndWith("Z");
    }

    [Fact]
    public async Task V2_RefreshToken_ShouldIssueNewTokenPair_WhenRefreshTokenIsValid()
    {
        var client = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, password);

        var loginResponse = await client.PostAsync("token", BuildLoginForm(email, password));
        var loginTokens = await loginResponse.Content.ReadFromJsonAsync<ApiAccessTokens>(JsonDefaults.Options);

        var refreshResponse = await client.PostAsync("token", BuildRefreshForm(loginTokens!.refresh_token));
        refreshResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var refreshedTokens = await refreshResponse.Content.ReadFromJsonAsync<ApiAccessTokens>(JsonDefaults.Options);
        refreshedTokens.Should().NotBeNull();
        refreshedTokens!.access_token.Should().NotBeNullOrWhiteSpace();
        refreshedTokens.refresh_token.Should().NotBeNullOrWhiteSpace();
        refreshedTokens.refresh_token.Should().NotBe(loginTokens.refresh_token);
    }

    [Fact]
    public async Task V2_RefreshToken_ShouldAdvanceLastLoginAt_WhenRefreshTokenIsValid()
    {
        var client = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, password);

        var loginResponse = await client.PostAsync("token", BuildLoginForm(email, password));
        var loginTokens = await loginResponse.Content.ReadFromJsonAsync<ApiAccessTokens>(JsonDefaults.Options);

        DateTimeOffset loginLastLoginAt;
        using (var scope = factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email);
            loginLastLoginAt = user!.LastLoginAt!.Value;
            user.LastLoginAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            (await userManager.UpdateAsync(user)).Succeeded.Should().BeTrue();
        }

        var refreshResponse = await client.PostAsync("token", BuildRefreshForm(loginTokens!.refresh_token));

        refreshResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var verificationScope = factory.Services.CreateScope();
        var verificationUserManager = verificationScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var refreshedUser = await verificationUserManager.FindByEmailAsync(email);
        refreshedUser!.LastLoginAt.Should().BeAfter(loginLastLoginAt);
        refreshedUser.LastLoginAt!.Value.Offset.Should().Be(TimeSpan.Zero);

        var userResponse = await CreateV2ClientWithTestToken(TestUser.Administrator).GetAsync($"users/{refreshedUser.Id}");
        using var userDocument = JsonDocument.Parse(await userResponse.Content.ReadAsStringAsync());
        userDocument.RootElement.GetProperty("lastLoginAt").GetString().Should().EndWith("Z");
    }

    [Fact]
    public async Task V2_RefreshToken_ShouldRevokeOldToken_PreventingReuse()
    {
        var client = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, password);

        var loginResponse = await client.PostAsync("token", BuildLoginForm(email, password));
        var loginTokens = await loginResponse.Content.ReadFromJsonAsync<ApiAccessTokens>(JsonDefaults.Options);

        // First use rotates the refresh token - the old one is revoked in the same operation.
        var firstRefresh = await client.PostAsync("token", BuildRefreshForm(loginTokens!.refresh_token));
        firstRefresh.StatusCode.Should().Be(HttpStatusCode.OK);

        // Reusing the original (now-revoked) refresh token must fail.
        var secondRefresh = await client.PostAsync("token", BuildRefreshForm(loginTokens.refresh_token));
        secondRefresh.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_RefreshToken_ShouldReturnBadRequest_WhenTokenIsUnknown()
    {
        var client = CreateV2Client();

        var response = await client.PostAsync("token", BuildRefreshForm("not-a-real-refresh-token"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_GetToken_ShouldNotChangeLastLoginAt_WhenPasswordIsInvalid()
    {
        var client = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, password);
        var expectedLastLoginAt = DateTimeOffset.UtcNow.AddDays(-1);

        using (var scope = factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email);
            user!.LastLoginAt = expectedLastLoginAt;
            (await userManager.UpdateAsync(user)).Succeeded.Should().BeTrue();
        }

        var response = await client.PostAsync("token", BuildLoginForm(email, "wrong-password"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var verificationScope = factory.Services.CreateScope();
        var verificationUserManager = verificationScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var userAfterFailure = await verificationUserManager.FindByEmailAsync(email);
        userAfterFailure!.LastLoginAt.Should().Be(expectedLastLoginAt);
    }

    [Fact]
    public async Task V2_RefreshToken_ShouldReturnBadRequest_WhenRefreshTokenIsMissing()
    {
        var client = CreateV2Client();

        var response = await client.PostAsync("token", new FormUrlEncodedContent(new List<KeyValuePair<string?, string?>>
        {
            new("grant_type", "refresh_token")
        }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_RefreshToken_ShouldReturnBadRequest_WhenTokenIsExpired()
    {
        var client = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, password);

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await userManager.FindByEmailAsync(email);
        var expectedLastLoginAt = DateTimeOffset.UtcNow.AddDays(-1);
        user!.LastLoginAt = expectedLastLoginAt;
        (await userManager.UpdateAsync(user)).Succeeded.Should().BeTrue();

        // Insert an already-expired refresh token directly, matching how AccessTokenFactory hashes
        // the raw value before persisting it, so the endpoint can look it up by its stored digest.
        const string rawToken = "expired-raw-refresh-token-value";
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user!.Id,
            Token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken))),
            CreatedAt = DateTime.UtcNow.AddDays(-8),
            ExpiresAt = DateTime.UtcNow.AddDays(-1)
        });
        await db.SaveChangesAsync();

        var response = await client.PostAsync("token", BuildRefreshForm(rawToken));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var userAfterFailure = await userManager.FindByEmailAsync(email);
        userAfterFailure!.LastLoginAt.Should().Be(expectedLastLoginAt);
    }

    [Fact]
    public async Task V2_RefreshToken_ShouldReturnBadRequest_WhenUserIsDeactivated()
    {
        var client = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, password);

        var loginResponse = await client.PostAsync("token", BuildLoginForm(email, password));
        var loginTokens = await loginResponse.Content.ReadFromJsonAsync<ApiAccessTokens>(JsonDefaults.Options);

        using (var scope = factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email);
            user!.Inactive = true;
            await userManager.UpdateAsync(user);
        }

        var response = await client.PostAsync("token", BuildRefreshForm(loginTokens!.refresh_token));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_GetToken_ShouldReturnBadRequest_WhenGrantTypeIsUnsupported()
    {
        var client = CreateV2Client();

        var response = await client.PostAsync("token", new FormUrlEncodedContent(new List<KeyValuePair<string?, string?>>
        {
            new("grant_type", "client_credentials"),
            new("username", TestUser.Testesen.Email),
            new("password", TestUser.Testesen.Password)
        }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_GetToken_ShouldReturnBadRequest_WhenUsernameIsMissing()
    {
        var client = CreateV2Client();

        var response = await client.PostAsync("token", new FormUrlEncodedContent(new List<KeyValuePair<string?, string?>>
        {
            new("grant_type", "basic"),
            new("password", TestUser.Testesen.Password)
        }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task V2_RefreshToken_ShouldOnlyAllowOneWinner_WhenRedeemedConcurrently()
    {
        var client = CreateV2Client();
        const string password = "SecurePassword123!";
        var email = await RegisterAndActivateUserAsync(client, password);

        var loginResponse = await client.PostAsync("token", BuildLoginForm(email, password));
        var loginTokens = await loginResponse.Content.ReadFromJsonAsync<ApiAccessTokens>(JsonDefaults.Options);

        // Fire two redemptions of the same refresh token concurrently. The conditional (atomic) revoke
        // in RefreshAccessToken.Handler must let exactly one of them succeed.
        var responses = await Task.WhenAll(
            client.PostAsync("token", BuildRefreshForm(loginTokens!.refresh_token)),
            client.PostAsync("token", BuildRefreshForm(loginTokens.refresh_token)));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.BadRequest).Should().Be(1);
    }

    private sealed class UserResponse
    {
        public string Name { get; set; } = null!;
        public string Email { get; set; } = null!;
    }
}
