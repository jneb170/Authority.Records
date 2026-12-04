using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class ReportsPublicOutputs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "IssuedPublicOutputFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuedOutputId = table.Column<Guid>(type: "uuid", nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Length = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IssuedPublicOutputFiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IssuedPublicOutputs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    BlotterDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Table = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Period = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    PeriodStart = table.Column<DateOnly>(type: "date", nullable: true),
                    PeriodEnd = table.Column<DateOnly>(type: "date", nullable: true),
                    PreparedOutputId = table.Column<Guid>(type: "uuid", nullable: false),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RowCount = table.Column<int>(type: "integer", nullable: false),
                    OutputId = table.Column<Guid>(type: "uuid", nullable: false),
                    OutputNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReplacesId = table.Column<Guid>(type: "uuid", nullable: true),
                    PreparedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("PK_IssuedPublicOutputs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PreparedPublicOutputs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    BlotterDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Table = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Period = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    PeriodStart = table.Column<DateOnly>(type: "date", nullable: true),
                    PeriodEnd = table.Column<DateOnly>(type: "date", nullable: true),
                    Content = table.Column<string>(type: "text", nullable: false),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RowCount = table.Column<int>(type: "integer", nullable: false),
                    HeldCount = table.Column<int>(type: "integer", nullable: false),
                    PreparedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreparedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IssuedOutputId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_PreparedPublicOutputs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IssuedPublicOutputCells",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuedOutputId = table.Column<Guid>(type: "uuid", nullable: false),
                    RowKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ColumnKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Value = table.Column<int>(type: "integer", nullable: false),
                    Suppressed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IssuedPublicOutputCells", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IssuedPublicOutputCells_IssuedPublicOutputs_IssuedOutputId",
                        column: x => x.IssuedOutputId,
                        principalTable: "IssuedPublicOutputs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "IssuedPublicOutputRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuedOutputId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IssuedPublicOutputRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IssuedPublicOutputRecords_IssuedPublicOutputs_IssuedOutputId",
                        column: x => x.IssuedOutputId,
                        principalTable: "IssuedPublicOutputs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PreparedPublicOutputDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PreparedOutputId = table.Column<Guid>(type: "uuid", nullable: false),
                    Decision = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PreparedPublicOutputDecisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PreparedPublicOutputDecisions_PreparedPublicOutputs_Prepare~",
                        column: x => x.PreparedOutputId,
                        principalTable: "PreparedPublicOutputs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_IssuedPublicOutputCells_IssuedOutputId",
                table: "IssuedPublicOutputCells",
                column: "IssuedOutputId");

            migrationBuilder.CreateIndex(
                name: "IX_IssuedPublicOutputFiles_IssuedOutputId",
                table: "IssuedPublicOutputFiles",
                column: "IssuedOutputId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IssuedPublicOutputRecords_IssuedOutputId",
                table: "IssuedPublicOutputRecords",
                column: "IssuedOutputId");

            migrationBuilder.CreateIndex(
                name: "IX_IssuedPublicOutputRecords_RecordId",
                table: "IssuedPublicOutputRecords",
                column: "RecordId");

            migrationBuilder.CreateIndex(
                name: "IX_IssuedPublicOutputs_AgencyId_IssuedAtUtc",
                table: "IssuedPublicOutputs",
                columns: new[] { "AgencyId", "IssuedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_IssuedPublicOutputs_PreparedOutputId",
                table: "IssuedPublicOutputs",
                column: "PreparedOutputId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PreparedPublicOutputDecisions_PreparedOutputId",
                table: "PreparedPublicOutputDecisions",
                column: "PreparedOutputId");

            migrationBuilder.CreateIndex(
                name: "IX_PreparedPublicOutputs_AgencyId_Status_PreparedAtUtc",
                table: "PreparedPublicOutputs",
                columns: new[] { "AgencyId", "Status", "PreparedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IssuedPublicOutputCells");

            migrationBuilder.DropTable(
                name: "IssuedPublicOutputFiles");

            migrationBuilder.DropTable(
                name: "IssuedPublicOutputRecords");

            migrationBuilder.DropTable(
                name: "PreparedPublicOutputDecisions");

            migrationBuilder.DropTable(
                name: "IssuedPublicOutputs");

            migrationBuilder.DropTable(
                name: "PreparedPublicOutputs");
        }
    }
}
