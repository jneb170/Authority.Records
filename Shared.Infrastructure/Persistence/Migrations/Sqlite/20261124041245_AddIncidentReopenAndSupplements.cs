using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddIncidentReopenAndSupplements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsSupplement",
                table: "NarrativeLinks",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsSupplement",
                table: "NarrativeLinkReadModels",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ReopenReason",
                table: "Incidents",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReopenedAtUtc",
                table: "Incidents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReopenedByUserId",
                table: "Incidents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReopenReason",
                table: "IncidentReadModels",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReopenedAtUtc",
                table: "IncidentReadModels",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReopenedByUserId",
                table: "IncidentReadModels",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsSupplement",
                table: "NarrativeLinks");

            migrationBuilder.DropColumn(
                name: "IsSupplement",
                table: "NarrativeLinkReadModels");

            migrationBuilder.DropColumn(
                name: "ReopenReason",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ReopenedAtUtc",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ReopenedByUserId",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ReopenReason",
                table: "IncidentReadModels");

            migrationBuilder.DropColumn(
                name: "ReopenedAtUtc",
                table: "IncidentReadModels");

            migrationBuilder.DropColumn(
                name: "ReopenedByUserId",
                table: "IncidentReadModels");
        }
    }
}
