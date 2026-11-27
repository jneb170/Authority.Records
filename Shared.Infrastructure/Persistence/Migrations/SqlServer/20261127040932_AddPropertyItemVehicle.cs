using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddPropertyItemVehicle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "VehicleId",
                table: "PropertyItems",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "VehicleId",
                table: "PropertyItemReadModels",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Snapshot_TakenFromVehicle",
                table: "PropertyInvolvements",
                type: "bit",
                nullable: true);

            // Every report copy taken before roadmap 1.9 D24 was taken from the item, not a vehicle record. The column is
            // nullable only because the copy is an optional owned part; a copy that is there always has a value.
            migrationBuilder.Sql(
                "UPDATE PropertyInvolvements SET Snapshot_TakenFromVehicle = 0 WHERE Snapshot_PropertyDescriptionCode IS NOT NULL;");

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItems_VehicleId",
                table: "PropertyItems",
                column: "VehicleId");

            migrationBuilder.AddForeignKey(
                name: "FK_PropertyItems_Vehicles_VehicleId",
                table: "PropertyItems",
                column: "VehicleId",
                principalTable: "Vehicles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PropertyItems_Vehicles_VehicleId",
                table: "PropertyItems");

            migrationBuilder.DropIndex(
                name: "IX_PropertyItems_VehicleId",
                table: "PropertyItems");

            migrationBuilder.DropColumn(
                name: "VehicleId",
                table: "PropertyItems");

            migrationBuilder.DropColumn(
                name: "VehicleId",
                table: "PropertyItemReadModels");

            migrationBuilder.DropColumn(
                name: "Snapshot_TakenFromVehicle",
                table: "PropertyInvolvements");
        }
    }
}
