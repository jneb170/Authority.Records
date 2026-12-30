using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddCourtOrderLetters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsReduced",
                table: "CourtOrders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastClearedAtUtc",
                table: "CourtOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReductionJournalEntryId",
                table: "CourtOrders",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CourtOrderLetters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    SentOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Method = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    IsOfEarlierReceipt = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourtOrderLetters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CourtOrderLetters_CourtOrders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "CourtOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrderLetters_OrderId_Kind",
                table: "CourtOrderLetters",
                columns: new[] { "OrderId", "Kind" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CourtOrderLetters");

            migrationBuilder.DropColumn(
                name: "IsReduced",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "LastClearedAtUtc",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "ReductionJournalEntryId",
                table: "CourtOrders");
        }
    }
}
