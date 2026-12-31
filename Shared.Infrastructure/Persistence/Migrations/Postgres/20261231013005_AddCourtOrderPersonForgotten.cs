using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddCourtOrderPersonForgotten : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PersonGone",
                table: "CourtOrderScopeLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PersonForgottenAtUtc",
                table: "CourtOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PersonJournalEntryId",
                table: "CourtOrders",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PersonGone",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "PersonForgottenAtUtc",
                table: "CourtOrders");

            migrationBuilder.DropColumn(
                name: "PersonJournalEntryId",
                table: "CourtOrders");
        }
    }
}
