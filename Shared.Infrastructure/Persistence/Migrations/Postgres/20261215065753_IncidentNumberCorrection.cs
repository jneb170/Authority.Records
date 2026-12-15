using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class IncidentNumberCorrection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "NumberCorrectedAtUtc",
                table: "Incidents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "NumberCorrectedByUserId",
                table: "Incidents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NumberCorrectionReason",
                table: "Incidents",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreviousIncidentNum",
                table: "Incidents",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NumberCorrectedAtUtc",
                table: "IncidentReadModels",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "NumberCorrectedByUserId",
                table: "IncidentReadModels",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NumberCorrectionReason",
                table: "IncidentReadModels",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreviousIncidentNum",
                table: "IncidentReadModels",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NumberCorrectedAtUtc",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "NumberCorrectedByUserId",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "NumberCorrectionReason",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "PreviousIncidentNum",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "NumberCorrectedAtUtc",
                table: "IncidentReadModels");

            migrationBuilder.DropColumn(
                name: "NumberCorrectedByUserId",
                table: "IncidentReadModels");

            migrationBuilder.DropColumn(
                name: "NumberCorrectionReason",
                table: "IncidentReadModels");

            migrationBuilder.DropColumn(
                name: "PreviousIncidentNum",
                table: "IncidentReadModels");
        }
    }
}
