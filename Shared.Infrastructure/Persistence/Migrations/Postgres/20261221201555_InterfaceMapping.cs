using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class InterfaceMapping : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InterfaceCrosswalkEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ConnectionOrProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ListKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TheirValue = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    MatchKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Disposition = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OurValue = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    TimesHeld = table.Column<int>(type: "integer", nullable: false),
                    FirstHeldUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastHeldUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AnsweredByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AnsweredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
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
                    table.PrimaryKey("PK_InterfaceCrosswalkEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InterfaceMappings",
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
                    CopiedFromNumber = table.Column<int>(type: "integer", nullable: true),
                    LinesJson = table.Column<string>(type: "text", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    LastEditedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastEditedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WentLiveByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WentLiveUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("PK_InterfaceMappings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceMappings_InterfaceConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InterfaceMappingSamples",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageTypeKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    MessageTypeVersion = table.Column<int>(type: "integer", nullable: false),
                    Protected = table.Column<byte[]>(type: "bytea", nullable: false),
                    SizeBytes = table.Column<int>(type: "integer", nullable: false),
                    ItemCount = table.Column<int>(type: "integer", nullable: false),
                    UploadedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UploadedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceMappingSamples", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceMappingSamples_InterfaceConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceCrosswalkEntries_AgencyId_ConnectionOrProjectId_Di~",
                table: "InterfaceCrosswalkEntries",
                columns: new[] { "AgencyId", "ConnectionOrProjectId", "Disposition" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceCrosswalkEntries_Owner_List_Match",
                table: "InterfaceCrosswalkEntries",
                columns: new[] { "OwnerKind", "ConnectionOrProjectId", "ListKey", "MatchKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMappings_AgencyId_ConnectionId_Status",
                table: "InterfaceMappings",
                columns: new[] { "AgencyId", "ConnectionId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMappings_Connection_Type_Number",
                table: "InterfaceMappings",
                columns: new[] { "ConnectionId", "MessageTypeKey", "MessageTypeVersion", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMappingSamples_Connection_Type",
                table: "InterfaceMappingSamples",
                columns: new[] { "ConnectionId", "MessageTypeKey", "MessageTypeVersion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceMappingSamples_ExpiresUtc",
                table: "InterfaceMappingSamples",
                column: "ExpiresUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InterfaceCrosswalkEntries");

            migrationBuilder.DropTable(
                name: "InterfaceMappings");

            migrationBuilder.DropTable(
                name: "InterfaceMappingSamples");
        }
    }
}
