using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Roadmap 1.11 PR 5a-1 (D14, D15): the requests to dispose of evidence, with each version of their terms, their items, the sign-offs
    /// and the decisions. The terms, sign-offs and decisions are insert-only (no <c>UPDATE</c>, <c>DELETE</c> or <c>TRUNCATE</c>); a
    /// request and its items change as they move, and are never deleted. New tables only and no row inserted, so the previous image
    /// runs on this schema.
    /// </summary>
    public partial class AddEvidenceDispositions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EvidenceDispositionRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'90000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TermsVersion = table.Column<int>(type: "integer", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    RequestedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CancelledAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelledByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CancelledByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    CancelReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_EvidenceDispositionRequests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EvidenceDispositionDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceDispositionRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    TermsVersion = table.Column<int>(type: "integer", nullable: false),
                    Approved = table.Column<bool>(type: "boolean", nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DecidedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DecidedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvidenceDispositionDecisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvidenceDispositionDecisions_EvidenceDispositionRequests_Ev~",
                        column: x => x.EvidenceDispositionRequestId,
                        principalTable: "EvidenceDispositionRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EvidenceDispositionDecisions_EvidenceItems_EvidenceItemId",
                        column: x => x.EvidenceItemId,
                        principalTable: "EvidenceItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EvidenceDispositionItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceDispositionRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    AddedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AddedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    HoldStartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReclassifiedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EndedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    EndedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvidenceDispositionItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvidenceDispositionItems_EvidenceDispositionRequests_Eviden~",
                        column: x => x.EvidenceDispositionRequestId,
                        principalTable: "EvidenceDispositionRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EvidenceDispositionItems_EvidenceItems_EvidenceItemId",
                        column: x => x.EvidenceItemId,
                        principalTable: "EvidenceItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EvidenceSignOffs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceDispositionRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    TermsVersion = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ForOfficerWhoLeft = table.Column<bool>(type: "boolean", nullable: false),
                    ProsecutorName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    ProsecutorOffice = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    SignedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    DocumentReference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvidenceSignOffs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvidenceSignOffs_EvidenceDispositionRequests_EvidenceDispos~",
                        column: x => x.EvidenceDispositionRequestId,
                        principalTable: "EvidenceDispositionRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EvidenceSignOffs_EvidenceItems_EvidenceItemId",
                        column: x => x.EvidenceItemId,
                        principalTable: "EvidenceItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EvidenceDispositionTerms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceDispositionRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    PartyCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PartyReference = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DestructionMethodCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ReviewOn = table.Column<DateOnly>(type: "date", nullable: true),
                    CourtOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    OrderDirectsDisposition = table.Column<bool>(type: "boolean", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvidenceDispositionTerms", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvidenceDispositionTerms_CourtOrders_CourtOrderId",
                        column: x => x.CourtOrderId,
                        principalTable: "CourtOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EvidenceDispositionTerms_EvidenceDispositionRequests_Eviden~",
                        column: x => x.EvidenceDispositionRequestId,
                        principalTable: "EvidenceDispositionRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionDecisions_EvidenceDispositionRequestId_E~",
                table: "EvidenceDispositionDecisions",
                columns: new[] { "EvidenceDispositionRequestId", "EvidenceItemId", "TermsVersion" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionDecisions_EvidenceItemId",
                table: "EvidenceDispositionDecisions",
                column: "EvidenceItemId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionDecisions_JurisdictionId_AgencyId",
                table: "EvidenceDispositionDecisions",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionItems_EvidenceDispositionRequestId",
                table: "EvidenceDispositionItems",
                column: "EvidenceDispositionRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionItems_EvidenceItemId",
                table: "EvidenceDispositionItems",
                column: "EvidenceItemId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionItems_EvidenceItemId_Open",
                table: "EvidenceDispositionItems",
                column: "EvidenceItemId",
                unique: true,
                filter: "\"State\" = 'Open'");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionItems_JurisdictionId_AgencyId",
                table: "EvidenceDispositionItems",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionRequests_AgencyId_Status",
                table: "EvidenceDispositionRequests",
                columns: new[] { "AgencyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionRequests_JurisdictionId_AgencyId_Request~",
                table: "EvidenceDispositionRequests",
                columns: new[] { "JurisdictionId", "AgencyId", "RequestedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionRequests_RecordNumber",
                table: "EvidenceDispositionRequests",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceSignOffs_EvidenceDispositionRequestId_EvidenceItemI~",
                table: "EvidenceSignOffs",
                columns: new[] { "EvidenceDispositionRequestId", "EvidenceItemId", "TermsVersion", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceSignOffs_EvidenceItemId",
                table: "EvidenceSignOffs",
                column: "EvidenceItemId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceSignOffs_JurisdictionId_AgencyId",
                table: "EvidenceSignOffs",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionTerms_CourtOrderId",
                table: "EvidenceDispositionTerms",
                column: "CourtOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionTerms_EvidenceDispositionRequestId_Versi~",
                table: "EvidenceDispositionTerms",
                columns: new[] { "EvidenceDispositionRequestId", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionTerms_JurisdictionId_AgencyId",
                table: "EvidenceDispositionTerms",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateNeverDeleted("EvidenceDispositionRequests"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateNeverDeleted("EvidenceDispositionItems"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateAppendOnly("EvidenceDispositionTerms"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateAppendOnly("EvidenceSignOffs"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateAppendOnly("EvidenceDispositionDecisions"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropAppendOnly("EvidenceDispositionDecisions"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropAppendOnly("EvidenceSignOffs"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropAppendOnly("EvidenceDispositionTerms"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropNeverDeleted("EvidenceDispositionItems"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropNeverDeleted("EvidenceDispositionRequests"));

            migrationBuilder.DropTable(
                name: "EvidenceDispositionDecisions");

            migrationBuilder.DropTable(
                name: "EvidenceDispositionItems");

            migrationBuilder.DropTable(
                name: "EvidenceSignOffs");

            migrationBuilder.DropTable(
                name: "EvidenceDispositionTerms");

            migrationBuilder.DropTable(
                name: "EvidenceDispositionRequests");
        }
    }
}
