using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddCourtOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CourtOrders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false),
                    KindCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Effect = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Authority = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Court = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CauseNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    County = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SignedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    FinalOn = table.Column<DateOnly>(type: "date", nullable: true),
                    SubjectName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    SubjectDateOfBirth = table.Column<DateOnly>(type: "date", nullable: true),
                    ReturnOnly = table.Column<bool>(type: "boolean", nullable: false),
                    HearingOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ReceivedFrom = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ReceivedBy = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    StatutoryDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    DueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    DueBasis = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DueSetByHand = table.Column<bool>(type: "boolean", nullable: false),
                    DueNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    NoticeDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    HoldReason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    HoldNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    HeldAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    HeldByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ScopeVersion = table.Column<Guid>(type: "uuid", nullable: false),
                    LoggedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LoggedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScopedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ScopedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConfirmedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClosedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ProposedOutcome = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ProposedNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ProposedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ProposedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_CourtOrders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CourtOrderMatters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ArrestOrConductOn = table.Column<DateOnly>(type: "date", nullable: true),
                    OffenseOn = table.Column<DateOnly>(type: "date", nullable: true),
                    CaseNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ArrestingAgency = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    StateTrackingNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourtOrderMatters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CourtOrderMatters_CourtOrders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "CourtOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CourtOrderScopeLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    Disposition = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PersonNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RetainClosed = table.Column<bool>(type: "boolean", nullable: true),
                    AddedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AddedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourtOrderScopeLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CourtOrderScopeLines_CourtOrders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "CourtOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrderMatters_OrderId",
                table: "CourtOrderMatters",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrders_AgencyId_Status_DueOn",
                table: "CourtOrders",
                columns: new[] { "AgencyId", "Status", "DueOn" });

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrders_AgencyId_Year_Number",
                table: "CourtOrders",
                columns: new[] { "AgencyId", "Year", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrderScopeLines_OrderId_RecordType_RecordId",
                table: "CourtOrderScopeLines",
                columns: new[] { "OrderId", "RecordType", "RecordId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CourtOrderScopeLines_RecordType_RecordId",
                table: "CourtOrderScopeLines",
                columns: new[] { "RecordType", "RecordId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CourtOrderMatters");

            migrationBuilder.DropTable(
                name: "CourtOrderScopeLines");

            migrationBuilder.DropTable(
                name: "CourtOrders");
        }
    }
}
