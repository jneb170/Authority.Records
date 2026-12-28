using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// The first of two steps that take the region's old setting columns away (roadmap 3.11 PR 4b-1). Eight columns of
    /// JurisdictionConfigurations left the model; EF proposed dropping them, and this migration deliberately does not: the
    /// previous image reads them with every row, writes them, and refuses to start on a database without them
    /// (PostgresDatabaseStartup). PR 4b-2 drops them once a deploy has carried this one.
    ///
    /// Until then a row this version adds names none of them. The four shortcuts may be null; the four switches may not, so
    /// each gets the default every row has had from the application: off. No row is read or changed.
    /// </summary>
    public partial class StopUsingRegionSettingColumns : Migration
    {
        private static readonly string[] Switches =
        [
            "AutoLinkNamesOnDefinitiveIdentifier",
            "MustCloseAllArrests",
            "MustCloseAllCitations",
            "MustCloseArrestsBeforeIncidentClose",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var column in Switches)
                migrationBuilder.Sql($"ALTER TABLE \"JurisdictionConfigurations\" ALTER COLUMN \"{column}\" SET DEFAULT false;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var column in Switches)
                migrationBuilder.Sql($"ALTER TABLE \"JurisdictionConfigurations\" ALTER COLUMN \"{column}\" DROP DEFAULT;");
        }
    }
}
