using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SheetMusic.Api.Migrations;

/// <inheritdoc />
public partial class _20261221100102_AddTenantOwnershipColumns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "OrganizationId",
            table: "SheetMusicSets",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "BandId",
            table: "Projects",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "OrganizationId",
            table: "MusicParts",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "BandId",
            table: "Musicians",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "OrganizationId",
            table: "Categories",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_SheetMusicSets_OrganizationId",
            table: "SheetMusicSets",
            column: "OrganizationId");

        migrationBuilder.CreateIndex(
            name: "IX_Projects_BandId",
            table: "Projects",
            column: "BandId");

        migrationBuilder.CreateIndex(
            name: "IX_MusicParts_OrganizationId",
            table: "MusicParts",
            column: "OrganizationId");

        migrationBuilder.CreateIndex(
            name: "IX_Musicians_BandId",
            table: "Musicians",
            column: "BandId");

        migrationBuilder.CreateIndex(
            name: "IX_Categories_OrganizationId",
            table: "Categories",
            column: "OrganizationId");

        migrationBuilder.AddForeignKey(
            name: "FK_Categories_Organizations_OrganizationId",
            table: "Categories",
            column: "OrganizationId",
            principalTable: "Organizations",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_Musicians_Bands_BandId",
            table: "Musicians",
            column: "BandId",
            principalTable: "Bands",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_MusicParts_Organizations_OrganizationId",
            table: "MusicParts",
            column: "OrganizationId",
            principalTable: "Organizations",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_Projects_Bands_BandId",
            table: "Projects",
            column: "BandId",
            principalTable: "Bands",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_SheetMusicSets_Organizations_OrganizationId",
            table: "SheetMusicSets",
            column: "OrganizationId",
            principalTable: "Organizations",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        // Backfill existing rows to the SBB tenant seeded by AddOrganizationBandMembership (TenantSeed).
        // Literal ids on purpose: a migration must not change if code constants ever move.
        //   Organization "Stavanger Brass Band": 08a9fb01-84fc-4e10-a95c-d352a9ff7a6f
        //   Band "SBB"                         : fab2a057-9d8e-4cd6-9f06-f57e999d8f4b
        migrationBuilder.Sql("UPDATE [SheetMusicSets] SET [OrganizationId] = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f' WHERE [OrganizationId] IS NULL;");
        migrationBuilder.Sql("UPDATE [MusicParts] SET [OrganizationId] = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f' WHERE [OrganizationId] IS NULL;");
        migrationBuilder.Sql("UPDATE [Categories] SET [OrganizationId] = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f' WHERE [OrganizationId] IS NULL;");
        migrationBuilder.Sql("UPDATE [Projects] SET [BandId] = 'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b' WHERE [BandId] IS NULL;");
        migrationBuilder.Sql("UPDATE [Musicians] SET [BandId] = 'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b' WHERE [BandId] IS NULL;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Categories_Organizations_OrganizationId",
            table: "Categories");

        migrationBuilder.DropForeignKey(
            name: "FK_Musicians_Bands_BandId",
            table: "Musicians");

        migrationBuilder.DropForeignKey(
            name: "FK_MusicParts_Organizations_OrganizationId",
            table: "MusicParts");

        migrationBuilder.DropForeignKey(
            name: "FK_Projects_Bands_BandId",
            table: "Projects");

        migrationBuilder.DropForeignKey(
            name: "FK_SheetMusicSets_Organizations_OrganizationId",
            table: "SheetMusicSets");

        migrationBuilder.DropIndex(
            name: "IX_SheetMusicSets_OrganizationId",
            table: "SheetMusicSets");

        migrationBuilder.DropIndex(
            name: "IX_Projects_BandId",
            table: "Projects");

        migrationBuilder.DropIndex(
            name: "IX_MusicParts_OrganizationId",
            table: "MusicParts");

        migrationBuilder.DropIndex(
            name: "IX_Musicians_BandId",
            table: "Musicians");

        migrationBuilder.DropIndex(
            name: "IX_Categories_OrganizationId",
            table: "Categories");

        migrationBuilder.DropColumn(
            name: "OrganizationId",
            table: "SheetMusicSets");

        migrationBuilder.DropColumn(
            name: "BandId",
            table: "Projects");

        migrationBuilder.DropColumn(
            name: "OrganizationId",
            table: "MusicParts");

        migrationBuilder.DropColumn(
            name: "BandId",
            table: "Musicians");

        migrationBuilder.DropColumn(
            name: "OrganizationId",
            table: "Categories");
    }
}
