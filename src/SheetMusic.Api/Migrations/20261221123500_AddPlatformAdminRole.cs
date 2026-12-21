using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SheetMusic.Api.Migrations;

/// <summary>
/// Adds the <c>PlatformAdmin</c> Identity role (#505). It is a plain role without a <c>Memberships</c> row: it only
/// allows creating organizations and reaches no tenant data. Users are granted it directly in the database.
/// </summary>
public partial class _20261221123500_AddPlatformAdminRole : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(@"
IF NOT EXISTS (SELECT 1 FROM [AspNetRoles] WHERE [NormalizedName] = N'PLATFORMADMIN')
    INSERT INTO [AspNetRoles] ([Id], [Name], [NormalizedName], [ConcurrencyStamp])
    VALUES ('5d0f3c1e-7a52-4b8e-9c3f-2b1d6e8a4f90', N'PlatformAdmin', N'PLATFORMADMIN', CONVERT(nvarchar(36), NEWID()));
");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(@"
DELETE ur FROM [AspNetUserRoles] ur INNER JOIN [AspNetRoles] r ON r.[Id] = ur.[RoleId] WHERE r.[NormalizedName] = N'PLATFORMADMIN';
DELETE FROM [AspNetRoles] WHERE [NormalizedName] = N'PLATFORMADMIN';
");
    }
}
