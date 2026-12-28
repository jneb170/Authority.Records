using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddReleaseFees : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FeeStatementId",
                table: "ReleaseLetters",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ReleaseFeeStatements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Rates = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    RulesOfState = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    SeparateBuildingsOrRemoteStorage = table.Column<bool>(type: "boolean", nullable: false),
                    LessCostlyWay = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CombinedRequestIds = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    EarlierStatementsAccepted = table.Column<bool>(type: "boolean", nullable: false),
                    TotalCents = table.Column<long>(type: "bigint", nullable: false),
                    ReplacesStatementId = table.Column<Guid>(type: "uuid", nullable: true),
                    LetterId = table.Column<Guid>(type: "uuid", nullable: true),
                    SentOn = table.Column<DateOnly>(type: "date", nullable: true),
                    SentMethod = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    AnswerDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Answer = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    AnsweredOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ProduceByOn = table.Column<DateOnly>(type: "date", nullable: true),
                    DepositCents = table.Column<long>(type: "bigint", nullable: true),
                    DepositAskedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    DepositDueBefore = table.Column<DateOnly>(type: "date", nullable: true),
                    DepositReceivedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ClockMovedFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    PayByOn = table.Column<DateOnly>(type: "date", nullable: true),
                    WaiverGround = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    WaivedCents = table.Column<long>(type: "bigint", nullable: false),
                    WaiverReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    WaivedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WaivedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DiscardedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DiscardedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseFeeStatements", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReleasePayments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    StatementId = table.Column<Guid>(type: "uuid", nullable: true),
                    AmountCents = table.Column<long>(type: "bigint", nullable: false),
                    PaidOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReceiptNumber = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    PayerName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReversedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReversedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversalReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleasePayments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseFeeLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StatementId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Purpose = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Quantity = table.Column<long>(type: "bigint", nullable: false),
                    RateCents = table.Column<long>(type: "bigint", nullable: true),
                    AmountCents = table.Column<long>(type: "bigint", nullable: false),
                    Rule = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CostCents = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseFeeLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReleaseFeeLines_ReleaseFeeStatements_StatementId",
                        column: x => x.StatementId,
                        principalTable: "ReleaseFeeStatements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseFeeLines_StatementId",
                table: "ReleaseFeeLines",
                column: "StatementId");

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseFeeStatements_LetterId",
                table: "ReleaseFeeStatements",
                column: "LetterId",
                unique: true,
                filter: "\"LetterId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseFeeStatements_RequestId_Sequence",
                table: "ReleaseFeeStatements",
                columns: new[] { "RequestId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReleasePayments_AgencyId_PaidOn",
                table: "ReleasePayments",
                columns: new[] { "AgencyId", "PaidOn" });

            migrationBuilder.CreateIndex(
                name: "IX_ReleasePayments_RequestId_Sequence",
                table: "ReleasePayments",
                columns: new[] { "RequestId", "Sequence" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReleaseFeeLines");

            migrationBuilder.DropTable(
                name: "ReleasePayments");

            migrationBuilder.DropTable(
                name: "ReleaseFeeStatements");

            migrationBuilder.DropColumn(
                name: "FeeStatementId",
                table: "ReleaseLetters");
        }
    }
}
