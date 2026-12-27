using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddHomeNoticesAndToDos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OwnToDos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Text = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DoneAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnToDos", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorkNotices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Topic = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    AboutId = table.Column<Guid>(type: "uuid", nullable: false),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    HappenedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ClearedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkNotices", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OwnToDos_JurisdictionId_AgencyId_CreatedAtUtc",
                table: "OwnToDos",
                columns: new[] { "JurisdictionId", "AgencyId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OwnToDos_UserId_AgencyId_CreatedAtUtc",
                table: "OwnToDos",
                columns: new[] { "UserId", "AgencyId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkNotices_AboutId_Topic_UserId_AgencyId",
                table: "WorkNotices",
                columns: new[] { "AboutId", "Topic", "UserId", "AgencyId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkNotices_JurisdictionId_AgencyId_HappenedAtUtc",
                table: "WorkNotices",
                columns: new[] { "JurisdictionId", "AgencyId", "HappenedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkNotices_RecordId",
                table: "WorkNotices",
                column: "RecordId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkNotices_UserId_AgencyId_HappenedAtUtc",
                table: "WorkNotices",
                columns: new[] { "UserId", "AgencyId", "HappenedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OwnToDos");

            migrationBuilder.DropTable(
                name: "WorkNotices");
        }
    }
}
