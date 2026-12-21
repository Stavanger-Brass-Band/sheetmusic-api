using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SheetMusic.Api.Migrations;

/// <summary>
/// Reconciles <c>Memberships</c> with <c>AspNetUserRoles</c> right before <c>Memberships</c> becomes the source of truth
/// (#507). While #493 was deployed, the old revision kept serving traffic and wrote only <c>AspNetUserRoles</c>, so the
/// two stores may have drifted:
///   1. SBB memberships with a mapped role (in the #493 mapping scope) that no <c>AspNetUserRoles</c> row backs are
///      deleted - the role was revoked by the old revision.
///   2. The #493 backfill is re-run, so a role granted by the old revision gets its membership.
/// Until this release every membership write was a dual-write, so a membership without a backing row can only be
/// drift. The mapping literals are duplicated from <c>CopyUserRolesToMemberships</c> on purpose.
/// <c>AspNetUserRoles</c> is left untouched as a read fallback until #515.
/// </summary>
public partial class _20261221121500_ReconcileUserRoleMemberships : Migration
{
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
        // One batch (the table variable only lives for the batch), inside EF's migration transaction.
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
    DECLARE @Message nvarchar(2048) = CONCAT(N'ReconcileUserRoleMemberships: AspNetUserRoles contains roles with no Membership mapping: ', @UnknownRoles, N'. Add them to the migration before re-running.');
    THROW 50507, @Message, 1;
END;

DELETE existing
FROM [Memberships] existing
INNER JOIN @RoleMap m
    ON m.[Role] = existing.[Role]
   AND (existing.[BandId] = m.[BandId] OR (existing.[BandId] IS NULL AND m.[BandId] IS NULL))
WHERE existing.[OrganizationId] = @OrganizationId
  AND NOT EXISTS (
    SELECT 1
    FROM [AspNetUserRoles] ur
    INNER JOIN [AspNetRoles] r ON r.[Id] = ur.[RoleId]
    WHERE ur.[UserId] = existing.[UserId] AND r.[NormalizedName] = m.[NormalizedName]);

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
        // Irreversible data reconcile: the deleted memberships were drift, and the inserted ones are backed by
        // AspNetUserRoles exactly like the #493 backfill, so there is nothing to undo.
    }
}
