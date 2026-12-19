using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class OfficersOfRecord : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BadgeNumber",
                table: "Personnel",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OfficersOfRecord",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    BadgeNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OtherAgency = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    NamedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NamedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfficersOfRecord", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Personnel_OneBadge",
                table: "Personnel",
                columns: new[] { "JurisdictionId", "AgencyId", "BadgeNumber" },
                unique: true,
                filter: "\"BadgeNumber\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OfficersOfRecord_JurisdictionId_AgencyId",
                table: "OfficersOfRecord",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_OfficersOfRecord_OneReporting",
                table: "OfficersOfRecord",
                column: "OwnerId",
                unique: true,
                filter: "\"Role\" = 'Reporting'");

            migrationBuilder.CreateIndex(
                name: "IX_OfficersOfRecord_OwnerId_Role_Position",
                table: "OfficersOfRecord",
                columns: new[] { "OwnerId", "Role", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_OfficersOfRecord_UserId_OwnerType",
                table: "OfficersOfRecord",
                columns: new[] { "UserId", "OwnerType" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OfficersOfRecord");

            migrationBuilder.DropIndex(
                name: "IX_Personnel_OneBadge",
                table: "Personnel");

            migrationBuilder.DropColumn(
                name: "BadgeNumber",
                table: "Personnel");
        }
    }
}
