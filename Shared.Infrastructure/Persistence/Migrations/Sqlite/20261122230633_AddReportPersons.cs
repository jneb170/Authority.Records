using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddReportPersons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DescriptionAtTime",
                table: "NameInvolvements",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EstimatedAgeHigh",
                table: "NameInvolvements",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EstimatedAgeLow",
                table: "NameInvolvements",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Snapshot_Address",
                table: "NameInvolvements",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "Snapshot_CapturedAtUtc",
                table: "NameInvolvements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "Snapshot_CapturedByUserId",
                table: "NameInvolvements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "Snapshot_DateOfBirth",
                table: "NameInvolvements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "Snapshot_EthnicityId",
                table: "NameInvolvements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "Snapshot_EyeColorId",
                table: "NameInvolvements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Snapshot_FirstName",
                table: "NameInvolvements",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "Snapshot_HairColorId",
                table: "NameInvolvements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Snapshot_HeightInches",
                table: "NameInvolvements",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Snapshot_IsUnidentified",
                table: "NameInvolvements",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Snapshot_LastOrBusinessName",
                table: "NameInvolvements",
                type: "TEXT",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Snapshot_MiddleName",
                table: "NameInvolvements",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Snapshot_NameType",
                table: "NameInvolvements",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Snapshot_Phone",
                table: "NameInvolvements",
                type: "TEXT",
                maxLength: 25,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Snapshot_PhoneExtension",
                table: "NameInvolvements",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "Snapshot_RaceId",
                table: "NameInvolvements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "Snapshot_SexId",
                table: "NameInvolvements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "Snapshot_SkinToneId",
                table: "NameInvolvements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "Snapshot_SourceNameRecordNumber",
                table: "NameInvolvements",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "Snapshot_SuffixId",
                table: "NameInvolvements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Snapshot_WeightLbs",
                table: "NameInvolvements",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "StatementTaken",
                table: "NameInvolvements",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DescriptionAtTime",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "EstimatedAgeHigh",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "EstimatedAgeLow",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_Address",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_CapturedAtUtc",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_CapturedByUserId",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_DateOfBirth",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_EthnicityId",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_EyeColorId",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_FirstName",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_HairColorId",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_HeightInches",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_IsUnidentified",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_LastOrBusinessName",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_MiddleName",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_NameType",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_Phone",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_PhoneExtension",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_RaceId",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_SexId",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_SkinToneId",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_SourceNameRecordNumber",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_SuffixId",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "Snapshot_WeightLbs",
                table: "NameInvolvements");

            migrationBuilder.DropColumn(
                name: "StatementTaken",
                table: "NameInvolvements");
        }
    }
}
