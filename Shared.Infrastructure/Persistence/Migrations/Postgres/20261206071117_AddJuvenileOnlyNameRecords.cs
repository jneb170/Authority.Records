using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddJuvenileOnlyNameRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CompletedDataSteps",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompletedDataSteps", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "JuvenileOnlyNameRecords",
                columns: table => new
                {
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    StampedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JuvenileOnlyNameRecords", x => new { x.NameId, x.RecordId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_JuvenileOnlyNameRecords_JurisdictionId_AgencyId",
                table: "JuvenileOnlyNameRecords",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_JuvenileOnlyNameRecords_RecordId",
                table: "JuvenileOnlyNameRecords",
                column: "RecordId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CompletedDataSteps");

            migrationBuilder.DropTable(
                name: "JuvenileOnlyNameRecords");
        }
    }
}
