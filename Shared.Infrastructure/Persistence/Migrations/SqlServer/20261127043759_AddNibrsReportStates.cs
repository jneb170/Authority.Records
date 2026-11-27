using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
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
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceKind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceRecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    ReportType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    AcceptedProjection = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AcceptedProjectionVersion = table.Column<int>(type: "int", nullable: false),
                    AcceptedFingerprint = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    AcceptedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    AcceptedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AcceptedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AcceptedReference = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    AcceptedOri = table.Column<string>(type: "nvarchar(9)", maxLength: 9, nullable: true),
                    AcceptedNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    AcceptedDate = table.Column<DateOnly>(type: "date", nullable: true),
                    CurrentFingerprint = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ChangeSummary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    DeletedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeletedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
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
