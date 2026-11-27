using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddVehicleIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "VehicleReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VinState = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    Vin = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    VinLookAlikeKey = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    VinWarnings = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    IsIdentified = table.Column<bool>(type: "bit", nullable: false),
                    ModelYear = table.Column<int>(type: "int", nullable: true),
                    MakeCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    ModelCode = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: true),
                    Model = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    StyleCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    PrimaryColorCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    SecondaryColorCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    VehicleTypeCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    OwnerAppliedNumber = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    CurrentPlateNumber = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    CurrentPlateStateCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    IsLocked = table.Column<bool>(type: "bit", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VehicleReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Vehicles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedFromOwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    CreatedFromOwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "50000, 1"),
                    VinState = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    Vin = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    VinWarnings = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    IsIdentified = table.Column<bool>(type: "bit", nullable: false),
                    ModelYear = table.Column<int>(type: "int", nullable: true),
                    MakeCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    ModelCode = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: true),
                    Model = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    StyleCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    PrimaryColorCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    SecondaryColorCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    VehicleTypeCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    OwnerAppliedNumber = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    OwnerAppliedNumberAsMarked = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    Features = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LockedByAgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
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
                    table.PrimaryKey("PK_Vehicles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "VehiclePlates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VehicleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    LookAlikeKey = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    StateCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    ExpiryYear = table.Column<int>(type: "int", nullable: true),
                    IsNonExpiring = table.Column<bool>(type: "bit", nullable: false),
                    PlateTypeCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    FromDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ToDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SourceOwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedByAgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RemovedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VehiclePlates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VehiclePlates_Vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "Vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VehiclePlates_JurisdictionId_LookAlikeKey",
                table: "VehiclePlates",
                columns: new[] { "JurisdictionId", "LookAlikeKey" });

            migrationBuilder.CreateIndex(
                name: "IX_VehiclePlates_JurisdictionId_Number",
                table: "VehiclePlates",
                columns: new[] { "JurisdictionId", "Number" });

            migrationBuilder.CreateIndex(
                name: "IX_VehiclePlates_VehicleId",
                table: "VehiclePlates",
                column: "VehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_JurisdictionId_MakeCode_ModelYear",
                table: "VehicleReadModels",
                columns: new[] { "JurisdictionId", "MakeCode", "ModelYear" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_JurisdictionId_OwnerAppliedNumber",
                table: "VehicleReadModels",
                columns: new[] { "JurisdictionId", "OwnerAppliedNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_JurisdictionId_Vin",
                table: "VehicleReadModels",
                columns: new[] { "JurisdictionId", "Vin" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_JurisdictionId_VinLookAlikeKey",
                table: "VehicleReadModels",
                columns: new[] { "JurisdictionId", "VinLookAlikeKey" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_RecordNumber",
                table: "VehicleReadModels",
                column: "RecordNumber");

            migrationBuilder.CreateIndex(
                name: "IX_Vehicles_JurisdictionId_AgencyId",
                table: "Vehicles",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_Vehicles_JurisdictionId_Vin",
                table: "Vehicles",
                columns: new[] { "JurisdictionId", "Vin" });

            migrationBuilder.CreateIndex(
                name: "IX_Vehicles_RecordNumber",
                table: "Vehicles",
                column: "RecordNumber",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VehiclePlates");

            migrationBuilder.DropTable(
                name: "VehicleReadModels");

            migrationBuilder.DropTable(
                name: "Vehicles");
        }
    }
}
