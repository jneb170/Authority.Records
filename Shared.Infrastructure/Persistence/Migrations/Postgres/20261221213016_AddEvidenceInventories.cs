using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Roadmap 1.11 PR 6 (D19): the counts of evidence storage locations and their lines, with the chain of custody's triggers: a
    /// line is insert-only (no <c>UPDATE</c>, <c>DELETE</c> or <c>TRUNCATE</c>), a count never deleted. New tables only and no row
    /// inserted, so the previous image runs on this schema.
    /// </summary>
    public partial class AddEvidenceInventories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EvidenceInventories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'80000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: false),
                    LocationPath = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: false),
                    SubtreePath = table.Column<string>(type: "character varying(198)", maxLength: 198, nullable: false),
                    OpenedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    OpenedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    OpenedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConductorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConductorName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    WitnessUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WitnessName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ExpectedCount = table.Column<int>(type: "integer", nullable: false),
                    LastSequence = table.Column<int>(type: "integer", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelledAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClosedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    CancelReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DiscrepancyCount = table.Column<int>(type: "integer", nullable: true),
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
                    table.PrimaryKey("PK_EvidenceInventories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvidenceInventories_EvidenceStorageLocations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "EvidenceStorageLocations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EvidenceInventoryLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceInventoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Result = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TagNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    EvidenceItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    ItemSequence = table.Column<int>(type: "integer", nullable: true),
                    ItemStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ItemLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    ItemLocationPath = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    ScannedLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    ScannedLocationPath = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvidenceInventoryLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvidenceInventoryLines_EvidenceInventories_EvidenceInventor~",
                        column: x => x.EvidenceInventoryId,
                        principalTable: "EvidenceInventories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EvidenceInventoryLines_EvidenceItems_EvidenceItemId",
                        column: x => x.EvidenceItemId,
                        principalTable: "EvidenceItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EvidenceInventoryLines_EvidenceStorageLocations_ItemLocatio~",
                        column: x => x.ItemLocationId,
                        principalTable: "EvidenceStorageLocations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EvidenceInventoryLines_EvidenceStorageLocations_ScannedLoca~",
                        column: x => x.ScannedLocationId,
                        principalTable: "EvidenceStorageLocations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceInventories_AgencyId_Status",
                table: "EvidenceInventories",
                columns: new[] { "AgencyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceInventories_JurisdictionId_AgencyId_OpenedAtUtc",
                table: "EvidenceInventories",
                columns: new[] { "JurisdictionId", "AgencyId", "OpenedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceInventories_LocationId",
                table: "EvidenceInventories",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceInventories_RecordNumber",
                table: "EvidenceInventories",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceInventoryLines_EvidenceInventoryId_Sequence",
                table: "EvidenceInventoryLines",
                columns: new[] { "EvidenceInventoryId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceInventoryLines_EvidenceInventoryId_TagNumber_Sequen~",
                table: "EvidenceInventoryLines",
                columns: new[] { "EvidenceInventoryId", "TagNumber", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceInventoryLines_EvidenceItemId",
                table: "EvidenceInventoryLines",
                column: "EvidenceItemId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceInventoryLines_ItemLocationId",
                table: "EvidenceInventoryLines",
                column: "ItemLocationId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceInventoryLines_JurisdictionId_AgencyId",
                table: "EvidenceInventoryLines",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceInventoryLines_ScannedLocationId",
                table: "EvidenceInventoryLines",
                column: "ScannedLocationId");

            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateNeverDeleted("EvidenceInventories"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateAppendOnly("EvidenceInventoryLines"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropAppendOnly("EvidenceInventoryLines"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropNeverDeleted("EvidenceInventories"));

            migrationBuilder.DropTable(
                name: "EvidenceInventoryLines");

            migrationBuilder.DropTable(
                name: "EvidenceInventories");
        }
    }
}
