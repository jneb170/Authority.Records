using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddProtectionOrderHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ArrestId",
                table: "ProtectionOrders",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "IncidentId",
                table: "ProtectionOrders",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProtectionOrderCustodyNotices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    OccurredOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ReceivedFrom = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ProtectionOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    WithdrawReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderCustodyNotices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderCustodyNotices_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderExpiryChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PreviousKind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    PreviousExpiresOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    PreviousExpiresAtTime = table.Column<TimeOnly>(type: "TEXT", nullable: true),
                    NewKind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    NewExpiresOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    NewExpiresAtTime = table.Column<TimeOnly>(type: "TEXT", nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ReceivedFrom = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ProtectionOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    WithdrawReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderExpiryChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderExpiryChanges_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderModifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModifiedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ReceivedFrom = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    CourtText = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Summary = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ProtectionOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    WithdrawReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderModifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderModifications_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderRelatedOrders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProtectionOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OtherOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    RecordedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderRelatedOrders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderRelatedOrders_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderServiceEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModificationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Outcome = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ServedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ServedAtTime = table.Column<TimeOnly>(type: "TEXT", nullable: true),
                    MethodId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ServedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ServedByText = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    Place = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ProtectionOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    WithdrawReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderServiceEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderServiceEntries_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderTerminations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    EffectiveOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ReceivedFrom = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    CourtText = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    SupersedingOrderId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Note = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ProtectionOrderId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    WithdrawReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderTerminations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderTerminations_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrders_ArrestId",
                table: "ProtectionOrders",
                column: "ArrestId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrders_IncidentId",
                table: "ProtectionOrders",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderCustodyNotices_ProtectionOrderId",
                table: "ProtectionOrderCustodyNotices",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderExpiryChanges_ProtectionOrderId",
                table: "ProtectionOrderExpiryChanges",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderModifications_ProtectionOrderId",
                table: "ProtectionOrderModifications",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderRelatedOrders_OtherOrderId",
                table: "ProtectionOrderRelatedOrders",
                column: "OtherOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderRelatedOrders_ProtectionOrderId",
                table: "ProtectionOrderRelatedOrders",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderServiceEntries_ProtectionOrderId",
                table: "ProtectionOrderServiceEntries",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderTerminations_ProtectionOrderId",
                table: "ProtectionOrderTerminations",
                column: "ProtectionOrderId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProtectionOrderCustodyNotices");

            migrationBuilder.DropTable(
                name: "ProtectionOrderExpiryChanges");

            migrationBuilder.DropTable(
                name: "ProtectionOrderModifications");

            migrationBuilder.DropTable(
                name: "ProtectionOrderRelatedOrders");

            migrationBuilder.DropTable(
                name: "ProtectionOrderServiceEntries");

            migrationBuilder.DropTable(
                name: "ProtectionOrderTerminations");

            migrationBuilder.DropIndex(
                name: "IX_ProtectionOrders_ArrestId",
                table: "ProtectionOrders");

            migrationBuilder.DropIndex(
                name: "IX_ProtectionOrders_IncidentId",
                table: "ProtectionOrders");

            migrationBuilder.DropColumn(
                name: "ArrestId",
                table: "ProtectionOrders");

            migrationBuilder.DropColumn(
                name: "IncidentId",
                table: "ProtectionOrders");
        }
    }
}
