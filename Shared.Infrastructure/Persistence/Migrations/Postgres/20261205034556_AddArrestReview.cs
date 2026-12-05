using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Supervisor review of arrest reports (roadmap 1.1 PR 7): the review state on Arrests, its history (ArrestReviews) and
    /// who changed each arrest (ArrestContributors), all additive, so the previous image runs against it (an arrest it
    /// creates gets the column's default, NotSubmitted, as a new one does here). The data steps are
    /// <see cref="ArrestReviewData"/>: arrests past Draft become NotRequired, and edited roles that delete arrests gain
    /// arrest.approve, each audited.
    /// </summary>
    public partial class AddArrestReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ApprovalWasSelf",
                table: "Arrests",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovedAtUtc",
                table: "Arrests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "Arrests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewStatus",
                table: "Arrests",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotSubmitted");

            migrationBuilder.CreateTable(
                name: "ArrestContributors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrestContributors", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrestContributors_Arrests_ArrestId",
                        column: x => x.ArrestId,
                        principalTable: "Arrests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ArrestReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmittedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmittedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Comments = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    IsSelfApproval = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrestReviews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrestReviews_Arrests_ArrestId",
                        column: x => x.ArrestId,
                        principalTable: "Arrests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Arrests_AgencyId_ReviewStatus",
                table: "Arrests",
                columns: new[] { "AgencyId", "ReviewStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_ArrestContributors_ArrestId_UserId",
                table: "ArrestContributors",
                columns: new[] { "ArrestId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArrestContributors_JurisdictionId_AgencyId",
                table: "ArrestContributors",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_ArrestReviews_ArrestId_SubmittedAtUtc",
                table: "ArrestReviews",
                columns: new[] { "ArrestId", "SubmittedAtUtc" });

            migrationBuilder.Sql(ArrestReviewData.ExistingArrests);
            // Each role changed is audited first, then given the permission.
            migrationBuilder.Sql(ArrestReviewData.Audit);
            migrationBuilder.Sql(ArrestReviewData.Grant);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArrestContributors");

            migrationBuilder.DropTable(
                name: "ArrestReviews");

            migrationBuilder.DropIndex(
                name: "IX_Arrests_AgencyId_ReviewStatus",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "ApprovalWasSelf",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "ApprovedAtUtc",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "ReviewStatus",
                table: "Arrests");
        }
    }
}
