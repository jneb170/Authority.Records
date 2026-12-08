using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddNibrsSubmissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NibrsSubmissionFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Length = table.Column<int>(type: "integer", nullable: false),
                    LineCount = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NibrsSubmissionFiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NibrsSubmissionResponses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    FileName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Length = table.Column<int>(type: "integer", nullable: false),
                    LineCount = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    HasEndingRecord = table.Column<bool>(type: "boolean", nullable: false),
                    MatchedCount = table.Column<int>(type: "integer", nullable: false),
                    UnmatchedCount = table.Column<int>(type: "integer", nullable: false),
                    LoadedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LoadedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NibrsSubmissionResponses", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NibrsSubmissionResults",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ResponseId = table.Column<Guid>(type: "uuid", nullable: true),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Number = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    SegmentLevel = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    DataElement = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                    ValueInError = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    Message = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SubmissionRecordNumber = table.Column<int>(type: "integer", nullable: true),
                    ReturnedNumber = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    ResponseLine = table.Column<int>(type: "integer", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NibrsSubmissionResults", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NibrsSubmissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReportingYear = table.Column<int>(type: "integer", nullable: false),
                    ReportingMonth = table.Column<int>(type: "integer", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Format = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Ori = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: false),
                    ReportsCargoTheft = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ZeroReportRequested = table.Column<bool>(type: "boolean", nullable: false),
                    PreparedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreparedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FailureReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    FileSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    FileLineCount = table.Column<int>(type: "integer", nullable: false),
                    FileDownloadedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SentOn = table.Column<DateOnly>(type: "date", nullable: true),
                    SentAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SentByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    StateReference = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DiscardedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DiscardedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ResponseCount = table.Column<int>(type: "integer", nullable: false),
                    ItemChanges = table.Column<int>(type: "integer", nullable: false),
                    NewReportCount = table.Column<int>(type: "integer", nullable: false),
                    ReplacementCount = table.Column<int>(type: "integer", nullable: false),
                    DeleteCount = table.Column<int>(type: "integer", nullable: false),
                    HeldCount = table.Column<int>(type: "integer", nullable: false),
                    AcceptedCount = table.Column<int>(type: "integer", nullable: false),
                    AcceptedWithWarningsCount = table.Column<int>(type: "integer", nullable: false),
                    RejectedCount = table.Column<int>(type: "integer", nullable: false),
                    PendingCount = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("PK_NibrsSubmissions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NibrsSubmissionItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    ReportType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Action = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Held = table.Column<bool>(type: "boolean", nullable: false),
                    HoldReasons = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    HeldRules = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    HeldRuleCount = table.Column<int>(type: "integer", nullable: false),
                    Projection = table.Column<string>(type: "text", nullable: true),
                    ProjectionVersion = table.Column<int>(type: "integer", nullable: true),
                    Fingerprint = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ReportNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ContributingRecords = table.Column<string>(type: "text", nullable: true),
                    DeleteOri = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    DeleteNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DeleteDate = table.Column<DateOnly>(type: "date", nullable: true),
                    FirstLine = table.Column<int>(type: "integer", nullable: true),
                    LastLine = table.Column<int>(type: "integer", nullable: true),
                    DeleteLine = table.Column<int>(type: "integer", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    OutcomeAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OutcomeSource = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OutcomeResponseId = table.Column<Guid>(type: "uuid", nullable: true),
                    RejectedAfterAcceptance = table.Column<bool>(type: "boolean", nullable: false),
                    PriorOutcome = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    PriorOutcomeSource = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PriorOutcomeResponseId = table.Column<Guid>(type: "uuid", nullable: true),
                    PriorOutcomeAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReportStateUpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NibrsSubmissionItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NibrsSubmissionItems_NibrsSubmissions_SubmissionId",
                        column: x => x.SubmissionId,
                        principalTable: "NibrsSubmissions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NibrsSubmissionFiles_SubmissionId",
                table: "NibrsSubmissionFiles",
                column: "SubmissionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NibrsSubmissionItems_AgencyId_SourceKind_SourceId",
                table: "NibrsSubmissionItems",
                columns: new[] { "AgencyId", "SourceKind", "SourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_NibrsSubmissionItems_SubmissionId",
                table: "NibrsSubmissionItems",
                column: "SubmissionId");

            migrationBuilder.CreateIndex(
                name: "IX_NibrsSubmissionResponses_SubmissionId_LoadedAtUtc",
                table: "NibrsSubmissionResponses",
                columns: new[] { "SubmissionId", "LoadedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_NibrsSubmissionResponses_SubmissionId_Sequence_Live",
                table: "NibrsSubmissionResponses",
                columns: new[] { "SubmissionId", "Sequence" },
                unique: true,
                filter: "\"RemovedAtUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_NibrsSubmissionResults_ResponseId",
                table: "NibrsSubmissionResults",
                column: "ResponseId");

            migrationBuilder.CreateIndex(
                name: "IX_NibrsSubmissionResults_SubmissionId_ItemId",
                table: "NibrsSubmissionResults",
                columns: new[] { "SubmissionId", "ItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_NibrsSubmissions_AgencyId_ReportingYear_ReportingMonth",
                table: "NibrsSubmissions",
                columns: new[] { "AgencyId", "ReportingYear", "ReportingMonth" });

            migrationBuilder.CreateIndex(
                name: "IX_NibrsSubmissions_AgencyId_Sequence",
                table: "NibrsSubmissions",
                columns: new[] { "AgencyId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NibrsSubmissions_AgencyId_Unsent",
                table: "NibrsSubmissions",
                column: "AgencyId",
                unique: true,
                filter: "\"Status\" IN ('Preparing', 'Prepared')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NibrsSubmissionFiles");

            migrationBuilder.DropTable(
                name: "NibrsSubmissionItems");

            migrationBuilder.DropTable(
                name: "NibrsSubmissionResponses");

            migrationBuilder.DropTable(
                name: "NibrsSubmissionResults");

            migrationBuilder.DropTable(
                name: "NibrsSubmissions");
        }
    }
}
