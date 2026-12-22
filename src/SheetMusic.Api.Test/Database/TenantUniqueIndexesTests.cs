using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Parts.Commands;
using SheetMusic.Api.Parts.Errors;
using SheetMusic.Api.Sets.Commands;
using SheetMusic.Api.Sets.Errors;
using SheetMusic.Api.Sets.RequestModels;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>
/// Per-tenant unique indexes and required owner columns from <c>MakeTenantColumnsRequired</c> (#495). The in-memory
/// provider used by the API tests enforces neither, so these run against a real SQL Server. The context has no tenant,
/// so the assertions read across organizations with <c>IgnoreQueryFilters</c> (#498).
/// </summary>
[Collection(Collections.SqlServer)]
public class TenantUniqueIndexesTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private const string MigrationId = "20261221110417_MakeTenantColumnsRequired";

    private static readonly Guid SbbOrganizationId = TenantSeed.StavangerBrassBandOrganizationId;
    private readonly Guid otherOrganizationId = Guid.NewGuid();
    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();

    public async Task InitializeAsync() => await db.Database.MigrateAsync();

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Fact]
    public async Task SheetMusicSet_ArchiveNumber_ShouldBeUniquePerOrganization()
    {
        await AddOtherOrganizationAsync();
        await SaveAsync(new SheetMusicSet(42, "Original") { OrganizationId = SbbOrganizationId });

        await SaveAsync(new SheetMusicSet(42, "Other organization") { OrganizationId = otherOrganizationId });
        var duplicate = () => SaveAsync(new SheetMusicSet(42, "Duplicate") { OrganizationId = SbbOrganizationId });

        await duplicate.Should().ThrowAsync<DbUpdateException>();
        (await db.SheetMusicSets.IgnoreQueryFilters().CountAsync(s => s.ArchiveNumber == 42)).Should().Be(2);
    }

    [Fact]
    public async Task MusicPart_Name_ShouldBeUniquePerOrganization()
    {
        await AddOtherOrganizationAsync();
        await SaveAsync(NewPart("Kornett 1", SbbOrganizationId));

        await SaveAsync(NewPart("Kornett 1", otherOrganizationId));
        var duplicate = () => SaveAsync(NewPart("kornett 1", SbbOrganizationId));

        await duplicate.Should().ThrowAsync<DbUpdateException>("the column collation is case-insensitive, like the #494 duplicate check");
        (await db.MusicParts.IgnoreQueryFilters().CountAsync(p => p.Name == "Kornett 1")).Should().Be(2);
    }

    [Fact]
    public async Task Category_Name_ShouldBeUniquePerOrganization_ButAllowSeveralWithoutName()
    {
        await AddOtherOrganizationAsync();
        await SaveAsync(NewCategory("Marsj", SbbOrganizationId), NewCategory(null, SbbOrganizationId));

        await SaveAsync(NewCategory("Marsj", otherOrganizationId), NewCategory(null, SbbOrganizationId));
        var duplicate = () => SaveAsync(NewCategory("Marsj", SbbOrganizationId));

        await duplicate.Should().ThrowAsync<DbUpdateException>();
        (await db.Categories.IgnoreQueryFilters().CountAsync(c => c.Name == "Marsj")).Should().Be(2);
    }

    [Fact]
    public async Task Musician_ShouldAllowSameUserInTwoBands_ButNotTwiceInOneBand()
    {
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = $"{Guid.NewGuid():N}@user.com" };
        await SaveAsync(user);
        await SaveAsync(NewMusician(user.Id, TenantSeed.SbbBandId));

        await SaveAsync(NewMusician(user.Id, TenantSeed.SbbUngBandId));
        var duplicate = () => SaveAsync(NewMusician(user.Id, TenantSeed.SbbBandId));

        await duplicate.Should().ThrowAsync<DbUpdateException>();
        (await db.Musicians.IgnoreQueryFilters().Where(m => m.ApplicationUserId == user.Id).Select(m => m.BandId).ToListAsync())
            .Should().BeEquivalentTo([TenantSeed.SbbBandId, TenantSeed.SbbUngBandId]);
    }

    [Fact]
    public async Task Migration_ShouldThrow50495_AndChangeNothing_WhenDuplicatesOrNullOwnersRemain()
    {
        var migrations = db.Database.GetMigrations().ToList();
        await db.Database.MigrateAsync(migrations[migrations.IndexOf(MigrationId) - 1]);
        await db.Database.ExecuteSqlAsync($@"
INSERT INTO [MusicParts] ([Id], [Name], [SortOrder], [Indexable], [AlwaysDisplay], [IsScore], [OrganizationId])
VALUES (NEWID(), N'Tuba', 1, 1, 0, 0, {SbbOrganizationId}), (NEWID(), N'TUBA', 2, 1, 0, 0, {SbbOrganizationId});
INSERT INTO [SheetMusicSets] ([Id], [ArchiveNumber], [Title], [OrganizationId]) VALUES (NEWID(), 1, N'Unowned', NULL);");

        var act = () => db.Database.MigrateAsync(MigrationId);

        (await act.Should().ThrowAsync<SqlException>()).Which.Should().Match<SqlException>(e =>
            e.Number == 50495
            && e.Message.Contains("SheetMusicSets.OrganizationId is NULL in 1 rows")
            && e.Message.Contains("MusicParts has 1 duplicate (OrganizationId, Name) groups"));
        (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(MigrationId);
        (await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM [MusicParts] WHERE [Name] = N'tuba'").SingleAsync()).Should().Be(2);
        (await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM [SheetMusicSets] WHERE [OrganizationId] IS NULL").SingleAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Down_ShouldRefuse_WhileAUserIsAMusicianInTwoBands_AndSucceedOnceResolved()
    {
        var migrations = db.Database.GetMigrations().ToList();
        var previousMigrationId = migrations[migrations.IndexOf(MigrationId) - 1];
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = $"{Guid.NewGuid():N}@user.com" };
        var secondBand = NewMusician(user.Id, TenantSeed.SbbUngBandId);
        await SaveAsync(user, NewMusician(user.Id, TenantSeed.SbbBandId), secondBand);

        var act = () => db.Database.MigrateAsync(previousMigrationId);

        (await act.Should().ThrowAsync<SqlException>()).Which.Number.Should().Be(50495);
        (await db.Database.GetAppliedMigrationsAsync()).Should().Contain(MigrationId);

        await db.Database.ExecuteSqlAsync($"DELETE FROM [Musicians] WHERE [Id] = {secondBand.Id}");
        await db.Database.MigrateAsync(previousMigrationId);

        (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(MigrationId);
    }

    [Fact]
    public async Task AddSet_ShouldAllocateNextFreeArchiveNumberInOwnOrganization_WhenConcurrentCreateTakesTheNumber()
    {
        await AddOtherOrganizationAsync();
        await SaveAsync(new SheetMusicSet(50, "Other organization") { OrganizationId = otherOrganizationId }, new SheetMusicSet(1, "First") { OrganizationId = SbbOrganizationId });
        await using var racingDb = CreateContextThatRacesWith(new SheetMusicSet(2, "Concurrent") { OrganizationId = SbbOrganizationId });

        await new AddSet.Handler(racingDb, SbbBandScope(), TestAuditLog.For(racingDb)).Handle(new AddSet(new SetRequest { Title = "Allocated" }), default);

        (await db.SheetMusicSets.IgnoreQueryFilters().Where(s => s.OrganizationId == SbbOrganizationId).OrderBy(s => s.ArchiveNumber).Select(s => s.ArchiveNumber).ToListAsync())
            .Should().Equal(1, 2, 3);
        (await db.SheetMusicSets.IgnoreQueryFilters().SingleAsync(s => s.Title == "Allocated")).ArchiveNumber.Should().Be(3);
    }

    [Fact]
    public async Task AddSet_ShouldThrowArchiveNumberOccupied_WhenConcurrentCreateTakesExplicitNumber()
    {
        await using var racingDb = CreateContextThatRacesWith(new SheetMusicSet(7, "Concurrent") { OrganizationId = SbbOrganizationId });

        var act = () => new AddSet.Handler(racingDb, SbbBandScope(), TestAuditLog.For(racingDb)).Handle(new AddSet(new SetRequest { Title = "Explicit", ArchiveNumber = 7 }), default);

        await act.Should().ThrowAsync<ArchiveNumberOccupiedError>();
    }

    [Fact]
    public async Task UpdateSetMetadata_ShouldThrowArchiveNumberOccupied_WhenConcurrentWriteTakesTheNumber()
    {
        var set = new SheetMusicSet(1, "Existing") { OrganizationId = SbbOrganizationId };
        await SaveAsync(set);
        await using var racingDb = CreateContextThatRacesWith(new SheetMusicSet(8, "Concurrent") { OrganizationId = SbbOrganizationId });

        var act = () => new UpdateSetMetadata.Handler(racingDb, TestAuditLog.For(racingDb)).Handle(new UpdateSetMetadata(set.Id, new SetRequest { Title = "Existing", ArchiveNumber = 8 }), default);

        await act.Should().ThrowAsync<ArchiveNumberOccupiedError>();
    }

    [Fact]
    public async Task AddPart_ShouldThrowPartAlreadyExists_WhenConcurrentCreateTakesTheName()
    {
        await using var racingDb = CreateContextThatRacesWith(NewPart("Baryton", SbbOrganizationId));

        var act = () => new AddPart.Handler(racingDb, SbbBandScope(), IndexUpdater(racingDb), TestAuditLog.For(racingDb)).Handle(new AddPart("Baryton", 1, true, false, false, null), default);

        await act.Should().ThrowAsync<PartAlreadyExistsError>();
        (await db.AuditEvents.IgnoreQueryFilters().CountAsync()).Should().Be(0, "the event rolls back with the rejected insert");
    }

    [Fact]
    public async Task UpdatePart_ShouldThrowPartAlreadyExists_WhenConcurrentCreateTakesTheName()
    {
        var part = NewPart("Euphonium", SbbOrganizationId);
        await SaveAsync(part);
        await using var racingDb = CreateContextThatRacesWith(NewPart("Baryton", SbbOrganizationId));

        var act = () => new UpdatePart.Handler(racingDb, IndexUpdater(racingDb), TestAuditLog.For(racingDb)).Handle(new UpdatePart(part.Id, "Baryton", 1, true, false, false, null), default);

        await act.Should().ThrowAsync<PartAlreadyExistsError>();
    }

    [Fact]
    public async Task AddCategory_ShouldThrowCategoryAlreadyExists_WhenConcurrentCreateTakesTheName()
    {
        await using var racingDb = CreateContextThatRacesWith(NewCategory("Hymne", SbbOrganizationId));

        var act = () => new AddCategory.Handler(racingDb, SbbBandScope(), TestAuditLog.For(racingDb)).Handle(new AddCategory("Hymne", false), default);

        await act.Should().ThrowAsync<CategoryAlreadyExistsError>();
    }

    [Fact]
    public async Task UpdateCategory_ShouldThrowCategoryAlreadyExists_WhenConcurrentCreateTakesTheName()
    {
        var category = NewCategory("Konsert", SbbOrganizationId);
        await SaveAsync(category);
        await using var racingDb = CreateContextThatRacesWith(NewCategory("Hymne", SbbOrganizationId));

        var act = () => new UpdateCategory.Handler(racingDb, TestAuditLog.For(racingDb)).Handle(new UpdateCategory(category.Id, new CategoryRequest { Name = "Hymne" }), default);

        await act.Should().ThrowAsync<CategoryAlreadyExistsError>();
    }

    private static PartIndexUpdater IndexUpdater(SheetMusicContext context) =>
        new(context, new FakeIndexAdminService(), NullLogger<PartIndexUpdater>.Instance);

    private ActiveBandScope SbbBandScope() => new(new HttpContextAccessor { HttpContext = new DefaultHttpContext() }, TestTenant.For(SbbOrganizationId), db);

    /// <summary>
    /// A context whose first save is preceded by <paramref name="concurrentEntity"/> being committed through another
    /// connection, i.e. a concurrent request that wins the race after the handler's duplicate check has passed.
    /// </summary>
    private SheetMusicContext CreateContextThatRacesWith(object concurrentEntity)
    {
        var options = new DbContextOptionsBuilder<SheetMusicContext>()
            .UseSqlServer(db.Database.GetConnectionString())
            .AddInterceptors(new ConcurrentSaveInterceptor(() => SaveAsync(concurrentEntity)))
            .Options;

        return new SheetMusicContext(options, TestTenant.For(SbbOrganizationId));
    }

    private sealed class ConcurrentSaveInterceptor(Func<Task> concurrentSave) : SaveChangesInterceptor
    {
        private bool hasRun;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!hasRun)
            {
                hasRun = true;
                await concurrentSave();
            }

            return result;
        }
    }

    private async Task AddOtherOrganizationAsync() =>
        await SaveAsync(new Organization { Id = otherOrganizationId, Name = "Other Brass Band", ShortName = "OBB", Slug = $"obb-{otherOrganizationId:N}" });

    /// <summary>Saves in its own unit of work so a rejected insert doesn't stay tracked and fail the next save.</summary>
    private async Task SaveAsync(params object[] entities)
    {
        try
        {
            db.AddRange(entities);
            await db.SaveChangesAsync();
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private static MusicPart NewPart(string name, Guid organizationId) =>
        new() { Id = Guid.NewGuid(), Name = name, OrganizationId = organizationId };

    private static Category NewCategory(string? name, Guid organizationId) =>
        new() { Id = Guid.NewGuid(), Name = name, OrganizationId = organizationId };

    private static Musician NewMusician(Guid userId, Guid bandId) =>
        new() { Id = Guid.NewGuid(), Name = "Musician", ApplicationUserId = userId, BandId = bandId };
}
