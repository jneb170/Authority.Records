using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddInterfaceDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "RepeatsWithoutHeld",
                table: "InterfaceLedgerEntries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RepeatsWithoutOrders",
                table: "InterfaceLedgerEntries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "SentBefore",
                table: "InterfaceLedgerEntries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "InterfaceRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageTypeKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    MessageTypeVersion = table.Column<int>(type: "integer", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    FacilityId = table.Column<Guid>(type: "uuid", nullable: true),
                    HeldBackFieldKeys = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    LastEditedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastEditedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WentLiveByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WentLiveUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_InterfaceRules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceRules_InterfaceConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InterfaceSendStates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageTypeKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RecordType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    DueSinceUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RaisedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Raises = table.Column<long>(type: "bigint", nullable: false),
                    TryId = table.Column<Guid>(type: "uuid", nullable: true),
                    TryingSinceUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TryRaises = table.Column<long>(type: "bigint", nullable: false),
                    Tries = table.Column<int>(type: "integer", nullable: false),
                    NextTryUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastCause = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    LastReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Messages = table.Column<long>(type: "bigint", nullable: false),
                    PendingMessageId = table.Column<Guid>(type: "uuid", nullable: true),
                    PendingDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SentMessageId = table.Column<Guid>(type: "uuid", nullable: true),
                    SentVersion = table.Column<long>(type: "bigint", nullable: true),
                    SentDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SentReference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    RefusedDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OutcomeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("PK_InterfaceSendStates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceSendStates_InterfaceConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceRules_Connection_Type_Number",
                table: "InterfaceRules",
                columns: new[] { "ConnectionId", "MessageTypeKey", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceRules_Connection_Type_Open",
                table: "InterfaceRules",
                columns: new[] { "ConnectionId", "MessageTypeKey", "Status" },
                unique: true,
                filter: "\"Status\" IN ('Draft', 'Live')");

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceRules_JurisdictionId_Status",
                table: "InterfaceRules",
                columns: new[] { "JurisdictionId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceSendStates_Connection_Type_Record",
                table: "InterfaceSendStates",
                columns: new[] { "ConnectionId", "MessageTypeKey", "RecordType", "RecordId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceSendStates_Due",
                table: "InterfaceSendStates",
                columns: new[] { "ConnectionId", "DueSinceUtc" },
                filter: "\"DueSinceUtc\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceSendStates_RecordId",
                table: "InterfaceSendStates",
                column: "RecordId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InterfaceRules");

            migrationBuilder.DropTable(
                name: "InterfaceSendStates");

            migrationBuilder.DropColumn(
                name: "RepeatsWithoutHeld",
                table: "InterfaceLedgerEntries");

            migrationBuilder.DropColumn(
                name: "RepeatsWithoutOrders",
                table: "InterfaceLedgerEntries");

            migrationBuilder.DropColumn(
                name: "SentBefore",
                table: "InterfaceLedgerEntries");
        }
    }
}
