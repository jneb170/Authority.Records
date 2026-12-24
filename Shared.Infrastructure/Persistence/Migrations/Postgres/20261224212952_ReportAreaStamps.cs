using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class ReportAreaStamps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AreaStampRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    LayerId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsFirst = table.Column<bool>(type: "boolean", nullable: false),
                    FromDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ToDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    RequestedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Reports = table.Column<int>(type: "integer", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AreaStampRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AreaStampRuns_AreaLayers_LayerId",
                        column: x => x.LayerId,
                        principalTable: "AreaLayers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReportAreaStamps",
                columns: table => new
                {
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    LayerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Retro = table.Column<bool>(type: "boolean", nullable: false),
                    AreaCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    AreaName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocationVersion = table.Column<Guid>(type: "uuid", nullable: true),
                    EventDate = table.Column<DateOnly>(type: "date", nullable: false),
                    StampedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportAreaStamps", x => new { x.OwnerId, x.LayerId });
                    table.ForeignKey(
                        name: "FK_ReportAreaStamps_AreaLayerVersions_VersionId",
                        column: x => x.VersionId,
                        principalTable: "AreaLayerVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportAreaStamps_AreaLayers_LayerId",
                        column: x => x.LayerId,
                        principalTable: "AreaLayers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReportAreaStampHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    LayerId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Retro = table.Column<bool>(type: "boolean", nullable: false),
                    AreaCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    AreaName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    EventDate = table.Column<DateOnly>(type: "date", nullable: false),
                    StampedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReplacedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportAreaStampHistory", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportAreaStampHistory_AreaLayerVersions_VersionId",
                        column: x => x.VersionId,
                        principalTable: "AreaLayerVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportAreaStampHistory_AreaLayers_LayerId",
                        column: x => x.LayerId,
                        principalTable: "AreaLayers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportAreaStampHistory_AreaStampRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "AreaStampRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AreaStampRuns_LayerId_RequestedAtUtc",
                table: "AreaStampRuns",
                columns: new[] { "LayerId", "RequestedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AreaStampRuns_OneWaiting",
                table: "AreaStampRuns",
                column: "LayerId",
                unique: true,
                filter: "\"CompletedAtUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ReportAreaStampHistory_LayerId",
                table: "ReportAreaStampHistory",
                column: "LayerId");

            migrationBuilder.CreateIndex(
                name: "IX_ReportAreaStampHistory_OwnerId_LayerId",
                table: "ReportAreaStampHistory",
                columns: new[] { "OwnerId", "LayerId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportAreaStampHistory_RunId",
                table: "ReportAreaStampHistory",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_ReportAreaStampHistory_VersionId",
                table: "ReportAreaStampHistory",
                column: "VersionId");

            migrationBuilder.CreateIndex(
                name: "IX_ReportAreaStamps_LayerId_EventDate",
                table: "ReportAreaStamps",
                columns: new[] { "LayerId", "EventDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportAreaStamps_LocationId",
                table: "ReportAreaStamps",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_ReportAreaStamps_VersionId",
                table: "ReportAreaStamps",
                column: "VersionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportAreaStampHistory");

            migrationBuilder.DropTable(
                name: "ReportAreaStamps");

            migrationBuilder.DropTable(
                name: "AreaStampRuns");
        }
    }
}
