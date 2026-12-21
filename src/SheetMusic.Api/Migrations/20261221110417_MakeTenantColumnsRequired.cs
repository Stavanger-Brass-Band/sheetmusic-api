using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SheetMusic.Api.Migrations;

/// <summary>
/// Makes the tenant owner columns from #492 required and enforces per-tenant uniqueness (#495):
/// <c>SheetMusicSets (OrganizationId, ArchiveNumber)</c>, <c>MusicParts (OrganizationId, Name)</c>,
/// <c>Categories (OrganizationId, Name)</c> and <c>Musicians (BandId, ApplicationUserId)</c>, which replaces the
/// global unique index on <c>Musicians.ApplicationUserId</c> so one user can be a musician in several bands.
/// <c>Name</c> becomes <c>nvarchar(200)</c> because <c>nvarchar(max)</c> cannot be an index key.
/// The guard runs first and throws 50495 instead of changing data, so leftover NULL owners, duplicates or
/// over-long names stop the migration with a readable message (see docs/runbooks/494-duplicate-cleanup.md).
/// </summary>
public partial class _20261221110417_MakeTenantColumnsRequired : Migration
{
    // Same collation as the unique indexes (GROUP BY on the raw columns) and the same IS NOT NULL filters,
    // so this reports exactly what CREATE UNIQUE INDEX / ALTER COLUMN would reject.
    private const string UpGuard = @"
DECLARE @Problems nvarchar(max) = N'';

SELECT @Problems += CONCAT(N'SheetMusicSets.OrganizationId is NULL in ', COUNT(*), N' rows; ') FROM [SheetMusicSets] WHERE [OrganizationId] IS NULL HAVING COUNT(*) > 0;
SELECT @Problems += CONCAT(N'MusicParts.OrganizationId is NULL in ', COUNT(*), N' rows; ') FROM [MusicParts] WHERE [OrganizationId] IS NULL HAVING COUNT(*) > 0;
SELECT @Problems += CONCAT(N'Categories.OrganizationId is NULL in ', COUNT(*), N' rows; ') FROM [Categories] WHERE [OrganizationId] IS NULL HAVING COUNT(*) > 0;
SELECT @Problems += CONCAT(N'Projects.BandId is NULL in ', COUNT(*), N' rows; ') FROM [Projects] WHERE [BandId] IS NULL HAVING COUNT(*) > 0;
SELECT @Problems += CONCAT(N'Musicians.BandId is NULL in ', COUNT(*), N' rows; ') FROM [Musicians] WHERE [BandId] IS NULL HAVING COUNT(*) > 0;

SELECT @Problems += CONCAT(N'SheetMusicSets has ', COUNT(*), N' duplicate (OrganizationId, ArchiveNumber) groups; ')
FROM (SELECT 1 AS [x] FROM [SheetMusicSets] GROUP BY [OrganizationId], [ArchiveNumber] HAVING COUNT(*) > 1) d HAVING COUNT(*) > 0;
SELECT @Problems += CONCAT(N'MusicParts has ', COUNT(*), N' duplicate (OrganizationId, Name) groups; ')
FROM (SELECT 1 AS [x] FROM [MusicParts] GROUP BY [OrganizationId], [Name] HAVING COUNT(*) > 1) d HAVING COUNT(*) > 0;
SELECT @Problems += CONCAT(N'Categories has ', COUNT(*), N' duplicate (OrganizationId, Name) groups; ')
FROM (SELECT 1 AS [x] FROM [Categories] WHERE [Name] IS NOT NULL GROUP BY [OrganizationId], [Name] HAVING COUNT(*) > 1) d HAVING COUNT(*) > 0;
SELECT @Problems += CONCAT(N'Musicians has ', COUNT(*), N' duplicate (BandId, ApplicationUserId) groups; ')
FROM (SELECT 1 AS [x] FROM [Musicians] WHERE [ApplicationUserId] IS NOT NULL GROUP BY [BandId], [ApplicationUserId] HAVING COUNT(*) > 1) d HAVING COUNT(*) > 0;

SELECT @Problems += CONCAT(N'MusicParts.Name is longer than 200 characters in ', COUNT(*), N' rows; ') FROM [MusicParts] WHERE DATALENGTH([Name]) > 400 HAVING COUNT(*) > 0;
SELECT @Problems += CONCAT(N'Categories.Name is longer than 200 characters in ', COUNT(*), N' rows; ') FROM [Categories] WHERE DATALENGTH([Name]) > 400 HAVING COUNT(*) > 0;

IF @Problems <> N''
BEGIN
    DECLARE @Message nvarchar(2048) = LEFT(CONCAT(N'MakeTenantColumnsRequired: data must be cleaned up before tenant columns can be required: ', @Problems,
        N'Run scripts/data-quality/494-find-duplicate-unique-keys.sql and follow docs/runbooks/494-duplicate-cleanup.md. No data was changed.'), 2048);
    THROW 50495, @Message, 1;
END;";

    // The old global unique index on Musicians.ApplicationUserId cannot come back while a user has musicians in two bands.
    private const string DownGuard = @"
DECLARE @Users int = (SELECT COUNT(*) FROM (SELECT 1 AS [x] FROM [Musicians] WHERE [ApplicationUserId] IS NOT NULL GROUP BY [ApplicationUserId] HAVING COUNT(*) > 1) d);
IF @Users > 0
BEGIN
    DECLARE @Message nvarchar(2048) = CONCAT(N'MakeTenantColumnsRequired (Down): ', @Users,
        N' users have a Musician row in more than one band, so the unique index on Musicians.ApplicationUserId cannot be restored. Remove the extra Musician rows first. No data was changed.');
    THROW 50495, @Message, 1;
END;";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpGuard);

        migrationBuilder.DropIndex(
            name: "IX_SheetMusicSets_OrganizationId",
            table: "SheetMusicSets");

        migrationBuilder.DropIndex(
            name: "IX_MusicParts_OrganizationId",
            table: "MusicParts");

        migrationBuilder.DropIndex(
            name: "IX_Musicians_ApplicationUserId",
            table: "Musicians");

        migrationBuilder.DropIndex(
            name: "IX_Musicians_BandId",
            table: "Musicians");

        migrationBuilder.DropIndex(
            name: "IX_Categories_OrganizationId",
            table: "Categories");

        migrationBuilder.AlterColumn<Guid>(
            name: "OrganizationId",
            table: "SheetMusicSets",
            type: "uniqueidentifier",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier",
            oldNullable: true);

        migrationBuilder.AlterColumn<Guid>(
            name: "BandId",
            table: "Projects",
            type: "uniqueidentifier",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier",
            oldNullable: true);

        migrationBuilder.AlterColumn<Guid>(
            name: "OrganizationId",
            table: "MusicParts",
            type: "uniqueidentifier",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier",
            oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "Name",
            table: "MusicParts",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)");

        migrationBuilder.AlterColumn<Guid>(
            name: "BandId",
            table: "Musicians",
            type: "uniqueidentifier",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier",
            oldNullable: true);

        migrationBuilder.AlterColumn<Guid>(
            name: "OrganizationId",
            table: "Categories",
            type: "uniqueidentifier",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier",
            oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "Name",
            table: "Categories",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)",
            oldNullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_SheetMusicSets_OrganizationId_ArchiveNumber",
            table: "SheetMusicSets",
            columns: new[] { "OrganizationId", "ArchiveNumber" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_MusicParts_OrganizationId_Name",
            table: "MusicParts",
            columns: new[] { "OrganizationId", "Name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Musicians_ApplicationUserId",
            table: "Musicians",
            column: "ApplicationUserId");

        migrationBuilder.CreateIndex(
            name: "IX_Musicians_BandId_ApplicationUserId",
            table: "Musicians",
            columns: new[] { "BandId", "ApplicationUserId" },
            unique: true,
            filter: "[ApplicationUserId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Categories_OrganizationId_Name",
            table: "Categories",
            columns: new[] { "OrganizationId", "Name" },
            unique: true,
            filter: "[Name] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(DownGuard);

        migrationBuilder.DropIndex(
            name: "IX_SheetMusicSets_OrganizationId_ArchiveNumber",
            table: "SheetMusicSets");

        migrationBuilder.DropIndex(
            name: "IX_MusicParts_OrganizationId_Name",
            table: "MusicParts");

        migrationBuilder.DropIndex(
            name: "IX_Musicians_ApplicationUserId",
            table: "Musicians");

        migrationBuilder.DropIndex(
            name: "IX_Musicians_BandId_ApplicationUserId",
            table: "Musicians");

        migrationBuilder.DropIndex(
            name: "IX_Categories_OrganizationId_Name",
            table: "Categories");

        migrationBuilder.AlterColumn<Guid>(
            name: "OrganizationId",
            table: "SheetMusicSets",
            type: "uniqueidentifier",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier");

        migrationBuilder.AlterColumn<Guid>(
            name: "BandId",
            table: "Projects",
            type: "uniqueidentifier",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier");

        migrationBuilder.AlterColumn<Guid>(
            name: "OrganizationId",
            table: "MusicParts",
            type: "uniqueidentifier",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier");

        migrationBuilder.AlterColumn<string>(
            name: "Name",
            table: "MusicParts",
            type: "nvarchar(max)",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(200)",
            oldMaxLength: 200);

        migrationBuilder.AlterColumn<Guid>(
            name: "BandId",
            table: "Musicians",
            type: "uniqueidentifier",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier");

        migrationBuilder.AlterColumn<Guid>(
            name: "OrganizationId",
            table: "Categories",
            type: "uniqueidentifier",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier");

        migrationBuilder.AlterColumn<string>(
            name: "Name",
            table: "Categories",
            type: "nvarchar(max)",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(200)",
            oldMaxLength: 200,
            oldNullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_SheetMusicSets_OrganizationId",
            table: "SheetMusicSets",
            column: "OrganizationId");

        migrationBuilder.CreateIndex(
            name: "IX_MusicParts_OrganizationId",
            table: "MusicParts",
            column: "OrganizationId");

        migrationBuilder.CreateIndex(
            name: "IX_Musicians_ApplicationUserId",
            table: "Musicians",
            column: "ApplicationUserId",
            unique: true,
            filter: "[ApplicationUserId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Musicians_BandId",
            table: "Musicians",
            column: "BandId");

        migrationBuilder.CreateIndex(
            name: "IX_Categories_OrganizationId",
            table: "Categories",
            column: "OrganizationId");
    }
}
