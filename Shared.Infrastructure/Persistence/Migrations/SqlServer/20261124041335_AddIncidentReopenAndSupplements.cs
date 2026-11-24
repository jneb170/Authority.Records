using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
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
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsSupplement",
                table: "NarrativeLinkReadModels",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ReopenReason",
                table: "Incidents",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReopenedAtUtc",
                table: "Incidents",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReopenedByUserId",
                table: "Incidents",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReopenReason",
                table: "IncidentReadModels",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReopenedAtUtc",
                table: "IncidentReadModels",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReopenedByUserId",
                table: "IncidentReadModels",
                type: "uniqueidentifier",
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
