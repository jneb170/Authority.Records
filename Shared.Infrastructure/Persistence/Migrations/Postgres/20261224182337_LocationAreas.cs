using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class LocationAreas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AreaWorkQueue",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: false),
                    QueuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AreaWorkQueue", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LocationAreaAssignments",
                columns: table => new
                {
                    LayerId = table.Column<Guid>(type: "uuid", nullable: false),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AreaCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationAreaAssignments", x => new { x.LayerId, x.LocationId });
                    table.ForeignKey(
                        name: "FK_LocationAreaAssignments_AreaLayerVersions_VersionId",
                        column: x => x.VersionId,
                        principalTable: "AreaLayerVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LocationAreaAssignments_AreaLayers_LayerId",
                        column: x => x.LayerId,
                        principalTable: "AreaLayers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LocationAreaAssignments_Locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AreaWorkQueue_JurisdictionId_QueuedAtUtc",
                table: "AreaWorkQueue",
                columns: new[] { "JurisdictionId", "QueuedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationAreaAssignments_LocationId",
                table: "LocationAreaAssignments",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_LocationAreaAssignments_VersionId",
                table: "LocationAreaAssignments",
                column: "VersionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AreaWorkQueue");

            migrationBuilder.DropTable(
                name: "LocationAreaAssignments");
        }
    }
}
