using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddNibrsReportStates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NibrsReportStates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AgencyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceKind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    SourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceRecordNumber = table.Column<long>(type: "INTEGER", nullable: false),
                    ReportType = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    AcceptedProjection = table.Column<string>(type: "TEXT", nullable: false),
                    AcceptedProjectionVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    AcceptedFingerprint = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    AcceptedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    AcceptedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    AcceptedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AcceptedReference = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    AcceptedOri = table.Column<string>(type: "TEXT", maxLength: 9, nullable: true),
                    AcceptedNumber = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    AcceptedDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    CurrentFingerprint = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    ChangedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ChangeSummary = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    DeletedOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DeletedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "TEXT", nullable: true),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NibrsReportStates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NibrsReportStates_AgencyId_SourceKind_SourceId_ReportType",
                table: "NibrsReportStates",
                columns: new[] { "AgencyId", "SourceKind", "SourceId", "ReportType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NibrsReportStates_JurisdictionId_AgencyId_Status_ChangedAtUtc",
                table: "NibrsReportStates",
                columns: new[] { "JurisdictionId", "AgencyId", "Status", "ChangedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NibrsReportStates");
        }
    }
}
