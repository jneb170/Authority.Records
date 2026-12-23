using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddInterfaceLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InterfaceLedgerEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Party = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    PartyOri = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    DestinationKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    MessageTypeKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    MessageTypeVersion = table.Column<int>(type: "integer", nullable: false),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: true),
                    RecordType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordVersion = table.Column<long>(type: "bigint", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ReleaseTable = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ReasonNames = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ChangeNames = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    FieldKeys = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceLedgerEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceLedgerEntries_InterfaceConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InterfaceLedgerPeople",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceLedgerPeople", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceLedgerPeople_InterfaceLedgerEntries_EntryId",
                        column: x => x.EntryId,
                        principalTable: "InterfaceLedgerEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceLedgerEntries_AgencyId_AtUtc",
                table: "InterfaceLedgerEntries",
                columns: new[] { "AgencyId", "AtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceLedgerEntries_ConnectionId",
                table: "InterfaceLedgerEntries",
                column: "ConnectionId");

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceLedgerEntries_RecordId_ConnectionId_AtUtc",
                table: "InterfaceLedgerEntries",
                columns: new[] { "RecordId", "ConnectionId", "AtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceLedgerPeople_EntryId_NameId",
                table: "InterfaceLedgerPeople",
                columns: new[] { "EntryId", "NameId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceLedgerPeople_NameId",
                table: "InterfaceLedgerPeople",
                column: "NameId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InterfaceLedgerPeople");

            migrationBuilder.DropTable(
                name: "InterfaceLedgerEntries");
        }
    }
}
