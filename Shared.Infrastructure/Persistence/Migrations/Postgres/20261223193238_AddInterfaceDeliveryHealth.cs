using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddInterfaceDeliveryHealth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "BehindOthers",
                table: "InterfaceSendStates",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "InterfaceConnectionHealth",
                columns: table => new
                {
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    FailuresInRow = table.Column<int>(type: "integer", nullable: false),
                    Cause = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    FailingSinceUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NextProbeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AnsweredAgainUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceConnectionHealth", x => x.ConnectionId);
                    table.ForeignKey(
                        name: "FK_InterfaceConnectionHealth_InterfaceConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InterfaceSentContents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    Protected = table.Column<byte[]>(type: "bytea", nullable: false),
                    HandedOverUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceSentContents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceSendStates_Failed",
                table: "InterfaceSendStates",
                columns: new[] { "ConnectionId", "OutcomeUtc" },
                filter: "\"Outcome\" = 'Failed' AND \"DueSinceUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceSentContents_AgencyId_HandedOverUtc",
                table: "InterfaceSentContents",
                columns: new[] { "AgencyId", "HandedOverUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceSentContents_MessageId",
                table: "InterfaceSentContents",
                column: "MessageId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceSentContents_RecordId",
                table: "InterfaceSentContents",
                column: "RecordId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InterfaceConnectionHealth");

            migrationBuilder.DropTable(
                name: "InterfaceSentContents");

            migrationBuilder.DropIndex(
                name: "IX_InterfaceSendStates_Failed",
                table: "InterfaceSendStates");

            migrationBuilder.DropColumn(
                name: "BehindOthers",
                table: "InterfaceSendStates");
        }
    }
}
