using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Audit;

/// <summary>Who can read the audit log, and what they see (#691).</summary>
public class AuditEventReadTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OrganizationEndpoint_ShouldOnlyReturnTheRequestedOrganization_ToAnAdminOfSeveral()
    {
        var first = await CreateOrganizationAsync();
        var second = await CreateOrganizationAsync();
        var admin = await CreateUserAsync((first, Roles.Admin), (second, Roles.Admin));
        var actor = Guid.NewGuid();
        var inFirst = Event(actor, "set.created", first);
        var inSecond = Event(actor, "set.created", second);
        await SeedAsync(inFirst, inSecond, Event(actor, "user.session.started", null));

        (await IdsAsync(admin, $"organizations/{first}/audit-events")).Should().Equal(inFirst.Id);
        (await IdsAsync(admin, $"organizations/{second}/audit-events")).Should().Equal(inSecond.Id);
    }

    [Theory]
    [InlineData(Roles.Noteansvarlig, false)]
    [InlineData(Roles.Arkivleser, false)]
    [InlineData(Roles.Musikant, true)]
    [InlineData(Roles.Prosjektleder, true)]
    public async Task OrganizationEndpoint_ShouldRefuseMembersWhoAreNotAdmin(string role, bool bandRole)
    {
        var organizationId = await CreateOrganizationAsync();
        var member = await CreateUserAsync();
        await AddMembershipAsync(member, organizationId, role, bandRole);

        var response = await Client(member).GetAsync($"organizations/{organizationId}/audit-events");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task OrganizationEndpoint_ShouldBeNotFound_ToNonMembers()
    {
        var organizationId = await CreateOrganizationAsync();
        var otherAdmin = await CreateUserAsync((await CreateOrganizationAsync(), Roles.Admin));
        var platformAdmin = await CreatePlatformAdminAsync();
        await SeedAsync(Event(Guid.NewGuid(), "set.created", organizationId));

        foreach (var caller in new[] { otherAdmin, platformAdmin })
        {
            (await Client(caller).GetAsync($"organizations/{organizationId}/audit-events")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await Client(caller).GetAsync($"organizations/{Guid.NewGuid()}/audit-events")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            // A bad filter must not be answered before the organization is checked.
            (await Client(caller).GetAsync($"organizations/{organizationId}/audit-events?limit=0")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task PlatformEndpoint_ShouldOnlyExposePlatformEventsAndPlatformAdminActions()
    {
        var organizationId = await CreateOrganizationAsync();
        var platformAdmin = await CreatePlatformAdminAsync();
        var actor = Guid.NewGuid();
        string[] platformAdminActions =
        [
            "organization.created", "organization.deleted", "organization.deactivated", "organization.activated",
            "organization.admin.appointed", "organization.admin.activated", "organization.admin.replaced",
            "set.invalid-part-file.deleted"
        ];
        string[] organizationActions =
        [
            "organization.updated", "organization.logo.uploaded", "organization.logo.removed", "organization.band.activated",
            "membership.role.assigned", "set.created", "set.deleted", "user.deactivated", "user.deleted", "part.deleted",
            "endpoint.auditevents.getorganizationauditevents"
        ];
        var visible = platformAdminActions.Select(action => Event(actor, action, organizationId))
            .Append(Event(actor, "user.session.started", null))
            .Append(Event(actor, "user.deleted", null))
            .ToList();
        await SeedAsync([.. visible, .. organizationActions.Select(action => Event(actor, action, organizationId))]);

        var ids = await IdsAsync(platformAdmin, $"platform/audit-events?actorUserId={actor}&limit=200");

        ids.Should().BeEquivalentTo(visible.Select(e => e.Id));
    }

    /// <summary>Events stored before refusals on platform endpoints stopped getting the caller's organization.</summary>
    [Fact]
    public async Task StoredPlatformEndpointRefusalWithOrganization_ShouldBeReadAsAPlatformEvent()
    {
        var organizationId = await CreateOrganizationAsync();
        var organizationAdmin = await CreateUserAsync((organizationId, Roles.Admin));
        var platformAdmin = await CreatePlatformAdminAsync();
        var actor = Guid.NewGuid();
        var stored = Event(actor, "endpoint.organizations.deleteorganization", organizationId, outcome: AuditOutcome.Refused);
        await SeedAsync(stored);

        (await IdsAsync(platformAdmin, $"platform/audit-events?actorUserId={actor}")).Should().Equal(stored.Id);
        (await IdsAsync(organizationAdmin, $"organizations/{organizationId}/audit-events")).Should().BeEmpty();
    }

    [Fact]
    public async Task PlatformEndpoint_ShouldOnlyExposeRefusalsOfPlatformAdminEndpoints_AmongThoseWithoutOrganization()
    {
        var platformAdmin = await CreatePlatformAdminAsync();
        var actor = Guid.NewGuid();
        var endpoints = factory.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>()
            .GroupBy(a => $"endpoint.{a.ControllerName}.{a.ActionName}".ToLowerInvariant())
            .Select(g => (
                Event: Event(actor, g.Key, null, outcome: AuditOutcome.Refused),
                PlatformOnly: g.All(a => a.EndpointMetadata.OfType<AuthorizeAttribute>().Any(x => x.Roles == Roles.PlatformAdmin))))
            .ToList();
        var unknown = Event(actor, "endpoint.unknown", null, outcome: AuditOutcome.Refused);
        await SeedAsync([.. endpoints.Select(e => e.Event), unknown]);

        var actions = (await PageAsync(platformAdmin, $"platform/audit-events?actorUserId={actor}&limit=200"))
            .GetProperty("items").EnumerateArray().Select(e => e.GetProperty("action").GetString());

        var expected = endpoints.Where(e => e.PlatformOnly).Select(e => e.Event.Action).ToList();
        expected.Should().NotBeEmpty();
        actions.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task PlatformEndpoint_ShouldRequirePlatformAdmin()
    {
        var organizationAdmin = await CreateUserAsync((await CreateOrganizationAsync(), Roles.Admin));

        var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("x-api-version", "2.0");

        (await Client(organizationAdmin).GetAsync("platform/audit-events")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await anonymous.GetAsync("platform/audit-events")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Events_ShouldBeFilteredByTimeActorActionTargetAndOutcome()
    {
        var organizationId = await CreateOrganizationAsync();
        var admin = await CreateUserAsync((organizationId, Roles.Admin));
        var actor = Guid.NewGuid();
        var target = Guid.NewGuid();
        var oldest = Event(actor, "set.created", organizationId, 0, targetType: "set", targetId: target);
        var middle = Event(actor, "set.deleted", organizationId, 1, targetType: "set");
        var newest = Event(Guid.NewGuid(), "set.created", organizationId, 2, targetType: "user", outcome: AuditOutcome.Refused);
        await SeedAsync(oldest, middle, newest);

        var url = $"organizations/{organizationId}/audit-events?";
        async Task Expect(string query, params AuditEvent[] expected) =>
            (await IdsAsync(admin, url + query)).Should().Equal(expected.Select(e => e.Id), query);

        await Expect("", newest, middle, oldest);
        // from is inclusive and to exclusive; offsets are honoured.
        await Expect($"from={Uri.EscapeDataString("2026-01-01T13:01:00+01:00")}", newest, middle);
        await Expect("to=2026-01-01T12:01:00Z", oldest);
        await Expect("from=2026-01-01T12:01:00Z&to=2026-01-01T12:02:00Z", middle);
        await Expect($"actorUserId={actor}", middle, oldest);
        await Expect("action=set.created", newest, oldest);
        await Expect("targetType=set", middle, oldest);
        await Expect($"targetId={target}", oldest);
        await Expect("outcome=refused", newest);
        await Expect($"action=set.created&actorUserId={actor}", oldest);
    }

    [Fact]
    public async Task Events_ShouldBePagedNewestFirst_WithoutSkippingOrRepeating()
    {
        var organizationId = await CreateOrganizationAsync();
        var admin = await CreateUserAsync((organizationId, Roles.Admin));
        var actor = Guid.NewGuid();
        // Events at the same instant are split across pages.
        var events = new[] { 0, 1, 1, 1, 2 }.Select(minute => Event(actor, "set.created", organizationId, minute)).ToArray();
        await SeedAsync(events);
        var url = $"organizations/{organizationId}/audit-events?limit=2";

        var ids = new List<Guid>();
        var pages = 0;
        string? cursor = null;
        do
        {
            var page = await PageAsync(admin, cursor is null ? url : $"{url}&after={cursor}");
            ids.AddRange(page.GetProperty("items").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()));
            cursor = page.GetProperty("nextCursor").GetString();
            pages++;
            if (pages == 1)
                await SeedAsync(Event(actor, "set.created", organizationId, 3)); // Newer events don't shift the pages.
        } while (cursor is not null && pages < 10);

        pages.Should().Be(3);
        ids.Should().Equal(events.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id).Select(e => e.Id));
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=201")]
    [InlineData("after=nonsense")]
    [InlineData("after=99999999999999999999-00000000000000000000000000000000")]
    [InlineData("from=2026-01-02T00:00:00Z&to=2026-01-01T00:00:00Z")]
    [InlineData("from=yesterday")]
    [InlineData("outcome=7")]
    [InlineData("actorUserId=someone")]
    public async Task InvalidQueries_ShouldBeBadRequests(string query)
    {
        var organizationId = await CreateOrganizationAsync();
        var admin = await CreateUserAsync((organizationId, Roles.Admin));
        var platformAdmin = await CreatePlatformAdminAsync();

        (await Client(admin).GetAsync($"organizations/{organizationId}/audit-events?{query}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Client(platformAdmin).GetAsync($"platform/audit-events?{query}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Response_ShouldContainTheStoredIdsAndCodes()
    {
        var organizationId = await CreateOrganizationAsync();
        var admin = await CreateUserAsync((organizationId, Roles.Admin));
        await SeedAsync(Event(Guid.NewGuid(), "set.created", organizationId));

        var item = (await PageAsync(admin, $"organizations/{organizationId}/audit-events")).GetProperty("items")[0];

        item.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "id", "occurredAt", "actorUserId", "actorKind", "action", "targetType", "targetId", "organizationId", "bandId",
            "outcome", "reasonCode", "roleName", "routeIds", "traceId", "repeatCount");
        item.GetProperty("actorKind").GetString().Should().Be("User");
        item.GetProperty("outcome").GetString().Should().Be("Succeeded");
    }

    [Fact]
    public async Task OpenApiDocument_ShouldDescribeTheReadOnlyEndpoints()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);
        using var document = JsonDocument.Parse(await client.GetStringAsync("openapi/2.0.json"));

        foreach (var path in new[] { "/organizations/{organizationId}/audit-events", "/platform/audit-events" })
        {
            var operations = document.RootElement.GetProperty("paths").GetProperty(path);
            operations.EnumerateObject().Select(o => o.Name).Should().Equal("get");
            operations.GetProperty("get").GetProperty("parameters").EnumerateArray()
                .Where(p => p.GetProperty("in").GetString() == "query")
                .Select(p => p.GetProperty("name").GetString())
                .Should().BeEquivalentTo("from", "to", "actorUserId", "action", "targetType", "targetId", "outcome", "after", "limit", "api-version");
        }
    }

    private static AuditEvent Event(Guid actor, string action, Guid? organizationId, int minute = 0, string targetType = "test",
        Guid? targetId = null, AuditOutcome outcome = AuditOutcome.Succeeded) => new()
    {
        Id = Guid.NewGuid(),
        OccurredAt = Start.AddMinutes(minute),
        ActorUserId = actor,
        ActorKind = AuditActorKind.User,
        Action = action,
        TargetType = targetType,
        TargetId = targetId ?? Guid.NewGuid(),
        OrganizationId = organizationId,
        Outcome = outcome,
        TraceId = "trace"
    };

    private HttpClient Client(TestUser user)
    {
        var client = factory.CreateClientWithTestToken(user);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    private async Task<JsonElement> PageAsync(TestUser user, string url)
    {
        var response = await Client(user).GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK, url);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<List<Guid>> IdsAsync(TestUser user, string url) =>
        [.. (await PageAsync(user, url)).GetProperty("items").EnumerateArray().Select(e => e.GetProperty("id").GetGuid())];

    private async Task SeedAsync(params AuditEvent[] events)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.AuditEvents.AddRange(events);
        await db.SaveChangesAsync();
    }

    private async Task<Guid> CreateOrganizationAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var id = Guid.NewGuid();
        db.Organizations.Add(new Organization
        {
            Id = id,
            Name = "Audited",
            ShortName = "A",
            Slug = $"audit-{id:N}",
            Bands = [new Band { Id = Guid.NewGuid(), Name = "Audited band", ShortName = "A" }]
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task AddMembershipAsync(TestUser user, Guid organizationId, string role, bool bandRole = false)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Memberships.Add(new Membership
        {
            Id = Guid.NewGuid(),
            UserId = user.Identifier,
            OrganizationId = organizationId,
            BandId = bandRole ? db.Bands.Single(b => b.OrganizationId == organizationId).Id : null,
            Role = role
        });
        await db.SaveChangesAsync();
    }

    private async Task<TestUser> CreateUserAsync(params (Guid OrganizationId, string Role)[] memberships)
    {
        var testUser = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Audit reader",
            Email = $"reader-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!"
        };

        using (var scope = factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            (await userManager.CreateAsync(testUser.AsApplicationUser(), testUser.Password)).Succeeded.Should().BeTrue();
        }

        foreach (var (organizationId, role) in memberships)
            await AddMembershipAsync(testUser, organizationId, role);

        return testUser;
    }

    private async Task<TestUser> CreatePlatformAdminAsync()
    {
        var user = await CreateUserAsync();
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = await userManager.FindByIdAsync(user.Identifier.ToString());
        (await userManager.AddToRoleAsync(appUser!, Roles.PlatformAdmin)).Succeeded.Should().BeTrue();
        return user;
    }
}
