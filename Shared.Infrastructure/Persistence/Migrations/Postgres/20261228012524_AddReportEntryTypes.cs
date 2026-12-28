using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddReportEntryTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EntryPattern",
                table: "Incidents",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EntryTypeId",
                table: "Incidents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StartDigest",
                table: "Incidents",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "StartKey",
                table: "Incidents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "StateAnswersCheckedByUserId",
                table: "Incidents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "StateAnswersCheckedOnUtc",
                table: "Incidents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "IncidentFilledAnswers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Answer = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Value = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FilledOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentFilledAnswers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentFilledAnswers_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReportEntryTypes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Hint = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Group = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    Pattern = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    OpenParts = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SentencesStartNarrative = table.Column<bool>(type: "boolean", nullable: false),
                    ChargeIds = table.Column<string>(type: "character varying(660)", maxLength: 660, nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportEntryTypes", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_AgencyId_StartKey",
                table: "Incidents",
                columns: new[] { "AgencyId", "StartKey" },
                unique: true,
                filter: "\"StartKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentFilledAnswers_IncidentId_Answer_EntryId",
                table: "IncidentFilledAnswers",
                columns: new[] { "IncidentId", "Answer", "EntryId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReportEntryTypes_AgencyId_IsActive_SortOrder",
                table: "ReportEntryTypes",
                columns: new[] { "AgencyId", "IsActive", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportEntryTypes_AgencyId_Key",
                table: "ReportEntryTypes",
                columns: new[] { "AgencyId", "Key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IncidentFilledAnswers");

            migrationBuilder.DropTable(
                name: "ReportEntryTypes");

            migrationBuilder.DropIndex(
                name: "IX_Incidents_AgencyId_StartKey",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "EntryPattern",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "EntryTypeId",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "StartDigest",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "StartKey",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "StateAnswersCheckedByUserId",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "StateAnswersCheckedOnUtc",
                table: "Incidents");
        }
    }
}
