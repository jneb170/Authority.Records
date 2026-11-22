using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddMasterIndexInvolvementsAndMatchKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InvolvementReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IndexType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    IndexEntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvolvedOn = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SequenceNumber = table.Column<int>(type: "int", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvolvementReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LocationInvolvements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvolvedOn = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SequenceNumber = table.Column<int>(type: "int", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnlinkedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UnlinkedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationInvolvements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LocationInvolvements_Locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NameInvolvements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvolvedOn = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SequenceNumber = table.Column<int>(type: "int", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnlinkedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UnlinkedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameInvolvements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameInvolvements_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NameMatchKeyReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    KeySource = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    NameType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    LastNameKey = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    LastNameSoundex = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: false),
                    FirstNameKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    FirstNameSoundex = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: true),
                    DateOfBirth = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DriversLicenseKey = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    DriversLicenseStateId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FbiNumberKey = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameMatchKeyReadModels", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InvolvementReadModels_JurisdictionId_IndexType_IndexEntryId",
                table: "InvolvementReadModels",
                columns: new[] { "JurisdictionId", "IndexType", "IndexEntryId" });

            migrationBuilder.CreateIndex(
                name: "IX_InvolvementReadModels_JurisdictionId_OwnerType_OwnerId",
                table: "InvolvementReadModels",
                columns: new[] { "JurisdictionId", "OwnerType", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationInvolvements_JurisdictionId_OwnerType_OwnerId_RoleId",
                table: "LocationInvolvements",
                columns: new[] { "JurisdictionId", "OwnerType", "OwnerId", "RoleId" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationInvolvements_LocationId",
                table: "LocationInvolvements",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_NameInvolvements_JurisdictionId_OwnerType_OwnerId_RoleId",
                table: "NameInvolvements",
                columns: new[] { "JurisdictionId", "OwnerType", "OwnerId", "RoleId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameInvolvements_NameId",
                table: "NameInvolvements",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_DriversLicenseKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "DriversLicenseKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_FbiNumberKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "FbiNumberKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_NameType_FirstNameKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "NameType", "FirstNameKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_NameType_LastNameKey_FirstNameKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "NameType", "LastNameKey", "FirstNameKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_NameType_LastNameSoundex_FirstNameSoundex",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "NameType", "LastNameSoundex", "FirstNameSoundex" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_NameId_KeySource_LastNameKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "NameId", "KeySource", "LastNameKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InvolvementReadModels");

            migrationBuilder.DropTable(
                name: "LocationInvolvements");

            migrationBuilder.DropTable(
                name: "NameInvolvements");

            migrationBuilder.DropTable(
                name: "NameMatchKeyReadModels");
        }
    }
}
