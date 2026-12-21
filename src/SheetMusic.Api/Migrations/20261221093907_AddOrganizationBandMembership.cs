using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SheetMusic.Api.Migrations;

/// <inheritdoc />
public partial class _20261221093907_AddOrganizationBandMembership : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Organizations",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ShortName = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Slug = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                LogoBlobName = table.Column<string>(type: "nvarchar(max)", nullable: true),
                Inactive = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Organizations", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Bands",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ShortName = table.Column<string>(type: "nvarchar(max)", nullable: false),
                SortOrder = table.Column<int>(type: "int", nullable: false),
                Inactive = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Bands", x => x.Id);
                table.ForeignKey(
                    name: "FK_Bands_Organizations_OrganizationId",
                    column: x => x.OrganizationId,
                    principalTable: "Organizations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Memberships",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BandId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Role = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Memberships", x => x.Id);
                table.ForeignKey(
                    name: "FK_Memberships_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_Memberships_Bands_BandId",
                    column: x => x.BandId,
                    principalTable: "Bands",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Memberships_Organizations_OrganizationId",
                    column: x => x.OrganizationId,
                    principalTable: "Organizations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Bands_OrganizationId",
            table: "Bands",
            column: "OrganizationId");

        migrationBuilder.CreateIndex(
            name: "IX_Memberships_BandId",
            table: "Memberships",
            column: "BandId");

        migrationBuilder.CreateIndex(
            name: "IX_Memberships_OrganizationId",
            table: "Memberships",
            column: "OrganizationId");

        migrationBuilder.CreateIndex(
            name: "IX_Memberships_UserId_OrganizationId_BandId_Role",
            table: "Memberships",
            columns: new[] { "UserId", "OrganizationId", "BandId", "Role" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Organizations_Slug",
            table: "Organizations",
            column: "Slug",
            unique: true);

        // Seed data. These ids are fixed and mirrored in SheetMusic.Api.Database.TenantSeed; later migrations
        // (#492 tenant column backfill, #493 membership copy) reference them, so they must never change.
        //   Organization "Stavanger Brass Band" (slug "sbb"): 08a9fb01-84fc-4e10-a95c-d352a9ff7a6f
        //   Band "SBB"                                     : fab2a057-9d8e-4cd6-9f06-f57e999d8f4b
        //   Band "SBB Ung"                                 : 682fc5b7-dd9c-4c35-8ad7-b2b46d387e77
        migrationBuilder.InsertData(
            table: "Organizations",
            columns: new[] { "Id", "Name", "ShortName", "Slug", "LogoBlobName", "Inactive" },
            values: new object[] { new Guid("08a9fb01-84fc-4e10-a95c-d352a9ff7a6f"), "Stavanger Brass Band", "SBB", "sbb", null, false });

        migrationBuilder.InsertData(
            table: "Bands",
            columns: new[] { "Id", "OrganizationId", "Name", "ShortName", "SortOrder", "Inactive" },
            values: new object[,]
            {
                { new Guid("fab2a057-9d8e-4cd6-9f06-f57e999d8f4b"), new Guid("08a9fb01-84fc-4e10-a95c-d352a9ff7a6f"), "SBB", "SBB", 1, false },
                { new Guid("682fc5b7-dd9c-4c35-8ad7-b2b46d387e77"), new Guid("08a9fb01-84fc-4e10-a95c-d352a9ff7a6f"), "SBB Ung", "SBB Ung", 2, false }
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Dropping the tables also removes the seeded organization and bands.
        migrationBuilder.DropTable(
            name: "Memberships");

        migrationBuilder.DropTable(
            name: "Bands");

        migrationBuilder.DropTable(
            name: "Organizations");
    }
}
