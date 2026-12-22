using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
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
using System.Text;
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
        var invitee = $"refused-{Guid.NewGuid():N}@user.com";
        (await OrganizationsClient(user).PostAsJsonAsync(url, new { Email = invitee, Name = "Refused" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await AnonymousClient().PostAsJsonAsync(url, new { UserId = user.Identifier })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        AdminIds(organization.Id).Should().BeEmpty();
        Query(db => db.Users.Any(u => u.Email == invitee)).Should().BeFalse();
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
        (await platformAdmin.PostAsJsonAsync(url, new { Email = $"late-{Guid.NewGuid():N}@user.com", Name = "Too late" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        AdminIds(organization.Id).Should().Equal(first.Identifier);
        InvitationsTo(first.Email).Should().BeEmpty("an existing account is appointed without an invitation");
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
        await ShouldReturnAsync(HttpStatusCode.BadRequest, url, new { Email = "new@user.com", Name = new string('n', ApplicationUser.NameMaxLength + 1) });
        await ShouldReturnAsync(HttpStatusCode.BadRequest, url, new { Email = $"{new string('e', 250)}@user.com", Name = "New admin" });

        AdminIds(organization.Id).Should().BeEmpty();
    }

    [Fact]
    public async Task InvitedAdmin_ShouldSetAPassword_LogIn_AndCreateABand()
    {
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var email = $"invited-{Guid.NewGuid():N}@user.com";
        var url = $"organizations/{organization.Id}/admins";

        (await platformAdmin.PostAsJsonAsync(url, new { Email = email, Name = "Invited admin" })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var invitation = InvitationsTo(email).Should().ContainSingle().Subject;
        invitation.DisplayName.Should().Be("Invited admin");
        invitation.Subject.Should().Be($"Du er invitert som administrator for {organization.Name}");
        (await LogInAsync(email, "IntgTest123!")).StatusCode.Should().NotBe(HttpStatusCode.OK, "no password is set yet");

        (await SetPasswordAsync(email, invitation.ResetToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LogInAsync(email, "IntgTest123!")).StatusCode.Should().Be(HttpStatusCode.OK);

        // The test host accepts its own test tokens only, not the access token from the login above.
        var admin = OrganizationsClient(new TestUser
        {
            Identifier = AdminIds(organization.Id).Single(),
            Name = "Invited admin",
            Email = email,
            Password = "IntgTest123!"
        });
        await CreatedIdAsync(await admin.PostAsJsonAsync($"organizations/{organization.Id}/bands", new { Name = "Invited band", ShortName = "IB" }));
        (await platformAdmin.PostAsJsonAsync(url, new { Email = email, Name = "Invited admin" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "the Admin has taken up the role");
    }

    [Fact]
    public async Task AppointFirstAdmin_ShouldResendTheInvitation_ForTheSameAddress()
    {
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var email = $"resent-{Guid.NewGuid():N}@user.com";
        var url = $"organizations/{organization.Id}/admins";

        (await platformAdmin.PostAsJsonAsync(url, new { Email = email, Name = "Invited admin" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await platformAdmin.PostAsJsonAsync(url, new { Email = email })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var invitations = InvitationsTo(email);
        invitations.Should().HaveCount(2);
        AdminIds(organization.Id).Should().ContainSingle();
        (await SetPasswordAsync(email, invitations[^1].ResetToken)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AppointFirstAdmin_ShouldReplaceAnAdminWhoNeverSetAPassword(bool existingAccount)
    {
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var wrongEmail = $"wrong-{Guid.NewGuid():N}@user.com";
        var url = $"organizations/{organization.Id}/admins";
        (await platformAdmin.PostAsJsonAsync(url, new { Email = wrongEmail, Name = "Wrong address" })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var rightEmail = existingAccount ? (await CreateUserAsync(null, null)).Email : $"right-{Guid.NewGuid():N}@user.com";
        (await platformAdmin.PostAsJsonAsync(url, new { Email = rightEmail, Name = "Right address" })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var rightId = Query(db => db.Users.Single(u => u.Email == rightEmail).Id);
        AdminIds(organization.Id).Should().Equal(rightId);
        InvitationsTo(rightEmail).Should().HaveCount(existingAccount ? 0 : 1, "an account with a password needs no invitation");
        (await SetPasswordAsync(wrongEmail, InvitationsTo(wrongEmail).Single().ResetToken))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the invitation to the wrong address is withdrawn");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvitedAddress_ShouldSetAPasswordThroughForgotPassword(bool replaced)
    {
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var email = $"forgot-{Guid.NewGuid():N}@user.com";
        var url = $"organizations/{organization.Id}/admins";
        (await platformAdmin.PostAsJsonAsync(url, new { Email = email, Name = "Invited admin" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var userId = AdminIds(organization.Id).Single();
        if (replaced)
        {
            var replacement = await CreateUserAsync(null, null);
            (await platformAdmin.PostAsJsonAsync(url, new { UserId = replacement.Identifier })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        (await AnonymousClient().PostAsJsonAsync("users/forgot-password", new { Email = email })).StatusCode.Should().Be(HttpStatusCode.OK);
        var emails = InvitationsTo(email);
        emails.Should().HaveCount(2, "the invitation and the password reset");

        (await SetPasswordAsync(email, emails[^1].ResetToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LogInAsync(email, "IntgTest123!")).StatusCode.Should().Be(HttpStatusCode.OK);

        var client = OrganizationsClient(new TestUser { Identifier = userId, Name = "Invited admin", Email = email, Password = "IntgTest123!" });
        var createBand = await client.PostAsJsonAsync($"organizations/{organization.Id}/bands", new { Name = "Band", ShortName = "B" });

        createBand.IsSuccessStatusCode.Should().Be(!replaced);
        AdminIds(organization.Id).Contains(userId).Should().Be(!replaced);
    }

    [Fact]
    public async Task ActivateAdmin_ShouldReplaceAPendingInvitee()
    {
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var admin = await CreateUserAsync(organization, Roles.Admin);
        SetUserInactive(admin.Identifier);
        var email = $"pending-{Guid.NewGuid():N}@user.com";
        (await platformAdmin.PostAsJsonAsync($"organizations/{organization.Id}/admins", new { Email = email, Name = "Pending admin" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var inviteeId = Query(db => db.Users.Single(u => u.Email == email).Id);
        Task<HttpResponseMessage> ActivateAsync(Guid userId) =>
            platformAdmin.PutAsync($"organizations/{organization.Id}/admins/{userId}/activate", null);

        (await ActivateAsync(inviteeId)).StatusCode.Should().Be(HttpStatusCode.Conflict, "a pending invitee is not inactive");
        (await ActivateAsync(admin.Identifier)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        IsInactive(admin.Identifier).Should().BeFalse();
        AdminIds(organization.Id).Should().Equal(admin.Identifier);
        (await SetPasswordAsync(email, InvitationsTo(email).Single().ResetToken))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the invitation is withdrawn");
    }

    private SentEmail[] InvitationsTo(string email) => factory.FakeEmail.SentEmails.Where(e => e.ToEmail == email).ToArray();

    private Task<HttpResponseMessage> SetPasswordAsync(string email, string token) =>
        AnonymousClient().PostAsJsonAsync("users/reset-password", new { Email = email, Token = token, NewPassword = "IntgTest123!" });

    private Task<HttpResponseMessage> LogInAsync(string email, string password) =>
        AnonymousClient().PostAsync("token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = email,
            ["password"] = password
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LastAdmin_ShouldNotBeRemovedOrHardDeleted_ButMayBeDeactivated(bool softDelete)
    {
        var admin = await CreateUserAsync(organization, Roles.Admin);
        var client = OrganizationsClient(admin);
        var user = $"users/{admin.Identifier}";

        (await client.DeleteAsync($"{user}/roles/{Roles.Admin}?organizationId={organization.Id}")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await client.DeleteAsync($"{user}?hardDelete=true")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var deactivation = softDelete ? await client.DeleteAsync(user) : await client.PutAsJsonAsync($"{user}/deactivate", new { });

        deactivation.IsSuccessStatusCode.Should().BeTrue();
        AdminIds(organization.Id).Should().Equal(admin.Identifier);
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var newAdmin = await CreateUserAsync(null, null);
        (await platformAdmin.PostAsJsonAsync($"organizations/{organization.Id}/admins", new { newAdmin.Email }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent, "there is no active Admin");
    }

    [Theory]
    [InlineData("/roles/Admin?organizationId=")]
    [InlineData("?hardDelete=true&ignored=")]
    public async Task LastAdmin_ShouldBeRemovable_WhenTheOrganizationHoldsNothing(string removal)
    {
        var empty = NewOrganization();
        empty.Bands.Clear();
        Query(db =>
        {
            db.Organizations.Add(empty);
            return db.SaveChanges();
        });
        var admin = await CreateUserAsync(empty, Roles.Admin);

        var response = await OrganizationsClient(admin).DeleteAsync($"users/{admin.Identifier}{removal}{empty.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task LegacyAdmin_ShouldStayAdmin_WhenGivenTheirFirstMembership()
    {
        // Only an AspNetUserRoles row makes this user Admin of SBB; a first membership must not revoke that (#602).
        var legacyAdmin = await CreateUserAsync(null, Roles.Admin);
        var platformAdmin = await CreatePlatformAdminClientAsync();

        var response = await platformAdmin.PostAsJsonAsync($"organizations/{organization.Id}/admins", new { legacyAdmin.Email });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        AdminIds(TenantSeed.StavangerBrassBandOrganizationId).Should().Contain(legacyAdmin.Identifier);
        AdminIds(organization.Id).Should().Equal(legacyAdmin.Identifier);
    }

    [Fact]
    public async Task AppointFirstAdmin_ShouldSucceed_WhenTheOnlyAdminIsInactive()
    {
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var inactiveAdmin = await CreateUserAsync(organization, Roles.Admin);
        var replacement = await CreateUserAsync(null, null);
        SetUserInactive(inactiveAdmin.Identifier);

        var response = await platformAdmin.PostAsJsonAsync($"organizations/{organization.Id}/admins", new { UserId = replacement.Identifier });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        AdminIds(organization.Id).Should().BeEquivalentTo([inactiveAdmin.Identifier, replacement.Identifier]);
        (await platformAdmin.PutAsync($"organizations/{organization.Id}/admins/{inactiveAdmin.Identifier}/activate", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        IsInactive(inactiveAdmin.Identifier).Should().BeTrue();
    }

    [Fact]
    public async Task ActivateAdmin_ShouldReactivateOnlyAnAdminOfAnOrganizationWithoutAnActiveAdmin()
    {
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var admin = await CreateUserAsync(organization, Roles.Admin);
        var member = await CreateUserAsync(organization, Roles.Noteansvarlig);
        var otherAdmin = await CreateUserAsync(otherOrganization, Roles.Admin);
        foreach (var user in new[] { admin, member, otherAdmin })
            SetUserInactive(user.Identifier);

        async Task ShouldReturnAsync(HttpStatusCode expected, Guid organizationId, Guid userId) =>
            (await platformAdmin.PutAsync($"organizations/{organizationId}/admins/{userId}/activate", null))
                .StatusCode.Should().Be(expected);

        await ShouldReturnAsync(HttpStatusCode.NotFound, Guid.NewGuid(), admin.Identifier);
        await ShouldReturnAsync(HttpStatusCode.NotFound, organization.Id, Guid.NewGuid());
        await ShouldReturnAsync(HttpStatusCode.NotFound, organization.Id, member.Identifier);
        await ShouldReturnAsync(HttpStatusCode.NotFound, organization.Id, otherAdmin.Identifier);
        IsInactive(member.Identifier).Should().BeTrue();
        IsInactive(otherAdmin.Identifier).Should().BeTrue();

        await ShouldReturnAsync(HttpStatusCode.NoContent, organization.Id, admin.Identifier);

        IsInactive(admin.Identifier).Should().BeFalse();
        AdminIds(organization.Id).Should().Equal(admin.Identifier);
        await ShouldReturnAsync(HttpStatusCode.Conflict, organization.Id, admin.Identifier);
    }

    [Fact]
    public async Task ActivateAdmin_ShouldRevokeRefreshTokensFromBeforeTheReactivation()
    {
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var admin = await CreateUserAsync(organization, Roles.Admin);
        SetUserInactive(admin.Identifier);
        Query(db =>
        {
            db.RefreshTokens.Add(new RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = admin.Identifier,
                Token = Guid.NewGuid().ToString("N"),
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddDays(1)
            });
            return db.SaveChanges();
        });

        var response = await platformAdmin.PutAsync($"organizations/{organization.Id}/admins/{admin.Identifier}/activate", null);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        Query(db => db.RefreshTokens.Single(t => t.UserId == admin.Identifier).RevokedAt).Should().NotBeNull();
    }

    [Fact]
    public async Task ActivateAdmin_ShouldReturn403_ForNonPlatformAdmin()
    {
        var admin = await CreateUserAsync(organization, Roles.Admin);
        SetUserInactive(admin.Identifier);
        var member = await CreateClientAsync(organization, Roles.Noteansvarlig);
        var otherOrganizationAdmin = await CreateClientAsync(otherOrganization, Roles.Admin);
        var url = $"organizations/{organization.Id}/admins/{admin.Identifier}/activate";

        (await member.PutAsync(url, null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await otherOrganizationAdmin.PutAsync(url, null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await AnonymousClient().PutAsync(url, null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        IsInactive(admin.Identifier).Should().BeTrue();
    }

    private void SetUserInactive(Guid userId) => Query(db =>
    {
        db.Users.Single(u => u.Id == userId).Inactive = true;
        return db.SaveChanges();
    });

    private bool IsInactive(Guid userId) => Query(db => db.Users.Single(u => u.Id == userId).Inactive);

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

    public static TheoryData<string, string> InvalidBandBodies => new()
    {
        { "Name", """{ "shortName": "B" }""" },
        { "Name", """{ "name": null, "shortName": "B" }""" },
        { "Name", """{ "name": "", "shortName": "B" }""" },
        { "Name", """{ "name": "   ", "shortName": "B" }""" },
        { "Name", $$"""{ "name": "{{new string('n', Band.NameMaxLength + 1)}}", "shortName": "B" }""" },
        { "ShortName", """{ "name": "Band" }""" },
        { "ShortName", """{ "name": "Band", "shortName": null }""" },
        { "ShortName", """{ "name": "Band", "shortName": "" }""" },
        { "ShortName", """{ "name": "Band", "shortName": "   " }""" },
    };

    [Theory]
    [MemberData(nameof(InvalidBandBodies))]
    public async Task AddAndUpdateBand_ShouldReturn400AndSaveNothing_ForInvalidInput(string field, string json)
    {
        var admin = await CreateClientAsync(organization, Roles.Admin);
        var band = organization.Bands.Single();
        var url = $"organizations/{organization.Id}/bands";

        var post = await admin.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));
        var put = await admin.PutAsync($"{url}/{band.Id}", new StringContent(json, Encoding.UTF8, "application/json"));

        await post.ShouldBeValidationProblemForAsync(field);
        await put.ShouldBeValidationProblemForAsync(field);
        var saved = Query(db => db.Bands.Where(b => b.OrganizationId == organization.Id).ToList()).Should().ContainSingle().Subject;
        (saved.Name, saved.ShortName).Should().Be((band.Name, band.ShortName));
    }

    [Fact]
    public async Task AddAndUpdateBand_ShouldAcceptNameOfMaximumLength()
    {
        var admin = await CreateClientAsync(organization, Roles.Admin);
        var url = $"organizations/{organization.Id}/bands";

        var post = await admin.PostAsJsonAsync(url, new { Name = new string('a', Band.NameMaxLength), ShortName = "A" });
        var put = await admin.PutAsJsonAsync($"{url}/{organization.Bands.Single().Id}", new { Name = new string('b', Band.NameMaxLength), ShortName = "B" });

        post.StatusCode.Should().Be(HttpStatusCode.Created);
        put.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task OpenApiDocument_ShouldMarkBandNamesAsRequired()
    {
        var document = await factory.CreateClient().GetFromJsonAsync<JsonElement>("openapi/2.0.json");

        var schema = document.GetProperty("components").GetProperty("schemas").GetProperty("BandRequest");

        schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()).Should().Contain(["name", "shortName"]);
    }

    [Fact]
    public async Task DeleteBand_ShouldRemoveEmptyBand()
    {
        var admin = await CreateClientAsync(organization, Roles.Admin);
        var bandId = organization.Bands.Single().Id;
        var url = $"organizations/{organization.Id}/bands/{bandId}";

        (await admin.DeleteAsync(url)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await admin.GetStringAsync($"organizations/{organization.Id}/bands")).Should().NotContain(bandId.ToString());
        (await admin.DeleteAsync(url)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("projects", "2 projects")]
    [InlineData("memberships", "1 member")]
    public async Task DeleteBand_ShouldReturn409AndKeepEverything_WhenBandHasContent(string content, string expected)
    {
        var admin = await CreateClientAsync(organization, Roles.Admin);
        var bandId = organization.Bands.Single().Id;
        var musicianId = Guid.NewGuid();
        if (content == "memberships")
        {
            // Two roles for one person count as one member.
            var user = await CreateUserAsync(organization, Roles.Musikant, bandMembership: true);
            await AddAsync(new Membership { Id = Guid.NewGuid(), UserId = user.Identifier, OrganizationId = organization.Id, BandId = bandId, Role = Roles.Prosjektleder });
        }
        else
        {
            await AddAsync(NewProject(bandId), NewProject(bandId));
        }
        await AddAsync(new Musician { Id = musicianId, Name = "Kept", BandId = bandId });

        var response = await admin.DeleteAsync($"organizations/{organization.Id}/bands/{bandId}");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain(expected);
        Query(db => db.Bands.Any(b => b.Id == bandId)).Should().BeTrue();
        Query(db => db.Musicians.IgnoreQueryFilters().Any(m => m.Id == musicianId)).Should().BeTrue();
        Query(db => content == "memberships"
            ? db.Memberships.Count(m => m.BandId == bandId)
            : db.Projects.IgnoreQueryFilters().Count(p => p.BandId == bandId)).Should().Be(2);
    }

    [Fact]
    public async Task DeleteBand_ShouldAlsoDeleteLeftoverMusiciansAndTheirParts_ButNotUsers()
    {
        var admin = await CreateClientAsync(organization, Roles.Admin);
        var bandId = organization.Bands.Single().Id;
        var formerMember = await CreateUserAsync(otherOrganization, Roles.Musikant, bandMembership: true);
        var part = new MusicPart { Id = Guid.NewGuid(), Name = "Cornet", OrganizationId = organization.Id };
        var leftover = new Musician { Id = Guid.NewGuid(), Name = "Former", BandId = bandId, ApplicationUserId = formerMember.Identifier };
        var deletedUser = new Musician { Id = Guid.NewGuid(), Name = "Deleted user", BandId = bandId };
        var elsewhere = new Musician { Id = Guid.NewGuid(), Name = "Elsewhere", BandId = otherOrganization.Bands.Single().Id, ApplicationUserId = formerMember.Identifier };
        var assignment = new MusicianMusicPart { Id = Guid.NewGuid(), MusicianId = leftover.Id, MusicPartId = part.Id };
        await AddAsync(part, leftover, deletedUser, elsewhere, assignment);

        var response = await admin.DeleteAsync($"organizations/{organization.Id}/bands/{bandId}");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        Query(db => db.Musicians.IgnoreQueryFilters().Any(m => m.BandId == bandId)).Should().BeFalse();
        Query(db => db.Set<MusicianMusicPart>().IgnoreQueryFilters().Any(m => m.Id == assignment.Id)).Should().BeFalse();
        Query(db => db.MusicParts.IgnoreQueryFilters().Any(p => p.Id == part.Id)).Should().BeTrue();
        Query(db => db.Musicians.IgnoreQueryFilters().Any(m => m.Id == elsewhere.Id)).Should().BeTrue();
        Query(db => db.Users.Any(u => u.Id == formerMember.Identifier)).Should().BeTrue();
        Query(db => db.Memberships.Count(m => m.UserId == formerMember.Identifier)).Should().Be(1);
    }

    [Theory]
    [InlineData(Roles.Noteansvarlig, false)]
    [InlineData(Roles.Arkivleser, false)]
    [InlineData(Roles.Musikant, true)]
    [InlineData(Roles.Prosjektleder, true)]
    public async Task DeleteBand_ShouldReturn403_ForSameOrganizationNonAdmin(string role, bool bandMembership)
    {
        var client = await CreateClientAsync(organization, role, bandMembership);
        var bandId = organization.Bands.Single().Id;

        var response = await client.DeleteAsync($"organizations/{organization.Id}/bands/{bandId}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Query(db => db.Bands.Any(b => b.Id == bandId)).Should().BeTrue();
    }

    [Fact]
    public async Task DeleteOrganization_ShouldRemoveEmptyOrganizationAndItsBlobs()
    {
        var empty = await AddEmptyOrganizationAsync();
        SetLogoBlobName(empty.Id, $"{empty.Id}/logo/{Guid.NewGuid():N}.png");
        var client = await CreatePlatformAdminClientAsync();

        (await client.DeleteAsync($"organizations/{empty.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        Query(db => db.Organizations.Any(o => o.Id == empty.Id)).Should().BeFalse();
        (await AnonymousClient().GetAsync($"organizations/by-slug/{empty.Slug}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.DeleteAsync($"organizations/{empty.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        factory.BlobMock.Verify(b => b.DeleteOrganizationContentAsync(empty.Id), Times.Once);
    }

    [Fact]
    public async Task DeleteOrganization_ShouldReturn204_WhenBlobCleanupFails()
    {
        var empty = await AddEmptyOrganizationAsync();
        var client = await CreatePlatformAdminClientAsync();
        factory.BlobMock.Setup(b => b.DeleteOrganizationContentAsync(empty.Id)).ThrowsAsync(new IOException("storage is down"));

        var response = await client.DeleteAsync($"organizations/{empty.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        Query(db => db.Organizations.Any(o => o.Id == empty.Id)).Should().BeFalse();
    }

    [Theory]
    [InlineData("band", "1 band")]
    [InlineData("inactive band", "1 band")]
    [InlineData("set", "1 set")]
    [InlineData("part", "1 part")]
    [InlineData("category", "1 category")]
    [InlineData("inactive category", "1 category")]
    [InlineData("membership", "1 member")]
    public async Task DeleteOrganization_ShouldReturn409AndKeepEverything_WhenOrganizationHasContent(string content, string expected)
    {
        var target = await AddEmptyOrganizationAsync();
        var id = Guid.NewGuid();
        switch (content)
        {
            case "band" or "inactive band":
                await AddAsync(new Band { Id = id, OrganizationId = target.Id, Name = "Band", ShortName = "B", Inactive = content != "band" });
                break;
            case "set":
                await AddAsync(new SheetMusicSet(1, "Set") { Id = id, OrganizationId = target.Id });
                break;
            case "part":
                await AddAsync(new MusicPart { Id = id, Name = "Part", OrganizationId = target.Id });
                break;
            case "category" or "inactive category":
                await AddAsync(new Category { Id = id, Name = "Category", OrganizationId = target.Id, Inactive = content != "category" });
                break;
            default:
                id = (await CreateUserAsync(target, Roles.Admin)).Identifier;
                break;
        }
        var client = await CreatePlatformAdminClientAsync();

        var response = await client.DeleteAsync($"organizations/{target.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain(expected);
        Query(db => db.Organizations.Any(o => o.Id == target.Id)).Should().BeTrue();
        Query(db => content switch
        {
            "set" => db.SheetMusicSets.IgnoreQueryFilters().Any(s => s.Id == id),
            "part" => db.MusicParts.IgnoreQueryFilters().Any(p => p.Id == id),
            "category" or "inactive category" => db.Categories.IgnoreQueryFilters().Any(c => c.Id == id),
            "membership" => db.Memberships.Any(m => m.UserId == id && m.OrganizationId == target.Id),
            _ => db.Bands.Any(b => b.Id == id)
        }).Should().BeTrue();
        factory.BlobMock.Verify(b => b.DeleteOrganizationContentAsync(target.Id), Times.Never);
    }

    [Theory]
    [InlineData("DELETE", "")]
    [InlineData("PUT", "/deactivate")]
    [InlineData("PUT", "/activate")]
    public async Task PlatformOnlyEndpoints_ShouldReturn403ForOrganizationAdmin_And404ForUnknownId(string method, string suffix)
    {
        var target = await AddEmptyOrganizationAsync();
        var admin = await CreateClientAsync(target, Roles.Admin);
        var platformAdmin = await CreatePlatformAdminClientAsync();
        if (suffix == "/activate")
            Query(db =>
            {
                db.Organizations.Single(o => o.Id == target.Id).Inactive = true;
                return db.SaveChanges();
            });

        var forbidden = await admin.SendAsync(new HttpRequestMessage(new HttpMethod(method), $"organizations/{target.Id}{suffix}"));
        var unknown = await platformAdmin.SendAsync(new HttpRequestMessage(new HttpMethod(method), $"organizations/{Guid.NewGuid()}{suffix}"));

        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        Query(db => db.Organizations.Single(o => o.Id == target.Id).Inactive).Should().Be(suffix == "/activate");
    }

    [Fact]
    public async Task DeactivateAndActivate_ShouldRemoveAndRestoreAccess_AndKeepData()
    {
        var member = await CreateUserAsync(organization, Roles.Admin);
        await AddAsync(new Membership { Id = Guid.NewGuid(), UserId = member.Identifier, OrganizationId = otherOrganization.Id, Role = Roles.Arkivleser });
        var set = new SheetMusicSet(1, "Kept set") { Id = Guid.NewGuid(), OrganizationId = organization.Id };
        await AddAsync(set);
        var client = OrganizationsClient(member);
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var url = $"organizations/{organization.Id}";

        (await platformAdmin.PutAsync($"{url}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await platformAdmin.PutAsync($"{url}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"{url}/bands")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await AnonymousClient().GetAsync($"organizations/by-slug/{organization.Slug}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"organizations/{otherOrganization.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        Query(db => db.Memberships.Count(m => m.UserId == member.Identifier)).Should().Be(2);
        Query(db => db.Users.Single(u => u.Id == member.Identifier).Inactive).Should().BeFalse();
        Query(db => db.Bands.Count(b => b.OrganizationId == organization.Id)).Should().Be(1);
        Query(db => db.SheetMusicSets.IgnoreQueryFilters().Any(s => s.Id == set.Id)).Should().BeTrue();

        (await platformAdmin.PutAsync($"{url}/activate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await platformAdmin.PutAsync($"{url}/activate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await AnonymousClient().GetAsync($"organizations/by-slug/{organization.Slug}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("/organizations/{organizationId}", "delete", "204,401,403,404,409")]
    [InlineData("/organizations/{organizationId}/bands/{bandId}", "delete", "204,401,403,404,409")]
    [InlineData("/organizations/{organizationId}/deactivate", "put", "204,401,403,404")]
    [InlineData("/organizations/{organizationId}/activate", "put", "204,401,403,404")]
    public async Task OpenApiDocument_ShouldListResponseCodes(string path, string method, string codes)
    {
        var document = await factory.CreateClient().GetFromJsonAsync<JsonElement>("openapi/2.0.json");

        var responses = document.GetProperty("paths").GetProperty(path).GetProperty(method).GetProperty("responses");

        responses.EnumerateObject().Select(r => r.Name).Should().Contain(codes.Split(','));
    }

    private async Task<Organization> AddEmptyOrganizationAsync()
    {
        var empty = NewOrganization();
        empty.Bands = [];
        await AddAsync(empty);
        return empty;
    }

    private async Task AddAsync(params object[] entities)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.AddRange(entities);
        await db.SaveChangesAsync();
    }

    private static Project NewProject(Guid bandId) =>
        new() { Id = Guid.NewGuid(), Name = $"Project {Guid.NewGuid():N}", BandId = bandId, StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(1) };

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
