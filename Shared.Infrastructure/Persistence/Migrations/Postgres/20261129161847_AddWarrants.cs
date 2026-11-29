using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddWarrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Warrants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'60000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TypeId = table.Column<Guid>(type: "uuid", nullable: false),
                    WarrantNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    CourtCaseNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    IssuingCourtName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IssuingCourtOri = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    IssuingState = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    JudgeName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    IssuedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ExpiresOn = table.Column<DateOnly>(type: "date", nullable: true),
                    SubjectNameId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectNameAsOnWarrant = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    SubjectDateOfBirthOnWarrant = table.Column<DateOnly>(type: "date", nullable: true),
                    Level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    BondKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    BondAmount = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
                    BondTypeId = table.Column<Guid>(type: "uuid", nullable: true),
                    BondNote = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    CautionNote = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Extradition = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ExtraditionLimits = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    StateFileOwner = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerAgencyName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    OwnerAgencyOri = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    NotEnteredReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PaperLocation = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    WarrantStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: true),
                    CitationId = table.Column<Guid>(type: "uuid", nullable: true),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsSealed = table.Column<bool>(type: "boolean", nullable: false),
                    SealedReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SubjectIsJuvenile = table.Column<bool>(type: "boolean", nullable: false),
                    EnteredByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    FactsLastEditedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeleteReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ValidationBaseOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ValidationBaseIsValidation = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Warrants", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WarrantCautionLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WarrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    CautionId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarrantCautionLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarrantCautionLines_Warrants_WarrantId",
                        column: x => x.WarrantId,
                        principalTable: "Warrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WarrantCharges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WarrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    ChargeId = table.Column<Guid>(type: "uuid", nullable: true),
                    OffenseText = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Counts = table.Column<int>(type: "integer", nullable: false),
                    NcicOffenseCode = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    OriginalCaseNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarrantCharges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarrantCharges_Warrants_WarrantId",
                        column: x => x.WarrantId,
                        principalTable: "Warrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WarrantConfirmations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConfirmedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    With = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    WithWhom = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    WarrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarrantConfirmations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarrantConfirmations_Warrants_WarrantId",
                        column: x => x.WarrantId,
                        principalTable: "Warrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WarrantLocates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HoldingAgency = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    HeldSince = table.Column<DateOnly>(type: "date", nullable: false),
                    HoldingReference = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Pickup = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    WarrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarrantLocates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarrantLocates_Warrants_WarrantId",
                        column: x => x.WarrantId,
                        principalTable: "Warrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WarrantSecondPartyChecks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SupersededAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WarrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarrantSecondPartyChecks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarrantSecondPartyChecks_Warrants_WarrantId",
                        column: x => x.WarrantId,
                        principalTable: "Warrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WarrantServiceAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AttemptedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ResultId = table.Column<Guid>(type: "uuid", nullable: false),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ByText = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AddressTried = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    WarrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarrantServiceAttempts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarrantServiceAttempts_Warrants_WarrantId",
                        column: x => x.WarrantId,
                        principalTable: "Warrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WarrantServices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ServedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: true),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ByText = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Place = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ConfirmationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    WarrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarrantServices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarrantServices_Warrants_WarrantId",
                        column: x => x.WarrantId,
                        principalTable: "Warrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WarrantStateFileEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    On = table.Column<DateOnly>(type: "date", nullable: false),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ByText = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Number = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    WarrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarrantStateFileEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarrantStateFileEntries_Warrants_WarrantId",
                        column: x => x.WarrantId,
                        principalTable: "Warrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WarrantStatusEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EffectiveOn = table.Column<DateOnly>(type: "date", nullable: false),
                    LearnedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    LearnedFrom = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CancelReason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SupersededByWarrantId = table.Column<Guid>(type: "uuid", nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    IsLateRecall = table.Column<bool>(type: "boolean", nullable: false),
                    WarrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarrantStatusEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarrantStatusEntries_Warrants_WarrantId",
                        column: x => x.WarrantId,
                        principalTable: "Warrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WarrantSubjectRelinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FromNameId = table.Column<Guid>(type: "uuid", nullable: false),
                    ToNameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    WarrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarrantSubjectRelinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarrantSubjectRelinks_Warrants_WarrantId",
                        column: x => x.WarrantId,
                        principalTable: "Warrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WarrantValidations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ValidatedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ContactKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Contact = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    WarrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarrantValidations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarrantValidations_Warrants_WarrantId",
                        column: x => x.WarrantId,
                        principalTable: "Warrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WarrantCautionLines_WarrantId",
                table: "WarrantCautionLines",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantCharges_WarrantId",
                table: "WarrantCharges",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantConfirmations_WarrantId",
                table: "WarrantConfirmations",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantLocates_WarrantId",
                table: "WarrantLocates",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_Warrants_AgencyId_ReceivedOn",
                table: "Warrants",
                columns: new[] { "AgencyId", "ReceivedOn" });

            migrationBuilder.CreateIndex(
                name: "IX_Warrants_AgencyId_ValidationBaseOn",
                table: "Warrants",
                columns: new[] { "AgencyId", "ValidationBaseOn" });

            migrationBuilder.CreateIndex(
                name: "IX_Warrants_AgencyId_WarrantStatus",
                table: "Warrants",
                columns: new[] { "AgencyId", "WarrantStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_Warrants_RecordNumber",
                table: "Warrants",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Warrants_SubjectNameId",
                table: "Warrants",
                column: "SubjectNameId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantSecondPartyChecks_WarrantId",
                table: "WarrantSecondPartyChecks",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantServiceAttempts_WarrantId",
                table: "WarrantServiceAttempts",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantServices_ArrestId",
                table: "WarrantServices",
                column: "ArrestId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantServices_WarrantId",
                table: "WarrantServices",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantStateFileEntries_WarrantId",
                table: "WarrantStateFileEntries",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantStatusEntries_WarrantId",
                table: "WarrantStatusEntries",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantSubjectRelinks_WarrantId",
                table: "WarrantSubjectRelinks",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantValidations_WarrantId",
                table: "WarrantValidations",
                column: "WarrantId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WarrantCautionLines");

            migrationBuilder.DropTable(
                name: "WarrantCharges");

            migrationBuilder.DropTable(
                name: "WarrantConfirmations");

            migrationBuilder.DropTable(
                name: "WarrantLocates");

            migrationBuilder.DropTable(
                name: "WarrantSecondPartyChecks");

            migrationBuilder.DropTable(
                name: "WarrantServiceAttempts");

            migrationBuilder.DropTable(
                name: "WarrantServices");

            migrationBuilder.DropTable(
                name: "WarrantStateFileEntries");

            migrationBuilder.DropTable(
                name: "WarrantStatusEntries");

            migrationBuilder.DropTable(
                name: "WarrantSubjectRelinks");

            migrationBuilder.DropTable(
                name: "WarrantValidations");

            migrationBuilder.DropTable(
                name: "Warrants");
        }
    }
}
