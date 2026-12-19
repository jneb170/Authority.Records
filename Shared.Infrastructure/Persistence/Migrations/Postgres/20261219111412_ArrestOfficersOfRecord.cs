using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class ArrestOfficersOfRecord : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_OfficersOfRecord_OneArrestingOneTransporting",
                table: "OfficersOfRecord",
                columns: new[] { "OwnerId", "Role" },
                unique: true,
                filter: "\"Role\" IN ('Arresting', 'Transporting')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OfficersOfRecord_OneArrestingOneTransporting",
                table: "OfficersOfRecord");
        }
    }
}
