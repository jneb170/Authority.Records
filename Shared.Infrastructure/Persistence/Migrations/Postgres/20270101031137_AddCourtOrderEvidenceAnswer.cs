using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddCourtOrderEvidenceAnswer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EvidenceAnswer",
                table: "CourtOrders",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EvidenceAnsweredAtUtc",
                table: "CourtOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EvidenceAnsweredByUserId",
                table: "CourtOrders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EvidenceLeftItemIds",
                table: "CourtOrders",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EvidenceAnswer",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "EvidenceAnsweredAtUtc",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "EvidenceAnsweredByUserId",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "EvidenceLeftItemIds",
                table: "CourtOrders");
        }
    }
}
