using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddSupplementReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ApprovalWasSelf",
                table: "NarrativeLinks",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovedAtUtc",
                table: "NarrativeLinks",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "NarrativeLinks",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewStatus",
                table: "NarrativeLinks",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotRequired");

            migrationBuilder.CreateTable(
                name: "SupplementReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NarrativeLinkId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubmittedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubmittedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Outcome = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DecidedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Comments = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    IsSelfApproval = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplementReviews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplementReviews_NarrativeLinks_NarrativeLinkId",
                        column: x => x.NarrativeLinkId,
                        principalTable: "NarrativeLinks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SupplementWriters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NarrativeLinkId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FirstChangedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplementWriters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplementWriters_NarrativeLinks_NarrativeLinkId",
                        column: x => x.NarrativeLinkId,
                        principalTable: "NarrativeLinks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NarrativeLinks_ReviewStatus_OwnerType",
                table: "NarrativeLinks",
                columns: new[] { "ReviewStatus", "OwnerType" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplementReviews_NarrativeLinkId_SubmittedAtUtc",
                table: "SupplementReviews",
                columns: new[] { "NarrativeLinkId", "SubmittedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplementWriters_NarrativeLinkId_UserId",
                table: "SupplementWriters",
                columns: new[] { "NarrativeLinkId", "UserId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SupplementReviews");

            migrationBuilder.DropTable(
                name: "SupplementWriters");

            migrationBuilder.DropIndex(
                name: "IX_NarrativeLinks_ReviewStatus_OwnerType",
                table: "NarrativeLinks");

            migrationBuilder.DropColumn(
                name: "ApprovalWasSelf",
                table: "NarrativeLinks");

            migrationBuilder.DropColumn(
                name: "ApprovedAtUtc",
                table: "NarrativeLinks");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "NarrativeLinks");

            migrationBuilder.DropColumn(
                name: "ReviewStatus",
                table: "NarrativeLinks");
        }
    }
}
