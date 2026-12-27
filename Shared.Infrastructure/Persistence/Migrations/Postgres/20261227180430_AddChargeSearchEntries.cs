using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddChargeSearchEntries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ChargeSearchEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Words = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Finds = table.Column<string>(type: "character varying(620)", maxLength: 620, nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    StateCode = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    StatuteCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    StatuteCitation = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    OffenseName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Place = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChargeSearchEntries", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChargeSearchEntries_JurisdictionId_AgencyId_Kind_Key",
                table: "ChargeSearchEntries",
                columns: new[] { "JurisdictionId", "AgencyId", "Kind", "Key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ChargeSearchEntries");
        }
    }
}
