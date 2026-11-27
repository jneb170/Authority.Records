using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddRecordsRelease : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReleaseRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AgencyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Number = table.Column<long>(type: "INTEGER", nullable: false),
                    RequesterName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    RequesterOrganization = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    RequesterContact = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    RequesterKind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ReceivedVia = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    PostmarkedOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    ClockStartsOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    StatutoryDueOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    OriginalStatutoryDueOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    ProductionDueOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    ProductionPromisedOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    TargetDueOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    DueOnSetByHand = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    DueOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    RulingSubmissionDueOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    ClarificationSentOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    ClarificationMethod = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    ClarificationWithdrawalOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Disposition = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    ClosingSummary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    AssignedToUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ContentVersion = table.Column<Guid>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "TEXT", nullable: true),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseRequests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "VictimPseudonyms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AgencyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    InvolvementId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "TEXT", nullable: false),
                    NameId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Pseudonym = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Basis = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    BasisCitation = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    FormReceivedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    WithdrawnByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    WithdrawalReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ContentVersion = table.Column<Guid>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "TEXT", nullable: true),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VictimPseudonyms", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseRequestEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    OnDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Note = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    AtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ByUserId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseRequestEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReleaseRequestEntries_ReleaseRequests_RequestId",
                        column: x => x.RequestId,
                        principalTable: "ReleaseRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseRequestRecordLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordType = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    RecordId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseRequestRecordLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReleaseRequestRecordLinks_ReleaseRequests_RequestId",
                        column: x => x.RequestId,
                        principalTable: "ReleaseRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VictimPseudonymDuties",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PseudonymId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Duty = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    OnDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    AtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ByUserId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VictimPseudonymDuties", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VictimPseudonymDuties_VictimPseudonyms_PseudonymId",
                        column: x => x.PseudonymId,
                        principalTable: "VictimPseudonyms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseRequestEntries_RequestId",
                table: "ReleaseRequestEntries",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseRequestRecordLinks_RecordType_RecordId",
                table: "ReleaseRequestRecordLinks",
                columns: new[] { "RecordType", "RecordId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseRequestRecordLinks_RequestId",
                table: "ReleaseRequestRecordLinks",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseRequests_AgencyId_Status_DueOn",
                table: "ReleaseRequests",
                columns: new[] { "AgencyId", "Status", "DueOn" });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseRequests_AgencyId_Year_Number",
                table: "ReleaseRequests",
                columns: new[] { "AgencyId", "Year", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VictimPseudonymDuties_PseudonymId",
                table: "VictimPseudonymDuties",
                column: "PseudonymId");

            migrationBuilder.CreateIndex(
                name: "IX_VictimPseudonyms_AgencyId_OwnerType_OwnerId",
                table: "VictimPseudonyms",
                columns: new[] { "AgencyId", "OwnerType", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_VictimPseudonyms_InvolvementId",
                table: "VictimPseudonyms",
                column: "InvolvementId",
                unique: true,
                filter: "[WithdrawnAtUtc] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReleaseRequestEntries");

            migrationBuilder.DropTable(
                name: "ReleaseRequestRecordLinks");

            migrationBuilder.DropTable(
                name: "VictimPseudonymDuties");

            migrationBuilder.DropTable(
                name: "ReleaseRequests");

            migrationBuilder.DropTable(
                name: "VictimPseudonyms");
        }
    }
}
