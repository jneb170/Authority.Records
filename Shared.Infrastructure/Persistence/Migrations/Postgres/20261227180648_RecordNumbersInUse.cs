using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// The list of numbers in use by incidents, arrests and citations (roadmap 3.10). The table alone: <c>RecordNumberList.SyncAsync</c> fills it at the same
    /// start, after this, and at every later one. The previous image runs beside it and knows nothing of it.
    /// </summary>
    public partial class RecordNumbersInUse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RecordNumbersInUse",
                columns: table => new
                {
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Number = table.Column<string>(type: "text", nullable: false),
                    Occurrence = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecordNumbersInUse", x => x.RecordId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RecordNumbersInUse_Number",
                table: "RecordNumbersInUse",
                columns: new[] { "JurisdictionId", "AgencyId", "RecordType", "Number", "Occurrence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RecordNumbersInUse_Shared",
                table: "RecordNumbersInUse",
                columns: new[] { "JurisdictionId", "AgencyId" },
                filter: "\"Occurrence\" > 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RecordNumbersInUse");
        }
    }
}
