using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class InterfaceMessageStore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InterfaceMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Direction = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    MessageTypeKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    MessageTypeVersion = table.Column<int>(type: "integer", nullable: false),
                    TestMode = table.Column<bool>(type: "boolean", nullable: false),
                    ReceivedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReceivedByKeyId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReceivedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceMessageId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ContentDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ContentClearedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    HeldCause = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    OutcomeReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Summary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DuplicateOfMessageId = table.Column<Guid>(type: "uuid", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    ProcessingStartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NextAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ProcessedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("PK_InterfaceMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceMessages_InterfaceConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InterfaceMessageAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Result = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    MappingVersion = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceMessageAttempts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceMessageAttempts_InterfaceMessages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "InterfaceMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "InterfaceMessageContents",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Protected = table.Column<byte[]>(type: "bytea", nullable: false),
                    StoredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceMessageContents", x => x.MessageId);
                    table.ForeignKey(
                        name: "FK_InterfaceMessageContents_InterfaceMessages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "InterfaceMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMessageAttempts_MessageId_Number",
                table: "InterfaceMessageAttempts",
                columns: new[] { "MessageId", "Number" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMessageContents_AgencyId_StoredUtc",
                table: "InterfaceMessageContents",
                columns: new[] { "AgencyId", "StoredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMessages_AgencyId_ReceivedUtc",
                table: "InterfaceMessages",
                columns: new[] { "AgencyId", "ReceivedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMessages_Connection_Digest",
                table: "InterfaceMessages",
                columns: new[] { "ConnectionId", "ContentDigest" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMessages_Connection_Mode_SourceMessageId",
                table: "InterfaceMessages",
                columns: new[] { "ConnectionId", "TestMode", "SourceMessageId" },
                unique: true,
                filter: "\"SourceMessageId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMessages_Waiting",
                table: "InterfaceMessages",
                columns: new[] { "ReceivedUtc", "Id" },
                filter: "\"Outcome\" = 'Waiting'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InterfaceMessageAttempts");

            migrationBuilder.DropTable(
                name: "InterfaceMessageContents");

            migrationBuilder.DropTable(
                name: "InterfaceMessages");
        }
    }
}
