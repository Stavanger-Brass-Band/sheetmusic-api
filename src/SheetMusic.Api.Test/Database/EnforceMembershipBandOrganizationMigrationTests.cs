using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>
/// Runs the <c>EnforceMembershipBandOrganization</c> migration (#497) against a real SQL Server: the composite FK and
/// the fail-loud pre-check only exist on the real engine. Each test gets its own database migrated to just before it.
/// </summary>
[Collection(Collections.SqlServer)]
public class EnforceMembershipBandOrganizationMigrationTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private const string MigrationId = "20261221113122_EnforceMembershipBandOrganization";
    private const int ForeignKeyViolation = 547;

    // Pinned literals, not TenantSeed: seeded by AddOrganizationBandMembership.
    private static readonly Guid SbbOrganizationId = new("08a9fb01-84fc-4e10-a95c-d352a9ff7a6f");
    private static readonly Guid SbbBandId = new("fab2a057-9d8e-4cd6-9f06-f57e999d8f4b");

    private readonly Guid otherOrganizationId = Guid.NewGuid();
    private readonly Guid otherBandId = Guid.NewGuid();
    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();

    private string PreviousMigrationId
    {
        get
        {
            var migrations = db.Database.GetMigrations().ToList();
            return migrations[migrations.IndexOf(MigrationId) - 1];
        }
    }

    public async Task InitializeAsync()
    {
        await db.Database.MigrateAsync(PreviousMigrationId);
        await db.Database.ExecuteSqlAsync($@"
INSERT INTO [Organizations] ([Id], [Name], [ShortName], [Slug], [Inactive]) VALUES ({otherOrganizationId}, N'Other', N'O', {otherOrganizationId.ToString("N")}, 0);
INSERT INTO [Bands] ([Id], [OrganizationId], [Name], [ShortName], [SortOrder], [Inactive]) VALUES ({otherBandId}, {otherOrganizationId}, N'Other band', N'OB', 0, 0);");
    }

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Fact]
    public async Task AfterUp_ShouldRejectMembershipWithBandFromAnotherOrganization_AndAcceptConsistentOrOrganizationWideOnes()
    {
        await db.Database.MigrateAsync(MigrationId);
        var userId = await InsertUserAsync();

        await InsertMembershipAsync(userId, SbbOrganizationId, SbbBandId, "Musikant");
        await InsertMembershipAsync(userId, SbbOrganizationId, null, "Admin");
        await InsertMembershipAsync(userId, otherOrganizationId, otherBandId, "Musikant");

        var act = () => InsertMembershipAsync(userId, SbbOrganizationId, otherBandId, "Prosjektleder");

        (await act.Should().ThrowAsync<SqlException>())
            .Which.Should().Match<SqlException>(e => e.Number == ForeignKeyViolation && e.Message.Contains("FK_Memberships_Bands_BandId_OrganizationId"));
        (await CountMembershipsAsync()).Should().Be(3);
    }

    [Fact]
    public async Task Up_ShouldThrow50497_AndLeaveSchemaUnchanged_WhenAMembershipPointsAtABandInAnotherOrganization()
    {
        var userId = await InsertUserAsync();
        await InsertMembershipAsync(userId, SbbOrganizationId, otherBandId, "Musikant");

        var act = () => db.Database.MigrateAsync(MigrationId);

        (await act.Should().ThrowAsync<SqlException>())
            .Which.Should().Match<SqlException>(e => e.Number == 50497 && e.Message.Contains(otherBandId.ToString(), StringComparison.OrdinalIgnoreCase));
        (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(MigrationId);
        (await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.foreign_keys WHERE [name] = N'FK_Memberships_Bands_BandId'").SingleAsync())
            .Should().Be(1, "the old FK must survive a failed migration");
    }

    [Fact]
    public async Task Down_ShouldRestoreSingleColumnForeignKey()
    {
        await db.Database.MigrateAsync(MigrationId);
        await db.Database.MigrateAsync(PreviousMigrationId);
        var userId = await InsertUserAsync();

        await InsertMembershipAsync(userId, SbbOrganizationId, otherBandId, "Musikant");
        var act = () => InsertMembershipAsync(userId, SbbOrganizationId, Guid.NewGuid(), "Musikant");

        (await act.Should().ThrowAsync<SqlException>())
            .Which.Should().Match<SqlException>(e => e.Number == ForeignKeyViolation && e.Message.Contains("FK_Memberships_Bands_BandId"));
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

    private Task InsertMembershipAsync(Guid userId, Guid organizationId, Guid? bandId, string role) =>
        db.Database.ExecuteSqlAsync($@"
INSERT INTO [Memberships] ([Id], [UserId], [OrganizationId], [BandId], [Role])
VALUES (NEWID(), {userId}, {organizationId}, {bandId}, {role});");

    private Task<int> CountMembershipsAsync() =>
        db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM [Memberships]").SingleAsync();
}
