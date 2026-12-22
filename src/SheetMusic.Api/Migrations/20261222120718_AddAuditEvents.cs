using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SheetMusic.Api.Migrations;

/// <inheritdoc />
public partial class _20261222120718_AddAuditEvents : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AuditEvents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                ActorKind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Action = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                TargetType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                TargetId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                BandId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Outcome = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                ReasonCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                RoleName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                RouteIds = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                TraceId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuditEvents", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AuditEvents_OccurredAt",
            table: "AuditEvents",
            column: "OccurredAt");

        migrationBuilder.CreateIndex(
            name: "IX_AuditEvents_OrganizationId_OccurredAt",
            table: "AuditEvents",
            columns: new[] { "OrganizationId", "OccurredAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AuditEvents");
    }
}
