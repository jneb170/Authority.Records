using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddIncidentRecordsChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "WroteAtUtc",
                table: "IncidentContributors",
                type: "timestamp with time zone",
                nullable: true);

            // Every contributor row so far was written by a change to the report's content, and until now nobody could tell
            // a change before approval from an amendment after it. Records' check (post-MVP item 14) keeps a report's writers
            // from checking it, so the rows that exist count as writers: the cautious reading. New rows say which they are.
            migrationBuilder.Sql("""UPDATE "IncidentContributors" SET "WroteAtUtc" = "LastChangedAtUtc";""");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastChangedAtUtc",
                table: "IncidentAmendments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "IncidentRecordsChecks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    StepNumber = table.Column<int>(type: "integer", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Answer = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    BasisUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentRecordsChecks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentRecordsChecks_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentRecordsChecks_IncidentId_BasisUtc",
                table: "IncidentRecordsChecks",
                columns: new[] { "IncidentId", "BasisUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentRecordsChecks_IncidentId_StepNumber",
                table: "IncidentRecordsChecks",
                columns: new[] { "IncidentId", "StepNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentRecordsChecks_JurisdictionId_AgencyId",
                table: "IncidentRecordsChecks",
                columns: new[] { "JurisdictionId", "AgencyId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IncidentRecordsChecks");

            migrationBuilder.DropColumn(
                name: "WroteAtUtc",
                table: "IncidentContributors");

            migrationBuilder.DropColumn(
                name: "LastChangedAtUtc",
                table: "IncidentAmendments");
        }
    }
}
