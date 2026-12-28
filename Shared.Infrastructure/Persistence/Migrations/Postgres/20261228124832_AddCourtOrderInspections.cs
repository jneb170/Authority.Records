using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddCourtOrderInspections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "InspectionEndsOn",
                table: "CourtOrders",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InspectionPurpose",
                table: "CourtOrders",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InspectionReleasedTo",
                table: "CourtOrders",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InspectorKind",
                table: "CourtOrders",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InspectorName",
                table: "CourtOrders",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CourtOrderInspectionPrints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    LineId = table.Column<Guid>(type: "uuid", nullable: false),
                    InspectorKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    InspectorName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Purpose = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    EndsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReleasedTo = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourtOrderInspectionPrints", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CourtOrderInspectionPrints_CourtOrders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "CourtOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrderInspectionPrints_OrderId",
                table: "CourtOrderInspectionPrints",
                column: "OrderId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CourtOrderInspectionPrints");

            migrationBuilder.DropColumn(
                name: "InspectionEndsOn",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "InspectionPurpose",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "InspectionReleasedTo",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "InspectorKind",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "InspectorName",
                table: "CourtOrders");
        }
    }
}
