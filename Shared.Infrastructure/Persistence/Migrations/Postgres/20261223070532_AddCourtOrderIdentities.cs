using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddCourtOrderIdentities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IdentityBasis",
                table: "CourtOrderScopeLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ProtectionOrderNamedWrongPerson",
                table: "CourtOrderScopeLines",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SubstituteNameId",
                table: "CourtOrderScopeLines",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CourtOrderLineRowDecisions",
                columns: table => new
                {
                    LineId = table.Column<Guid>(type: "uuid", nullable: false),
                    RowId = table.Column<Guid>(type: "uuid", nullable: false),
                    Decision = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourtOrderLineRowDecisions", x => new { x.LineId, x.RowId });
                    table.ForeignKey(
                        name: "FK_CourtOrderLineRowDecisions_CourtOrderScopeLines_LineId",
                        column: x => x.LineId,
                        principalTable: "CourtOrderScopeLines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CourtOrderLineRowDecisions");

            migrationBuilder.DropColumn(
                name: "IdentityBasis",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "ProtectionOrderNamedWrongPerson",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "SubstituteNameId",
                table: "CourtOrderScopeLines");
        }
    }
}
