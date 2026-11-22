using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddInvolvementUniqueIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_NameInvolvements_OwnerType_OwnerId_NameId_RoleId",
                table: "NameInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "NameId", "RoleId" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_NameInvolvements_OwnerType_OwnerId_RoleId_SequenceNumber",
                table: "NameInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "RoleId", "SequenceNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LocationInvolvements_OwnerType_OwnerId_LocationId_RoleId",
                table: "LocationInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "LocationId", "RoleId" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_LocationInvolvements_OwnerType_OwnerId_RoleId_SequenceNumber",
                table: "LocationInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "RoleId", "SequenceNumber" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_NameInvolvements_OwnerType_OwnerId_NameId_RoleId",
                table: "NameInvolvements");

            migrationBuilder.DropIndex(
                name: "IX_NameInvolvements_OwnerType_OwnerId_RoleId_SequenceNumber",
                table: "NameInvolvements");

            migrationBuilder.DropIndex(
                name: "IX_LocationInvolvements_OwnerType_OwnerId_LocationId_RoleId",
                table: "LocationInvolvements");

            migrationBuilder.DropIndex(
                name: "IX_LocationInvolvements_OwnerType_OwnerId_RoleId_SequenceNumber",
                table: "LocationInvolvements");
        }
    }
}
