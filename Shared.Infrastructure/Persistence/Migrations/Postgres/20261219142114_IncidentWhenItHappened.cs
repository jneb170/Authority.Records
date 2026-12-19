using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class IncidentWhenItHappened : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "OccurredToOffsetMinutes",
                table: "Incidents",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "OccurredToUtc",
                table: "Incidents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "ReportedOnOffsetMinutes",
                table: "Incidents",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReportedOnUtc",
                table: "Incidents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "OccurredToOffsetMinutes",
                table: "IncidentReadModels",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "OccurredToUtc",
                table: "IncidentReadModels",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "ReportedOnOffsetMinutes",
                table: "IncidentReadModels",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReportedOnUtc",
                table: "IncidentReadModels",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OccurredToOffsetMinutes",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "OccurredToUtc",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ReportedOnOffsetMinutes",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ReportedOnUtc",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "OccurredToOffsetMinutes",
                table: "IncidentReadModels");

            migrationBuilder.DropColumn(
                name: "OccurredToUtc",
                table: "IncidentReadModels");

            migrationBuilder.DropColumn(
                name: "ReportedOnOffsetMinutes",
                table: "IncidentReadModels");

            migrationBuilder.DropColumn(
                name: "ReportedOnUtc",
                table: "IncidentReadModels");
        }
    }
}
