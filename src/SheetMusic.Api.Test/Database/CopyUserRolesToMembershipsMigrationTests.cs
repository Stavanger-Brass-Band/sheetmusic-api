using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using SheetMusic.Api.Database;
using SheetMusic.Api.Migrations;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>
/// Runs the raw-SQL <c>CopyUserRolesToMemberships</c> migration (#493) against a real SQL Server: the in-memory
/// provider used by the API tests can't execute it, so idempotency, the fail-loud check and <c>Down</c> are only
/// provable here. Each test gets its own database migrated to just before the migration, then seeds Identity rows.
/// </summary>
[Collection(Collections.SqlServer)]
public class CopyUserRolesToMembershipsMigrationTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private const string MigrationId = "20261221102117_CopyUserRolesToMemberships";

    // Pinned literals, not TenantSeed: the migration hard-codes them and must keep matching the seeded rows.
    private static readonly Guid OrganizationId = new("08a9fb01-84fc-4e10-a95c-d352a9ff7a6f");
    private static readonly Guid SbbBandId = new("fab2a057-9d8e-4cd6-9f06-f57e999d8f4b");
    private static readonly Guid SbbUngBandId = new("682fc5b7-dd9c-4c35-8ad7-b2b46d387e77");

    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();

    private string PreviousMigrationId
    {
        get
        {
            var migrations = db.Database.GetMigrations().ToList();
            return migrations[migrations.IndexOf(MigrationId) - 1];
        }
    }

    public async Task InitializeAsync() => await db.Database.MigrateAsync(PreviousMigrationId);

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Fact]
    public async Task Up_ShouldCopyEveryUserRoleToMembership_MatchingRoleNamesCaseInsensitively_AndBeIdempotent()
    {
        // Role names in non-canonical casing; the migration must match on NormalizedName and write canonical names.
        var musikant = await UpsertRoleAsync("musikant");
        var prosjektleder = await UpsertRoleAsync("PROSJEKTLEDER");
        var arkivleser = await UpsertRoleAsync("Arkivleser");
        var noteansvarlig = await UpsertRoleAsync("NoteAnsvarlig");
        var admin = await UpsertRoleAsync("admin");

        var musician = await InsertUserAsync();
        var leader = await InsertUserAsync();
        await InsertUserAsync(); // no roles, so no memberships
        await AssignRoleAsync(musician, musikant);
        await AssignRoleAsync(musician, admin);
        await AssignRoleAsync(leader, prosjektleder);
        await AssignRoleAsync(leader, arkivleser);
        await AssignRoleAsync(leader, noteansvarlig);
        // Already written by the dual-write before the migration ran - must not be duplicated.
        await InsertMembershipAsync(musician, SbbBandId, "Musikant");

        await db.Database.MigrateAsync(MigrationId);

        // Record equality compares Role ordinally, so a copied "musikant" or "admin" would fail this.
        var expected = new[]
        {
            new MembershipRow(musician, OrganizationId, SbbBandId, "Musikant"),
            new MembershipRow(musician, OrganizationId, null, "Admin"),
            new MembershipRow(leader, OrganizationId, SbbBandId, "Prosjektleder"),
            new MembershipRow(leader, OrganizationId, null, "Arkivleser"),
            new MembershipRow(leader, OrganizationId, null, "Noteansvarlig"),
        };
        var afterFirstRun = await GetMembershipsAsync();
        afterFirstRun.Select(m => m.WithoutId()).Should().BeEquivalentTo(expected);

        await RunUpSqlAgainAsync();

        (await GetMembershipsAsync()).Should().BeEquivalentTo(afterFirstRun, "re-running Up must neither insert nor replace rows");
    }

    [Fact]
    public async Task Up_ShouldThrow50493_AndCopyNothing_WhenAUserHasARoleWithoutMapping()
    {
        var musikant = await UpsertRoleAsync("Musikant");
        var gjest = await UpsertRoleAsync("Gjest");
        var first = await InsertUserAsync();
        var second = await InsertUserAsync();
        await AssignRoleAsync(first, musikant);
        await AssignRoleAsync(first, gjest);
        await AssignRoleAsync(second, gjest);

        var act = () => db.Database.MigrateAsync(MigrationId);

        (await act.Should().ThrowAsync<SqlException>())
            .Which.Should().Match<SqlException>(e => e.Number == 50493 && e.Message.Contains("Gjest (2 users)"));
        (await GetMembershipsAsync()).Should().BeEmpty("the check runs before any insert");
        (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(MigrationId);
    }

    [Fact]
    public async Task Down_ShouldRemoveOnlyMembershipsBackedByAUserRole()
    {
        var musikant = await UpsertRoleAsync("Musikant");
        var admin = await UpsertRoleAsync("Admin");
        var musician = await InsertUserAsync();
        var other = await InsertUserAsync();
        await AssignRoleAsync(musician, musikant);
        await AssignRoleAsync(musician, admin);
        await AssignRoleAsync(other, musikant);
        await db.Database.MigrateAsync(MigrationId);

        // Created some other way than from AspNetUserRoles: a different band, and an org role with no user role.
        await InsertMembershipAsync(musician, SbbUngBandId, "Musikant");
        await InsertMembershipAsync(other, null, "Admin");

        await db.Database.MigrateAsync(PreviousMigrationId);

        (await GetMembershipsAsync()).Select(m => m.WithoutId()).Should().BeEquivalentTo(new[]
        {
            new MembershipRow(musician, OrganizationId, SbbUngBandId, "Musikant"),
            new MembershipRow(other, OrganizationId, null, "Admin"),
        });
        (await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM [AspNetUserRoles]").SingleAsync())
            .Should().Be(3, "Down must leave AspNetUserRoles untouched");
    }

    private async Task RunUpSqlAgainAsync()
    {
        var sql = new _20261221102117_CopyUserRolesToMemberships().UpOperations.OfType<SqlOperation>().Should().ContainSingle().Subject.Sql;
        await db.Database.ExecuteSqlRawAsync(sql);
    }

    /// <summary>Earlier migrations seed some roles but not all; insert or rename so the role has exactly this name.</summary>
    private async Task<Guid> UpsertRoleAsync(string name)
    {
        var normalized = name.ToUpperInvariant();
        await db.Database.ExecuteSqlAsync($@"
IF EXISTS (SELECT 1 FROM [AspNetRoles] WHERE [NormalizedName] = {normalized})
    UPDATE [AspNetRoles] SET [Name] = {name} WHERE [NormalizedName] = {normalized};
ELSE
    INSERT INTO [AspNetRoles] ([Id], [Name], [NormalizedName], [ConcurrencyStamp]) VALUES (NEWID(), {name}, {normalized}, CONVERT(nvarchar(36), NEWID()));");
        return await db.Database.SqlQuery<Guid>($"SELECT [Id] AS [Value] FROM [AspNetRoles] WHERE [NormalizedName] = {normalized}").SingleAsync();
    }

    private async Task<Guid> InsertUserAsync()
    {
        var id = Guid.NewGuid();
        var userName = $"{id:N}@user.com";
        await db.Database.ExecuteSqlAsync($@"
INSERT INTO [AspNetUsers] ([Id], [UserName], [NormalizedUserName], [Email], [NormalizedEmail], [EmailConfirmed], [Inactive],
    [PhoneNumberConfirmed], [TwoFactorEnabled], [LockoutEnabled], [AccessFailedCount])
VALUES ({id}, {userName}, {userName.ToUpperInvariant()}, {userName}, {userName.ToUpperInvariant()}, 0, 0, 0, 0, 0, 0);");
        return id;
    }

    private Task AssignRoleAsync(Guid userId, Guid roleId) =>
        db.Database.ExecuteSqlAsync($"INSERT INTO [AspNetUserRoles] ([UserId], [RoleId]) VALUES ({userId}, {roleId});");

    private Task InsertMembershipAsync(Guid userId, Guid? bandId, string role) =>
        db.Database.ExecuteSqlAsync($@"
INSERT INTO [Memberships] ([Id], [UserId], [OrganizationId], [BandId], [Role])
VALUES (NEWID(), {userId}, {OrganizationId}, {bandId}, {role});");

    // Raw SQL rather than db.Memberships: the current model may differ from the schema at this migration.
    private Task<List<MembershipRow>> GetMembershipsAsync() =>
        db.Database.SqlQuery<MembershipRow>($"SELECT [Id], [UserId], [OrganizationId], [BandId], [Role] FROM [Memberships]").ToListAsync();

    private sealed record MembershipRow(Guid UserId, Guid OrganizationId, Guid? BandId, string Role)
    {
        public Guid Id { get; init; }

        public MembershipRow WithoutId() => this with { Id = Guid.Empty };
    }
}
