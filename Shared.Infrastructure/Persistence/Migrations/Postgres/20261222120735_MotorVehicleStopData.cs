using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class MotorVehicleStopData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "HasStopData",
                table: "FieldContactReadModels",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsNotableStop",
                table: "FieldContactReadModels",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "StopReason",
                table: "FieldContactReadModels",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FromMotorVehicleStop",
                table: "Citations",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FromMotorVehicleStop",
                table: "Arrests",
                type: "boolean",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FieldContactStopData",
                columns: table => new
                {
                    FieldContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlaceKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    RaceOrEthnicityKnownBefore = table.Column<bool>(type: "boolean", nullable: true),
                    RaceOrEthnicity = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    RaceOrEthnicitySource = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Gender = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Searched = table.Column<bool>(type: "boolean", nullable: true),
                    SearchReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    SearchConsented = table.Column<bool>(type: "boolean", nullable: true),
                    ContrabandFound = table.Column<bool>(type: "boolean", nullable: true),
                    ContrabandKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ContrabandDescription = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ContrabandLedToArrest = table.Column<bool>(type: "boolean", nullable: true),
                    Result = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ArrestBasis = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    OffenseChargeId = table.Column<Guid>(type: "uuid", nullable: true),
                    OffenseText = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ForceUsed = table.Column<bool>(type: "boolean", nullable: true),
                    InjuryTo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldContactStopData", x => x.FieldContactId);
                    table.ForeignKey(
                        name: "FK_FieldContactStopData_FieldContacts_FieldContactId",
                        column: x => x.FieldContactId,
                        principalTable: "FieldContacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FieldContactStopData");

            migrationBuilder.DropColumn(
                name: "HasStopData",
                table: "FieldContactReadModels");

            migrationBuilder.DropColumn(
                name: "IsNotableStop",
                table: "FieldContactReadModels");

            migrationBuilder.DropColumn(
                name: "StopReason",
                table: "FieldContactReadModels");

            migrationBuilder.DropColumn(
                name: "FromMotorVehicleStop",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "FromMotorVehicleStop",
                table: "Arrests");
        }
    }
}
