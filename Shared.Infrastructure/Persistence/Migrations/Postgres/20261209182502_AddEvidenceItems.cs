using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddEvidenceItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EvidenceItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    TagNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PropertyItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReportItemNumber = table.Column<int>(type: "integer", nullable: false),
                    CustodyReason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CategoryCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    RetentionClass = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SeizureBasis = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    IsFromPawnshop = table.Column<bool>(type: "boolean", nullable: true),
                    IntakeCopy_PropertyDescriptionCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    IntakeCopy_IsIdentifiable = table.Column<bool>(type: "boolean", nullable: false),
                    IntakeCopy_ArticleTypeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    IntakeCopy_Make = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    IntakeCopy_Model = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    IntakeCopy_SerialNumberState = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    IntakeCopy_SerialNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    IntakeCopy_SerialNumberAsMarked = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    IntakeCopy_OwnerAppliedNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    IntakeCopy_OwnerAppliedNumberAsMarked = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    IntakeCopy_Color = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    IntakeCopy_Size = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    IntakeCopy_Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    IntakeCopy_GunTypeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    IntakeCopy_GunMakeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    IntakeCopy_Caliber = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    IntakeCopy_BarrelLength = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                    IntakeCopy_SourceRecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    IntakeCopy_CopiedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IntakeCopy_CopiedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IntakeCopy_TakenFromVehicle = table.Column<bool>(type: "boolean", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    PackagingCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SealNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    CurrencyAmount = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
                    GrossWeight = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    WeightUnit = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    SubmittedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmittedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    SubmittedByNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    SubmittedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IntakeWitnessUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    IntakeWitnessConfirmedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocationPath = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    HolderUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    HolderUserName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    HolderUserNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    HolderPartyCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    HolderPartyPersonName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    HolderPartyPersonNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    PendingReceiverUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    PendingHandOffEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    DueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    DisposedKind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ReviewOn = table.Column<DateOnly>(type: "date", nullable: true),
                    PendingWitnessUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    PendingWitnessEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    PendingMissingEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    PendingReclassificationEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastSequence = table.Column<int>(type: "integer", nullable: false),
                    LastOccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("PK_EvidenceItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvidenceItems_EvidenceStorageLocations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "EvidenceStorageLocations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EvidenceItems_PropertyItems_PropertyItemId",
                        column: x => x.PropertyItemId,
                        principalTable: "PropertyItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EvidenceCustodyEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsLateEntry = table.Column<bool>(type: "boolean", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    RecordedByNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    FromLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    FromLocationPath = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    FromUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    FromUserName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    FromUserNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    FromPartyCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FromPartyPersonName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    FromPartyPersonNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ToLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    ToLocationPath = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    ToUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ToUserName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    ToUserNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ToPartyCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ToPartyPersonName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    ToPartyPersonNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    PurposeCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ExternalReference = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    SealIntact = table.Column<bool>(type: "boolean", nullable: true),
                    OldQuantity = table.Column<int>(type: "integer", nullable: true),
                    NewQuantity = table.Column<int>(type: "integer", nullable: true),
                    OldPackagingCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    NewPackagingCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    OldSealNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    NewSealNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    OldCurrencyAmount = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
                    NewCurrencyAmount = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
                    OldGrossWeight = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    NewGrossWeight = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    OldWeightUnit = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    NewWeightUnit = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    OldCustodyReason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    NewCustodyReason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OldCategoryCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    NewCategoryCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    OldRetentionClass = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    NewRetentionClass = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OldSeizureBasis = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    NewSeizureBasis = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OldIsFromPawnshop = table.Column<bool>(type: "boolean", nullable: true),
                    NewIsFromPawnshop = table.Column<bool>(type: "boolean", nullable: true),
                    WitnessUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WitnessName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    WitnessNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    RefersToEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    CorrectsEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DispositionRequestId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvidenceCustodyEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvidenceCustodyEvents_EvidenceItems_EvidenceItemId",
                        column: x => x.EvidenceItemId,
                        principalTable: "EvidenceItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceCustodyEvents_EvidenceItemId_Sequence",
                table: "EvidenceCustodyEvents",
                columns: new[] { "EvidenceItemId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceCustodyEvents_JurisdictionId_AgencyId",
                table: "EvidenceCustodyEvents",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceCustodyEvents_RecordedByUserId",
                table: "EvidenceCustodyEvents",
                column: "RecordedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceItems_AgencyId_PropertyItemId_Active",
                table: "EvidenceItems",
                columns: new[] { "AgencyId", "PropertyItemId" },
                unique: true,
                filter: "\"Status\" <> 'Disposed'");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceItems_AgencyId_TagNumber",
                table: "EvidenceItems",
                columns: new[] { "AgencyId", "TagNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceItems_HolderUserId",
                table: "EvidenceItems",
                column: "HolderUserId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceItems_JurisdictionId_AgencyId_Status",
                table: "EvidenceItems",
                columns: new[] { "JurisdictionId", "AgencyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceItems_LocationId",
                table: "EvidenceItems",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceItems_OwnerType_OwnerId",
                table: "EvidenceItems",
                columns: new[] { "OwnerType", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceItems_PendingReceiverUserId",
                table: "EvidenceItems",
                column: "PendingReceiverUserId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceItems_PendingWitnessUserId",
                table: "EvidenceItems",
                column: "PendingWitnessUserId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceItems_PropertyItemId",
                table: "EvidenceItems",
                column: "PropertyItemId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EvidenceCustodyEvents");

            migrationBuilder.DropTable(
                name: "EvidenceItems");
        }
    }
}
