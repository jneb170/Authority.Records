using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddCourtOrderRetainedLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EndAskedAs",
                table: "CourtOrderScopeLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EndAskedAtUtc",
                table: "CourtOrderScopeLines",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EndAskedByUserId",
                table: "CourtOrderScopeLines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EndAuthority",
                table: "CourtOrderScopeLines",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EndJournalEntryId",
                table: "CourtOrderScopeLines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EndedAs",
                table: "CourtOrderScopeLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EndedAtUtc",
                table: "CourtOrderScopeLines",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EndedByUserId",
                table: "CourtOrderScopeLines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LiftCondition",
                table: "CourtOrderScopeLines",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "NoReviewDate",
                table: "CourtOrderScopeLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ReviewOn",
                table: "CourtOrderScopeLines",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EndAskedAs",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "EndAskedAtUtc",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "EndAskedByUserId",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "EndAuthority",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "EndJournalEntryId",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "EndedAs",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "EndedAtUtc",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "EndedByUserId",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "LiftCondition",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "NoReviewDate",
                table: "CourtOrderScopeLines");

            migrationBuilder.DropColumn(
                name: "ReviewOn",
                table: "CourtOrderScopeLines");
        }
    }
}
