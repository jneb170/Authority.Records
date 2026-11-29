using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddLegacyImportStaging : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ImportProjects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    LegacySystem = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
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
                    table.PrimaryKey("PK_ImportProjects", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ImportExclusionRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceTable = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Column = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Match = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ValuesJson = table.Column<string>(type: "character varying(12000)", maxLength: 12000, nullable: false),
                    Reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportExclusionRules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImportExclusionRules_ImportProjects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "ImportProjects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ImportExtracts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Label = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    AsOfUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("PK_ImportExtracts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImportExtracts_ImportProjects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "ImportProjects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ImportExtractTables",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ExtractId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceTable = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReportedRowCount = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportExtractTables", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImportExtractTables_ImportExtracts_ExtractId",
                        column: x => x.ExtractId,
                        principalTable: "ImportExtracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ImportSourceFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExtractId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceTable = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    FileName = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    Delimiter = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                    DeclaredEncoding = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    EncodingRead = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    HeadersJson = table.Column<string>(type: "text", nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    RowCount = table.Column<long>(type: "bigint", nullable: false),
                    ExcludedRowCount = table.Column<long>(type: "bigint", nullable: false),
                    MalformedRowCount = table.Column<long>(type: "bigint", nullable: false),
                    BlankLineCount = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FailureCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    FailureMessage = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    StagedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastProgressAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_ImportSourceFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImportSourceFiles_ImportExtracts_ExtractId",
                        column: x => x.ExtractId,
                        principalTable: "ImportExtracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ImportSourceFiles_ImportProjects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "ImportProjects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ImportColumnProfiles",
                columns: table => new
                {
                    FileId = table.Column<Guid>(type: "uuid", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Header = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    NonBlankCount = table.Column<long>(type: "bigint", nullable: false),
                    DistinctCount = table.Column<int>(type: "integer", nullable: false),
                    DistinctCountCapped = table.Column<bool>(type: "boolean", nullable: false),
                    MinLength = table.Column<int>(type: "integer", nullable: false),
                    MaxLength = table.Column<int>(type: "integer", nullable: false),
                    DateLikeCount = table.Column<long>(type: "bigint", nullable: false),
                    SsnLikeCount = table.Column<long>(type: "bigint", nullable: false),
                    ValueCountsJson = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportColumnProfiles", x => new { x.FileId, x.Ordinal });
                    table.ForeignKey(
                        name: "FK_ImportColumnProfiles_ImportSourceFiles_FileId",
                        column: x => x.FileId,
                        principalTable: "ImportSourceFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ImportStagedRows",
                columns: table => new
                {
                    FileId = table.Column<Guid>(type: "uuid", nullable: false),
                    RowNumber = table.Column<long>(type: "bigint", nullable: false),
                    LineNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ValuesJson = table.Column<string>(type: "text", nullable: true),
                    RowHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Flags = table.Column<int>(type: "integer", nullable: false),
                    ExclusionRuleId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExclusionReason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    EmptiedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportStagedRows", x => new { x.FileId, x.RowNumber });
                    table.ForeignKey(
                        name: "FK_ImportStagedRows_ImportSourceFiles_FileId",
                        column: x => x.FileId,
                        principalTable: "ImportSourceFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ImportExclusionRules_ProjectId",
                table: "ImportExclusionRules",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_ImportExtracts_ProjectId_AsOfUtc",
                table: "ImportExtracts",
                columns: new[] { "ProjectId", "AsOfUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportExtractTables_ExtractId",
                table: "ImportExtractTables",
                column: "ExtractId");

            migrationBuilder.CreateIndex(
                name: "IX_ImportProjects_AgencyId_LegacySystem",
                table: "ImportProjects",
                columns: new[] { "AgencyId", "LegacySystem" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportSourceFiles_ExtractId",
                table: "ImportSourceFiles",
                column: "ExtractId");

            migrationBuilder.CreateIndex(
                name: "IX_ImportSourceFiles_ProjectId_Sha256",
                table: "ImportSourceFiles",
                columns: new[] { "ProjectId", "Sha256" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportSourceFiles_ProjectId_SourceTable_Status",
                table: "ImportSourceFiles",
                columns: new[] { "ProjectId", "SourceTable", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ImportColumnProfiles");

            migrationBuilder.DropTable(
                name: "ImportExclusionRules");

            migrationBuilder.DropTable(
                name: "ImportExtractTables");

            migrationBuilder.DropTable(
                name: "ImportStagedRows");

            migrationBuilder.DropTable(
                name: "ImportSourceFiles");

            migrationBuilder.DropTable(
                name: "ImportExtracts");

            migrationBuilder.DropTable(
                name: "ImportProjects");
        }
    }
}
