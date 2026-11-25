using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddChargeState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_UcrCode_OffenseName",
                table: "Charges");

            migrationBuilder.AddColumn<string>(
                name: "State",
                table: "Charges",
                type: "nvarchar(2)",
                maxLength: 2,
                nullable: false,
                // Rows saved by an image from before this migration (after a rollback) follow Texas law, the
                // default state. The model sets no default: every row the current code saves names its state.
                defaultValue: "TX");

            // Every existing row follows Texas law (the default above) unless its agency's AgencyState setting names
            // another state and nothing about the row is Texas: it is not a DPS list row and its level is not in the
            // Texas vocabulary (anything but FelonyUnspecified and MisdemeanorUnspecified). Such a row was added by an
            // administrator for that agency's own law. The codes are every USPS code but TX, as of this migration.
            migrationBuilder.Sql("""
                UPDATE Charges
                SET State = (
                    SELECT UPPER(TRIM(c.Value)) FROM AgencyConfigurations c
                    WHERE c.JurisdictionId = Charges.JurisdictionId AND c.AgencyId = Charges.AgencyId
                      AND c.[Key] = 'AgencyState' AND c.IsDeleted = 0)
                WHERE DpsListVersion IS NULL
                  AND (OffenseLevel IS NULL OR OffenseLevel IN ('FelonyUnspecified', 'MisdemeanorUnspecified'))
                  AND EXISTS (
                    SELECT 1 FROM AgencyConfigurations c
                    WHERE c.JurisdictionId = Charges.JurisdictionId AND c.AgencyId = Charges.AgencyId
                      AND c.[Key] = 'AgencyState' AND c.IsDeleted = 0
                      AND UPPER(TRIM(c.Value)) IN (
                  'AK', 'AL', 'AR', 'AS', 'AZ', 'CA', 'CO', 'CT', 'DC', 'DE', 'FL', 'GA', 'GU', 'HI',
                  'IA', 'ID', 'IL', 'IN', 'KS', 'KY', 'LA', 'MA', 'MD', 'ME', 'MI', 'MN', 'MO', 'MP',
                  'MS', 'MT', 'NC', 'ND', 'NE', 'NH', 'NJ', 'NM', 'NV', 'NY', 'OH', 'OK', 'OR', 'PA',
                  'PR', 'RI', 'SC', 'SD', 'TN', 'UT', 'VA', 'VI', 'VT', 'WA', 'WI', 'WV', 'WY'));
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_State_UcrCode_OffenseName",
                table: "Charges",
                columns: new[] { "JurisdictionId", "AgencyId", "State", "UcrCode", "OffenseName" },
                unique: true,
                filter: "[DpsListVersion] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_State_UcrCode_OffenseName",
                table: "Charges");

            migrationBuilder.DropColumn(
                name: "State",
                table: "Charges");

            migrationBuilder.CreateIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_UcrCode_OffenseName",
                table: "Charges",
                columns: new[] { "JurisdictionId", "AgencyId", "UcrCode", "OffenseName" },
                unique: true,
                filter: "[DpsListVersion] IS NULL");
        }
    }
}
