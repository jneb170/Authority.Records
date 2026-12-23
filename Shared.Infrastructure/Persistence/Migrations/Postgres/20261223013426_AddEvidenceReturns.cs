using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddEvidenceReturns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OrderCondition",
                table: "EvidenceDispositionTerms",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "OwnershipContested",
                table: "EvidenceDispositionTerms",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecipientName",
                table: "EvidenceDispositionTerms",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RecipientNameId",
                table: "EvidenceDispositionTerms",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RelinkReason",
                table: "EvidenceDispositionTerms",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ReturnRequestedOn",
                table: "EvidenceDispositionTerms",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RecipientNameId",
                table: "EvidenceDispositionRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IdentificationSeen",
                table: "EvidenceCustodyEvents",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReceivedByName",
                table: "EvidenceCustodyEvents",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecipientName",
                table: "EvidenceCustodyEvents",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionTerms_RecipientNameId",
                table: "EvidenceDispositionTerms",
                column: "RecipientNameId");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceDispositionRequests_RecipientNameId",
                table: "EvidenceDispositionRequests",
                column: "RecipientNameId");

            migrationBuilder.AddForeignKey(
                name: "FK_EvidenceDispositionRequests_Names_RecipientNameId",
                table: "EvidenceDispositionRequests",
                column: "RecipientNameId",
                principalTable: "Names",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_EvidenceDispositionTerms_Names_RecipientNameId",
                table: "EvidenceDispositionTerms",
                column: "RecipientNameId",
                principalTable: "Names",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_EvidenceDispositionRequests_Names_RecipientNameId",
                table: "EvidenceDispositionRequests");

            migrationBuilder.DropForeignKey(
                name: "FK_EvidenceDispositionTerms_Names_RecipientNameId",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropIndex(
                name: "IX_EvidenceDispositionTerms_RecipientNameId",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropIndex(
                name: "IX_EvidenceDispositionRequests_RecipientNameId",
                table: "EvidenceDispositionRequests");

            migrationBuilder.DropColumn(
                name: "OrderCondition",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "OwnershipContested",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "RecipientName",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "RecipientNameId",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "RelinkReason",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "ReturnRequestedOn",
                table: "EvidenceDispositionTerms");

            migrationBuilder.DropColumn(
                name: "RecipientNameId",
                table: "EvidenceDispositionRequests");

            migrationBuilder.DropColumn(
                name: "IdentificationSeen",
                table: "EvidenceCustodyEvents");

            migrationBuilder.DropColumn(
                name: "ReceivedByName",
                table: "EvidenceCustodyEvents");

            migrationBuilder.DropColumn(
                name: "RecipientName",
                table: "EvidenceCustodyEvents");
        }
    }
}
