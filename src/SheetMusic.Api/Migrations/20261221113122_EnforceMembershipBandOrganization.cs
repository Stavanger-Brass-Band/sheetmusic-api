using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SheetMusic.Api.Migrations;

/// <summary>
/// Makes the database guarantee that a membership's band belongs to the membership's organization (#497). The FK from
/// <c>Memberships.BandId</c> to <c>Bands.Id</c> is replaced by a composite FK <c>(BandId, OrganizationId)</c> to the
/// new alternate key <c>Bands (Id, OrganizationId)</c>. Organization-wide memberships (<c>BandId</c> NULL) are not
/// checked, because SQL Server ignores a composite FK when any of its columns is NULL.
/// </summary>
public partial class _20261221113122_EnforceMembershipBandOrganization : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Steps, all inside EF's migration transaction, so a failure anywhere leaves the schema as it was:
        //   1. Fail with a clear message if any membership points at a band in another organization. Nothing is fixed
        //      automatically - which side is wrong is a data decision. Detection query (also for a prod copy):
        //        SELECT m.Id, m.UserId, m.OrganizationId, m.BandId, b.OrganizationId AS BandOrganizationId, m.Role
        //        FROM Memberships m INNER JOIN Bands b ON b.Id = m.BandId
        //        WHERE b.OrganizationId <> m.OrganizationId;
        //   2. Swap the single-column FK and index for the composite ones. The alternate key cannot fail: Id is
        //      already the primary key. Adding the FK WITH CHECK would also reject violating rows, step 1 just
        //      explains why.
        migrationBuilder.Sql(@"
DECLARE @Violations nvarchar(max);
SELECT @Violations = STRING_AGG(CAST(CONCAT(N'Membership ', m.[Id], N' (organization ', m.[OrganizationId], N', band ', m.[BandId], N' in organization ', b.[OrganizationId], N')') AS nvarchar(max)), N', ')
FROM [Memberships] m
INNER JOIN [Bands] b ON b.[Id] = m.[BandId]
WHERE b.[OrganizationId] <> m.[OrganizationId];

IF @Violations IS NOT NULL
BEGIN
    DECLARE @Message nvarchar(2048) = LEFT(CONCAT(N'EnforceMembershipBandOrganization: memberships point at a band in another organization: ', @Violations, N'. Fix or delete them before re-running.'), 2048);
    THROW 50497, @Message, 1;
END;");

        migrationBuilder.DropForeignKey(
            name: "FK_Memberships_Bands_BandId",
            table: "Memberships");

        migrationBuilder.DropIndex(
            name: "IX_Memberships_BandId",
            table: "Memberships");

        migrationBuilder.AddUniqueConstraint(
            name: "AK_Bands_Id_OrganizationId",
            table: "Bands",
            columns: new[] { "Id", "OrganizationId" });

        migrationBuilder.CreateIndex(
            name: "IX_Memberships_BandId_OrganizationId",
            table: "Memberships",
            columns: new[] { "BandId", "OrganizationId" });

        migrationBuilder.AddForeignKey(
            name: "FK_Memberships_Bands_BandId_OrganizationId",
            table: "Memberships",
            columns: new[] { "BandId", "OrganizationId" },
            principalTable: "Bands",
            principalColumns: new[] { "Id", "OrganizationId" },
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Memberships_Bands_BandId_OrganizationId",
            table: "Memberships");

        migrationBuilder.DropIndex(
            name: "IX_Memberships_BandId_OrganizationId",
            table: "Memberships");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_Bands_Id_OrganizationId",
            table: "Bands");

        migrationBuilder.CreateIndex(
            name: "IX_Memberships_BandId",
            table: "Memberships",
            column: "BandId");

        migrationBuilder.AddForeignKey(
            name: "FK_Memberships_Bands_BandId",
            table: "Memberships",
            column: "BandId",
            principalTable: "Bands",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }
}
