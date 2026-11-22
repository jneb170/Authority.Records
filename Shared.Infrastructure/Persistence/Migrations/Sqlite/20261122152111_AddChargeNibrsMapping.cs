using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddChargeNibrsMapping : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "NibrsCandidateCodes",
                table: "Charges",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsMappingKind",
                table: "Charges",
                type: "TEXT",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsMappingText",
                table: "Charges",
                type: "TEXT",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NibrsCandidateCodes",
                table: "Charges");

            migrationBuilder.DropColumn(
                name: "NibrsMappingKind",
                table: "Charges");

            migrationBuilder.DropColumn(
                name: "NibrsMappingText",
                table: "Charges");
        }
    }
}
