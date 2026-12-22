using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddEvidenceStateTerms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AttestsGround",
                table: "EvidenceSignOffs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "AttorneyNoticeMailedOn",
                table: "EvidenceDispositionTerms",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "CourtNoticeMailedOn",
                table: "EvidenceDispositionTerms",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "DefendantNoticeProvedOn",
                table: "EvidenceDispositionTerms",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "FairMarketValue",
                table: "EvidenceDispositionTerms",
                type: "numeric(10,2)",
                precision: 10,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Ground",
                table: "EvidenceDispositionTerms",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OrderCourt",
                table: "EvidenceDispositionTerms",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OrderNumber",
                table: "EvidenceDispositionTerms",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OwnerNotice",
                table: "EvidenceDispositionTerms",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "OwnerNoticeOn",
                table: "EvidenceDispositionTerms",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "RetentionNoticeOn",
                table: "EvidenceDispositionTerms",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ReturnNoticeOn",
                table: "EvidenceDispositionTerms",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "SaleNoticeOn",
                table: "EvidenceDispositionTerms",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Attestations",
                table: "EvidenceCustodyEvents",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AttestsGround",
                table: "EvidenceSignOffs");

            migrationBuilder.DropColumn(
                name: "AttorneyNoticeMailedOn",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "CourtNoticeMailedOn",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "DefendantNoticeProvedOn",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "FairMarketValue",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "Ground",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "OrderCourt",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "OrderNumber",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "OwnerNotice",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "OwnerNoticeOn",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "RetentionNoticeOn",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "ReturnNoticeOn",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "SaleNoticeOn",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "Attestations",
                table: "EvidenceCustodyEvents");
        }
    }
}
