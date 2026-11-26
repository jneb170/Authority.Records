using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddAccessAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "AuditTrailEntries",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Change");

            migrationBuilder.AddColumn<string>(
                name: "ClientAddress",
                table: "AuditTrailEntries",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CorrelationId",
                table: "AuditTrailEntries",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DurationMs",
                table: "AuditTrailEntries",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Outcome",
                table: "AuditTrailEntries",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Succeeded");

            migrationBuilder.AddColumn<long>(
                name: "RecordNumber",
                table: "AuditTrailEntries",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestName",
                table: "AuditTrailEntries",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ResponseBytes",
                table: "AuditTrailEntries",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SessionId",
                table: "AuditTrailEntries",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "AuditTrailEntries",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "System");

            migrationBuilder.AddColumn<int>(
                name: "SubjectCount",
                table: "AuditTrailEntries",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AuditEntrySubjects",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AuditEntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    RecordType = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    RecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEntrySubjects", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AuditEntrySubjects_AuditTrailEntries_AuditEntryId",
                        column: x => x.AuditEntryId,
                        principalTable: "AuditTrailEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_AggregateId",
                table: "AuditTrailEntries",
                column: "AggregateId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_CorrelationId",
                table: "AuditTrailEntries",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_JurisdictionId_AgencyId_Category_OccurredOnUtc",
                table: "AuditTrailEntries",
                columns: new[] { "JurisdictionId", "AgencyId", "Category", "OccurredOnUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_RecordType_RecordNumber",
                table: "AuditTrailEntries",
                columns: new[] { "RecordType", "RecordNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_SessionId",
                table: "AuditTrailEntries",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_UserId_OccurredOnUtc",
                table: "AuditTrailEntries",
                columns: new[] { "UserId", "OccurredOnUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntrySubjects_AuditEntryId",
                table: "AuditEntrySubjects",
                column: "AuditEntryId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntrySubjects_RecordId",
                table: "AuditEntrySubjects",
                column: "RecordId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntrySubjects_RecordType_RecordNumber",
                table: "AuditEntrySubjects",
                columns: new[] { "RecordType", "RecordNumber" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditEntrySubjects");

            migrationBuilder.DropIndex(
                name: "IX_AuditTrailEntries_AggregateId",
                table: "AuditTrailEntries");

            migrationBuilder.DropIndex(
                name: "IX_AuditTrailEntries_CorrelationId",
                table: "AuditTrailEntries");

            migrationBuilder.DropIndex(
                name: "IX_AuditTrailEntries_JurisdictionId_AgencyId_Category_OccurredOnUtc",
                table: "AuditTrailEntries");

            migrationBuilder.DropIndex(
                name: "IX_AuditTrailEntries_RecordType_RecordNumber",
                table: "AuditTrailEntries");

            migrationBuilder.DropIndex(
                name: "IX_AuditTrailEntries_SessionId",
                table: "AuditTrailEntries");

            migrationBuilder.DropIndex(
                name: "IX_AuditTrailEntries_UserId_OccurredOnUtc",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "Category",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "ClientAddress",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "DurationMs",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "Outcome",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "RecordNumber",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "RequestName",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "ResponseBytes",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "SessionId",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "SubjectCount",
                table: "AuditTrailEntries");
        }
    }
}
