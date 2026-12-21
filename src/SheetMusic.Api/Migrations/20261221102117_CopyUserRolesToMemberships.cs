using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SheetMusic.Api.Migrations;

/// <summary>
/// Copies every <c>AspNetUserRoles</c> row into <c>Memberships</c> (#493). Band roles (Musikant, Prosjektleder) go to
/// the SBB band, organization roles (Arkivleser, Noteansvarlig, Admin) to Stavanger Brass Band with <c>BandId = null</c>.
/// The same mapping lives in <c>RoleMembershipMapping</c>, which keeps both stores in sync afterwards; the literals are
/// duplicated here on purpose so this migration keeps doing the same thing if that class changes later.
/// <c>AspNetUserRoles</c> is left untouched as a fallback until #515.
/// </summary>
public partial class _20261221102117_CopyUserRolesToMemberships : Migration
{
    // Seeded by AddOrganizationBandMembership; see SheetMusic.Api.Database.TenantSeed.
    private const string RoleMap = @"
DECLARE @RoleMap TABLE ([NormalizedName] nvarchar(256) NOT NULL PRIMARY KEY, [Role] nvarchar(256) NOT NULL, [BandId] uniqueidentifier NULL);
INSERT INTO @RoleMap ([NormalizedName], [Role], [BandId]) VALUES
    (N'MUSIKANT',      N'Musikant',      'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b'),
    (N'PROSJEKTLEDER', N'Prosjektleder', 'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b'),
    (N'ARKIVLESER',    N'Arkivleser',    NULL),
    (N'NOTEANSVARLIG', N'Noteansvarlig', NULL),
    (N'ADMIN',         N'Admin',         NULL);
DECLARE @OrganizationId uniqueidentifier = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f';
";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // One batch, because the table variable only lives for the batch. Steps, all inside EF's migration transaction:
        //   1. Fail if any assigned role has no mapping - nothing is inserted, so no user is silently left without a role.
        //   2. Insert the missing memberships. NOT EXISTS makes a re-run (or a run after dual-writes) a no-op, and it
        //      matches the unique index (UserId, OrganizationId, BandId, Role) including NULL BandIds.
        // Roles are matched on NormalizedName and written with their canonical casing from the map.
        migrationBuilder.Sql(RoleMap + @"
DECLARE @UnknownRoles nvarchar(2000);
SELECT @UnknownRoles = STRING_AGG(CAST(CONCAT(ISNULL([Name], N'<null>'), N' (', [UserCount], N' users)') AS nvarchar(max)), N', ')
FROM (
    SELECT r.[Name], COUNT(*) AS [UserCount]
    FROM [AspNetUserRoles] ur
    INNER JOIN [AspNetRoles] r ON r.[Id] = ur.[RoleId]
    LEFT JOIN @RoleMap m ON m.[NormalizedName] = r.[NormalizedName]
    WHERE m.[NormalizedName] IS NULL
    GROUP BY r.[Name]
) unknown;

IF @UnknownRoles IS NOT NULL
BEGIN
    DECLARE @Message nvarchar(2048) = CONCAT(N'CopyUserRolesToMemberships: AspNetUserRoles contains roles with no Membership mapping: ', @UnknownRoles, N'. Add them to the migration and RoleMembershipMapping before re-running.');
    THROW 50493, @Message, 1;
END;

INSERT INTO [Memberships] ([Id], [UserId], [OrganizationId], [BandId], [Role])
SELECT NEWID(), ur.[UserId], @OrganizationId, m.[BandId], m.[Role]
FROM [AspNetUserRoles] ur
INNER JOIN [AspNetRoles] r ON r.[Id] = ur.[RoleId]
INNER JOIN @RoleMap m ON m.[NormalizedName] = r.[NormalizedName]
WHERE NOT EXISTS (
    SELECT 1 FROM [Memberships] existing
    WHERE existing.[UserId] = ur.[UserId]
      AND existing.[OrganizationId] = @OrganizationId
      AND (existing.[BandId] = m.[BandId] OR (existing.[BandId] IS NULL AND m.[BandId] IS NULL))
      AND existing.[Role] = m.[Role]);");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Deletes only memberships this migration (or the dual-write that mirrors it) could have produced: mapped role,
        // Stavanger Brass Band scope, and still backed by an AspNetUserRoles row. AspNetUserRoles is untouched and
        // remains the source of truth, so re-applying Up restores exactly these rows. Memberships with no matching
        // AspNetUserRoles row were created some other way and are kept.
        migrationBuilder.Sql(RoleMap + @"
DELETE existing
FROM [Memberships] existing
INNER JOIN @RoleMap m
    ON m.[Role] = existing.[Role]
   AND (existing.[BandId] = m.[BandId] OR (existing.[BandId] IS NULL AND m.[BandId] IS NULL))
WHERE existing.[OrganizationId] = @OrganizationId
  AND EXISTS (
    SELECT 1
    FROM [AspNetUserRoles] ur
    INNER JOIN [AspNetRoles] r ON r.[Id] = ur.[RoleId]
    WHERE ur.[UserId] = existing.[UserId] AND r.[NormalizedName] = m.[NormalizedName]);");
    }
}
