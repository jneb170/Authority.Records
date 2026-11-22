using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddNameMerge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "MergedAtUtc",
                table: "Names",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "MergedIntoNameId",
                table: "Names",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "MergedAtUtc",
                table: "NameReadModels",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "MergedIntoNameId",
                table: "NameReadModels",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NameMerges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SurvivorNameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RetiredNameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DuplicateCandidateId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    EvidenceCodes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    MergedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MergedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UnmergedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UnmergedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UnmergeReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_NameMerges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameMerges_Names_RetiredNameId",
                        column: x => x.RetiredNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NameMerges_Names_SurvivorNameId",
                        column: x => x.SurvivorNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NameMergeEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MergeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FieldKey = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    PreviousValue = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    MergedValue = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    Detail = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameMergeEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameMergeEntries_NameMerges_MergeId",
                        column: x => x.MergeId,
                        principalTable: "NameMerges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Names_MergedIntoNameId",
                table: "Names",
                column: "MergedIntoNameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_MergedIntoNameId",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "MergedIntoNameId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMergeEntries_MergeId_Kind",
                table: "NameMergeEntries",
                columns: new[] { "MergeId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMerges_JurisdictionId_RetiredNameId",
                table: "NameMerges",
                columns: new[] { "JurisdictionId", "RetiredNameId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMerges_JurisdictionId_SurvivorNameId",
                table: "NameMerges",
                columns: new[] { "JurisdictionId", "SurvivorNameId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMerges_RetiredNameId",
                table: "NameMerges",
                column: "RetiredNameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameMerges_SurvivorNameId",
                table: "NameMerges",
                column: "SurvivorNameId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NameMergeEntries");

            migrationBuilder.DropTable(
                name: "NameMerges");

            migrationBuilder.DropIndex(
                name: "IX_Names_MergedIntoNameId",
                table: "Names");

            migrationBuilder.DropIndex(
                name: "IX_NameReadModels_JurisdictionId_MergedIntoNameId",
                table: "NameReadModels");

            migrationBuilder.DropColumn(
                name: "MergedAtUtc",
                table: "Names");

            migrationBuilder.DropColumn(
                name: "MergedIntoNameId",
                table: "Names");

            migrationBuilder.DropColumn(
                name: "MergedAtUtc",
                table: "NameReadModels");

            migrationBuilder.DropColumn(
                name: "MergedIntoNameId",
                table: "NameReadModels");
        }
    }
}
