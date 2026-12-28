using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddInterfaceCallDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DraftDueUtc",
                table: "InterfaceSuggestions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DraftTries",
                table: "InterfaceSuggestions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "DraftedForUserId",
                table: "InterfaceSuggestions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NoDraftReason",
                table: "InterfaceSuggestions",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DraftedForUserId",
                table: "InterfaceRecordSources",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceSuggestions_DraftDueUtc",
                table: "InterfaceSuggestions",
                column: "DraftDueUtc",
                filter: "\"DraftDueUtc\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InterfaceSuggestions_DraftDueUtc",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "DraftDueUtc",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "DraftTries",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "DraftedForUserId",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "NoDraftReason",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "DraftedForUserId",
                table: "InterfaceRecordSources");
        }
    }
}
