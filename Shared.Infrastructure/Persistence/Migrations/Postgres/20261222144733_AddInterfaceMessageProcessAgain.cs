using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddInterfaceMessageProcessAgain : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "EarlierAttempts",
                table: "InterfaceMessages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "ProcessAgainByUserId",
                table: "InterfaceMessages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ProcessAgainUtc",
                table: "InterfaceMessages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMessages_NeedsPerson",
                table: "InterfaceMessages",
                columns: new[] { "AgencyId", "ReceivedUtc" },
                filter: "\"Outcome\" IN ('Held', 'Failed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InterfaceMessages_NeedsPerson",
                table: "InterfaceMessages");

            migrationBuilder.DropColumn(
                name: "EarlierAttempts",
                table: "InterfaceMessages");

            migrationBuilder.DropColumn(
                name: "ProcessAgainByUserId",
                table: "InterfaceMessages");

            migrationBuilder.DropColumn(
                name: "ProcessAgainUtc",
                table: "InterfaceMessages");
        }
    }
}
