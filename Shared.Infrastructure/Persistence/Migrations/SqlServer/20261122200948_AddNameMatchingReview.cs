using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddNameMatchingReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_NameMatchKeyReadModels_NameId_KeySource_LastNameKey",
                table: "NameMatchKeyReadModels");

            migrationBuilder.AddColumn<bool>(
                name: "IsUnidentified",
                table: "NameMatchKeyReadModels",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceItemId",
                table: "NameMatchKeyReadModels",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<string>(
                name: "StateIdIssuerKey",
                table: "NameMatchKeyReadModels",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StateIdKey",
                table: "NameMatchKeyReadModels",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NameDuplicateCandidates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FirstNameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SecondNameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ClosedReason = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    Score = table.Column<int>(type: "int", nullable: false),
                    Strength = table.Column<int>(type: "int", nullable: false),
                    EvidenceCodes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    FirstFoundAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastFoundAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReviewedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReviewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameDuplicateCandidates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameDuplicateCandidates_Names_FirstNameId",
                        column: x => x.FirstNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NameDuplicateCandidates_Names_SecondNameId",
                        column: x => x.SecondNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NameDuplicateScanStates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LastScanStartedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastScanCompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastNamesScanned = table.Column<int>(type: "int", nullable: false),
                    LastPairsFound = table.Column<int>(type: "int", nullable: false),
                    LastPairsClosed = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameDuplicateScanStates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NameNicknames",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GivenName = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Nickname = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    GivenNameKey = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    NicknameKey = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    IsStandard = table.Column<bool>(type: "bit", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameNicknames", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_StateIdKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "StateIdKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_NameId_KeySource_SourceItemId_LastNameKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "NameId", "KeySource", "SourceItemId", "LastNameKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateCandidates_FirstNameId",
                table: "NameDuplicateCandidates",
                column: "FirstNameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateCandidates_JurisdictionId_FirstNameId_SecondNameId",
                table: "NameDuplicateCandidates",
                columns: new[] { "JurisdictionId", "FirstNameId", "SecondNameId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateCandidates_JurisdictionId_SecondNameId",
                table: "NameDuplicateCandidates",
                columns: new[] { "JurisdictionId", "SecondNameId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateCandidates_JurisdictionId_Status_Score",
                table: "NameDuplicateCandidates",
                columns: new[] { "JurisdictionId", "Status", "Score" });

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateCandidates_SecondNameId",
                table: "NameDuplicateCandidates",
                column: "SecondNameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateScanStates_JurisdictionId",
                table: "NameDuplicateScanStates",
                column: "JurisdictionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameNicknames_JurisdictionId_GivenNameKey_NicknameKey",
                table: "NameNicknames",
                columns: new[] { "JurisdictionId", "GivenNameKey", "NicknameKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameNicknames_JurisdictionId_NicknameKey",
                table: "NameNicknames",
                columns: new[] { "JurisdictionId", "NicknameKey" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NameDuplicateCandidates");

            migrationBuilder.DropTable(
                name: "NameDuplicateScanStates");

            migrationBuilder.DropTable(
                name: "NameNicknames");

            migrationBuilder.DropIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_StateIdKey",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropIndex(
                name: "IX_NameMatchKeyReadModels_NameId_KeySource_SourceItemId_LastNameKey",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropColumn(
                name: "IsUnidentified",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropColumn(
                name: "SourceItemId",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropColumn(
                name: "StateIdIssuerKey",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropColumn(
                name: "StateIdKey",
                table: "NameMatchKeyReadModels");

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_NameId_KeySource_LastNameKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "NameId", "KeySource", "LastNameKey" },
                unique: true);
        }
    }
}
