using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddFieldContactDisposals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DisposedAtUtc",
                table: "FieldContacts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FieldContactDisposals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ScheduleItem = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RequiresAnotherUser = table.Column<bool>(type: "boolean", nullable: false),
                    ProposedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ProposedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DecidedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContactCount = table.Column<int>(type: "integer", nullable: false),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_FieldContactDisposals", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FieldContactDisposalLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DisposalId = table.Column<Guid>(type: "uuid", nullable: false),
                    FieldContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldContactDisposalLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FieldContactDisposalLines_FieldContactDisposals_DisposalId",
                        column: x => x.DisposalId,
                        principalTable: "FieldContactDisposals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FieldContactDisposalLines_FieldContacts_FieldContactId",
                        column: x => x.FieldContactId,
                        principalTable: "FieldContacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactDisposalLines_DisposalId",
                table: "FieldContactDisposalLines",
                column: "DisposalId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactDisposalLines_FieldContactId",
                table: "FieldContactDisposalLines",
                column: "FieldContactId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldContactDisposals_AgencyId_Status_DecidedAtUtc",
                table: "FieldContactDisposals",
                columns: new[] { "AgencyId", "Status", "DecidedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FieldContactDisposalLines");

            migrationBuilder.DropTable(
                name: "FieldContactDisposals");

            migrationBuilder.DropColumn(
                name: "DisposedAtUtc",
                table: "FieldContacts");
        }
    }
}
