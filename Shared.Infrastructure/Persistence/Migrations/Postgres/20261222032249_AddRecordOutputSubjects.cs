using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddRecordOutputSubjects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RecordOutputSubjects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordOutputId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecordOutputSubjects", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecordOutputSubjects_RecordOutputs_RecordOutputId",
                        column: x => x.RecordOutputId,
                        principalTable: "RecordOutputs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RecordOutputSubjects_AgencyId_RecordType_RecordId",
                table: "RecordOutputSubjects",
                columns: new[] { "AgencyId", "RecordType", "RecordId" });

            migrationBuilder.CreateIndex(
                name: "IX_RecordOutputSubjects_RecordOutputId_RecordType_RecordId",
                table: "RecordOutputSubjects",
                columns: new[] { "RecordOutputId", "RecordType", "RecordId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RecordOutputSubjects");
        }
    }
}
