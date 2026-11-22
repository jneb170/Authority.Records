using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddCaseFiling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FilingDraftCount",
                table: "CaseReadModels",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "FilingInCustodySinceUtc",
                table: "CaseReadModels",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FilingNeedsRefiling",
                table: "CaseReadModels",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "FilingsAwaitingDecision",
                table: "CaseReadModels",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "LatestFilingStatus",
                table: "CaseReadModels",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UnfiledArrestAtUtc",
                table: "CaseReadModels",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CaseFilings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    DefendantNameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProsecutorOfficeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustodyStatus = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    RefilesFilingId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DraftedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DraftedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FiledAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    FiledByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FilingMethod = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    ProsecutorCaseNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    DecidedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DecidedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DeclineReason = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    DiscardedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DiscardedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilings_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingCharges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FilingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Stage = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    ChargeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Counts = table.Column<int>(type: "int", nullable: false),
                    OffenseName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    StatuteCitation = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    OffenseLevel = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    DpsOffenseCode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilingCharges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingCharges_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingChecklistAnswers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FilingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    ItemCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Label = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Answer = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilingChecklistAnswers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingChecklistAnswers_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingDisclosedItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FilingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DisclosureNumber = table.Column<int>(type: "int", nullable: false),
                    ItemType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Fingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilingDisclosedItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingDisclosedItems_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingDisclosures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FilingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    DisclosedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CertifiedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilingDisclosures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingDisclosures_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingExports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FilingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DisclosureNumber = table.Column<int>(type: "int", nullable: true),
                    ExportedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExportedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilingExports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingExports_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingPackets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FilingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DisclosureNumber = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilingPackets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingPackets_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingCharges_ChargeId",
                table: "CaseFilingCharges",
                column: "ChargeId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingCharges_FilingId",
                table: "CaseFilingCharges",
                column: "FilingId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingChecklistAnswers_FilingId",
                table: "CaseFilingChecklistAnswers",
                column: "FilingId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingDisclosedItems_FilingId",
                table: "CaseFilingDisclosedItems",
                column: "FilingId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingDisclosedItems_ItemType_ItemId",
                table: "CaseFilingDisclosedItems",
                columns: new[] { "ItemType", "ItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingDisclosures_FilingId_Number",
                table: "CaseFilingDisclosures",
                columns: new[] { "FilingId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingExports_FilingId_ExportedAtUtc",
                table: "CaseFilingExports",
                columns: new[] { "FilingId", "ExportedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingExports_JurisdictionId_AgencyId",
                table: "CaseFilingExports",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingPackets_FilingId_DisclosureNumber",
                table: "CaseFilingPackets",
                columns: new[] { "FilingId", "DisclosureNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingPackets_JurisdictionId_AgencyId",
                table: "CaseFilingPackets",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilings_CaseId_Number",
                table: "CaseFilings",
                columns: new[] { "CaseId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilings_DefendantNameId",
                table: "CaseFilings",
                column: "DefendantNameId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilings_JurisdictionId_AgencyId_Status",
                table: "CaseFilings",
                columns: new[] { "JurisdictionId", "AgencyId", "Status" });

            // Cases on incidents that already have an arrest: none has a filing yet, so each such
            // arrest is unfiled and the case belongs in "To file". Plain SQL that runs on both providers.
            // Arrest times are agency wall-clock time; the next projection or rebuild stores the UTC time.
            migrationBuilder.Sql(
                "UPDATE CaseReadModels SET UnfiledArrestAtUtc = (" +
                "SELECT MIN(a.ArrestedAt) FROM IncidentArrestLinks l INNER JOIN Arrests a ON a.Id = l.ArrestId " +
                "WHERE l.IncidentId = CaseReadModels.IncidentId AND l.IsDeleted = 0 AND a.IsDeleted = 0);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CaseFilingCharges");

            migrationBuilder.DropTable(
                name: "CaseFilingChecklistAnswers");

            migrationBuilder.DropTable(
                name: "CaseFilingDisclosedItems");

            migrationBuilder.DropTable(
                name: "CaseFilingDisclosures");

            migrationBuilder.DropTable(
                name: "CaseFilingExports");

            migrationBuilder.DropTable(
                name: "CaseFilingPackets");

            migrationBuilder.DropTable(
                name: "CaseFilings");

            migrationBuilder.DropColumn(
                name: "FilingDraftCount",
                table: "CaseReadModels");

            migrationBuilder.DropColumn(
                name: "FilingInCustodySinceUtc",
                table: "CaseReadModels");

            migrationBuilder.DropColumn(
                name: "FilingNeedsRefiling",
                table: "CaseReadModels");

            migrationBuilder.DropColumn(
                name: "FilingsAwaitingDecision",
                table: "CaseReadModels");

            migrationBuilder.DropColumn(
                name: "LatestFilingStatus",
                table: "CaseReadModels");

            migrationBuilder.DropColumn(
                name: "UnfiledArrestAtUtc",
                table: "CaseReadModels");
        }
    }
}
