using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddChargeStatuteAndDpsCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_UcrCode_OffenseName",
                table: "Charges");

            migrationBuilder.AddColumn<int>(
                name: "DpsListVersion",
                table: "Charges",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DpsOffenseCode",
                table: "Charges",
                type: "nvarchar(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "EffectiveFrom",
                table: "Charges",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "EffectiveTo",
                table: "Charges",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OffenseLevel",
                table: "Charges",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatuteCitation",
                table: "Charges",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatuteCode",
                table: "Charges",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_DpsOffenseCode_EffectiveFrom",
                table: "Charges",
                columns: new[] { "JurisdictionId", "AgencyId", "DpsOffenseCode", "EffectiveFrom" },
                unique: true,
                filter: "[DpsListVersion] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_StatuteCode_StatuteCitation",
                table: "Charges",
                columns: new[] { "JurisdictionId", "AgencyId", "StatuteCode", "StatuteCitation" });

            migrationBuilder.CreateIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_UcrCode_OffenseName",
                table: "Charges",
                columns: new[] { "JurisdictionId", "AgencyId", "UcrCode", "OffenseName" },
                unique: true,
                filter: "[DpsListVersion] IS NULL");

            // Existing rows are agency-defined; read their level from the legacy free-text pair, the same
            // way OffenseLevels.FromLegacy does. Rows whose text cannot be read keep a null level until edited.
            migrationBuilder.Sql(@"
                UPDATE [Charges] SET [OffenseLevel] = CASE
                    WHEN UPPER(LTRIM(RTRIM([ChargeLevel]))) = 'FELONY' THEN 'FelonyUnspecified'
                    WHEN UPPER(LTRIM(RTRIM([ChargeLevel]))) = 'MISDEMEANOR' AND UPPER(LTRIM(RTRIM(COALESCE([StateClass], '')))) = 'CLASS A' THEN 'ClassAMisdemeanor'
                    WHEN UPPER(LTRIM(RTRIM([ChargeLevel]))) = 'MISDEMEANOR' AND UPPER(LTRIM(RTRIM(COALESCE([StateClass], '')))) = 'CLASS B' THEN 'ClassBMisdemeanor'
                    WHEN UPPER(LTRIM(RTRIM([ChargeLevel]))) = 'MISDEMEANOR' AND UPPER(LTRIM(RTRIM(COALESCE([StateClass], '')))) = 'CLASS C' THEN 'ClassCMisdemeanor'
                    WHEN UPPER(LTRIM(RTRIM([ChargeLevel]))) = 'MISDEMEANOR' AND LTRIM(RTRIM(COALESCE([StateClass], ''))) = '' THEN 'MisdemeanorUnspecified'
                END
                WHERE [OffenseLevel] IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restoring the unfiltered unique index fails while DPS-imported rows exist (they share an empty
            // NIBRS code and repeat literals). Remove them first if they are not linked to any record.
            migrationBuilder.DropIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_DpsOffenseCode_EffectiveFrom",
                table: "Charges");

            migrationBuilder.DropIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_StatuteCode_StatuteCitation",
                table: "Charges");

            migrationBuilder.DropIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_UcrCode_OffenseName",
                table: "Charges");

            migrationBuilder.DropColumn(
                name: "DpsListVersion",
                table: "Charges");

            migrationBuilder.DropColumn(
                name: "DpsOffenseCode",
                table: "Charges");

            migrationBuilder.DropColumn(
                name: "EffectiveFrom",
                table: "Charges");

            migrationBuilder.DropColumn(
                name: "EffectiveTo",
                table: "Charges");

            migrationBuilder.DropColumn(
                name: "OffenseLevel",
                table: "Charges");

            migrationBuilder.DropColumn(
                name: "StatuteCitation",
                table: "Charges");

            migrationBuilder.DropColumn(
                name: "StatuteCode",
                table: "Charges");

            migrationBuilder.CreateIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_UcrCode_OffenseName",
                table: "Charges",
                columns: new[] { "JurisdictionId", "AgencyId", "UcrCode", "OffenseName" },
                unique: true);
        }
    }
}
