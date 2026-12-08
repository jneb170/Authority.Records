using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Auth.Postgres
{
    /// <inheritdoc />
    public partial class AuditRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuditChainCheckpoints",
                schema: "auth",
                columns: table => new
                {
                    ChainId = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                    Epoch = table.Column<int>(type: "integer", nullable: false),
                    PurgedThroughSequence = table.Column<long>(type: "bigint", nullable: false),
                    HashAtSequence = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RowsPurged = table.Column<long>(type: "bigint", nullable: false),
                    CutoffUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RetentionDays = table.Column<int>(type: "integer", nullable: false),
                    PurgedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    KeyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mac = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditChainCheckpoints", x => new { x.ChainId, x.Epoch, x.PurgedThroughSequence });
                });

            migrationBuilder.CreateTable(
                name: "AuditRetentionStates",
                schema: "auth",
                columns: table => new
                {
                    ChainId = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                    AppliedDays = table.Column<int>(type: "integer", nullable: false),
                    PendingDays = table.Column<int>(type: "integer", nullable: true),
                    PendingSinceUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    KeyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mac = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditRetentionStates", x => x.ChainId);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditChainCheckpoints",
                schema: "auth");

            migrationBuilder.DropTable(
                name: "AuditRetentionStates",
                schema: "auth");
        }
    }
}
