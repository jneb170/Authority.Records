using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddFieldContacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FieldContactReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReasonId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContactStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ContactedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ContactedAtOffsetMinutes = table.Column<short>(type: "smallint", nullable: false),
                    TimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EndedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    SubmittedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReviewedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    IsLocked = table.Column<bool>(type: "boolean", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldContactReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FieldContacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'70000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ContactStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReasonId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContactedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ContactedAtOffsetMinutes = table.Column<short>(type: "smallint", nullable: false),
                    TimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EndedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocationDetail = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    LegalBasis = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Narrative = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    SubmittedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SubmittedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReviewedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReturnReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeleteReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_FieldContacts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FieldContacts_Locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FieldContactActions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FieldContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    ActionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Basis = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldContactActions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FieldContactActions_FieldContacts_FieldContactId",
                        column: x => x.FieldContactId,
                        principalTable: "FieldContacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FieldContactLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FieldContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldContactLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FieldContactLinks_FieldContacts_FieldContactId",
                        column: x => x.FieldContactId,
                        principalTable: "FieldContacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FieldContactPersons",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FieldContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_NameType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Snapshot_LastOrBusinessName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    Snapshot_FirstName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Snapshot_MiddleName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Snapshot_SuffixId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_SexId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_RaceId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_EthnicityId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_DateOfBirth = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Snapshot_HeightInches = table.Column<int>(type: "integer", nullable: true),
                    Snapshot_WeightLbs = table.Column<int>(type: "integer", nullable: true),
                    Snapshot_HairColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_EyeColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_SkinToneId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_IsUnidentified = table.Column<bool>(type: "boolean", nullable: true),
                    Snapshot_Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Snapshot_Phone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    Snapshot_PhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_SourceNameRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    Snapshot_CapturedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Snapshot_CapturedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    EstimatedAgeLow = table.Column<int>(type: "integer", nullable: true),
                    EstimatedAgeHigh = table.Column<int>(type: "integer", nullable: true),
                    DescriptionAtTime = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    InVehicleLineId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldContactPersons", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FieldContactPersons_FieldContacts_FieldContactId",
                        column: x => x.FieldContactId,
                        principalTable: "FieldContacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FieldContactPersons_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FieldContactVehicles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FieldContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_VinState = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_Vin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Snapshot_VinWarnings = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Snapshot_ModelYear = table.Column<int>(type: "integer", nullable: true),
                    Snapshot_MakeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_ModelCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    Snapshot_Model = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Snapshot_StyleCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_PrimaryColorCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_SecondaryColorCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_VehicleTypeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_OwnerAppliedNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Snapshot_OwnerAppliedNumberAsMarked = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Snapshot_Features = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Snapshot_PlateId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_PlateNumber = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_PlateStateCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_PlateExpiryYear = table.Column<int>(type: "integer", nullable: true),
                    Snapshot_PlateIsNonExpiring = table.Column<bool>(type: "boolean", nullable: true),
                    Snapshot_PlateTypeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_SourceRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    Snapshot_CopiedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Snapshot_CopiedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    PlateNumber = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    PlateStateCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldContactVehicles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FieldContactVehicles_FieldContacts_FieldContactId",
                        column: x => x.FieldContactId,
                        principalTable: "FieldContacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FieldContactVehicles_Vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "Vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactActions_FieldContactId",
                table: "FieldContactActions",
                column: "FieldContactId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactLinks_FieldContactId_RecordType_RecordId",
                table: "FieldContactLinks",
                columns: new[] { "FieldContactId", "RecordType", "RecordId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactLinks_RecordType_RecordId",
                table: "FieldContactLinks",
                columns: new[] { "RecordType", "RecordId" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactPersons_FieldContactId",
                table: "FieldContactPersons",
                column: "FieldContactId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactPersons_NameId",
                table: "FieldContactPersons",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactReadModels_AgencyId_ContactedAtUtc",
                table: "FieldContactReadModels",
                columns: new[] { "AgencyId", "ContactedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactReadModels_AgencyId_RecordNumber",
                table: "FieldContactReadModels",
                columns: new[] { "AgencyId", "RecordNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactReadModels_JurisdictionId",
                table: "FieldContactReadModels",
                column: "JurisdictionId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactReadModels_LocationId",
                table: "FieldContactReadModels",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldContacts_AgencyId_ContactedAtUtc",
                table: "FieldContacts",
                columns: new[] { "AgencyId", "ContactedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldContacts_LocationId",
                table: "FieldContacts",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldContacts_OwningUnitId",
                table: "FieldContacts",
                column: "OwningUnitId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldContacts_RecordNumber",
                table: "FieldContacts",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactVehicles_FieldContactId",
                table: "FieldContactVehicles",
                column: "FieldContactId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactVehicles_VehicleId",
                table: "FieldContactVehicles",
                column: "VehicleId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FieldContactActions");

            migrationBuilder.DropTable(
                name: "FieldContactLinks");

            migrationBuilder.DropTable(
                name: "FieldContactPersons");

            migrationBuilder.DropTable(
                name: "FieldContactReadModels");

            migrationBuilder.DropTable(
                name: "FieldContactVehicles");

            migrationBuilder.DropTable(
                name: "FieldContacts");
        }
    }
}
