using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Tenancy.CrossOrganization;

/// <summary>
/// Two organizations for the cross-organization isolation suite (#499):
/// <list type="bullet">
/// <item>Org A is Stavanger Brass Band with its two bands, SBB and SBB Ung.</item>
/// <item>Org B is another organization with one band.</item>
/// </list>
/// Each organization has a user in every role at every level (organization roles once, band roles per band), all
/// with explicit <see cref="Membership"/> rows only (AspNet roles fall back to SBB, which would blur the boundary), and
/// the same kind of data: sets, parts with aliases, categories, projects, musicians, part files and part search documents.
/// </summary>
public sealed class CrossOrganizationFixture : IAsyncLifetime
{
    public SheetMusicWebAppFactory Factory { get; } = new();

    public OrganizationWorld OrgA { get; private set; } = null!;
    public OrganizationWorld OrgB { get; private set; } = null!;

    /// <summary>Ids and names that were never seeded, to compare "other organization" with "does not exist".</summary>
    public OrganizationWorld Ghost { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var archiveNumber = Random.Shared.Next(10_000, 400_000);

        // Both organizations use the same archive numbers, so a lookup by archive number must pick the caller's own.
        OrgA = OrganizationWorld.Create($"IsoA{suffix}", TenantSeed.StavangerBrassBandOrganizationId, [TenantSeed.SbbBandId, TenantSeed.SbbUngBandId], archiveNumber);
        OrgB = OrganizationWorld.Create($"IsoB{suffix}", Guid.NewGuid(), [Guid.NewGuid()], archiveNumber);
        Ghost = OrganizationWorld.Create($"IsoGhost{suffix}", Guid.NewGuid(), [Guid.NewGuid()], archiveNumber + 500_000);

        _ = Factory.Server; // Starts the host, which creates the mocks and seeds the SBB organization.
        Factory.BlobMock.Setup(client => client.GetProfilePictureAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult<Stream>(new MemoryStream([1, 2, 3])));
        Factory.BlobMock.Setup(client => client.AddProfilePictureAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        Factory.BlobMock.Setup(client => client.DeleteProfilePictureAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        db.Organizations.Add(new Organization
        {
            Id = OrgB.OrganizationId,
            Name = $"Organization {OrgB.Label}",
            ShortName = OrgB.Label[..8],
            Slug = $"org-{OrgB.Label.ToLowerInvariant()}",
            Bands = [new Band { Id = OrgB.BandIds[0], Name = $"Band {OrgB.Label}", ShortName = OrgB.Label[..8] }]
        });
        await db.SaveChangesAsync();

        foreach (var world in new[] { OrgA, OrgB })
        {
            foreach (var user in world.Users)
            {
                (await userManager.CreateAsync(user.User.AsApplicationUser(), user.User.Password)).Succeeded.Should().BeTrue();
                db.Memberships.Add(new Membership
                {
                    Id = Guid.NewGuid(),
                    UserId = user.User.Identifier,
                    OrganizationId = world.OrganizationId,
                    BandId = user.BandId,
                    Role = user.Role
                });
            }

            world.Seed(db);
            Factory.FakeIndexAdmin.PartIndexItems.Add(new PartIndex { Id = world.PartId.ToString(), PartName = world.PartName, Aliases = [world.AliasName], OrganizationId = world.OrganizationId.ToString() });
        }

        await db.SaveChangesAsync();
    }

    public Task DisposeAsync()
    {
        Factory.Dispose();
        return Task.CompletedTask;
    }

    public HttpClient CreateClient(TestUser user) => Factory.CreateClientWithTestToken(user);

    /// <summary>A database context that sees exactly <paramref name="world"/>'s organization.</summary>
    public static SheetMusicContext CreateDbContextFor(OrganizationWorld world, IServiceScope scope) =>
        new(scope.ServiceProvider.GetRequiredService<DbContextOptions<SheetMusicContext>>(), TestTenant.For(world.OrganizationId));
}

/// <summary>A user with one membership: an organization role (<see cref="BandId"/> null) or a band role.</summary>
public sealed record RoleUser(string Role, Guid? BandId, TestUser User)
{
    public override string ToString() => BandId is null ? Role : $"{Role}@{BandId}";
}

/// <summary>One organization's users and archive. Every name contains <see cref="Label"/> so leaks are easy to spot.</summary>
public sealed record OrganizationWorld(
    string Label,
    Guid OrganizationId,
    IReadOnlyList<Guid> BandIds,
    int ArchiveNumber,
    Guid SetId,
    Guid UnplayedSetId,
    Guid PartId,
    Guid CategoryId,
    Guid ProjectId,
    Guid MusicianId,
    IReadOnlyList<RoleUser> Users)
{
    public string SetTitle => $"Set {Label}";
    public string PartName => $"Part {Label}";
    public string AliasName => $"Alias {Label}";
    public string CategoryName => $"Category {Label}";
    public string ProjectName => $"Project {Label}";

    public Guid BandId => BandIds[0];

    public RoleUser Admin => Users.Single(u => u.Role == Roles.Admin);

    /// <summary>The user other organizations try to manage: a Musikant in the first band.</summary>
    public RoleUser TargetUser => Users.First(u => u.Role == Roles.Musikant);

    public static OrganizationWorld Create(string label, Guid organizationId, Guid[] bandIds, int archiveNumber)
    {
        var users = new List<RoleUser>();
        foreach (var role in new[] { Roles.Admin, Roles.Noteansvarlig, Roles.Arkivleser })
            users.Add(new RoleUser(role, null, NewUser(label, role, "org")));
        for (var i = 0; i < bandIds.Length; i++)
        {
            foreach (var role in new[] { Roles.Musikant, Roles.Prosjektleder })
                users.Add(new RoleUser(role, bandIds[i], NewUser(label, role, $"band{i}")));
        }

        return new OrganizationWorld(label, organizationId, bandIds, archiveNumber, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), users);
    }

    private static TestUser NewUser(string label, string role, string level) => new()
    {
        Identifier = Guid.NewGuid(),
        Name = $"{role} {level} {label}",
        Email = $"{role}.{level}.{label}@isolation.test".ToLowerInvariant(),
        Password = "IntgTest123!"
    };

    public void Seed(SheetMusicContext db)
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
            Name = ProjectName,
            BandId = BandId,
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(30),
            SetConnections = [new ProjectSheetMusicSet { Id = Guid.NewGuid(), SheetMusicSetId = SetId }]
        });

        db.Musicians.Add(new Musician { Id = MusicianId, Name = TargetUser.User.Name, BandId = BandId, ApplicationUserId = TargetUser.User.Identifier });
        db.Add(new MusicianMusicPart { Id = Guid.NewGuid(), MusicianId = MusicianId, MusicPartId = PartId });
        db.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            OccurredAt = DateTimeOffset.UtcNow,
            ActorKind = AuditActorKind.User,
            ActorUserId = Admin.User.Identifier,
            Action = "set.created",
            TargetType = "set",
            TargetId = SetId,
            OrganizationId = OrganizationId,
            Outcome = AuditOutcome.Succeeded,
            TraceId = "seed"
        });
    }

    /// <summary>Every id and name of this organization; none may appear in another organization's responses.</summary>
    public IEnumerable<string> Markers =>
        new[] { OrganizationId, SetId, UnplayedSetId, PartId, CategoryId, ProjectId, MusicianId }
            .Concat(BandIds)
            .Concat(Users.Select(u => u.User.Identifier))
            .Select(id => id.ToString())
            .Append(Label);
}
