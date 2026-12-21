using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SheetMusic.Api.Migrations;

/// <inheritdoc />
public partial class _20261221131248_AddBandAllowSelfRegistration : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AllowSelfRegistration",
            table: "Bands",
            type: "bit",
            nullable: false,
            defaultValue: false);

        // Keep self-registration working for SBB's existing bands; every other band starts closed.
        migrationBuilder.Sql("UPDATE [Bands] SET [AllowSelfRegistration] = 1 WHERE [OrganizationId] = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f'");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AllowSelfRegistration",
            table: "Bands");
    }
}
