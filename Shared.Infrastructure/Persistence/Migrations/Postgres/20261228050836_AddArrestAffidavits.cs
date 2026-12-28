using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddArrestAffidavits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ArrestAffidavits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    NarrativeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    ReplacesAffidavitId = table.Column<Guid>(type: "uuid", nullable: true),
                    ChargeLineIds = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    AffiantUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Form = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SignedHow = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SwornAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SwornForm = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OathGiverUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    OathGiverName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    OathGiverTitle = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DeclarationCounty = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SignedFileId = table.Column<Guid>(type: "uuid", nullable: true),
                    AffiantName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    AffiantBadge = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    MarkedSwornByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    MarkedSwornAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FirstSwornAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FirstOathGiverName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    FirstOathGiverTitle = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FirstDeclarationCounty = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CorrectionReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CorrectedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CorrectedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("PK_ArrestAffidavits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrestAffidavits_Arrests_ArrestId",
                        column: x => x.ArrestId,
                        principalTable: "Arrests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ArrestAffidavitFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    AffidavitId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    OutputId = table.Column<Guid>(type: "uuid", nullable: false),
                    OutputNumber = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Length = table.Column<int>(type: "integer", nullable: false),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: true),
                    StatementFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PlacesFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Form = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AffiantUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AffiantName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    AffiantBadge = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    PrintedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrestAffidavitFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrestAffidavitFiles_ArrestAffidavits_AffidavitId",
                        column: x => x.AffidavitId,
                        principalTable: "ArrestAffidavits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArrestAffidavitFiles_AffidavitId",
                table: "ArrestAffidavitFiles",
                column: "AffidavitId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrestAffidavitFiles_OutputId",
                table: "ArrestAffidavitFiles",
                column: "OutputId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArrestAffidavits_ArrestId_Number",
                table: "ArrestAffidavits",
                columns: new[] { "ArrestId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArrestAffidavits_NarrativeId",
                table: "ArrestAffidavits",
                column: "NarrativeId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArrestAffidavitFiles");

            migrationBuilder.DropTable(
                name: "ArrestAffidavits");
        }
    }
}
