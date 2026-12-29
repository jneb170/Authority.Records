using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// The first of two steps that take the text of a location's coordinates away (roadmap 1.12 PR 10; D10). The column Coordinates of
    /// Locations and LocationReadModels left the model, since the numbers say the same. EF proposed renaming it to the new column, and this
    /// migration deliberately does not: the previous image reads it with every row, writes it, and refuses to start on a database without it
    /// (PostgresDatabaseStartup). PR 11 drops it once a deploy has carried this one. It may be null, so a row this version adds leaves it out.
    ///
    /// The new column keeps the text that has no numbers beside it: what an earlier version could not read as a point, and what none has read
    /// yet, on a database that skipped the versions that would have (LocationCoordinatesBackfill reads that after the start). Deleted
    /// locations included. Nothing else of a location is changed, so what a person has verified stays verified, and no change row is written:
    /// the location says what it said.
    /// </summary>
    public partial class LocationLegacyCoordinatesText : Migration
    {
        /// <summary>
        /// Never over a value already there, so that running it again changes nothing. A blank is no text, whatever its white space is.
        /// </summary>
        internal static string CopyInto(string table) =>
            $"""
            UPDATE "{table}" SET "LegacyCoordinatesText" = "Coordinates"
            WHERE "Coordinates" ~ '\S' AND "Latitude" IS NULL AND "LegacyCoordinatesText" IS NULL;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in new[] { "Locations", "LocationReadModels" })
            {
                migrationBuilder.AddColumn<string>(
                    name: "LegacyCoordinatesText",
                    table: table,
                    type: "character varying(100)",
                    maxLength: 100,
                    nullable: true);
                migrationBuilder.Sql(CopyInto(table));
            }
        }

        /// <summary>The text is still in the column it was copied from.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in new[] { "Locations", "LocationReadModels" })
                migrationBuilder.DropColumn(name: "LegacyCoordinatesText", table: table);
        }
    }
}
