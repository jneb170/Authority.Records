using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Auth.Postgres
{
    /// <inheritdoc />
    public partial class AuditAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EntryFingerprint",
                schema: "auth",
                table: "AuditChainBreaks",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScopeMac",
                schema: "auth",
                table: "AuditChainBreaks",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ThroughSequence",
                schema: "auth",
                table: "AuditChainBreaks",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AuditAlerts",
                schema: "auth",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ChainId = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                    BreakId = table.Column<Guid>(type: "uuid", nullable: true),
                    Detail = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    OpenedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false),
                    AcknowledgedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AcknowledgedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AcknowledgedReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    OpenKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    NotifiedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NotifyAttempts = table.Column<int>(type: "integer", nullable: false),
                    NextNotifyUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    KeyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mac = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditAlerts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuditVerifierRuns",
                schema: "auth",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Epoch = table.Column<int>(type: "integer", nullable: false),
                    Chains = table.Column<int>(type: "integer", nullable: false),
                    Entries = table.Column<long>(type: "bigint", nullable: false),
                    Breaks = table.Column<int>(type: "integer", nullable: false),
                    KeyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mac = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditVerifierRuns", x => x.Name);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditAlerts_BreakId",
                schema: "auth",
                table: "AuditAlerts",
                column: "BreakId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditAlerts_OpenKey",
                schema: "auth",
                table: "AuditAlerts",
                column: "OpenKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditAlerts",
                schema: "auth");

            migrationBuilder.DropTable(
                name: "AuditVerifierRuns",
                schema: "auth");

            migrationBuilder.DropColumn(
                name: "EntryFingerprint",
                schema: "auth",
                table: "AuditChainBreaks");

            migrationBuilder.DropColumn(
                name: "ScopeMac",
                schema: "auth",
                table: "AuditChainBreaks");

            migrationBuilder.DropColumn(
                name: "ThroughSequence",
                schema: "auth",
                table: "AuditChainBreaks");
        }
    }
}
