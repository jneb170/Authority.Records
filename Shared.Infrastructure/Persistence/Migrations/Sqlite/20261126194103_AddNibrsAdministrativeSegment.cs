using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddNibrsAdministrativeSegment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CargoTheft",
                table: "Incidents",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExceptionalClearance",
                table: "Incidents",
                type: "TEXT",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ExceptionalClearanceDate",
                table: "Incidents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExceptionalClearanceCode",
                table: "CaseClosureRequests",
                type: "TEXT",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ExceptionalClearanceDate",
                table: "CaseClosureRequests",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CargoTheft",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ExceptionalClearance",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ExceptionalClearanceDate",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ExceptionalClearanceCode",
                table: "CaseClosureRequests");

            migrationBuilder.DropColumn(
                name: "ExceptionalClearanceDate",
                table: "CaseClosureRequests");
        }
    }
}
