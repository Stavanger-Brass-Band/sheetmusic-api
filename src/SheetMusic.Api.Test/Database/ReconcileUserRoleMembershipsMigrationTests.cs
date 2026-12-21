using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>
/// The <c>ReconcileUserRoleMemberships</c> migration (#507) closes the drift window from deploying #493: unbacked SBB
/// memberships in the mapping scope are deleted, missing ones are backfilled, everything else is kept.
/// </summary>
[Collection(Collections.SqlServer)]
public class ReconcileUserRoleMembershipsMigrationTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private const string MigrationId = "20261221121500_ReconcileUserRoleMemberships";

    private static readonly Guid OrganizationId = new("08a9fb01-84fc-4e10-a95c-d352a9ff7a6f");
    private static readonly Guid SbbBandId = new("fab2a057-9d8e-4cd6-9f06-f57e999d8f4b");
    private static readonly Guid SbbUngBandId = new("682fc5b7-dd9c-4c35-8ad7-b2b46d387e77");

    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();

    public async Task InitializeAsync()
    {
        var migrations = db.Database.GetMigrations().ToList();
        await db.Database.MigrateAsync(migrations[migrations.IndexOf(MigrationId) - 1]);
    }

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Fact]
    public async Task Up_ShouldDeleteUnbackedSbbMemberships_AndBackfillMissingOnes()
    {
        var musikant = await RoleIdAsync("Musikant");
        var admin = await RoleIdAsync("Admin");
        var revoked = await InsertUserAsync();
        var granted = await InsertUserAsync();
        var kept = await InsertUserAsync();

        // Revoked by the old revision: membership left, user role gone.
        await InsertMembershipAsync(revoked, SbbBandId, "Musikant");
        await InsertMembershipAsync(revoked, null, "Admin");
        // Granted by the old revision: user role, no membership.
        await AssignRoleAsync(granted, admin);
        // In sync, plus a membership outside the #493 mapping scope (SBB Ung), which is never drift.
        await AssignRoleAsync(kept, musikant);
        await InsertMembershipAsync(kept, SbbBandId, "Musikant");
        await InsertMembershipAsync(kept, SbbUngBandId, "Musikant");

        await db.Database.MigrateAsync(MigrationId);

        var memberships = await db.Database
            .SqlQuery<MembershipRow>($"SELECT [UserId], [OrganizationId], [BandId], [Role] FROM [Memberships]")
            .ToListAsync();
        memberships.Should().BeEquivalentTo(new[]
        {
            new MembershipRow(granted, OrganizationId, null, "Admin"),
            new MembershipRow(kept, OrganizationId, SbbBandId, "Musikant"),
            new MembershipRow(kept, OrganizationId, SbbUngBandId, "Musikant"),
        });
    }

    private async Task<Guid> RoleIdAsync(string name)
    {
        var normalized = name.ToUpperInvariant();
        await db.Database.ExecuteSqlAsync($@"
IF NOT EXISTS (SELECT 1 FROM [AspNetRoles] WHERE [NormalizedName] = {normalized})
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

    private sealed record MembershipRow(Guid UserId, Guid OrganizationId, Guid? BandId, string Role);
}
