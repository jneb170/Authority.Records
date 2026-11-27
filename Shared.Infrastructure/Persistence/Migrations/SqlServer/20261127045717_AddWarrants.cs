using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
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
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "60000, 1"),
                    TypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WarrantNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    CourtCaseNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    IssuingCourtName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IssuingCourtOri = table.Column<string>(type: "nvarchar(9)", maxLength: 9, nullable: true),
                    IssuingState = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: true),
                    JudgeName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    IssuedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ExpiresOn = table.Column<DateOnly>(type: "date", nullable: true),
                    SubjectNameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubjectNameAsOnWarrant = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    SubjectDateOfBirthOnWarrant = table.Column<DateOnly>(type: "date", nullable: true),
                    Level = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    BondKind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    BondAmount = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: true),
                    BondTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    BondNote = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    CautionNote = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Extradition = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    ExtraditionLimits = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    StateFileOwner = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    OwnerAgencyName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    OwnerAgencyOri = table.Column<string>(type: "nvarchar(9)", maxLength: 9, nullable: true),
                    NotEnteredReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    PaperLocation = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    WarrantStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CitationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IsSealed = table.Column<bool>(type: "bit", nullable: false),
                    SealedReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SubjectIsJuvenile = table.Column<bool>(type: "bit", nullable: false),
                    EnteredByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FactsLastEditedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeleteReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Warrants", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WarrantCautionLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WarrantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CautionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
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
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WarrantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    ChargeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OffenseText = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Counts = table.Column<int>(type: "int", nullable: false),
                    NcicOffenseCode = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: true),
                    OriginalCaseNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true)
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

            migrationBuilder.CreateIndex(
                name: "IX_WarrantCautionLines_WarrantId",
                table: "WarrantCautionLines",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarrantCharges_WarrantId",
                table: "WarrantCharges",
                column: "WarrantId");

            migrationBuilder.CreateIndex(
                name: "IX_Warrants_AgencyId_ReceivedOn",
                table: "Warrants",
                columns: new[] { "AgencyId", "ReceivedOn" });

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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WarrantCautionLines");

            migrationBuilder.DropTable(
                name: "WarrantCharges");

            migrationBuilder.DropTable(
                name: "Warrants");
        }
    }
}
