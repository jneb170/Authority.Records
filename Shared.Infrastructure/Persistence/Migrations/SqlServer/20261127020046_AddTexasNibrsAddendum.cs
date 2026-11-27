using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddTexasNibrsAddendum : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "TexasFamilyViolenceOverride",
                table: "Incidents",
                type: "bit",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "IncidentTexasSexOffenses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VictimSequenceNumber = table.Column<int>(type: "int", nullable: false),
                    OffenderSequenceNumber = table.Column<int>(type: "int", nullable: false),
                    Codes = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    HasExtended = table.Column<bool>(type: "bit", nullable: false),
                    VictimAge = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: true),
                    VictimSex = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    VictimRace = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    VictimEthnicity = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    OffenderAge = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: true),
                    OffenderSex = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    OffenderRace = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    OffenderEthnicity = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    Relationship = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: true),
                    Weapons = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false),
                    Injuries = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    LocationType = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: true),
                    OffenderSuspectedOfUsing = table.Column<string>(type: "nvarchar(6)", maxLength: 6, nullable: false),
                    BiasMotivations = table.Column<string>(type: "nvarchar(15)", maxLength: 15, nullable: false),
                    AddedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AddedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentTexasSexOffenses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentTexasSexOffenses_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentTexasSexOffenses_IncidentId_VictimSequenceNumber_OffenderSequenceNumber",
                table: "IncidentTexasSexOffenses",
                columns: new[] { "IncidentId", "VictimSequenceNumber", "OffenderSequenceNumber" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IncidentTexasSexOffenses");

            migrationBuilder.DropColumn(
                name: "TexasFamilyViolenceOverride",
                table: "Incidents");
        }
    }
}
