using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddAgencyRoleKindAndNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BasedOn",
                table: "AgencyRoles",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DefaultsSeen",
                table: "AgencyRoles",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "AgencyRoles",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DisplayName",
                table: "AgencyRoles",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "AgencyRoles",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Default");

            migrationBuilder.AddColumn<DateTime>(
                name: "RetiredAtUtc",
                table: "AgencyRoles",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BasedOn",
                table: "AgencyRoles");

            migrationBuilder.DropColumn(
                name: "DefaultsSeen",
                table: "AgencyRoles");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "AgencyRoles");

            migrationBuilder.DropColumn(
                name: "DisplayName",
                table: "AgencyRoles");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "AgencyRoles");

            migrationBuilder.DropColumn(
                name: "RetiredAtUtc",
                table: "AgencyRoles");
        }
    }
}
