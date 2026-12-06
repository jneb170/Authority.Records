using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Auth.Postgres
{
    /// <inheritdoc />
    public partial class AddAuditKeyRingAndChainHeads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuditChainBreaks",
                schema: "auth",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChainId = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                    Epoch = table.Column<int>(type: "integer", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    DetectedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Detail = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    AcknowledgedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AcknowledgedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AcknowledgedReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    KeyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mac = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditChainBreaks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuditChainHeads",
                schema: "auth",
                columns: table => new
                {
                    ChainId = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                    Epoch = table.Column<int>(type: "integer", nullable: false),
                    FirstSequence = table.Column<long>(type: "bigint", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    KeyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mac = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditChainHeads", x => new { x.ChainId, x.Epoch });
                });

            migrationBuilder.CreateTable(
                name: "AuditChainVerifications",
                schema: "auth",
                columns: table => new
                {
                    ChainId = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                    Epoch = table.Column<int>(type: "integer", nullable: false),
                    VerifiedSequence = table.Column<long>(type: "bigint", nullable: false),
                    VerifiedHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    VerifiedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FullVerifiedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    KeyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mac = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditChainVerifications", x => new { x.ChainId, x.Epoch });
                });

            migrationBuilder.CreateTable(
                name: "AuditEpochs",
                schema: "auth",
                columns: table => new
                {
                    Number = table.Column<int>(type: "integer", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    LegacyBeforeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LegacySealedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    KeyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mac = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEpochs", x => x.Number);
                });

            migrationBuilder.CreateTable(
                name: "AuditKeys",
                schema: "auth",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Purpose = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ProtectedKey = table.Column<string>(type: "text", nullable: true),
                    KeyCheck = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RetiredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditKeys", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditChainBreaks_ChainId_Epoch_Sequence_Kind",
                schema: "auth",
                table: "AuditChainBreaks",
                columns: new[] { "ChainId", "Epoch", "Sequence", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditKeys_Purpose",
                schema: "auth",
                table: "AuditKeys",
                column: "Purpose",
                unique: true,
                filter: "\"RetiredUtc\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditChainBreaks",
                schema: "auth");

            migrationBuilder.DropTable(
                name: "AuditChainHeads",
                schema: "auth");

            migrationBuilder.DropTable(
                name: "AuditChainVerifications",
                schema: "auth");

            migrationBuilder.DropTable(
                name: "AuditEpochs",
                schema: "auth");

            migrationBuilder.DropTable(
                name: "AuditKeys",
                schema: "auth");
        }
    }
}
