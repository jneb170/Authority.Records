using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddRecordRestrictions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RecordAccessGrants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<int>(type: "integer", nullable: false),
                    GrantedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecordAccessGrants", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RestrictedRecords",
                columns: table => new
                {
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Restrictions = table.Column<int>(type: "integer", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RestrictedRecords", x => x.RecordId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RecordAccessGrants_JurisdictionId_AgencyId",
                table: "RecordAccessGrants",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_RecordAccessGrants_RecordId_UserId_Reason",
                table: "RecordAccessGrants",
                columns: new[] { "RecordId", "UserId", "Reason" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RestrictedRecords_JurisdictionId_AgencyId",
                table: "RestrictedRecords",
                columns: new[] { "JurisdictionId", "AgencyId" });

            // The data step: edited Command, Supervisor and Records roles keep their sight of juvenile records, each
            // change audited first (RestrictedJuvenileGrant says which roles and why).
            migrationBuilder.Sql(RestrictedJuvenileGrant.Audit);
            migrationBuilder.Sql(RestrictedJuvenileGrant.Grant);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The permission given to edited roles is not taken back: which roles gained it is in the audit log.
            migrationBuilder.DropTable(
                name: "RecordAccessGrants");

            migrationBuilder.DropTable(
                name: "RestrictedRecords");
        }
    }
}
