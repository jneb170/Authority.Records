using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddPropertyOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OwnerNameId",
                table: "PropertyInvolvements",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_OwnerNameId",
                table: "PropertyInvolvements",
                column: "OwnerNameId");

            migrationBuilder.AddForeignKey(
                name: "FK_PropertyInvolvements_Names_OwnerNameId",
                table: "PropertyInvolvements",
                column: "OwnerNameId",
                principalTable: "Names",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PropertyInvolvements_Names_OwnerNameId",
                table: "PropertyInvolvements");

            migrationBuilder.DropIndex(
                name: "IX_PropertyInvolvements_OwnerNameId",
                table: "PropertyInvolvements");

            migrationBuilder.DropColumn(
                name: "OwnerNameId",
                table: "PropertyInvolvements");
        }
    }
}
