using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class CourtOrderCarryOut : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DoneAtUtc",
                table: "CourtOrderScopeLines",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "JournalEntryId",
                table: "CourtOrderScopeLines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "WasRestricted",
                table: "CourtOrderScopeLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "CarriedOutAtUtc",
                table: "CourtOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CarriedOutByUserId",
                table: "CourtOrders",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CourtOrderCopiesLeft",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Recipient = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    OnDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Format = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    LineIds = table.Column<string>(type: "text", nullable: false),
                    IsOfIncident = table.Column<bool>(type: "boolean", nullable: false),
                    OfIncidentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourtOrderCopiesLeft", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CourtOrderCopiesLeft_CourtOrders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "CourtOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CourtOrderPendingFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Store = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Key = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    ListedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourtOrderPendingFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CourtOrderPendingFiles_CourtOrders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "CourtOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CourtOrderStoreCounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    LineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Store = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Found = table.Column<int>(type: "integer", nullable: false),
                    Cleared = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourtOrderStoreCounts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CourtOrderStoreCounts_CourtOrders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "CourtOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrders_CarriedOutAtUtc",
                table: "CourtOrders",
                column: "CarriedOutAtUtc",
                filter: "\"CarriedOutAtUtc\" IS NOT NULL AND \"Status\" = 'Confirmed'");

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrderCopiesLeft_OfIncidentId",
                table: "CourtOrderCopiesLeft",
                column: "OfIncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrderCopiesLeft_OrderId",
                table: "CourtOrderCopiesLeft",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrderPendingFiles_OrderId",
                table: "CourtOrderPendingFiles",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrderStoreCounts_OrderId_LineId_Store",
                table: "CourtOrderStoreCounts",
                columns: new[] { "OrderId", "LineId", "Store" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CourtOrderCopiesLeft");

            migrationBuilder.DropTable(
                name: "CourtOrderPendingFiles");

            migrationBuilder.DropTable(
                name: "CourtOrderStoreCounts");

            migrationBuilder.DropIndex(
                name: "IX_CourtOrders_CarriedOutAtUtc",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "DoneAtUtc",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "JournalEntryId",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "WasRestricted",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "CarriedOutAtUtc",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "CarriedOutByUserId",
                table: "CourtOrders");
        }
    }
}
