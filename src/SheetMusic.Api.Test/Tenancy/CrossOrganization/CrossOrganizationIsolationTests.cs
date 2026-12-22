using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Tenancy.CrossOrganization;

/// <summary>
/// Cross-organization isolation for every endpoint (#499), on top of the tenant query filters (#498). The cases live in
/// <see cref="IsolationCatalog"/>; see README.md in this folder for how to add one.
/// </summary>
public class CrossOrganizationIsolationTests(CrossOrganizationFixture fixture) : IClassFixture<CrossOrganizationFixture>
{
    public static TheoryData<string> ForeignIdCases => CasesOf<ForeignIdCase>();
    public static TheoryData<string> ListCases => CasesOf<ListCase>();
    public static TheoryData<string> CreateCases => CasesOf<CreateCase>();
    public static TheoryData<string> CustomCases => CasesOf<CustomCase>();

    [Fact]
    public void EveryEndpoint_ShouldHaveAnIsolationCase()
    {
        var discovered = EndpointInventory.Discover(fixture.Factory.Services);

        EndpointInventory.Uncovered(discovered).Should().BeEmpty(
            "every endpoint needs an isolation case or an explicit exemption in IsolationCatalog (see Tenancy/CrossOrganization/README.md)");
        EndpointInventory.Stale(discovered).Should().BeEmpty("catalog entries must match a mapped endpoint; update them when a route changes");
        IsolationCatalog.Cases.OfType<ExemptCase>().Should().OnlyContain(c => !string.IsNullOrWhiteSpace(c.Reason));
        IsolationCatalog.Cases.GroupBy(c => c.Id).Should().OnlyContain(g => g.Count() == 1, "case names must be unique per endpoint");
    }

    [Fact]
    public void EndpointAddedWithoutIsolationCase_ShouldFailTheGuard()
    {
        // A fresh host (the shared one is already seeded) with one extra endpoint, the way a developer would add one.
        using var baseline = new SheetMusicWebAppFactory();
        using var extended = baseline.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IStartupFilter>(new ExtraEndpointStartupFilter())));

        var discovered = EndpointInventory.Discover(extended.Services);

        discovered.Should().Contain(ExtraEndpointStartupFilter.Key, "the probe endpoint must be discovered like any other");
        EndpointInventory.Uncovered(discovered).Should().Equal(ExtraEndpointStartupFilter.Key);
    }

    [Theory]
    [MemberData(nameof(ForeignIdCases))]
    public async Task OtherOrganizationsIds_ShouldBeNotFoundForEveryRole(string caseId)
    {
        var isolationCase = (ForeignIdCase)IsolationCatalog.Find(caseId);
        var failures = new List<string>();

        foreach (var (caller, target) in new[] { (fixture.OrgA, fixture.OrgB), (fixture.OrgB, fixture.OrgA) })
        {
            foreach (var user in caller.Users)
            {
                var client = CreateClient(user);
                var foreign = await SendAsync(isolationCase.Build, new CaseContext(fixture, client, caller, target));
                var ghost = await SendAsync(isolationCase.Build, new CaseContext(fixture, client, caller, fixture.Ghost));
                var who = $"{caller.Label} {user}";

                if (foreign.Status != ghost.Status)
                    failures.Add($"{who}: {(int)foreign.Status} for the other organization's id, but {(int)ghost.Status} for an id that doesn't exist (existence oracle)");
                if ((int)foreign.Status is >= 200 and < 300)
                    failures.Add($"{who}: {(int)foreign.Status} - reached the other organization's resource");
                // 403 is only acceptable when the endpoint is off-limits to this Admin whatever the id (ghost gets 403 too).
                if (user == caller.Admin && foreign.Status != HttpStatusCode.NotFound
                    && !(foreign.Status == HttpStatusCode.Forbidden && ghost.Status == HttpStatusCode.Forbidden))
                    failures.Add($"{who}: expected 404 for an organization Admin, got {(int)foreign.Status}");
                failures.AddRange(Leaks(foreign, target).Select(leak => $"{who}: {leak}"));
            }
        }

        await RemoveRowsNamedAfterOtherOrganizationAsync();
        failures.Should().BeEmpty(caseId);
        await OtherOrganizationsDataShouldBeIntactAsync(fixture.OrgA);
        await OtherOrganizationsDataShouldBeIntactAsync(fixture.OrgB);
    }

    [Theory]
    [MemberData(nameof(ListCases))]
    public async Task ListsAndSearches_ShouldOnlyContainTheCallersOrganization(string caseId)
    {
        var isolationCase = (ListCase)IsolationCatalog.Find(caseId);
        var failures = new List<string>();

        foreach (var (caller, target) in new[] { (fixture.OrgA, fixture.OrgB), (fixture.OrgB, fixture.OrgA) })
        {
            foreach (var user in caller.Users)
            {
                var response = await SendAsync(isolationCase.Build, new CaseContext(fixture, CreateClient(user), caller, target));
                var who = $"{caller.Label} {user}";

                if (response.Status is not (HttpStatusCode.OK or HttpStatusCode.Forbidden))
                    failures.Add($"{who}: unexpected {(int)response.Status}");
                failures.AddRange(Leaks(response, target).Select(leak => $"{who}: {leak}"));

                if (user == caller.Admin && isolationCase.OwnMarker is { } ownMarker)
                {
                    if (response.Status != HttpStatusCode.OK)
                        failures.Add($"{who}: an organization Admin must be able to list, got {(int)response.Status}");
                    else if (!response.Body.Contains(ownMarker(caller), StringComparison.OrdinalIgnoreCase))
                        failures.Add($"{who}: the caller's own row {ownMarker(caller)} is missing, so the case proves nothing");
                }
            }
        }

        failures.Should().BeEmpty(caseId);
    }

    [Theory]
    [MemberData(nameof(CreateCases))]
    public async Task CreatesWithOtherOrganizationsNames_ShouldSucceedAndLeaveItUntouched(string caseId)
    {
        var isolationCase = (CreateCase)IsolationCatalog.Find(caseId);
        var client = CreateClient(fixture.OrgA.Admin);

        var response = await SendAsync(isolationCase.Build, new CaseContext(fixture, client, fixture.OrgA, fixture.OrgB));
                await RemoveRowsNamedAfterOtherOrganizationAsync();

        ((int)response.Status).Should().BeInRange(200, 299, $"names are unique per organization, so org B's name must not block org A ({caseId}): {response.Body}");
        Leaks(response, fixture.OrgB).Should().BeEmpty(caseId);
        await OtherOrganizationsDataShouldBeIntactAsync(fixture.OrgB);
    }

    [Theory]
    [MemberData(nameof(CustomCases))]
    public async Task CustomCases_ShouldPass(string caseId) =>
        await ((CustomCase)IsolationCatalog.Find(caseId)).Run(fixture);

    private HttpClient CreateClient(RoleUser user)
        => fixture.CreateClient(user.User);

    private static async Task<Outcome> SendAsync(BuildRequest build, CaseContext context)
    {
        using var request = IsolationCatalog.WithApiVersion(await build(context));
        var requestText = request.RequestUri + (request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync());
        if (request.Headers.TryGetValues(ActiveBandScope.HeaderName, out var bandIds))
            requestText += string.Join(',', bandIds);
        using var response = await context.Client.SendAsync(request);
        return new Outcome(response.StatusCode, await response.Content.ReadAsStringAsync(), requestText);
    }

    /// <summary>The other organization's ids and names in the response, except those the caller sent itself.</summary>
    private static IEnumerable<string> Leaks(Outcome outcome, OrganizationWorld target) =>
        target.Markers
            .Where(marker => !outcome.RequestText.Contains(marker, StringComparison.OrdinalIgnoreCase)
                && !Uri.UnescapeDataString(outcome.RequestText).Contains(marker, StringComparison.OrdinalIgnoreCase))
            .Where(marker => outcome.Body.Contains(marker, StringComparison.OrdinalIgnoreCase))
            .Select(marker => $"response leaks '{marker}' of {target.Label}");

    /// <summary>
    /// Creating a row with the other organization's name is legal (names are unique per organization), but the row would then show
    /// up in later list cases as a false leak, so it is removed again.
    /// </summary>
    private async Task RemoveRowsNamedAfterOtherOrganizationAsync()
    {
        foreach (var (world, other) in new[] { (fixture.OrgA, fixture.OrgB), (fixture.OrgB, fixture.OrgA) })
        {
            using var scope = fixture.Factory.Services.CreateScope();
            await using var db = CrossOrganizationFixture.CreateDbContextFor(world, scope);
            db.SheetMusicSets.RemoveRange(await db.SheetMusicSets.Where(s => s.Title == other.SetTitle).ToListAsync());
            db.MusicParts.RemoveRange(await db.MusicParts.Where(p => p.Name == other.PartName).ToListAsync());
            db.Categories.RemoveRange(await db.Categories.Where(c => c.Name == other.CategoryName).ToListAsync());
            db.Projects.RemoveRange(await db.Projects.Where(p => p.Name == other.ProjectName).ToListAsync());
            await db.SaveChangesAsync();
        }
    }

    /// <summary>
    private async Task OtherOrganizationsDataShouldBeIntactAsync(OrganizationWorld world)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        await using var db = CrossOrganizationFixture.CreateDbContextFor(world, scope);

        (await db.SheetMusicSets.SingleAsync(s => s.Id == world.SetId)).Title.Should().Be(world.SetTitle);
        (await db.MusicParts.SingleAsync(p => p.Id == world.PartId)).Name.Should().Be(world.PartName);
        (await db.Categories.SingleAsync(c => c.Id == world.CategoryId)).Name.Should().Be(world.CategoryName);
        (await db.Projects.SingleAsync(p => p.Id == world.ProjectId)).Name.Should().Be(world.ProjectName);
        (await db.SheetMusicParts.CountAsync(p => p.SetId == world.SetId)).Should().Be(1);
        (await db.SheetMusicCategories.CountAsync(c => c.SheetMusicSetId == world.SetId)).Should().Be(1);
        (await db.ProjectSheetMusicSets.CountAsync(c => c.ProjectId == world.ProjectId)).Should().Be(1);
        (await db.MusicPartAliases.CountAsync(a => a.MusicPartId == world.PartId)).Should().Be(1);
        (await db.Memberships.CountAsync(m => m.UserId == world.TargetUser.User.Identifier)).Should().Be(1, "no role may be added or removed across organizations");
        var target = await db.Users.SingleAsync(u => u.Id == world.TargetUser.User.Identifier);
        target.Inactive.Should().BeFalse();
        target.DisplayName.Should().Be(world.TargetUser.User.Name);
    }

    private static TheoryData<string> CasesOf<T>() where T : IsolationCase
    {
        var data = new TheoryData<string>();
        foreach (var isolationCase in IsolationCatalog.Cases.OfType<T>())
            data.Add(isolationCase.Id);
        return data;
    }

    private sealed record Outcome(HttpStatusCode Status, string Body, string RequestText);

    /// <summary>Maps one endpoint that is deliberately missing from <see cref="IsolationCatalog"/>.</summary>
    private sealed class ExtraEndpointStartupFilter : IStartupFilter
    {
        public static readonly string Key = EndpointInventory.Key("GET", "isolation-guard/unlisted/{id}");

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseRouting();
            app.UseEndpoints(endpoints => endpoints.MapGet("isolation-guard/unlisted/{id}", (string id) => Results.Ok(id)));
        };
    }
}
