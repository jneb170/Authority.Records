using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddInterfaceAcceptanceBatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AcceptanceBatchId",
                table: "InterfaceSuggestions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BatchConfirmedUtc",
                table: "InterfaceSuggestions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TryFailedUtc",
                table: "InterfaceSuggestions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AcceptanceBatchId",
                table: "InterfaceMessages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AcceptsFilesOfAnySize",
                table: "InterfaceConnections",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "FileRuleProposedAtUtc",
                table: "InterfaceConnections",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FileRuleProposedByUserId",
                table: "InterfaceConnections",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FileRuleRevision",
                table: "InterfaceConnections",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "FileRuleSetByUserId",
                table: "InterfaceConnections",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LargestFileUnasked",
                table: "InterfaceConnections",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<bool>(
                name: "ProposedAnySize",
                table: "InterfaceConnections",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProposedLargestFile",
                table: "InterfaceConnections",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EndProposedAtUtc",
                table: "AgencyConfigurations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EndProposedByUserId",
                table: "AgencyConfigurations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InterfaceAcceptanceBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Origin = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    MadeByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    MadeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Size = table.Column<int>(type: "integer", nullable: false),
                    LetThrough = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    LetThroughUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    RuleSetByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReportsShown = table.Column<int>(type: "integer", nullable: true),
                    CorrectionsShown = table.Column<int>(type: "integer", nullable: true),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceAcceptanceBatches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceAcceptanceBatches_InterfaceConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceSuggestions_AcceptanceBatchId",
                table: "InterfaceSuggestions",
                column: "AcceptanceBatchId",
                filter: "\"AcceptanceBatchId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMessages_AcceptanceBatchId",
                table: "InterfaceMessages",
                column: "AcceptanceBatchId",
                filter: "\"AcceptanceBatchId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceAcceptanceBatches_ConnectionId_MadeUtc",
                table: "InterfaceAcceptanceBatches",
                columns: new[] { "ConnectionId", "MadeUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InterfaceAcceptanceBatches");

            migrationBuilder.DropIndex(
                name: "IX_InterfaceSuggestions_AcceptanceBatchId",
                table: "InterfaceSuggestions");

            migrationBuilder.DropIndex(
                name: "IX_InterfaceMessages_AcceptanceBatchId",
                table: "InterfaceMessages");

            migrationBuilder.DropColumn(
                name: "AcceptanceBatchId",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "BatchConfirmedUtc",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "TryFailedUtc",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "AcceptanceBatchId",
                table: "InterfaceMessages");

            migrationBuilder.DropColumn(
                name: "AcceptsFilesOfAnySize",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "FileRuleProposedAtUtc",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "FileRuleProposedByUserId",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "FileRuleRevision",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "FileRuleSetByUserId",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "LargestFileUnasked",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "ProposedAnySize",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "ProposedLargestFile",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "EndProposedAtUtc",
                table: "AgencyConfigurations");

            migrationBuilder.DropColumn(
                name: "EndProposedByUserId",
                table: "AgencyConfigurations");
        }
    }
}
