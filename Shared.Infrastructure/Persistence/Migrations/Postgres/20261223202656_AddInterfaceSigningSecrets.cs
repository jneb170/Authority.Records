using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddInterfaceSigningSecrets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InterfaceSigningSecrets",
                columns: table => new
                {
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Protected = table.Column<byte[]>(type: "bytea", nullable: false),
                    StoredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StoredByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    EndsUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceSigningSecrets", x => x.ConnectionId);
                    table.ForeignKey(
                        name: "FK_InterfaceSigningSecrets_InterfaceConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InterfaceSigningSecrets");
        }
    }
}
