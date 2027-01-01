using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddIndexFacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "IndexFacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByAgencyId = table.Column<Guid>(type: "uuid", nullable: true),
                    SubjectType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    Field = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Value = table.Column<string>(type: "text", nullable: true),
                    Text = table.Column<string>(type: "text", nullable: true),
                    Label = table.Column<string>(type: "text", nullable: true),
                    RefersToNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    EarliestOn = table.Column<DateOnly>(type: "date", nullable: true),
                    LatestOn = table.Column<DateOnly>(type: "date", nullable: true),
                    DateBasis = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EndEarliestOn = table.Column<DateOnly>(type: "date", nullable: true),
                    EndLatestOn = table.Column<DateOnly>(type: "date", nullable: true),
                    DateAsWritten = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    KindSaidBy = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ShownFromUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    AlsoSourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    AlsoSourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Origin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    MergeId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProposalId = table.Column<Guid>(type: "uuid", nullable: true),
                    ImportProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    ImportRowKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    EnteredThereOn = table.Column<DateOnly>(type: "date", nullable: true),
                    CorrectsFactId = table.Column<Guid>(type: "uuid", nullable: true),
                    InErrorAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    InErrorByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    InErrorReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    UndoneAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClosedByOrderLineId = table.Column<Guid>(type: "uuid", nullable: true),
                    BesideOnly = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndexFacts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IndexFactState",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    BeganAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndexFactState", x => x.Id);
                });

            // Written by hand (roadmap 1.29, D5): the moment the store began, only where an index record is older than it. A new database has none, so it keeps no
            // row and still reads as empty (MigrationSetModelTests), and every value of it is known since its record was made.
            migrationBuilder.Sql("""
                INSERT INTO "IndexFactState" ("Id", "BeganAtUtc")
                SELECT 1, now()
                WHERE EXISTS (SELECT 1 FROM "Names") OR EXISTS (SELECT 1 FROM "Vehicles")
                   OR EXISTS (SELECT 1 FROM "PropertyItems") OR EXISTS (SELECT 1 FROM "Locations");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_IndexFacts_AlsoSourceOwnerId",
                table: "IndexFacts",
                column: "AlsoSourceOwnerId",
                filter: "\"AlsoSourceOwnerId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IndexFacts_ClosedByOrderLineId",
                table: "IndexFacts",
                column: "ClosedByOrderLineId",
                filter: "\"ClosedByOrderLineId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IndexFacts_CorrectsFactId",
                table: "IndexFacts",
                column: "CorrectsFactId",
                filter: "\"CorrectsFactId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IndexFacts_ImportProjectId_ImportRowKey_SubjectId_Field",
                table: "IndexFacts",
                columns: new[] { "ImportProjectId", "ImportRowKey", "SubjectId", "Field" },
                unique: true,
                filter: "\"ImportProjectId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IndexFacts_ItemId_Field",
                table: "IndexFacts",
                columns: new[] { "ItemId", "Field" },
                filter: "\"ItemId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IndexFacts_MergeId",
                table: "IndexFacts",
                column: "MergeId",
                filter: "\"MergeId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IndexFacts_ProposalId",
                table: "IndexFacts",
                column: "ProposalId",
                filter: "\"ProposalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IndexFacts_RefersToNameId",
                table: "IndexFacts",
                column: "RefersToNameId",
                filter: "\"RefersToNameId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IndexFacts_SourceOwnerId",
                table: "IndexFacts",
                column: "SourceOwnerId",
                filter: "\"SourceOwnerId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IndexFacts_SubjectId_Field",
                table: "IndexFacts",
                columns: new[] { "SubjectId", "Field" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IndexFacts");

            migrationBuilder.DropTable(
                name: "IndexFactState");
        }
    }
}
