using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddInterfaceAcceptanceDecisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InterfaceSuggestions_ConnectionId",
                table: "InterfaceSuggestions");

            migrationBuilder.AddColumn<bool>(
                name: "AskedLive",
                table: "InterfaceSuggestions",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AcceptanceCountedFromUtc",
                table: "InterfaceConnections",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AcceptanceHourlyLimit",
                table: "InterfaceConnections",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "AcceptanceLimitsRevision",
                table: "InterfaceConnections",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AcceptanceOverruledLimit",
                table: "InterfaceConnections",
                type: "integer",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<DateTime>(
                name: "LimitsProposedAtUtc",
                table: "InterfaceConnections",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LimitsProposedByUserId",
                table: "InterfaceConnections",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProposedHourlyLimit",
                table: "InterfaceConnections",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProposedOverruledLimit",
                table: "InterfaceConnections",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InterfaceAcceptanceDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SuggestionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SuggestionRevision = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Position = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    RuleRevision = table.Column<int>(type: "integer", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PersonDid = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    PersonAnsweredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceAcceptanceDecisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceAcceptanceDecisions_InterfaceConnections_Connectio~",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InterfaceAcceptanceDecisions_InterfaceSuggestions_Suggestio~",
                        column: x => x.SuggestionId,
                        principalTable: "InterfaceSuggestions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceSuggestions_ConnectionId_AnsweredUtc",
                table: "InterfaceSuggestions",
                columns: new[] { "ConnectionId", "AnsweredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceAcceptanceDecisions_ConnectionId_DecidedUtc",
                table: "InterfaceAcceptanceDecisions",
                columns: new[] { "ConnectionId", "DecidedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceAcceptanceDecisions_SuggestionId",
                table: "InterfaceAcceptanceDecisions",
                column: "SuggestionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InterfaceAcceptanceDecisions");

            migrationBuilder.DropIndex(
                name: "IX_InterfaceSuggestions_ConnectionId_AnsweredUtc",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "AskedLive",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "AcceptanceCountedFromUtc",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "AcceptanceHourlyLimit",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "AcceptanceLimitsRevision",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "AcceptanceOverruledLimit",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "LimitsProposedAtUtc",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "LimitsProposedByUserId",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "ProposedHourlyLimit",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "ProposedOverruledLimit",
                table: "InterfaceConnections");

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceSuggestions_ConnectionId",
                table: "InterfaceSuggestions",
                column: "ConnectionId");
        }
    }
}
