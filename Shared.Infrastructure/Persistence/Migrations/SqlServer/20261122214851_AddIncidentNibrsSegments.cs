using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddIncidentNibrsSegments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "IncidentOffenders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SequenceNumber = table.Column<int>(type: "int", nullable: false),
                    NameId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Age = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: true),
                    Sex = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    Race = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    Ethnicity = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    AddedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AddedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentOffenders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentOffenders_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "IncidentOffenses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OffenseCode = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    AttemptedCompleted = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    OffenderSuspectedOfUsing = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    BiasMotivations = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    LocationType = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: true),
                    PremisesEntered = table.Column<int>(type: "int", nullable: true),
                    MethodOfEntry = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    CriminalActivities = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    Weapons = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    AddedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AddedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentOffenses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentOffenses_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "IncidentVictims",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SequenceNumber = table.Column<int>(type: "int", nullable: false),
                    NameId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    VictimType = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: false),
                    OffenseCodes = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Age = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: true),
                    Sex = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    Race = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    Ethnicity = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    ResidentStatus = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    OfficerActivity = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: true),
                    OfficerAssignment = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    OfficerOtherOri = table.Column<string>(type: "nvarchar(9)", maxLength: 9, nullable: true),
                    Circumstances = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    JustifiableHomicideCircumstance = table.Column<string>(type: "nvarchar(1)", maxLength: 1, nullable: true),
                    Injuries = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    Relationships = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    AddedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AddedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentVictims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentVictims_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentOffenders_IncidentId_SequenceNumber",
                table: "IncidentOffenders",
                columns: new[] { "IncidentId", "SequenceNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentOffenders_NameId",
                table: "IncidentOffenders",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentOffenses_IncidentId_OffenseCode",
                table: "IncidentOffenses",
                columns: new[] { "IncidentId", "OffenseCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentOffenses_OffenseCode",
                table: "IncidentOffenses",
                column: "OffenseCode");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentVictims_IncidentId_SequenceNumber",
                table: "IncidentVictims",
                columns: new[] { "IncidentId", "SequenceNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentVictims_NameId",
                table: "IncidentVictims",
                column: "NameId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IncidentOffenders");

            migrationBuilder.DropTable(
                name: "IncidentOffenses");

            migrationBuilder.DropTable(
                name: "IncidentVictims");
        }
    }
}
