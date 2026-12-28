using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddArrestChargeLinesAndTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ArrestChargeLinks_ArrestId_ChargeId",
                table: "ArrestChargeLinks");

            migrationBuilder.AddColumn<int>(
                name: "Counts",
                table: "ArrestChargeLinks",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<bool>(
                name: "FamilyViolence",
                table: "ArrestChargeLinks",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "OffenseDate",
                table: "ArrestChargeLinks",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Sequence",
                table: "ArrestChargeLinks",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ArrestTrackings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    BookingNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    StateTrackingNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    StateIdNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    NumbersVersion = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_ArrestTrackings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrestTrackings_Arrests_ArrestId",
                        column: x => x.ArrestId,
                        principalTable: "Arrests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ArrestChargeSuffixes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestTrackingId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestChargeLinkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Suffix = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrestChargeSuffixes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrestChargeSuffixes_ArrestChargeLinks_ArrestChargeLinkId",
                        column: x => x.ArrestChargeLinkId,
                        principalTable: "ArrestChargeLinks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ArrestChargeSuffixes_ArrestTrackings_ArrestTrackingId",
                        column: x => x.ArrestTrackingId,
                        principalTable: "ArrestTrackings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArrestChargeSuffixes_ArrestChargeLinkId",
                table: "ArrestChargeSuffixes",
                column: "ArrestChargeLinkId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrestChargeSuffixes_ArrestTrackingId_Suffix",
                table: "ArrestChargeSuffixes",
                columns: new[] { "ArrestTrackingId", "Suffix" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArrestTrackings_AgencyId_StateTrackingNumber",
                table: "ArrestTrackings",
                columns: new[] { "AgencyId", "StateTrackingNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_ArrestTrackings_ArrestId",
                table: "ArrestTrackings",
                column: "ArrestId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArrestChargeSuffixes");

            migrationBuilder.DropTable(
                name: "ArrestTrackings");

            migrationBuilder.DropColumn(
                name: "Counts",
                table: "ArrestChargeLinks");

            migrationBuilder.DropColumn(
                name: "FamilyViolence",
                table: "ArrestChargeLinks");

            migrationBuilder.DropColumn(
                name: "OffenseDate",
                table: "ArrestChargeLinks");

            migrationBuilder.DropColumn(
                name: "Sequence",
                table: "ArrestChargeLinks");

            migrationBuilder.CreateIndex(
                name: "IX_ArrestChargeLinks_ArrestId_ChargeId",
                table: "ArrestChargeLinks",
                columns: new[] { "ArrestId", "ChargeId" },
                unique: true);
        }
    }
}
