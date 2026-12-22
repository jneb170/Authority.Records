using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Roadmap 1.11 PR 5a-2 (D14 to D16): what was carried out on a disposition request, insert-only (no <c>UPDATE</c>, <c>DELETE</c> or
    /// <c>TRUNCATE</c>), and what the custody event that carries it out records: its request, which the table already had a column for, the
    /// day a kept item is looked at again, and how an item was destroyed. A new table and two empty columns, and no row inserted, so the
    /// previous image runs on this schema.
    /// </summary>
    public partial class AddEvidenceDispositionOutcomes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DestructionMethodCode",
                table: "EvidenceCustodyEvents",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ReviewOn",
                table: "EvidenceCustodyEvents",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EvidenceDispositionOutcomes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceDispositionRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    TermsVersion = table.Column<int>(type: "integer", nullable: false),
                    EvidenceCustodyEventId = table.Column<Guid>(type: "uuid", nullable: false),
                    CarriedOutAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CarriedOutByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CarriedOutByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    WitnessUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WitnessName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    WitnessConfirmedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvidenceDispositionOutcomes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvidenceDispositionOutcomes_EvidenceCustodyEvents_EvidenceC~",
                        column: x => x.EvidenceCustodyEventId,
                        principalTable: "EvidenceCustodyEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EvidenceDispositionOutcomes_EvidenceDispositionRequests_Evi~",
                        column: x => x.EvidenceDispositionRequestId,
                        principalTable: "EvidenceDispositionRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EvidenceDispositionOutcomes_EvidenceItems_EvidenceItemId",
                        column: x => x.EvidenceItemId,
                        principalTable: "EvidenceItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceCustodyEvents_DispositionRequestId",
                table: "EvidenceCustodyEvents",
                column: "DispositionRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionOutcomes_EvidenceCustodyEventId",
                table: "EvidenceDispositionOutcomes",
                column: "EvidenceCustodyEventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionOutcomes_EvidenceDispositionRequestId_Ev~",
                table: "EvidenceDispositionOutcomes",
                columns: new[] { "EvidenceDispositionRequestId", "EvidenceItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionOutcomes_EvidenceItemId",
                table: "EvidenceDispositionOutcomes",
                column: "EvidenceItemId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionOutcomes_JurisdictionId_AgencyId",
                table: "EvidenceDispositionOutcomes",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.AddForeignKey(
                name: "FK_EvidenceCustodyEvents_EvidenceDispositionRequests_Dispositi~",
                table: "EvidenceCustodyEvents",
                column: "DispositionRequestId",
                principalTable: "EvidenceDispositionRequests",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateAppendOnly("EvidenceDispositionOutcomes"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropAppendOnly("EvidenceDispositionOutcomes"));

            migrationBuilder.DropForeignKey(
                name: "FK_EvidenceCustodyEvents_EvidenceDispositionRequests_Dispositi~",
                table: "EvidenceCustodyEvents");

            migrationBuilder.DropTable(
                name: "EvidenceDispositionOutcomes");

            migrationBuilder.DropIndex(
                name: "IX_EvidenceCustodyEvents_DispositionRequestId",
                table: "EvidenceCustodyEvents");

            migrationBuilder.DropColumn(
                name: "DestructionMethodCode",
                table: "EvidenceCustodyEvents");

            migrationBuilder.DropColumn(
                name: "ReviewOn",
                table: "EvidenceCustodyEvents");
        }
    }
}
