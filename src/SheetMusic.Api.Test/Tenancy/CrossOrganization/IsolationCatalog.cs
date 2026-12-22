using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;

namespace SheetMusic.Api.Test.Tenancy.CrossOrganization;

/// <summary>The caller's client and organization, and the organization whose ids the request uses.</summary>
public sealed record CaseContext(CrossOrganizationFixture Fixture, HttpClient Client, OrganizationWorld Caller, OrganizationWorld Target);

public delegate Task<HttpRequestMessage> BuildRequest(CaseContext context);

/// <summary>One isolation check for one endpoint (<c>METHOD route/template</c> as <see cref="EndpointInventory"/> lists it).</summary>
public abstract record IsolationCase(string Endpoint, string Name)
{
    public string Id => $"{Endpoint} | {Name}";
}

/// <summary>
/// The request addresses the other organization's resource (path, query or body). For every role in either
/// organization it must answer exactly like for an id that does not exist, never succeed, and never echo the other
/// organization's data; an organization Admin, who would be allowed in their own organization, gets 404 (not 403).
/// </summary>
public sealed record ForeignIdCase(string Endpoint, string Name, BuildRequest Build) : IsolationCase(Endpoint, Name);

/// <summary>A list or search: every role sees no row of the other organization, and an Admin sees their own.</summary>
public sealed record ListCase(string Endpoint, string Name, BuildRequest Build, Func<OrganizationWorld, string>? OwnMarker = null) : IsolationCase(Endpoint, Name);

/// <summary>
/// A create without ids, sent by org A's Admin with org B's names: names are unique per organization, so it must
/// succeed (no existence oracle across organizations) and change nothing in org B.
/// </summary>
public sealed record CreateCase(string Endpoint, string Name, BuildRequest Build) : IsolationCase(Endpoint, Name);

/// <summary>A check that does not fit the request/response shapes above.</summary>
public sealed record CustomCase(string Endpoint, string Name, Func<CrossOrganizationFixture, Task> Run) : IsolationCase(Endpoint, Name);

/// <summary>An endpoint with no organization data (anonymous account flows, infrastructure). The reason is required.</summary>
public sealed record ExemptCase(string Endpoint, string Reason) : IsolationCase(Endpoint, "exempt");

/// <summary>
/// Every endpoint's isolation cases (#499). <see cref="CrossOrganizationIsolationTests"/> fails when the application
/// maps an endpoint that has no entry here, so a new endpoint cannot ship without deciding how it is isolated.
/// See README.md in this folder.
/// </summary>
public static class IsolationCatalog
{
    private const string Sets = "sheetmusic/sets";

    public static IReadOnlyList<IsolationCase> Cases { get; } =
    [
        // --- Organizations and bands ---
        new ExemptCase("POST organizations",
            "Restricted to the PlatformAdmin role (no tenant-scoped caller can create organizations); creates a new, empty organization."),
        new ForeignIdCase("POST organizations/{organizationId:guid}/admins", "appoint own member in other organization",
            c => Json(HttpMethod.Post, $"organizations/{c.Target.OrganizationId}/admins", new { UserId = c.Caller.TargetUser.User.Identifier })),
        new CustomCase("POST organizations/{organizationId:guid}/admins", "platform admin cannot appoint into an organization that has an active Admin", AppointIntoEstablishedOrganizationsAsync),
        new ForeignIdCase("PUT organizations/{organizationId:guid}/admins/{userId:guid}/activate", "member of other organization",
            c => Send(HttpMethod.Put, $"organizations/{c.Target.OrganizationId}/admins/{c.Target.TargetUser.User.Identifier}/activate")),
        new ExemptCase("GET organizations/by-slug/{slug}",
            "Anonymous, rate-limited public profile (name, short name, logo version) for the login page; resolved by public slug, no tenant data."),
        new ExemptCase("GET organizations/by-slug/{slug}/logo",
            "Anonymous, rate-limited public logo for the login page; resolved by public slug, no tenant data."),
        new ForeignIdCase("GET organizations/{organizationId:guid}", "other organization",
            c => Get($"organizations/{c.Target.OrganizationId}")),
        new ForeignIdCase("PUT organizations/{organizationId:guid}", "other organization",
            c => Json(HttpMethod.Put, $"organizations/{c.Target.OrganizationId}", new { Name = $"Hijacked {Guid.NewGuid():N}", ShortName = "HJ" })),
        new ForeignIdCase("GET organizations/{organizationId:guid}/logo", "other organization",
            c => Get($"organizations/{c.Target.OrganizationId}/logo")),
        new ForeignIdCase("PUT organizations/{organizationId:guid}/logo", "other organization",
            c => Multipart($"organizations/{c.Target.OrganizationId}/logo", "File", "logo.png")),
        new ForeignIdCase("DELETE organizations/{organizationId:guid}/logo", "other organization",
            c => Send(HttpMethod.Delete, $"organizations/{c.Target.OrganizationId}/logo")),
        new ForeignIdCase("GET organizations/{organizationId:guid}/bands", "other organization",
            c => Get($"organizations/{c.Target.OrganizationId}/bands")),
        new ListCase("GET organizations/{organizationId:guid}/bands", "own organization",
            c => Get($"organizations/{c.Caller.OrganizationId}/bands"), w => w.BandId.ToString()),
        new ForeignIdCase("POST organizations/{organizationId:guid}/bands", "other organization",
            c => Json(HttpMethod.Post, $"organizations/{c.Target.OrganizationId}/bands", new { Name = $"New band {Guid.NewGuid():N}", ShortName = "NB" })),
        new ForeignIdCase("PUT organizations/{organizationId:guid}/bands/{bandId:guid}", "other organization and band",
            c => Json(HttpMethod.Put, $"organizations/{c.Target.OrganizationId}/bands/{c.Target.BandId}", new { Name = "Renamed", ShortName = "RN" })),
        new ForeignIdCase("PUT organizations/{organizationId:guid}/bands/{bandId:guid}", "own organization, other band",
            c => Json(HttpMethod.Put, $"organizations/{c.Caller.OrganizationId}/bands/{c.Target.BandId}", new { Name = "Renamed", ShortName = "RN" })),
        new ForeignIdCase("DELETE organizations/{organizationId:guid}/bands/{bandId:guid}", "other organization and band",
            c => Send(HttpMethod.Delete, $"organizations/{c.Target.OrganizationId}/bands/{c.Target.BandId}")),
        new ForeignIdCase("DELETE organizations/{organizationId:guid}/bands/{bandId:guid}", "own organization, other band",
            c => Send(HttpMethod.Delete, $"organizations/{c.Caller.OrganizationId}/bands/{c.Target.BandId}")),
        new ForeignIdCase("DELETE organizations/{organizationId:guid}", "other organization",
            c => Send(HttpMethod.Delete, $"organizations/{c.Target.OrganizationId}")),
        new ForeignIdCase("PUT organizations/{organizationId:guid}/deactivate", "other organization",
            c => Send(HttpMethod.Put, $"organizations/{c.Target.OrganizationId}/deactivate")),
        new ForeignIdCase("PUT organizations/{organizationId:guid}/activate", "other organization",
            c => Send(HttpMethod.Put, $"organizations/{c.Target.OrganizationId}/activate")),

        // --- Audit log ---
        new ForeignIdCase("GET organizations/{organizationId:guid}/audit-events", "other organization",
            c => Get($"organizations/{c.Target.OrganizationId}/audit-events")),
        // Filtered to set.created: other cases leave refused requests in the caller's own log, with the foreign ids
        // the caller sent.
        new ListCase("GET organizations/{organizationId:guid}/audit-events", "own organization",
            c => Get($"organizations/{c.Caller.OrganizationId}/audit-events?action=set.created"), w => w.SetId.ToString()),
        new ListCase("GET organizations/{organizationId:guid}/audit-events", "own organization filtered on other organization's set",
            c => Get($"organizations/{c.Caller.OrganizationId}/audit-events?action=set.created&targetId={c.Target.SetId}")),
        new ListCase("GET platform/audit-events", "as organization user", c => Get("platform/audit-events")),

        // --- Parts ---
        new ListCase("GET parts", "all", c => Get("parts"), w => w.PartId.ToString()),
        new ListCase("GET parts", "expand aliases", c => Get("parts?$expand=aliases"), w => w.AliasName),
        new ForeignIdCase("GET parts/index", "search document of other organization's part", c => Get($"parts/index?searchTerm={Uri.EscapeDataString(c.Target.PartName)}")),
        new ForeignIdCase("GET parts/index", "search document by other organization's alias", c => Get($"parts/index?searchTerm={Uri.EscapeDataString(c.Target.AliasName)}")),
        new CustomCase("POST parts/index", "rebuilt index holds only the caller's parts", RebuildPartIndexAsync),
        new CreateCase("POST parts", "other organization's part name", c => Json(HttpMethod.Post, "parts", new { Name = c.Target.PartName, SortOrder = 1, Indexable = true })),
        new ForeignIdCase("GET parts/{partIdentifier}", "id", c => Get($"parts/{c.Target.PartId}")),
        new ForeignIdCase("GET parts/{partIdentifier}", "name", c => Get($"parts/{Uri.EscapeDataString(c.Target.PartName)}")),
        new ForeignIdCase("GET parts/{partIdentifier}", "alias", c => Get($"parts/{Uri.EscapeDataString(c.Target.AliasName)}")),
        new ForeignIdCase("PUT parts/{partIdentifier}", "id", c => Json(HttpMethod.Put, $"parts/{c.Target.PartId}", new { Name = $"Renamed {Guid.NewGuid():N}", SortOrder = 1, Indexable = true })),
        new ForeignIdCase("DELETE parts/{partIdentifier}", "id", c => Send(HttpMethod.Delete, $"parts/{c.Target.PartId}")),
        new ForeignIdCase("POST parts/{partIdentifier}/aliases", "id", c => Send(HttpMethod.Post, $"parts/{c.Target.PartId}/aliases?alias=Leaked{Guid.NewGuid():N}")),
        new ForeignIdCase("DELETE parts/{partIdentifier}/aliases/{alias}", "id", c => Send(HttpMethod.Delete, $"parts/{c.Target.PartId}/aliases/{Uri.EscapeDataString(c.Target.AliasName)}")),

        // --- Categories ---
        new ListCase("GET categories", "all", c => Get("categories"), w => w.CategoryId.ToString()),
        new CreateCase("POST categories", "other organization's category name", c => Json(HttpMethod.Post, "categories", new { Name = c.Target.CategoryName })),
        new ForeignIdCase("GET categories/{categoryIdentifier}", "id", c => Get($"categories/{c.Target.CategoryId}")),
        new ForeignIdCase("GET categories/{categoryIdentifier}", "name", c => Get($"categories/{Uri.EscapeDataString(c.Target.CategoryName)}")),
        new ForeignIdCase("PUT categories/{categoryIdentifier}", "id", c => Json(HttpMethod.Put, $"categories/{c.Target.CategoryId}", new { Name = $"Renamed {Guid.NewGuid():N}" })),
        new ForeignIdCase("DELETE categories/{categoryIdentifier}", "id", c => Send(HttpMethod.Delete, $"categories/{c.Target.CategoryId}")),

        // --- Projects ---
        new ListCase("GET projects", "all", c => Get("projects"), w => w.ProjectId.ToString()),
        new CreateCase("POST projects", "other organization's project name",
            c => Json(HttpMethod.Post, "projects", new { Name = c.Target.ProjectName, StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(7) })),
        new ForeignIdCase("GET projects/{projectIdentifier}", "id", c => Get($"projects/{c.Target.ProjectId}")),
        new ForeignIdCase("GET projects/{projectIdentifier}", "name", c => Get($"projects/{Uri.EscapeDataString(c.Target.ProjectName)}")),
        new ForeignIdCase("PUT projects/{projectIdentifier}", "id",
            c => Json(HttpMethod.Put, $"projects/{c.Target.ProjectId}", new { Name = $"Renamed {Guid.NewGuid():N}", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(7) })),
        new ForeignIdCase("DELETE projects/{projectIdentifier}", "id", c => Send(HttpMethod.Delete, $"projects/{c.Target.ProjectId}")),
        new ForeignIdCase("GET projects/{projectIdentifier}/sets", "id", c => Get($"projects/{c.Target.ProjectId}/sets")),
        new ForeignIdCase("POST projects/{projectIdentifier}/sets", "other organization's project, own set",
            c => Json(HttpMethod.Post, $"projects/{c.Target.ProjectId}/sets", new { SetIdentifiers = new[] { c.Caller.UnplayedSetId.ToString() } })),
        new ForeignIdCase("POST projects/{projectIdentifier}/sets", "own project, other organization's set",
            c => Json(HttpMethod.Post, $"projects/{c.Caller.ProjectId}/sets", new { SetIdentifiers = new[] { c.Target.SetId.ToString() } })),
        new ForeignIdCase("POST projects/{projectIdentifier}/sets", "own project, other organization's set title",
            c => Json(HttpMethod.Post, $"projects/{c.Caller.ProjectId}/sets", new { SetIdentifiers = new[] { c.Target.SetTitle } })),
        new ForeignIdCase("DELETE projects/{projectIdentifier}/sets", "other organization's project and set",
            c => Json(HttpMethod.Delete, $"projects/{c.Target.ProjectId}/sets", new { SetIdentifiers = new[] { c.Target.SetId.ToString() } })),

        // --- Sets ---
        new ListCase($"GET {Sets}", "all", c => Get(Sets), w => w.SetId.ToString()),
        new ListCase($"GET {Sets}", "expand parts and projects", c => Get($"{Sets}?$expand=parts,projects"), w => w.SetId.ToString()),
        new ListCase($"GET {Sets}", "filter by the other organization's title", c => Get($"{Sets}?$filter=title eq '{c.Target.SetTitle}'")),
        new ForeignIdCase($"GET {Sets}", "category of other organization", c => Get($"{Sets}?category={Uri.EscapeDataString(c.Target.CategoryName)}")),
        new ListCase($"GET {Sets}/withoutFiles", "all", c => Get($"{Sets}/withoutFiles")),
        new CreateCase($"POST {Sets}", "other organization's title", c => Json(HttpMethod.Post, Sets, new { Title = c.Target.SetTitle })),
        new ExemptCase($"POST {Sets}/pdf",
            "Creates a set in the caller's organization from an uploaded PDF; there is no id or name input that could address another organization (the title comes from OCR)."),
        new ForeignIdCase($"GET {Sets}/{{setIdentifier}}", "id", c => Get($"{Sets}/{c.Target.SetId}")),
        new ForeignIdCase($"GET {Sets}/{{setIdentifier}}", "title", c => Get($"{Sets}/{Uri.EscapeDataString(c.Target.SetTitle)}")),
        new ForeignIdCase($"PUT {Sets}/{{setIdentifier}}", "id", c => Json(HttpMethod.Put, $"{Sets}/{c.Target.SetId}", new { Title = $"Renamed {Guid.NewGuid():N}" })),
        new ForeignIdCase($"DELETE {Sets}/{{setIdentifier}}", "id", c => Send(HttpMethod.Delete, $"{Sets}/{c.Target.SetId}")),
        new ForeignIdCase($"POST {Sets}/{{identifier}}", "zip upload to other organization's set", c => Multipart($"{Sets}/{c.Target.SetId}", "file", "parts.zip")),
        new ForeignIdCase($"GET {Sets}/{{identifier}}/parts", "id", c => Get($"{Sets}/{c.Target.SetId}/parts")),
        new ForeignIdCase($"GET {Sets}/{{setIdentifier}}/parts/{{partIdentifier}}", "ids", c => Get($"{Sets}/{c.Target.SetId}/parts/{c.Target.PartId}")),
        new ForeignIdCase($"PUT {Sets}/{{setIdentifier}}/parts/{{partIdentifier}}", "other organization's set, own replacement part",
            c => Json(HttpMethod.Put, $"{Sets}/{c.Target.SetId}/parts/{c.Target.PartId}", new { PartIdentifier = c.Caller.PartId.ToString() })),
        new ForeignIdCase($"DELETE {Sets}/{{setIdentifier}}/parts/{{partIdentifier}}", "ids", c => Send(HttpMethod.Delete, $"{Sets}/{c.Target.SetId}/parts/{c.Target.PartId}")),
        new ForeignIdCase($"POST {Sets}/{{setIdentifier}}/parts/{{partIdentifier}}/content", "file upload to other organization's set",
            c => Multipart($"{Sets}/{c.Target.SetId}/parts/{c.Target.PartId}/content", "file", "part.pdf")),
        new ForeignIdCase($"POST {Sets}/{{setId:guid}}/parts/pdf", "score upload to other organization's set", c => Multipart($"{Sets}/{c.Target.SetId}/parts/pdf", "file", "score.pdf")),
        new ForeignIdCase($"GET {Sets}/{{setIdentifier}}/categories", "id", c => Get($"{Sets}/{c.Target.SetId}/categories")),
        new ForeignIdCase($"POST {Sets}/{{setIdentifier}}/categories", "other organization's set, own category",
            c => Json(HttpMethod.Post, $"{Sets}/{c.Target.SetId}/categories", new { CategoryIdentifier = c.Caller.CategoryId.ToString() })),
        new ForeignIdCase($"POST {Sets}/{{setIdentifier}}/categories", "own set, other organization's category name",
            c => Json(HttpMethod.Post, $"{Sets}/{c.Caller.UnplayedSetId}/categories", new { CategoryIdentifier = c.Target.CategoryName })),
        new ForeignIdCase($"DELETE {Sets}/{{setIdentifier}}/categories/{{categoryIdentifier}}", "ids",
            c => Send(HttpMethod.Delete, $"{Sets}/{c.Target.SetId}/categories/{c.Target.CategoryId}")),
        new ForeignIdCase($"GET {Sets}/{{setIdentifier}}/zip/token", "id", c => Get($"{Sets}/{c.Target.SetId}/zip/token")),
        new ForeignIdCase($"GET {Sets}/{{setIdentifier}}/zip", "file download with the caller's own token", async c =>
            await Get($"{Sets}/{c.Target.SetId}/zip?downloadToken={await DownloadTokenAsync(c)}")),
        new ForeignIdCase($"GET {Sets}/{{setIdentifier}}/parts/{{partIdentifier}}/pdf", "file download with the caller's own token", async c =>
            await Get($"{Sets}/{c.Target.SetId}/parts/{c.Target.PartId}/pdf?downloadToken={await DownloadTokenAsync(c)}")),
        new ForeignIdCase("POST sheetmusic/agent/chat", "other organization's set title",
            c => Json(HttpMethod.Post, "sheetmusic/agent/chat", new { SetName = c.Target.SetTitle, Question = "Who composed it?" })),

        // --- Users and musicians: users are global, management only reaches members of the caller's organizations ---
        new ListCase("GET musicians", "roster", c => Get("musicians")),
        new ListCase("GET users", "all", c => Get("users"), w => w.TargetUser.User.Identifier.ToString()),
        new ForeignIdCase("GET users", "X-Band-Id of other organization", async c =>
        {
            var request = await Get("users");
            request.Headers.Add(ActiveBandScope.HeaderName, c.Target.BandId.ToString());
            return request;
        }),
        new CustomCase("GET users", "X-Band-Id where the Admin is only a member lists nobody", ListUsersInNonAdminBandAsync),
        new ListCase("GET users/{identifier}", "me", c => Get("users/me")),
        new ForeignIdCase("GET users/{identifier}", "member of other organization", c => Get($"users/{c.Target.TargetUser.User.Identifier}")),
        new ForeignIdCase("PUT users/{identifier}", "member of other organization",
            c => Json(HttpMethod.Put, $"users/{c.Target.TargetUser.User.Identifier}", new { Name = "Changed", Email = $"changed-{Guid.NewGuid():N}@isolation.test", Password = "" })),
        new ForeignIdCase("DELETE users/{id}", "member of other organization", c => Send(HttpMethod.Delete, $"users/{c.Target.TargetUser.User.Identifier}")),
        new ForeignIdCase("PUT users/{id}/activate", "member of other organization", c => Send(HttpMethod.Put, $"users/{c.Target.TargetUser.User.Identifier}/activate")),
        new ForeignIdCase("PUT users/{id}/deactivate", "member of other organization", c => Send(HttpMethod.Put, $"users/{c.Target.TargetUser.User.Identifier}/deactivate")),
        new ForeignIdCase("PUT users/{id}/parts", "member of other organization",
            c => Json(HttpMethod.Put, $"users/{c.Target.TargetUser.User.Identifier}/parts", new { PartIds = new[] { c.Target.PartId } })),
        new ForeignIdCase("PUT users/{id}/parts", "own member, other organization's part",
            c => Json(HttpMethod.Put, $"users/{c.Caller.TargetUser.User.Identifier}/parts", new { PartIds = new[] { c.Target.PartId } })),
        new ForeignIdCase("PUT users/{id}/roles", "member of other organization, band role in its band",
            c => Json(HttpMethod.Put, $"users/{c.Target.TargetUser.User.Identifier}/roles", new { RoleName = Roles.Prosjektleder, BandId = c.Target.BandId })),
        new ForeignIdCase("PUT users/{id}/roles", "organization role in other organization",
            c => Json(HttpMethod.Put, $"users/{c.Target.TargetUser.User.Identifier}/roles", new { RoleName = Roles.Admin, OrganizationId = c.Target.OrganizationId })),
        new ForeignIdCase("DELETE users/{id}/roles/{roleName}", "band role in other organization's band",
            c => Send(HttpMethod.Delete, $"users/{c.Target.TargetUser.User.Identifier}/roles/{Roles.Musikant}?bandId={c.Target.BandId}")),
        new ForeignIdCase("POST users/memberships", "band in other organization",
            c => Json(HttpMethod.Post, "users/memberships", new { Email = c.Caller.TargetUser.User.Email, BandId = c.Target.BandId })),
        new ForeignIdCase("GET users/{identifier:guid}/profile-picture", "member of other organization", c => Get($"users/{c.Target.TargetUser.User.Identifier}/profile-picture")),
        new ForeignIdCase("PUT users/{identifier:guid}/profile-picture", "member of other organization",
            c => Multipart($"users/{c.Target.TargetUser.User.Identifier}/profile-picture", "File", "picture.png")),
        new ForeignIdCase("DELETE users/{identifier:guid}/profile-picture", "member of other organization", c => Send(HttpMethod.Delete, $"users/{c.Target.TargetUser.User.Identifier}/profile-picture")),
        new ExemptCase("GET sheetmusic/invalid-part-files",
            "Restricted to the PlatformAdmin role (#637); lists broken part files across all organizations by design."),
        new ExemptCase("DELETE sheetmusic/invalid-part-files/{id:guid}",
            "Restricted to the PlatformAdmin role (#637); removes only parts whose file is empty or not a PDF."),
        new ExemptCase("GET users/without-memberships",
            "Restricted to the PlatformAdmin role (#580); lists only users with no membership in any organization."),
        new ExemptCase("POST users/register",
            "Anonymous self-registration into a band given in the body; only active bands whose organization opted in (Band.AllowSelfRegistration, #563) may be joined, as an inactive Musikant awaiting activation by that organization's Admin."),
        new ExemptCase("POST token", "Anonymous login and refresh; returns only the caller's own tokens."),
        new ExemptCase("GET users/password-requirements", "Anonymous, static password policy; no organization data."),
        new ExemptCase("POST users/forgot-password", "Anonymous; always 200 regardless of the e-mail, so nothing is revealed."),
        new ExemptCase("POST users/reset-password", "Anonymous; acts only on the account the e-mailed reset token was issued for."),

        // --- Infrastructure ---
        new ExemptCase("ANY alive", "Liveness probe; no data."),
        new ExemptCase("ANY health", "Health checks (Development only); no organization data."),
        new ExemptCase("GET openapi/{documentName}.json", "OpenAPI document; describes the API, contains no data."),
        new ExemptCase("GET scalar/{documentName?}", "Scalar API reference UI; no data."),
        new ExemptCase("GET scalar/scalar.js", "Scalar UI asset; no data."),
        new ExemptCase("GET scalar/scalar.aspnetcore.js", "Scalar UI asset; no data."),
        new ExemptCase("GET scalar/favicon.svg", "Scalar UI asset; no data."),
    ];

    public static IEnumerable<string> EndpointKeys => Cases.Select(c => c.Endpoint).Distinct(StringComparer.Ordinal);

    public static IsolationCase Find(string id) => Cases.Single(c => c.Id == id);

    /// <summary>Parts, projects and categories only exist in API version 1.0 (the default); everything else is called as 2.0.</summary>
    public static HttpRequestMessage WithApiVersion(HttpRequestMessage request)
    {
        var path = request.RequestUri!.OriginalString.TrimStart('/');
        if (!new[] { "parts", "projects", "categories" }.Any(p => path == p || path.StartsWith(p + "/") || path.StartsWith(p + "?")))
            request.Headers.Add("x-api-version", "2.0");
        return request;
    }

    private static Task<HttpRequestMessage> Get(string url) => Send(HttpMethod.Get, url);

    private static Task<HttpRequestMessage> Send(HttpMethod method, string url) => Task.FromResult(new HttpRequestMessage(method, url));

    private static Task<HttpRequestMessage> Json(HttpMethod method, string url, object body) =>
        Task.FromResult(new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) });

    private static Task<HttpRequestMessage> Multipart(string url, string field, string fileName)
    {
        var content = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes("%PDF-1.4 isolation")), field, fileName }
        };
        return Task.FromResult(new HttpRequestMessage(HttpMethod.Post, url) { Content = content }.WithMethodFor(url));
    }

    private static HttpRequestMessage WithMethodFor(this HttpRequestMessage request, string url)
    {
        if (url.EndsWith("/profile-picture", StringComparison.Ordinal) || url.EndsWith("/logo", StringComparison.Ordinal))
            request.Method = HttpMethod.Put;
        return request;
    }

    /// <summary>A download token the caller legitimately gets for a set in their own organization.</summary>
    private static async Task<string> DownloadTokenAsync(CaseContext context)
    {
        var response = await context.Client.SendAsync(WithApiVersion(new HttpRequestMessage(HttpMethod.Get, $"{Sets}/{context.Caller.SetId}/zip/token")));
        return response.IsSuccessStatusCode ? (await response.Content.ReadAsStringAsync()).Trim('"') : "no-token";
    }

    private static async Task AppointIntoEstablishedOrganizationsAsync(CrossOrganizationFixture fixture)
    {
        var platformAdmin = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Isolation platform admin",
            Email = $"platform-{Guid.NewGuid():N}@isolation.test",
            Password = "IntgTest123!"
        };
        using var scope = fixture.Factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = platformAdmin.AsApplicationUser();
        (await userManager.CreateAsync(appUser, platformAdmin.Password)).Succeeded.Should().BeTrue();
        (await userManager.AddToRoleAsync(appUser, Roles.PlatformAdmin)).Succeeded.Should().BeTrue();

        var client = fixture.CreateClient(platformAdmin);
        foreach (var world in new[] { fixture.OrgA, fixture.OrgB })
        {
            var invitee = $"invitee-{Guid.NewGuid():N}@isolation.test";
            foreach (object appointment in new object[] { new { UserId = platformAdmin.Identifier }, new { Email = invitee, Name = "Isolation invitee" } })
            {
                var response = await client.SendAsync(WithApiVersion(await Json(HttpMethod.Post,
                    $"organizations/{world.OrganizationId}/admins", appointment)));

                response.StatusCode.Should().Be(HttpStatusCode.Conflict, world.Label);
            }

            (await userManager.FindByEmailAsync(invitee)).Should().BeNull(world.Label);
            (await client.SendAsync(WithApiVersion(await Get($"{Sets}/{world.SetId}")))).StatusCode.Should().Be(HttpStatusCode.NotFound, world.Label);
        }
    }

    private static async Task ListUsersInNonAdminBandAsync(CrossOrganizationFixture fixture)
    {
        var caller = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Admin here, member there",
            Email = $"admin-and-member-{Guid.NewGuid():N}@isolation.test",
            Password = "IntgTest123!"
        };
        using var scope = fixture.Factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var user = caller.AsApplicationUser();
        (await userManager.CreateAsync(user, caller.Password)).Succeeded.Should().BeTrue();
        try
        {
            db.Memberships.AddRange(
                new Membership { Id = Guid.NewGuid(), UserId = user.Id, OrganizationId = fixture.OrgA.OrganizationId, Role = Roles.Admin },
                new Membership { Id = Guid.NewGuid(), UserId = user.Id, OrganizationId = fixture.OrgB.OrganizationId, BandId = fixture.OrgB.BandId, Role = Roles.Musikant });
            await db.SaveChangesAsync();

            var request = WithApiVersion(new HttpRequestMessage(HttpMethod.Get, "users"));
            request.Headers.Add(ActiveBandScope.HeaderName, fixture.OrgB.BandId.ToString());
            var response = await fixture.CreateClient(caller).SendAsync(request);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await response.Content.ReadAsStringAsync()).Should().Be("[]", "the header must not add users of an organization the caller doesn't administer");
        }
        finally
        {
            // The fixture is shared: later list cases must not see this user.
            (await userManager.DeleteAsync(user)).Succeeded.Should().BeTrue();
        }
    }

    /// <summary>
    /// The part index is shared by all organizations, but a rebuild only covers the caller's (#653): it leaves the other
    /// organization's documents alone, and neither organization can find the other's parts afterwards.
    /// </summary>
    private static async Task RebuildPartIndexAsync(CrossOrganizationFixture fixture)
    {
        var index = fixture.Factory.FakeIndexAdmin;
        var seeded = index.PartIndexItems.ToList();
        try
        {
            var orgA = fixture.CreateClient(fixture.OrgA.Admin.User);
            var orgB = fixture.CreateClient(fixture.OrgB.Admin.User);
            var orgADocument = seeded.Single(p => p.Id == fixture.OrgA.PartId.ToString());

            var foreignBand = WithApiVersion(new HttpRequestMessage(HttpMethod.Post, "parts/index"));
            foreignBand.Headers.Add(ActiveBandScope.HeaderName, fixture.OrgA.BandId.ToString());
            (await orgB.SendAsync(foreignBand)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            index.PartIndexItems.Should().BeEquivalentTo(seeded);

            (await orgB.SendAsync(WithApiVersion(new HttpRequestMessage(HttpMethod.Post, "parts/index")))).StatusCode.Should().Be(HttpStatusCode.NoContent);
            index.PartIndexItems.Should().Contain(orgADocument, "another organization's documents must be left as they were");

            foreach (var (client, caller, other) in new[] { (orgA, fixture.OrgA, fixture.OrgB), (orgB, fixture.OrgB, fixture.OrgA) })
            {
                var own = await client.SendAsync(WithApiVersion(new HttpRequestMessage(HttpMethod.Get, $"parts/index?searchTerm={Uri.EscapeDataString(caller.PartName)}")));
                var foreign = await client.SendAsync(WithApiVersion(new HttpRequestMessage(HttpMethod.Get, $"parts/index?searchTerm={Uri.EscapeDataString(other.PartName)}")));
                var foreignBody = await foreign.Content.ReadAsStringAsync();

                foreignBody.Should().NotContain(other.PartId.ToString(), $"{caller.Label} must not find {other.Label}'s part after a rebuild");
                (await own.Content.ReadAsStringAsync()).Should().Contain(caller.PartId.ToString(), $"{caller.Label} must still find its own part, or the check proves nothing");
            }
        }
        finally
        {
            index.PartIndexItems.Clear();
            index.PartIndexItems.AddRange(seeded);
        }
    }
}
