using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddProtectionOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProtectionOrders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AgencyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordNumber = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<Guid>(type: "TEXT", nullable: false),
                    IssuingCourtName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    IssuingCourtOri = table.Column<string>(type: "TEXT", maxLength: 9, nullable: true),
                    IssuingState = table.Column<string>(type: "TEXT", maxLength: 2, nullable: true),
                    JudgeName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CourtCaseNumber = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    IssuedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    EffectiveOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ExpiryKind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ExpiresOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    ExpiresAtTime = table.Column<TimeOnly>(type: "TEXT", nullable: true),
                    ReceivedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ReceivedFrom = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    BradyIndicator = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    RestrainedStreet = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    RestrainedCity = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    RestrainedState = table.Column<string>(type: "TEXT", maxLength: 2, nullable: true),
                    RestrainedZip = table.Column<string>(type: "TEXT", maxLength: 10, nullable: true),
                    RestrainedCounty = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    RestrainedCountyCode = table.Column<string>(type: "TEXT", maxLength: 3, nullable: true),
                    OtherTerms = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    RestrainedPersonIsJuvenile = table.Column<bool>(type: "INTEGER", nullable: false),
                    DeletedBy = table.Column<Guid>(type: "TEXT", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DeleteReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "TEXT", nullable: true),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "BLOB", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderConditionLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProtectionOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ConditionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AppliesTo = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Details = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderConditionLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderConditionLines_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderParties",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProtectionOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    NameId = table.Column<Guid>(type: "TEXT", nullable: false),
                    NameAsOnOrder = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    RelationshipId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CourtExcludedDetails = table.Column<bool>(type: "INTEGER", nullable: false),
                    ApplicantAddressProtected = table.Column<bool>(type: "INTEGER", nullable: false),
                    PseudonymOnFile = table.Column<bool>(type: "INTEGER", nullable: false),
                    AddressConfidentialityParticipant = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderParties", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderParties_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderPlaces",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProtectionOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    MinimumDistance = table.Column<decimal>(type: "TEXT", precision: 8, scale: 2, nullable: true),
                    DistanceUnit = table.Column<string>(type: "TEXT", maxLength: 10, nullable: true),
                    DescriptionOmittedByCourt = table.Column<bool>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderPlaces", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderPlaces_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderProtectedContacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProtectionOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PartyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Street = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    City = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    State = table.Column<string>(type: "TEXT", maxLength: 2, nullable: true),
                    Zip = table.Column<string>(type: "TEXT", maxLength: 10, nullable: true),
                    County = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    CountyCode = table.Column<string>(type: "TEXT", maxLength: 3, nullable: true),
                    Phone = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    WorkplaceName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    WorkplaceStreet = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    WorkplaceCity = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    WorkplaceState = table.Column<string>(type: "TEXT", maxLength: 2, nullable: true),
                    WorkplaceZip = table.Column<string>(type: "TEXT", maxLength: 10, nullable: true),
                    WorkplaceCounty = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    WorkplaceCountyCode = table.Column<string>(type: "TEXT", maxLength: 3, nullable: true),
                    ChildCareOrSchool = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderProtectedContacts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderProtectedContacts_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderConditionLines_ProtectionOrderId",
                table: "ProtectionOrderConditionLines",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderParties_NameId",
                table: "ProtectionOrderParties",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderParties_ProtectionOrderId",
                table: "ProtectionOrderParties",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderPlaces_ProtectionOrderId",
                table: "ProtectionOrderPlaces",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderProtectedContacts_PartyId",
                table: "ProtectionOrderProtectedContacts",
                column: "PartyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderProtectedContacts_ProtectionOrderId",
                table: "ProtectionOrderProtectedContacts",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrders_AgencyId_ExpiresOn",
                table: "ProtectionOrders",
                columns: new[] { "AgencyId", "ExpiresOn" });

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrders_AgencyId_ReceivedOn",
                table: "ProtectionOrders",
                columns: new[] { "AgencyId", "ReceivedOn" });

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrders_RecordNumber",
                table: "ProtectionOrders",
                column: "RecordNumber",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProtectionOrderConditionLines");

            migrationBuilder.DropTable(
                name: "ProtectionOrderParties");

            migrationBuilder.DropTable(
                name: "ProtectionOrderPlaces");

            migrationBuilder.DropTable(
                name: "ProtectionOrderProtectedContacts");

            migrationBuilder.DropTable(
                name: "ProtectionOrders");
        }
    }
}
