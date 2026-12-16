using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddSearchIndexes : Migration
    {
        // The display text the search compares lower-cased (roadmap 1.14, D4 to D8 and D11), as literals: a shipped
        // migration must not change, so this list is not shared with any other code.
        private static readonly (string Name, string Table, string Column)[] LowerTrigramIndexes =
        [
            ("IX_NameReadModels_LastOrBusinessName_LowerTrgm", "NameReadModels", "LastOrBusinessName"),
            ("IX_NameReadModels_FirstName_LowerTrgm", "NameReadModels", "FirstName"),
            ("IX_NameReadModels_MiddleName_LowerTrgm", "NameReadModels", "MiddleName"),
            ("IX_LocationReadModels_StreetAddress_LowerTrgm", "LocationReadModels", "StreetAddress"),
            ("IX_LocationReadModels_City_LowerTrgm", "LocationReadModels", "City"),
            ("IX_LocationReadModels_CommonPlaceName_LowerTrgm", "LocationReadModels", "CommonPlaceName"),
            ("IX_VehicleReadModels_Model_LowerTrgm", "VehicleReadModels", "Model"),
            ("IX_PropertyItemReadModels_Make_LowerTrgm", "PropertyItemReadModels", "Make"),
            ("IX_PropertyItemReadModels_Model_LowerTrgm", "PropertyItemReadModels", "Model"),
            ("IX_IncidentReadModels_IncidentNum_LowerTrgm", "IncidentReadModels", "IncidentNum"),
            ("IX_IncidentReadModels_CFSNum_LowerTrgm", "IncidentReadModels", "CFSNum"),
            ("IX_IncidentReadModels_LocalNum_LowerTrgm", "IncidentReadModels", "LocalNum"),
            ("IX_ArrestReadModels_ArrestNum_LowerTrgm", "ArrestReadModels", "ArrestNum"),
            ("IX_CitationReadModels_CitationNum_LowerTrgm", "CitationReadModels", "CitationNum"),
            ("IX_CaseReadModels_IncidentNum_LowerTrgm", "CaseReadModels", "IncidentNum"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,");

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_OwnerAppliedNumber",
                table: "VehicleReadModels",
                column: "OwnerAppliedNumber")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_Vin",
                table: "VehicleReadModels",
                column: "Vin")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_VehiclePlates_Number",
                table: "VehiclePlates",
                column: "Number")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_OwnerAppliedNumber",
                table: "PropertyItemReadModels",
                column: "OwnerAppliedNumber")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_SerialNumber",
                table: "PropertyItemReadModels",
                column: "SerialNumber")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_RecordNumber",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "RecordNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_FirstNameKey",
                table: "NameMatchKeyReadModels",
                column: "FirstNameKey")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_DateOfBirth",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "DateOfBirth" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_NameType_FirstNameSou~",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "NameType", "FirstNameSoundex" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_LastNameKey",
                table: "NameMatchKeyReadModels",
                column: "LastNameKey")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationReadModels_JurisdictionId_RecordNumber",
                table: "LocationReadModels",
                columns: new[] { "JurisdictionId", "RecordNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationReadModels_StreetNumber",
                table: "LocationReadModels",
                column: "StreetNumber")
                .Annotation("Npgsql:IndexOperators", new[] { "text_pattern_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationReadModels_Zip",
                table: "LocationReadModels",
                column: "Zip")
                .Annotation("Npgsql:IndexOperators", new[] { "text_pattern_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentReadModels_JurisdictionId_RecordNumber",
                table: "IncidentReadModels",
                columns: new[] { "JurisdictionId", "RecordNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_CitationReadModels_JurisdictionId_RecordNumber",
                table: "CitationReadModels",
                columns: new[] { "JurisdictionId", "RecordNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_ArrestReadModels_JurisdictionId_RecordNumber",
                table: "ArrestReadModels",
                columns: new[] { "JurisdictionId", "RecordNumber" });

            // Hand-written: EF Core cannot declare an index on an expression, so these are not in the model and the
            // snapshot does not hold them. If this migration is ever regenerated (the runbook's "Regenerating a
            // migration"), these Sql calls and their DROPs in Down must be put back by hand. Roadmap 1.14, D11: the
            // search compares display text as lower("Column") LIKE '%word%' (D10), which only an index on lower() of
            // the column, with the trigram operator class, serves. Built in the migration's transaction (no
            // CONCURRENTLY): the read models are small in the demo, and an agency-scale first deploy is 1.6's.
            foreach (var (name, table, column) in LowerTrigramIndexes)
                migrationBuilder.Sql(
                    $"CREATE INDEX IF NOT EXISTS \"{name}\" ON \"{table}\" USING gin (lower(\"{column}\") gin_trgm_ops);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Hand-written, as in Up. pg_trgm itself stays: Npgsql drops no extension in Down (the AlterDatabase
            // below only records the old annotation).
            foreach (var (name, _, _) in LowerTrigramIndexes)
                migrationBuilder.Sql($"DROP INDEX IF EXISTS \"{name}\";");

            migrationBuilder.DropIndex(
                name: "IX_VehicleReadModels_OwnerAppliedNumber",
                table: "VehicleReadModels");

            migrationBuilder.DropIndex(
                name: "IX_VehicleReadModels_Vin",
                table: "VehicleReadModels");

            migrationBuilder.DropIndex(
                name: "IX_VehiclePlates_Number",
                table: "VehiclePlates");

            migrationBuilder.DropIndex(
                name: "IX_PropertyItemReadModels_OwnerAppliedNumber",
                table: "PropertyItemReadModels");

            migrationBuilder.DropIndex(
                name: "IX_PropertyItemReadModels_SerialNumber",
                table: "PropertyItemReadModels");

            migrationBuilder.DropIndex(
                name: "IX_NameReadModels_JurisdictionId_RecordNumber",
                table: "NameReadModels");

            migrationBuilder.DropIndex(
                name: "IX_NameMatchKeyReadModels_FirstNameKey",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_DateOfBirth",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_NameType_FirstNameSou~",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropIndex(
                name: "IX_NameMatchKeyReadModels_LastNameKey",
                table: "NameMatchKeyReadModels");

            migrationBuilder.DropIndex(
                name: "IX_LocationReadModels_JurisdictionId_RecordNumber",
                table: "LocationReadModels");

            migrationBuilder.DropIndex(
                name: "IX_LocationReadModels_StreetNumber",
                table: "LocationReadModels");

            migrationBuilder.DropIndex(
                name: "IX_LocationReadModels_Zip",
                table: "LocationReadModels");

            migrationBuilder.DropIndex(
                name: "IX_IncidentReadModels_JurisdictionId_RecordNumber",
                table: "IncidentReadModels");

            migrationBuilder.DropIndex(
                name: "IX_CitationReadModels_JurisdictionId_RecordNumber",
                table: "CitationReadModels");

            migrationBuilder.DropIndex(
                name: "IX_ArrestReadModels_JurisdictionId_RecordNumber",
                table: "ArrestReadModels");

            migrationBuilder.AlterDatabase()
                .OldAnnotation("Npgsql:PostgresExtension:pg_trgm", ",,");
        }
    }
}
