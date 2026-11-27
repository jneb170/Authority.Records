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
        }
    }
}
