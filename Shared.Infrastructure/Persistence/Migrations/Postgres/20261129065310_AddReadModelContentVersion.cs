using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddReadModelContentVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ContentVersion",
                table: "NarrativeReadModels",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "ContentVersion",
                table: "NameReadModels",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "ContentVersion",
                table: "LocationReadModels",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "ContentVersion",
                table: "IncidentReadModels",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "ContentVersion",
                table: "CitationReadModels",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "ContentVersion",
                table: "ArrestReadModels",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContentVersion",
                table: "NarrativeReadModels");

            migrationBuilder.DropColumn(
                name: "ContentVersion",
                table: "NameReadModels");

            migrationBuilder.DropColumn(
                name: "ContentVersion",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "ContentVersion",
                table: "IncidentReadModels");

            migrationBuilder.DropColumn(
                name: "ContentVersion",
                table: "CitationReadModels");

            migrationBuilder.DropColumn(
                name: "ContentVersion",
                table: "ArrestReadModels");
        }
    }
}
