using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class CallsForService : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BatchId",
                table: "InterfaceMessages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BatchPosition",
                table: "InterfaceMessages",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "FileFirstReceivedUtc",
                table: "InterfaceMessages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CallsForService",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceKey = table.Column<string>(type: "character varying(67)", maxLength: 67, nullable: false),
                    SourceKeyUse = table.Column<int>(type: "integer", nullable: false),
                    CallNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    SourceCallId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    DispatchReportNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    CallReceivedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DispatchedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EnrouteUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ArrivedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClearedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TypeReceived = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TypeReceivedKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TypeClosed = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    TypeClosedKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Priority = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Address = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PlaceName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    City = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Units = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Officers = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    OfficerUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Disposition = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ReportNeed = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    HasCaller = table.Column<bool>(type: "boolean", nullable: false),
                    HasRemarks = table.Column<bool>(type: "boolean", nullable: false),
                    UpdateSequence = table.Column<int>(type: "integer", nullable: true),
                    SourceUpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastMessageReceivedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastMessagePosition = table.Column<int>(type: "integer", nullable: false),
                    FirstHeldUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastChangedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("PK_CallsForService", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CallsForService_InterfaceConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InterfaceMessageRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceMessageRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceMessageRecords_InterfaceMessages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "InterfaceMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CallIncidentLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CallId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_CallIncidentLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CallIncidentLinks_CallsForService_CallId",
                        column: x => x.CallId,
                        principalTable: "CallsForService",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CallRemarks",
                columns: table => new
                {
                    CallId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Protected = table.Column<byte[]>(type: "bytea", nullable: false),
                    StoredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CallRemarks", x => x.CallId);
                    table.ForeignKey(
                        name: "FK_CallRemarks_CallsForService_CallId",
                        column: x => x.CallId,
                        principalTable: "CallsForService",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMessages_Batch",
                table: "InterfaceMessages",
                column: "BatchId",
                filter: "\"BatchId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CallIncidentLinks_CallId_IncidentId",
                table: "CallIncidentLinks",
                columns: new[] { "CallId", "IncidentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CallIncidentLinks_IncidentId",
                table: "CallIncidentLinks",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_CallRemarks_AgencyId",
                table: "CallRemarks",
                column: "AgencyId");

            migrationBuilder.CreateIndex(
                name: "IX_CallsForService_AgencyId_CallReceivedUtc",
                table: "CallsForService",
                columns: new[] { "AgencyId", "CallReceivedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CallsForService_Connection_SourceKey_Use",
                table: "CallsForService",
                columns: new[] { "ConnectionId", "SourceKey", "SourceKeyUse" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CallsForService_ConnectionId_CallNumber",
                table: "CallsForService",
                columns: new[] { "ConnectionId", "CallNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_CallsForService_ConnectionId_CallReceivedUtc",
                table: "CallsForService",
                columns: new[] { "ConnectionId", "CallReceivedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMessageRecords_MessageId_RecordType_RecordId",
                table: "InterfaceMessageRecords",
                columns: new[] { "MessageId", "RecordType", "RecordId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMessageRecords_RecordType_RecordId",
                table: "InterfaceMessageRecords",
                columns: new[] { "RecordType", "RecordId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CallIncidentLinks");

            migrationBuilder.DropTable(
                name: "CallRemarks");

            migrationBuilder.DropTable(
                name: "InterfaceMessageRecords");

            migrationBuilder.DropTable(
                name: "CallsForService");

            migrationBuilder.DropIndex(
                name: "IX_InterfaceMessages_Batch",
                table: "InterfaceMessages");

            migrationBuilder.DropColumn(
                name: "BatchId",
                table: "InterfaceMessages");

            migrationBuilder.DropColumn(
                name: "BatchPosition",
                table: "InterfaceMessages");

            migrationBuilder.DropColumn(
                name: "FileFirstReceivedUtc",
                table: "InterfaceMessages");
        }
    }
}
