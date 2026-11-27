using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddReleaseCopies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReleaseCopies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AgencyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    RecordType = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    RecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordNumber = table.Column<long>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    IssuedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    IssuedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    OutputId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ContentSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    IncludedCount = table.Column<int>(type: "INTEGER", nullable: true),
                    WithheldCount = table.Column<int>(type: "INTEGER", nullable: true),
                    WithholdsUnderRuling = table.Column<bool>(type: "INTEGER", nullable: false),
                    DiscardedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DiscardedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    DiscardReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ContentVersion = table.Column<Guid>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "TEXT", nullable: true),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseCopies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseCopyConfirmations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CopyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Key = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseCopyConfirmations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReleaseCopyConfirmations_ReleaseCopies_CopyId",
                        column: x => x.CopyId,
                        principalTable: "ReleaseCopies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseCopyDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CopyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ElementKey = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Decision = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ReasonCode = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    ReasonLabel = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    PrintedCitation = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Reviewed = table.Column<bool>(type: "INTEGER", nullable: false),
                    SpansText = table.Column<string>(type: "TEXT", nullable: true),
                    Fingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    DecidedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DecidedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseCopyDecisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReleaseCopyDecisions_ReleaseCopies_CopyId",
                        column: x => x.CopyId,
                        principalTable: "ReleaseCopies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseCopyPreparers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CopyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseCopyPreparers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReleaseCopyPreparers_ReleaseCopies_CopyId",
                        column: x => x.CopyId,
                        principalTable: "ReleaseCopies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseCopies_AgencyId_RecordType_RecordId",
                table: "ReleaseCopies",
                columns: new[] { "AgencyId", "RecordType", "RecordId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseCopies_RequestId_Sequence",
                table: "ReleaseCopies",
                columns: new[] { "RequestId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseCopyConfirmations_CopyId",
                table: "ReleaseCopyConfirmations",
                column: "CopyId");

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseCopyDecisions_CopyId_ElementKey",
                table: "ReleaseCopyDecisions",
                columns: new[] { "CopyId", "ElementKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseCopyPreparers_CopyId_UserId",
                table: "ReleaseCopyPreparers",
                columns: new[] { "CopyId", "UserId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReleaseCopyConfirmations");

            migrationBuilder.DropTable(
                name: "ReleaseCopyDecisions");

            migrationBuilder.DropTable(
                name: "ReleaseCopyPreparers");

            migrationBuilder.DropTable(
                name: "ReleaseCopies");
        }
    }
}
