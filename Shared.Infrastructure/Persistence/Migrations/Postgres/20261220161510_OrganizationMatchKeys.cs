using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class OrganizationMatchKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OrganizationIdentifierIssuerKey",
                table: "NameMatchKeyReadModels",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OrganizationIdentifierKey",
                table: "NameMatchKeyReadModels",
                type: "character varying(70)",
                maxLength: 70,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PremisesLocationId",
                table: "NameMatchKeyReadModels",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "PremisesToDate",
                table: "NameMatchKeyReadModels",
                type: "date",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_OrganizationIdentifie~",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "OrganizationIdentifierKey" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_OrganizationIdentifie~",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropColumn(
                name: "OrganizationIdentifierIssuerKey",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropColumn(
                name: "OrganizationIdentifierKey",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropColumn(
                name: "PremisesLocationId",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropColumn(
                name: "PremisesToDate",
                table: "NameMatchKeyReadModels");
        }
    }
}
