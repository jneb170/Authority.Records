using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddAuditRowIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ChainId",
                table: "AuditTrailEntries",
                type: "character varying(96)",
                maxLength: 96,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ChainSequence",
                table: "AuditTrailEntries",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContentDigest",
                table: "AuditTrailEntries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Hash",
                table: "AuditTrailEntries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "HashKeyId",
                table: "AuditTrailEntries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreviousHash",
                table: "AuditTrailEntries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RowMac",
                table: "AuditTrailEntries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RowMacKeyId",
                table: "AuditTrailEntries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SealFlag",
                table: "AuditTrailEntries",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_ChainId_ChainSequence",
                table: "AuditTrailEntries",
                columns: new[] { "ChainId", "ChainSequence" },
                unique: true,
                filter: "\"ChainSequence\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_Unsealed",
                table: "AuditTrailEntries",
                column: "OccurredOnUtc",
                filter: "\"ChainSequence\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AuditTrailEntries_ChainId_ChainSequence",
                table: "AuditTrailEntries");

            migrationBuilder.DropIndex(
                name: "IX_AuditTrailEntries_Unsealed",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "ChainId",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "ChainSequence",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "ContentDigest",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "Hash",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "HashKeyId",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "PreviousHash",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "RowMac",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "RowMacKeyId",
                table: "AuditTrailEntries");

            migrationBuilder.DropColumn(
                name: "SealFlag",
                table: "AuditTrailEntries");
        }
    }
}
