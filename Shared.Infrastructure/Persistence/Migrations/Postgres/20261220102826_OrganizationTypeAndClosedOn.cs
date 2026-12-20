using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class OrganizationTypeAndClosedOn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "ClosedOn",
                table: "Names",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OrganizationTypeCode",
                table: "Names",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ClosedOn",
                table: "NameReadModels",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OrganizationTypeCode",
                table: "NameReadModels",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_NameType_OrganizationTypeCode",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "NameType", "OrganizationTypeCode" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_NameReadModels_JurisdictionId_NameType_OrganizationTypeCode",
                table: "NameReadModels");

            migrationBuilder.DropColumn(
                name: "ClosedOn",
                table: "Names");

            migrationBuilder.DropColumn(
                name: "OrganizationTypeCode",
                table: "Names");

            migrationBuilder.DropColumn(
                name: "ClosedOn",
                table: "NameReadModels");

            migrationBuilder.DropColumn(
                name: "OrganizationTypeCode",
                table: "NameReadModels");
        }
    }
}
