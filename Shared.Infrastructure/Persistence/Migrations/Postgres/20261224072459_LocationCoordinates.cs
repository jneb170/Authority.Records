using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class LocationCoordinates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CoordinateAccuracyMeters",
                table: "Locations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CoordinateSource",
                table: "Locations",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CoordinatesUnreadable",
                table: "Locations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "GeocodeQuality",
                table: "Locations",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Latitude",
                table: "Locations",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Longitude",
                table: "Locations",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CoordinateAccuracyMeters",
                table: "LocationReadModels",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CoordinateSource",
                table: "LocationReadModels",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CoordinatesUnreadable",
                table: "LocationReadModels",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "GeocodeQuality",
                table: "LocationReadModels",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Latitude",
                table: "LocationReadModels",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Longitude",
                table: "LocationReadModels",
                type: "double precision",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CoordinateAccuracyMeters",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "CoordinateSource",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "CoordinatesUnreadable",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "GeocodeQuality",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "Latitude",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "Longitude",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "CoordinateAccuracyMeters",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "CoordinateSource",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "CoordinatesUnreadable",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "GeocodeQuality",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "Latitude",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "Longitude",
                table: "LocationReadModels");
        }
    }
}
