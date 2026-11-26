using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddPropertyInvolvements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PropertyInvolvements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PropertyItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    Snapshot_PropertyDescriptionCode = table.Column<string>(type: "TEXT", maxLength: 10, nullable: true),
                    Snapshot_IsIdentifiable = table.Column<bool>(type: "INTEGER", nullable: true),
                    Snapshot_ArticleTypeCode = table.Column<string>(type: "TEXT", maxLength: 10, nullable: true),
                    Snapshot_Make = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Snapshot_Model = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Snapshot_SerialNumberState = table.Column<string>(type: "TEXT", maxLength: 10, nullable: true),
                    Snapshot_SerialNumber = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    Snapshot_SerialNumberAsMarked = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    Snapshot_OwnerAppliedNumber = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    Snapshot_OwnerAppliedNumberAsMarked = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    Snapshot_Color = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Snapshot_Size = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Snapshot_Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Snapshot_GunTypeCode = table.Column<string>(type: "TEXT", maxLength: 10, nullable: true),
                    Snapshot_GunMakeCode = table.Column<string>(type: "TEXT", maxLength: 10, nullable: true),
                    Snapshot_Caliber = table.Column<string>(type: "TEXT", maxLength: 4, nullable: true),
                    Snapshot_BarrelLength = table.Column<decimal>(type: "TEXT", precision: 4, scale: 1, nullable: true),
                    Snapshot_SourceRecordNumber = table.Column<long>(type: "INTEGER", nullable: true),
                    Snapshot_CopiedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Snapshot_CopiedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: true),
                    Value = table.Column<long>(type: "INTEGER", nullable: true),
                    IsValueUnknown = table.Column<bool>(type: "INTEGER", nullable: false),
                    ValueSourceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LocationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Remarks = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "TEXT", nullable: true),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "BLOB", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AgencyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RoleId = table.Column<Guid>(type: "TEXT", nullable: false),
                    InvolvedOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    SequenceNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    UnlinkedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UnlinkedByUserId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PropertyInvolvements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PropertyInvolvements_PropertyItems_PropertyItemId",
                        column: x => x.PropertyItemId,
                        principalTable: "PropertyItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PropertyReportItemNumbers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PropertyItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemNumber = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PropertyReportItemNumbers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PropertyReportItemNumbers_PropertyItems_PropertyItemId",
                        column: x => x.PropertyItemId,
                        principalTable: "PropertyItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PropertyInvolvementDrugs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PropertyInvolvementId = table.Column<Guid>(type: "TEXT", nullable: false),
                    LineNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    DrugTypeId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DrugTypeCode = table.Column<string>(type: "TEXT", maxLength: 2, nullable: false),
                    Quantity = table.Column<decimal>(type: "TEXT", precision: 12, scale: 3, nullable: true),
                    MeasurementId = table.Column<Guid>(type: "TEXT", nullable: false),
                    MeasurementCode = table.Column<string>(type: "TEXT", maxLength: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PropertyInvolvementDrugs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PropertyInvolvementDrugs_PropertyInvolvements_PropertyInvolvementId",
                        column: x => x.PropertyInvolvementId,
                        principalTable: "PropertyInvolvements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvementDrugs_PropertyInvolvementId_LineNumber",
                table: "PropertyInvolvementDrugs",
                columns: new[] { "PropertyInvolvementId", "LineNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_JurisdictionId_OwnerType_OwnerId_RoleId",
                table: "PropertyInvolvements",
                columns: new[] { "JurisdictionId", "OwnerType", "OwnerId", "RoleId" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_OwnerType_OwnerId_PropertyItemId",
                table: "PropertyInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "PropertyItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_OwnerType_OwnerId_PropertyItemId_RoleId",
                table: "PropertyInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "PropertyItemId", "RoleId" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_OwnerType_OwnerId_RoleId_SequenceNumber",
                table: "PropertyInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "RoleId", "SequenceNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_PropertyItemId",
                table: "PropertyInvolvements",
                column: "PropertyItemId");

            migrationBuilder.CreateIndex(
                name: "IX_PropertyReportItemNumbers_OwnerType_OwnerId_ItemNumber",
                table: "PropertyReportItemNumbers",
                columns: new[] { "OwnerType", "OwnerId", "ItemNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PropertyReportItemNumbers_OwnerType_OwnerId_PropertyItemId",
                table: "PropertyReportItemNumbers",
                columns: new[] { "OwnerType", "OwnerId", "PropertyItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PropertyReportItemNumbers_PropertyItemId",
                table: "PropertyReportItemNumbers",
                column: "PropertyItemId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PropertyInvolvementDrugs");

            migrationBuilder.DropTable(
                name: "PropertyReportItemNumbers");

            migrationBuilder.DropTable(
                name: "PropertyInvolvements");
        }
    }
}
