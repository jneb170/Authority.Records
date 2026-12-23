using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddArrestCustody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ArrestCustodies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Answer = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    FacilityId = table.Column<Guid>(type: "uuid", nullable: true),
                    PlaceName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    BookedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    MedicalReleaseAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    MagistrateAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    MagistrateName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ProbableCauseAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReleasedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReleaseMethodId = table.Column<Guid>(type: "uuid", nullable: true),
                    AffidavitWritten = table.Column<bool>(type: "boolean", nullable: false),
                    ForeignNational = table.Column<bool>(type: "boolean", nullable: true),
                    CountryId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConsularRightsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConsulateToldAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CustodyVersion = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_ArrestCustodies", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrestCustodies_Arrests_ArrestId",
                        column: x => x.ArrestId,
                        principalTable: "Arrests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArrestCustodies_ArrestId",
                table: "ArrestCustodies",
                column: "ArrestId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArrestCustodies");
        }
    }
}
