using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddJuvenileCustody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CaseHandledAtUtc",
                table: "ArrestCustodies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CaseHandling",
                table: "ArrestCustodies",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CourtOfficeToldAtUtc",
                table: "ArrestCustodies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "JuvenileFacilityId",
                table: "ArrestCustodies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ParentName",
                table: "ArrestCustodies",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ParentNote",
                table: "ArrestCustodies",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ParentRelation",
                table: "ArrestCustodies",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ParentToldAtUtc",
                table: "ArrestCustodies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ProcessingInAtUtc",
                table: "ArrestCustodies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProcessingOfficeId",
                table: "ArrestCustodies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ProcessingOutAtUtc",
                table: "ArrestCustodies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReleasedToName",
                table: "ArrestCustodies",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReleasedToRelation",
                table: "ArrestCustodies",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReturnPromised",
                table: "ArrestCustodies",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "StatementWarnedAtUtc",
                table: "ArrestCustodies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatementWarnedBy",
                table: "ArrestCustodies",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CaseHandledAtUtc",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "CaseHandling",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "CourtOfficeToldAtUtc",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "JuvenileFacilityId",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "ParentName",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "ParentNote",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "ParentRelation",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "ParentToldAtUtc",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "ProcessingInAtUtc",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "ProcessingOfficeId",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "ProcessingOutAtUtc",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "ReleasedToName",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "ReleasedToRelation",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "ReturnPromised",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "StatementWarnedAtUtc",
                table: "ArrestCustodies");

            migrationBuilder.DropColumn(
                name: "StatementWarnedBy",
                table: "ArrestCustodies");
        }
    }
}
