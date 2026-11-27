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

            // Every report copy taken before roadmap 1.9 D24 was taken from the item, not a vehicle record. Only rows that
            // hold a copy are set (CopiedAtUtc is set on every copy): setting the rest would give a row with no copy a
            // half-empty one. The column stays nullable, with no default, because the copy is an optional owned part.
            // When these migrations are replaced by a generated PostgreSQL one at the cutover (roadmap 1.6D), its Up needs:
            //   UPDATE "PropertyInvolvements" SET "Snapshot_TakenFromVehicle" = FALSE WHERE "Snapshot_CopiedAtUtc" IS NOT NULL;
            migrationBuilder.Sql(
                "UPDATE [PropertyInvolvements] SET [Snapshot_TakenFromVehicle] = CAST(0 AS bit) WHERE [Snapshot_CopiedAtUtc] IS NOT NULL;");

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
