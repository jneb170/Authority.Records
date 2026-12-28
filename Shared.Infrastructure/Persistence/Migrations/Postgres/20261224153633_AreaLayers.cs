using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AreaLayers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AreaLayers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    FoldedName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ParentLayerId = table.Column<Guid>(type: "uuid", nullable: true),
                    UsableInPublicOutputs = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_AreaLayers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AreaLayers_AreaLayers_ParentLayerId",
                        column: x => x.ParentLayerId,
                        principalTable: "AreaLayers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AreaLayerVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    LayerId = table.Column<Guid>(type: "uuid", nullable: false),
                    EffectiveOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Format = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    FileBytes = table.Column<long>(type: "bigint", nullable: false),
                    FileSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AreaCount = table.Column<int>(type: "integer", nullable: false),
                    AddressRangeCount = table.Column<int>(type: "integer", nullable: false),
                    RefusedCount = table.Column<int>(type: "integer", nullable: false),
                    South = table.Column<double>(type: "double precision", nullable: true),
                    West = table.Column<double>(type: "double precision", nullable: true),
                    North = table.Column<double>(type: "double precision", nullable: true),
                    East = table.Column<double>(type: "double precision", nullable: true),
                    LoadedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LoadedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ActivatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActivatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReplacedByVersionId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_AreaLayerVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AreaLayerVersions_AreaLayers_LayerId",
                        column: x => x.LayerId,
                        principalTable: "AreaLayers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AreaAddressRanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreDirection = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    StreetName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    StreetType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    PostDirection = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    StreetKey = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    FromNumber = table.Column<int>(type: "integer", nullable: false),
                    ToNumber = table.Column<int>(type: "integer", nullable: false),
                    Side = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    City = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CityKey = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    Zip = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                    AreaCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AreaAddressRanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AreaAddressRanges_AreaLayerVersions_VersionId",
                        column: x => x.VersionId,
                        principalTable: "AreaLayerVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Areas",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ParentCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    GeometryJson = table.Column<string>(type: "text", nullable: true),
                    South = table.Column<double>(type: "double precision", nullable: true),
                    West = table.Column<double>(type: "double precision", nullable: true),
                    North = table.Column<double>(type: "double precision", nullable: true),
                    East = table.Column<double>(type: "double precision", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Areas", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Areas_AreaLayerVersions_VersionId",
                        column: x => x.VersionId,
                        principalTable: "AreaLayerVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AreaAddressRanges_VersionId_StreetKey_FromNumber",
                table: "AreaAddressRanges",
                columns: new[] { "VersionId", "StreetKey", "FromNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_AreaLayers_AgencyId_FoldedName",
                table: "AreaLayers",
                columns: new[] { "AgencyId", "FoldedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AreaLayers_ParentLayerId",
                table: "AreaLayers",
                column: "ParentLayerId");

            migrationBuilder.CreateIndex(
                name: "IX_AreaLayerVersions_AgencyId",
                table: "AreaLayerVersions",
                column: "AgencyId");

            migrationBuilder.CreateIndex(
                name: "IX_AreaLayerVersions_LayerId_EffectiveOn",
                table: "AreaLayerVersions",
                columns: new[] { "LayerId", "EffectiveOn" });

            migrationBuilder.CreateIndex(
                name: "IX_Areas_VersionId_Code",
                table: "Areas",
                columns: new[] { "VersionId", "Code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AreaAddressRanges");

            migrationBuilder.DropTable(
                name: "Areas");

            migrationBuilder.DropTable(
                name: "AreaLayerVersions");

            migrationBuilder.DropTable(
                name: "AreaLayers");
        }
    }
}
