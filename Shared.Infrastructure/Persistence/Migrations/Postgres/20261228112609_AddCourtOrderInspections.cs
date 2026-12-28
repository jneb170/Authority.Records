using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddCourtOrderInspections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "InspectionLineId",
                table: "RecordOutputs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "InspectionEndsOn",
                table: "CourtOrders",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InspectionPurpose",
                table: "CourtOrders",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InspectionReleasedTo",
                table: "CourtOrders",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InspectorKind",
                table: "CourtOrders",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InspectorName",
                table: "CourtOrders",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InspectionLineId",
                table: "RecordOutputs");

            migrationBuilder.DropColumn(
                name: "InspectionEndsOn",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "InspectionPurpose",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "InspectionReleasedTo",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "InspectorKind",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "InspectorName",
                table: "CourtOrders");
        }
    }
}
