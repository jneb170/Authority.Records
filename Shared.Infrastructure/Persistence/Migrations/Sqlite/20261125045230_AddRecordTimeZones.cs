using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddRecordTimeZones : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "OccurredOnOffsetMinutes",
                table: "Incidents",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "Incidents",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "OccurredOnOffsetMinutes",
                table: "IncidentReadModels",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "IncidentReadModels",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CourtAppearanceTimeZoneId",
                table: "Citations",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "IssuedAtOffsetMinutes",
                table: "Citations",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IssuedAtTimeUnknown",
                table: "Citations",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedAtUtc",
                table: "Citations",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "Citations",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CourtAppearanceTimeZoneId",
                table: "CitationReadModels",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "IssuedAtOffsetMinutes",
                table: "CitationReadModels",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IssuedAtTimeUnknown",
                table: "CitationReadModels",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedAtUtc",
                table: "CitationReadModels",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "CitationReadModels",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "ArrestedAtOffsetMinutes",
                table: "Arrests",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ArrestedAtTimeUnknown",
                table: "Arrests",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ArrestedAtUtc",
                table: "Arrests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "Arrests",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "ArrestedAtOffsetMinutes",
                table: "ArrestReadModels",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ArrestedAtTimeUnknown",
                table: "ArrestReadModels",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ArrestedAtUtc",
                table: "ArrestReadModels",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "ArrestReadModels",
                type: "TEXT",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OccurredOnOffsetMinutes",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "TimeZoneId",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "OccurredOnOffsetMinutes",
                table: "IncidentReadModels");

            migrationBuilder.DropColumn(
                name: "TimeZoneId",
                table: "IncidentReadModels");

            migrationBuilder.DropColumn(
                name: "CourtAppearanceTimeZoneId",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "IssuedAtOffsetMinutes",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "IssuedAtTimeUnknown",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "IssuedAtUtc",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "TimeZoneId",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "CourtAppearanceTimeZoneId",
                table: "CitationReadModels");

            migrationBuilder.DropColumn(
                name: "IssuedAtOffsetMinutes",
                table: "CitationReadModels");

            migrationBuilder.DropColumn(
                name: "IssuedAtTimeUnknown",
                table: "CitationReadModels");

            migrationBuilder.DropColumn(
                name: "IssuedAtUtc",
                table: "CitationReadModels");

            migrationBuilder.DropColumn(
                name: "TimeZoneId",
                table: "CitationReadModels");

            migrationBuilder.DropColumn(
                name: "ArrestedAtOffsetMinutes",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "ArrestedAtTimeUnknown",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "ArrestedAtUtc",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "TimeZoneId",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "ArrestedAtOffsetMinutes",
                table: "ArrestReadModels");

            migrationBuilder.DropColumn(
                name: "ArrestedAtTimeUnknown",
                table: "ArrestReadModels");

            migrationBuilder.DropColumn(
                name: "ArrestedAtUtc",
                table: "ArrestReadModels");

            migrationBuilder.DropColumn(
                name: "TimeZoneId",
                table: "ArrestReadModels");
        }
    }
}
