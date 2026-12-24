using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class LocationMatchKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CityKey",
                table: "Locations",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CrossStreetKey",
                table: "Locations",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StreetKey",
                table: "Locations",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StreetNumberValue",
                table: "Locations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UnitKey",
                table: "Locations",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CrossStreetKey",
                table: "LocationReadModels",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StreetKey",
                table: "LocationReadModels",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StreetNumberValue",
                table: "LocationReadModels",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NameKey",
                table: "LocationPlaceNames",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Locations_JurisdictionId_CrossStreetKey",
                table: "Locations",
                columns: new[] { "JurisdictionId", "CrossStreetKey" });

            migrationBuilder.CreateIndex(
                name: "IX_Locations_JurisdictionId_StreetKey_StreetNumberValue",
                table: "Locations",
                columns: new[] { "JurisdictionId", "StreetKey", "StreetNumberValue" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationReadModels_CrossStreetKey",
                table: "LocationReadModels",
                column: "CrossStreetKey")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationPlaceNames_NameKey",
                table: "LocationPlaceNames",
                column: "NameKey")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Locations_JurisdictionId_CrossStreetKey",
                table: "Locations");

            migrationBuilder.DropIndex(
                name: "IX_Locations_JurisdictionId_StreetKey_StreetNumberValue",
                table: "Locations");

            migrationBuilder.DropIndex(
                name: "IX_LocationReadModels_CrossStreetKey",
                table: "LocationReadModels");

            migrationBuilder.DropIndex(
                name: "IX_LocationPlaceNames_NameKey",
                table: "LocationPlaceNames");

            migrationBuilder.DropColumn(
                name: "CityKey",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "CrossStreetKey",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "StreetKey",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "StreetNumberValue",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "UnitKey",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "CrossStreetKey",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "StreetKey",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "StreetNumberValue",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "NameKey",
                table: "LocationPlaceNames");
        }
    }
}
