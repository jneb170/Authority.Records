using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddInterfaceConnections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InterfaceConnections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectorKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    AgreementOtherParty = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AgreementOtherPartyOri = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    AgreementDestinationKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    AgreementKindConfirmedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AgreementSignedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    AgreementReviewDue = table.Column<DateOnly>(type: "date", nullable: true),
                    AgreementVendorCloud = table.Column<bool>(type: "boolean", nullable: false),
                    AgreementSecurityAddendumSigned = table.Column<bool>(type: "boolean", nullable: false),
                    AgreementNoOtherUseOfData = table.Column<bool>(type: "boolean", nullable: false),
                    LastEditedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_InterfaceConnections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InterfaceConnectionChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ChangedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionVersion = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Summary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceConnectionChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceConnectionChanges_InterfaceConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceConnectionChanges_Agency_Connection_Version",
                table: "InterfaceConnectionChanges",
                columns: new[] { "AgencyId", "ConnectionId", "ConnectionVersion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceConnectionChanges_ConnectionId",
                table: "InterfaceConnectionChanges",
                column: "ConnectionId");

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceConnections_AgencyId_Status",
                table: "InterfaceConnections",
                columns: new[] { "AgencyId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InterfaceConnectionChanges");

            migrationBuilder.DropTable(
                name: "InterfaceConnections");
        }
    }
}
