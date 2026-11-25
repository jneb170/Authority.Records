using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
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
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "Incidents",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "OccurredOnOffsetMinutes",
                table: "IncidentReadModels",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "IncidentReadModels",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CourtAppearanceTimeZoneId",
                table: "Citations",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "IssuedAtOffsetMinutes",
                table: "Citations",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IssuedAtTimeUnknown",
                table: "Citations",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedAtUtc",
                table: "Citations",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "Citations",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CourtAppearanceTimeZoneId",
                table: "CitationReadModels",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "IssuedAtOffsetMinutes",
                table: "CitationReadModels",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IssuedAtTimeUnknown",
                table: "CitationReadModels",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedAtUtc",
                table: "CitationReadModels",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "CitationReadModels",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "ArrestedAtOffsetMinutes",
                table: "Arrests",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ArrestedAtTimeUnknown",
                table: "Arrests",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ArrestedAtUtc",
                table: "Arrests",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "Arrests",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "ArrestedAtOffsetMinutes",
                table: "ArrestReadModels",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ArrestedAtTimeUnknown",
                table: "ArrestReadModels",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ArrestedAtUtc",
                table: "ArrestReadModels",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "ArrestReadModels",
                type: "nvarchar(64)",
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
