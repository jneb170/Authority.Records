using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddPropertyIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PropertyItemReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PropertyDescriptionCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    IsIdentifiable = table.Column<bool>(type: "bit", nullable: false),
                    ArticleTypeCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    Make = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    MakeKey = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Model = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    SerialNumberState = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    SerialNumber = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    SerialNumberAsMarked = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    SerialLookAlikeKey = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    OwnerAppliedNumber = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    GunTypeCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    GunMakeCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    Caliber = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: true),
                    Color = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    IsLocked = table.Column<bool>(type: "bit", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PropertyItemReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PropertyItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "40000, 1"),
                    PropertyDescriptionCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    IsIdentifiable = table.Column<bool>(type: "bit", nullable: false),
                    ArticleTypeCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    Make = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Model = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    SerialNumberState = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    SerialNumber = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    SerialNumberAsMarked = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    OwnerAppliedNumber = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    OwnerAppliedNumberAsMarked = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    Color = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Size = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    GunTypeCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    GunMakeCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    Caliber = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: true),
                    BarrelLength = table.Column<decimal>(type: "decimal(4,1)", precision: 4, scale: 1, nullable: true),
                    Finish = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Importer = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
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
                    LockedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PropertyItems", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_JurisdictionId_OwnerAppliedNumber",
                table: "PropertyItemReadModels",
                columns: new[] { "JurisdictionId", "OwnerAppliedNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_JurisdictionId_PropertyDescriptionCode_MakeKey",
                table: "PropertyItemReadModels",
                columns: new[] { "JurisdictionId", "PropertyDescriptionCode", "MakeKey" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_JurisdictionId_SerialLookAlikeKey",
                table: "PropertyItemReadModels",
                columns: new[] { "JurisdictionId", "SerialLookAlikeKey" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_JurisdictionId_SerialNumber",
                table: "PropertyItemReadModels",
                columns: new[] { "JurisdictionId", "SerialNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_RecordNumber",
                table: "PropertyItemReadModels",
                column: "RecordNumber");

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItems_JurisdictionId_AgencyId",
                table: "PropertyItems",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItems_JurisdictionId_SerialNumber",
                table: "PropertyItems",
                columns: new[] { "JurisdictionId", "SerialNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItems_RecordNumber",
                table: "PropertyItems",
                column: "RecordNumber",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PropertyItemReadModels");

            migrationBuilder.DropTable(
                name: "PropertyItems");
        }
    }
}
