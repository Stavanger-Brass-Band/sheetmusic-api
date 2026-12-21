using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SheetMusic.Api.Migrations;

/// <inheritdoc />
public partial class _20261221121930_AddBandNameUniqueIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Only the two seeded bands (SBB, SBB Ung) exist before #506, so no dedupe backfill is needed.
        // Guard anyway: abort instead of truncating names or failing on the index with an opaque error.
        migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM Bands WHERE LEN(Name) > 200)
    THROW 50000, 'Bands.Name values longer than 200 characters must be shortened before this migration.', 1;
IF EXISTS (SELECT 1 FROM Bands GROUP BY OrganizationId, Name HAVING COUNT(*) > 1)
    THROW 50000, 'Duplicate band names within an organization must be renamed before this migration.', 1;
");

        migrationBuilder.DropIndex(
            name: "IX_Bands_OrganizationId",
            table: "Bands");

        migrationBuilder.AlterColumn<string>(
            name: "Name",
            table: "Bands",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)");

        migrationBuilder.CreateIndex(
            name: "IX_Bands_OrganizationId_Name",
            table: "Bands",
            columns: new[] { "OrganizationId", "Name" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Bands_OrganizationId_Name",
            table: "Bands");

        migrationBuilder.AlterColumn<string>(
            name: "Name",
            table: "Bands",
            type: "nvarchar(max)",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(200)",
            oldMaxLength: 200);

        migrationBuilder.CreateIndex(
            name: "IX_Bands_OrganizationId",
            table: "Bands",
            column: "OrganizationId");
    }
}
