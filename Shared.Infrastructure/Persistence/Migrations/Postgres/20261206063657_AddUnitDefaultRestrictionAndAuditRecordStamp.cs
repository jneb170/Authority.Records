using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddUnitDefaultRestrictionAndAuditRecordStamp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LimitedTo",
                table: "RecordAccessListEntries",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DefaultRestriction",
                table: "OrgUnits",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "DefaultRestrictionReason",
                table: "OrgUnits",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DefaultRestrictionSetBy",
                table: "OrgUnits",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RestrictedRecordId",
                table: "AuditTrailEntries",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LimitedTo",
                table: "RecordAccessListEntries");

            migrationBuilder.DropColumn(
                name: "DefaultRestriction",
                table: "OrgUnits");

            migrationBuilder.DropColumn(
                name: "DefaultRestrictionReason",
                table: "OrgUnits");

            migrationBuilder.DropColumn(
                name: "DefaultRestrictionSetBy",
                table: "OrgUnits");

            migrationBuilder.DropColumn(
                name: "RestrictedRecordId",
                table: "AuditTrailEntries");
        }
    }
}
