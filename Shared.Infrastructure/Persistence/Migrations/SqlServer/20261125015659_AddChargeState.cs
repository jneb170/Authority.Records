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
            // another state and nothing about the row is Texas. A Texas row is a DPS list row, or has a level in the
            // Texas vocabulary (anything but FelonyUnspecified and MisdemeanorUnspecified), a class, a statute, a DPS
            // code, or the name of an entry the Texas seed has ever written: the seed's unclassed felonies (Murder,
            // Rape, Robbery...) read as FelonyUnspecified, so the level alone cannot tell them apart. What is left was
            // added by an administrator for that agency's own law. A row of that kind that happens to share a seed
            // name stays Texas: it leaves the agency's pickers with a "Texas law" badge and can be added again, while
            // the opposite mistake would offer Texas law to another state. The codes are every USPS code but TX, as
            // of this migration.
            migrationBuilder.Sql("""
                UPDATE Charges
                SET State = (
                    SELECT UPPER(TRIM(c.Value)) FROM AgencyConfigurations c
                    WHERE c.JurisdictionId = Charges.JurisdictionId AND c.AgencyId = Charges.AgencyId
                      AND c.[Key] = 'AgencyState' AND c.IsDeleted = 0)
                WHERE DpsListVersion IS NULL AND DpsOffenseCode IS NULL
                  AND (OffenseLevel IS NULL OR OffenseLevel IN ('FelonyUnspecified', 'MisdemeanorUnspecified'))
                  AND (StateClass IS NULL OR TRIM(StateClass) = '')
                  AND (StatuteCode IS NULL OR TRIM(StatuteCode) = '')
                  AND (StatuteCitation IS NULL OR TRIM(StatuteCitation) = '')
                  AND OffenseName NOT IN (
                  'Aggravated Assault', 'Arson', 'Assault Causing Bodily Injury', 'Bad Checks', 'Bribery',
                  'Burglary', 'Criminal Trespass', 'Disorderly Conduct', 'Driving Without License',
                  'Evading Arrest on Foot', 'Failure to Identify', 'Forcible Rape', 'Forgery and Counterfeiting',
                  'Fraud', 'Harassment', 'Interference with Public Duties', 'Larceny-Theft',
                  'Minor in Possession of Alcohol', 'Motor Vehicle Theft', 'Murder / Nonnegligent Manslaughter',
                  'No Insurance (FMFR)', 'Open Container', 'Possession of Drug Paraphernalia',
                  'Possession of Marijuana < 2 oz', 'Public Intoxication', 'Rape', 'Reckless Driving', 'Robbery',
                  'Simple Assault', 'Theft Under $100')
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
