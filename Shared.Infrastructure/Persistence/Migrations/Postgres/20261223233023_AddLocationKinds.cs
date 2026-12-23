using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddLocationKinds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "County",
                table: "Locations",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CrossPostDirectionId",
                table: "Locations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CrossPreDirectionId",
                table: "Locations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CrossStreetName",
                table: "Locations",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CrossStreetTypeId",
                table: "Locations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Floors",
                table: "Locations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "Locations",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Address");

            migrationBuilder.AddColumn<string>(
                name: "PlaceDescription",
                table: "Locations",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PremiseTypeCode",
                table: "Locations",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UnitType",
                table: "Locations",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VerificationStatus",
                table: "Locations",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Unverified");

            migrationBuilder.AddColumn<DateTime>(
                name: "VerifiedAtUtc",
                table: "Locations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "VerifiedByUserId",
                table: "Locations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "County",
                table: "LocationReadModels",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CrossPostDirectionId",
                table: "LocationReadModels",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CrossPreDirectionId",
                table: "LocationReadModels",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CrossStreetName",
                table: "LocationReadModels",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CrossStreetTypeId",
                table: "LocationReadModels",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Floors",
                table: "LocationReadModels",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "LocationReadModels",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Address");

            migrationBuilder.AddColumn<string>(
                name: "PlaceDescription",
                table: "LocationReadModels",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PremiseTypeCode",
                table: "LocationReadModels",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UnitType",
                table: "LocationReadModels",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VerificationStatus",
                table: "LocationReadModels",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Unverified");

            migrationBuilder.AddColumn<DateTime>(
                name: "VerifiedAtUtc",
                table: "LocationReadModels",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "VerifiedByUserId",
                table: "LocationReadModels",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LocationPlaceNames",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationPlaceNames", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LocationPlaceNames_Locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LocationPlaceNames_LocationId_SortOrder",
                table: "LocationPlaceNames",
                columns: new[] { "LocationId", "SortOrder" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LocationPlaceNames");

            migrationBuilder.DropColumn(
                name: "County",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "CrossPostDirectionId",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "CrossPreDirectionId",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "CrossStreetName",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "CrossStreetTypeId",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "Floors",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "PlaceDescription",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "PremiseTypeCode",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "UnitType",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "VerificationStatus",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "VerifiedAtUtc",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "VerifiedByUserId",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "County",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "CrossPostDirectionId",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "CrossPreDirectionId",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "CrossStreetName",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "CrossStreetTypeId",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "Floors",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "PlaceDescription",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "PremiseTypeCode",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "UnitType",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "VerificationStatus",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "VerifiedAtUtc",
                table: "LocationReadModels");

            migrationBuilder.DropColumn(
                name: "VerifiedByUserId",
                table: "LocationReadModels");
        }
    }
}
