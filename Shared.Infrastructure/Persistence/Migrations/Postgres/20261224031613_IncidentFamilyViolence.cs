using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class IncidentFamilyViolence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FamilyViolenceAnswer",
                table: "Incidents",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "IncidentFamilyViolences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChildrenPresent = table.Column<bool>(type: "boolean", nullable: true),
                    DeadlyWeapon = table.Column<bool>(type: "boolean", nullable: true),
                    EarlierViolence = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OrderRequestedBy = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    FosterHome = table.Column<bool>(type: "boolean", nullable: true),
                    FosterHomeReportedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SuspectMilitary = table.Column<bool>(type: "boolean", nullable: true),
                    MilitaryNoticeAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SectionVersion = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_IncidentFamilyViolences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentFamilyViolences_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "IncidentFamilyViolenceVictims",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvolvementId = table.Column<Guid>(type: "uuid", nullable: false),
                    NoticeGivenAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NoticeNotGiven = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    BreathingImpeded = table.Column<bool>(type: "boolean", nullable: true),
                    Injury = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    InjuriesPhotographed = table.Column<bool>(type: "boolean", nullable: true),
                    Lethality = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentFamilyViolenceVictims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentFamilyViolenceVictims_IncidentFamilyViolences_Secti~",
                        column: x => x.SectionId,
                        principalTable: "IncidentFamilyViolences",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentFamilyViolences_IncidentId",
                table: "IncidentFamilyViolences",
                column: "IncidentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentFamilyViolenceVictims_InvolvementId",
                table: "IncidentFamilyViolenceVictims",
                column: "InvolvementId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentFamilyViolenceVictims_SectionId_InvolvementId",
                table: "IncidentFamilyViolenceVictims",
                columns: new[] { "SectionId", "InvolvementId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IncidentFamilyViolenceVictims");

            migrationBuilder.DropTable(
                name: "IncidentFamilyViolences");

            migrationBuilder.DropColumn(
                name: "FamilyViolenceAnswer",
                table: "Incidents");
        }
    }
}
