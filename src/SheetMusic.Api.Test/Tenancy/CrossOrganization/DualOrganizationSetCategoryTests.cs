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
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Tenancy.CrossOrganization;

/// <summary>
/// A user who is Admin in both organizations sees both catalogs, so the query filters don't keep categories apart: a set
/// may only be given categories of its own organization (#710).
/// </summary>
public class DualOrganizationSetCategoryTests(CrossOrganizationFixture fixture) : IClassFixture<CrossOrganizationFixture>
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task AssignOtherOrganizationsCategory_ShouldBeNotFoundAndAudited(bool setInOrgA, bool byName)
    {
        var (own, other) = setInOrgA ? (fixture.OrgA, fixture.OrgB) : (fixture.OrgB, fixture.OrgA);
        var (client, userId) = await CreateDualAdminClientAsync();
        var set = await AddSetAsync(own);
        var identifier = byName ? other.CategoryName : other.CategoryId.ToString();

        var response = await client.PostAsJsonAsync($"sheetmusic/sets/{set}/categories", new { CategoryIdentifier = identifier });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CategoriesOnSetAsync(set)).Should().BeEmpty();
        var audited = await WithDbAsync(db => db.AuditEvents.Where(e => e.ActorUserId == userId).ToListAsync());
        audited.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Action = "set.category.assigned",
            TargetType = "set",
            TargetId = (Guid?)set,
            OrganizationId = (Guid?)own.OrganizationId,
            Outcome = AuditOutcome.Refused,
            ReasonCode = "category-other-organization",
            RouteIds = $"categoryId={other.CategoryId}"
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CategoryNameInBothOrganizations_ShouldAssignAndRemoveTheSetsOwn(bool setInOrgA)
    {
        var (own, other) = setInOrgA ? (fixture.OrgA, fixture.OrgB) : (fixture.OrgB, fixture.OrgA);
        var (client, _) = await CreateDualAdminClientAsync();
        var set = await AddSetAsync(own);
        var name = $"Shared-{Guid.NewGuid():N}";
        // The other organization's category has the lower id, so an unscoped name lookup picks it.
        var middle = Guid.NewGuid().ToString()[9..23];
        var ownId = Guid.Parse($"e0000000-{middle}-e00000000000");
        await WithDbAsync(db =>
        {
            db.Categories.Add(new Category { Id = Guid.Parse($"10000000-{middle}-100000000000"), Name = name, OrganizationId = other.OrganizationId });
            db.Categories.Add(new Category { Id = ownId, Name = name, OrganizationId = own.OrganizationId });
            return db.SaveChangesAsync();
        });

        var assign = await client.PostAsJsonAsync($"sheetmusic/sets/{set}/categories", new { CategoryIdentifier = name });

        assign.StatusCode.Should().Be(HttpStatusCode.OK, await assign.Content.ReadAsStringAsync());
        (await CategoriesOnSetAsync(set)).Should().Equal(ownId);

        var remove = await client.DeleteAsync($"sheetmusic/sets/{set}/categories/{name}");

        remove.IsSuccessStatusCode.Should().BeTrue(await remove.Content.ReadAsStringAsync());
        (await CategoriesOnSetAsync(set)).Should().BeEmpty();
    }

    private async Task<(HttpClient Client, Guid UserId)> CreateDualAdminClientAsync()
    {
        var user = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Admin in both organizations",
            Email = $"dual-{Guid.NewGuid():N}@isolation.test",
            Password = "IntgTest123!"
        };
        using var scope = fixture.Factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        (await userManager.CreateAsync(user.AsApplicationUser(), user.Password)).Succeeded.Should().BeTrue();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        foreach (var world in new[] { fixture.OrgA, fixture.OrgB })
            db.Memberships.Add(new Membership { Id = Guid.NewGuid(), UserId = user.Identifier, OrganizationId = world.OrganizationId, Role = Roles.Admin });
        await db.SaveChangesAsync();

        return (fixture.CreateClient(user), user.Identifier);
    }

    private async Task<T> WithDbAsync<T>(Func<SheetMusicContext, Task<T>> action)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        await using var db = new SheetMusicContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<SheetMusicContext>>(),
            TestTenant.For(fixture.OrgA.OrganizationId, fixture.OrgB.OrganizationId));
        return await action(db);
    }

    private Task<Guid> AddSetAsync(OrganizationWorld world) => WithDbAsync(async db =>
    {
        var set = new SheetMusicSet(Random.Shared.Next(500_000, 900_000), $"Set-{Guid.NewGuid():N}") { Id = Guid.NewGuid(), OrganizationId = world.OrganizationId };
        db.SheetMusicSets.Add(set);
        await db.SaveChangesAsync();
        return set.Id;
    });

    private Task<List<Guid>> CategoriesOnSetAsync(Guid setId) => WithDbAsync(db =>
        db.SheetMusicCategories.Where(link => link.SheetMusicSetId == setId).Select(link => link.CategoryId).ToListAsync());
}
