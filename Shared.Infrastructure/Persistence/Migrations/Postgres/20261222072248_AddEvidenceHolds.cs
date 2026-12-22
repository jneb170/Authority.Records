using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Roadmap 1.11 PR 4a (D11): the holds placed on evidence items and reports, and what lifted or released them, with the chain of
    /// custody's triggers: both are insert-only (no <c>UPDATE</c>, <c>DELETE</c> or <c>TRUNCATE</c>). New tables only and no row
    /// inserted, so the previous image runs on this schema.
    /// </summary>
    public partial class AddEvidenceHolds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EvidenceHolds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Court = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    OrderNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PlacedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PlacedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlacedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvidenceHolds", x => x.Id);
                    table.CheckConstraint("CK_EvidenceHolds_ItemOrReport", "(\"EvidenceItemId\" IS NOT NULL AND \"OwnerType\" IS NULL AND \"OwnerId\" IS NULL) OR (\"EvidenceItemId\" IS NULL AND \"OwnerType\" IS NOT NULL AND \"OwnerId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_EvidenceHolds_EvidenceItems_EvidenceItemId",
                        column: x => x.EvidenceItemId,
                        principalTable: "EvidenceItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EvidenceHoldReleases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    EvidenceHoldId = table.Column<Guid>(type: "uuid", nullable: true),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    EvidenceItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    Court = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ProsecutionConcludedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    CoversFilingsUntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvidenceHoldReleases", x => x.Id);
                    table.CheckConstraint("CK_EvidenceHoldReleases_HoldOrReport", "(\"EvidenceHoldId\" IS NOT NULL AND \"OwnerType\" IS NULL AND \"OwnerId\" IS NULL) OR (\"EvidenceHoldId\" IS NULL AND \"OwnerType\" IS NOT NULL AND \"OwnerId\" IS NOT NULL)");
                    table.CheckConstraint("CK_EvidenceHoldReleases_ItemOfALink", "(\"EvidenceItemId\" IS NOT NULL) = (\"Kind\" = 'LinkEnded')");
                    table.ForeignKey(
                        name: "FK_EvidenceHoldReleases_EvidenceHolds_EvidenceHoldId",
                        column: x => x.EvidenceHoldId,
                        principalTable: "EvidenceHolds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EvidenceHoldReleases_EvidenceItems_EvidenceItemId",
                        column: x => x.EvidenceItemId,
                        principalTable: "EvidenceItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceHoldReleases_AgencyId_OwnerId",
                table: "EvidenceHoldReleases",
                columns: new[] { "AgencyId", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceHoldReleases_EvidenceHoldId",
                table: "EvidenceHoldReleases",
                column: "EvidenceHoldId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceHoldReleases_EvidenceItemId",
                table: "EvidenceHoldReleases",
                column: "EvidenceItemId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceHoldReleases_JurisdictionId_AgencyId",
                table: "EvidenceHoldReleases",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceHolds_AgencyId_OwnerId",
                table: "EvidenceHolds",
                columns: new[] { "AgencyId", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceHolds_EvidenceItemId",
                table: "EvidenceHolds",
                column: "EvidenceItemId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceHolds_JurisdictionId_AgencyId",
                table: "EvidenceHolds",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateAppendOnly("EvidenceHolds"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateAppendOnly("EvidenceHoldReleases"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropAppendOnly("EvidenceHoldReleases"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropAppendOnly("EvidenceHolds"));

            migrationBuilder.DropTable(
                name: "EvidenceHoldReleases");

            migrationBuilder.DropTable(
                name: "EvidenceHolds");
        }
    }
}
