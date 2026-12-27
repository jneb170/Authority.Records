using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddRecentRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RecentRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastOpenedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastUsedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecentRecords", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RecentRecords_JurisdictionId_AgencyId_LastAtUtc",
                table: "RecentRecords",
                columns: new[] { "JurisdictionId", "AgencyId", "LastAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RecentRecords_UserId_AgencyId_LastAtUtc",
                table: "RecentRecords",
                columns: new[] { "UserId", "AgencyId", "LastAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RecentRecords_UserId_AgencyId_RecordType_RecordId",
                table: "RecentRecords",
                columns: new[] { "UserId", "AgencyId", "RecordType", "RecordId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RecentRecords");
        }
    }
}
