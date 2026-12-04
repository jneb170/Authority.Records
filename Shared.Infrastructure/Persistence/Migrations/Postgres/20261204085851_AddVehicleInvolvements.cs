using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddVehicleInvolvements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReportVehicleNumbers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleNumber = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportVehicleNumbers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportVehicleNumbers_Vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "Vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VehicleInvolvements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleNumber = table.Column<int>(type: "integer", nullable: false),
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
                    PlateId = table.Column<Guid>(type: "uuid", nullable: true),
                    DriverNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    OwnerNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsCommercial = table.Column<bool>(type: "boolean", nullable: false),
                    CarriesHazardousMaterial = table.Column<bool>(type: "boolean", nullable: false),
                    Damage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Remarks = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvolvedOn = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SequenceNumber = table.Column<int>(type: "integer", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UnlinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UnlinkedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VehicleInvolvements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VehicleInvolvements_Names_DriverNameId",
                        column: x => x.DriverNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VehicleInvolvements_Names_OwnerNameId",
                        column: x => x.OwnerNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VehicleInvolvements_VehiclePlates_PlateId",
                        column: x => x.PlateId,
                        principalTable: "VehiclePlates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VehicleInvolvements_Vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "Vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportVehicleNumbers_OwnerType_OwnerId_VehicleId",
                table: "ReportVehicleNumbers",
                columns: new[] { "OwnerType", "OwnerId", "VehicleId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReportVehicleNumbers_OwnerType_OwnerId_VehicleNumber",
                table: "ReportVehicleNumbers",
                columns: new[] { "OwnerType", "OwnerId", "VehicleNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReportVehicleNumbers_VehicleId",
                table: "ReportVehicleNumbers",
                column: "VehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_VehicleInvolvements_DriverNameId",
                table: "VehicleInvolvements",
                column: "DriverNameId");

            migrationBuilder.CreateIndex(
                name: "IX_VehicleInvolvements_JurisdictionId_OwnerType_OwnerId_RoleId",
                table: "VehicleInvolvements",
                columns: new[] { "JurisdictionId", "OwnerType", "OwnerId", "RoleId" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleInvolvements_OwnerNameId",
                table: "VehicleInvolvements",
                column: "OwnerNameId");

            migrationBuilder.CreateIndex(
                name: "IX_VehicleInvolvements_OwnerType_OwnerId_RoleId_SequenceNumber",
                table: "VehicleInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "RoleId", "SequenceNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VehicleInvolvements_OwnerType_OwnerId_VehicleId",
                table: "VehicleInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "VehicleId" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleInvolvements_OwnerType_OwnerId_VehicleId_RoleId",
                table: "VehicleInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "VehicleId", "RoleId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_VehicleInvolvements_PlateId",
                table: "VehicleInvolvements",
                column: "PlateId");

            migrationBuilder.CreateIndex(
                name: "IX_VehicleInvolvements_VehicleId",
                table: "VehicleInvolvements",
                column: "VehicleId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportVehicleNumbers");

            migrationBuilder.DropTable(
                name: "VehicleInvolvements");
        }
    }
}
