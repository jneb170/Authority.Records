using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class TexasDrugSeizure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "TexasAmphetamineLabs",
                table: "Incidents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TexasCrackCocaineLabs",
                table: "Incidents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TexasMarijuanaFieldCount",
                table: "Incidents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TexasMarijuanaFieldType",
                table: "Incidents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TexasMethamphetamineLabs",
                table: "Incidents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TexasOtherLabs",
                table: "Incidents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TexasP2pLabs",
                table: "Incidents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TexasPcpLabs",
                table: "Incidents",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "IncidentTexasPrecursors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    LineNumber = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    Measurement = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentTexasPrecursors", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentTexasPrecursors_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentTexasPrecursors_IncidentId_Measurement",
                table: "IncidentTexasPrecursors",
                columns: new[] { "IncidentId", "Measurement" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IncidentTexasPrecursors");

            migrationBuilder.DropColumn(
                name: "TexasAmphetamineLabs",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "TexasCrackCocaineLabs",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "TexasMarijuanaFieldCount",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "TexasMarijuanaFieldType",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "TexasMethamphetamineLabs",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "TexasOtherLabs",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "TexasP2pLabs",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "TexasPcpLabs",
                table: "Incidents");
        }
    }
}
