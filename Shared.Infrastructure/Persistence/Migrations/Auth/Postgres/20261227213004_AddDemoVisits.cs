using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Auth.Postgres
{
    /// <inheritdoc />
    public partial class AddDemoVisits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DemoVisits",
                schema: "auth",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastActiveUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SessionId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Roles = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Address = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    City = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Region = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Country = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PlaceCheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Automatic = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DemoVisits", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DemoVisits_PlaceCheckedUtc",
                schema: "auth",
                table: "DemoVisits",
                column: "PlaceCheckedUtc",
                filter: "\"PlaceCheckedUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DemoVisits_SessionId",
                schema: "auth",
                table: "DemoVisits",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_DemoVisits_StartedUtc",
                schema: "auth",
                table: "DemoVisits",
                column: "StartedUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DemoVisits",
                schema: "auth");
        }
    }
}
