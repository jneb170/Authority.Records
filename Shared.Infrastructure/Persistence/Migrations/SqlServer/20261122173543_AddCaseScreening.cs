using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddCaseScreening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ScreenedAtUtc",
                table: "Cases",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ScreenedByUserId",
                table: "Cases",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScreeningDecision",
                table: "Cases",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScreeningDeclineReason",
                table: "Cases",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AwaitingScreening",
                table: "CaseReadModels",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ScreenedAtUtc",
                table: "CaseReadModels",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScreeningDecision",
                table: "CaseReadModels",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SolvabilityAssessedAtUtc",
                table: "CaseReadModels",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SolvabilityFactors",
                table: "CaseReadModels",
                type: "nvarchar(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CaseSolvabilityAssessments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Factors = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    AssessedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AssessedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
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
                    table.PrimaryKey("PK_CaseSolvabilityAssessments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseSolvabilityAssessments_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CaseSolvabilityAssessments_CaseId_AssessedOnUtc",
                table: "CaseSolvabilityAssessments",
                columns: new[] { "CaseId", "AssessedOnUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseSolvabilityAssessments_JurisdictionId_AgencyId",
                table: "CaseSolvabilityAssessments",
                columns: new[] { "JurisdictionId", "AgencyId" });

            // Cases opened before screening existed that were never assigned are waiting for the
            // decision now. The projection computes this for new events; existing rows need it set.
            migrationBuilder.Sql(
                "UPDATE CaseReadModels SET AwaitingScreening = 1 " +
                "WHERE Status = 'Unassigned' AND Id NOT IN (SELECT CaseId FROM CaseAssignments);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CaseSolvabilityAssessments");

            migrationBuilder.DropColumn(
                name: "ScreenedAtUtc",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "ScreenedByUserId",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "ScreeningDecision",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "ScreeningDeclineReason",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "AwaitingScreening",
                table: "CaseReadModels");

            migrationBuilder.DropColumn(
                name: "ScreenedAtUtc",
                table: "CaseReadModels");

            migrationBuilder.DropColumn(
                name: "ScreeningDecision",
                table: "CaseReadModels");

            migrationBuilder.DropColumn(
                name: "SolvabilityAssessedAtUtc",
                table: "CaseReadModels");

            migrationBuilder.DropColumn(
                name: "SolvabilityFactors",
                table: "CaseReadModels");
        }
    }
}
