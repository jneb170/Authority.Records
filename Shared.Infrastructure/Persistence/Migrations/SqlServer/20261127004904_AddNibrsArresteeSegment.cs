using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <summary>
    /// NIBRS arrestee fields on arrests and citations (roadmap 1.2), and the link flag that reports
    /// the record as the incident's arrestee: true for existing links, which keep their meaning.
    /// </summary>
    public partial class AddNibrsArresteeSegment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ReportAsArrestee",
                table: "IncidentCitationLinks",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReportAsArrestee",
                table: "IncidentArrestLinks",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsAge",
                table: "Citations",
                type: "nvarchar(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsArmedWith",
                table: "Citations",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsArrestOffenseCode",
                table: "Citations",
                type: "nvarchar(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsEthnicity",
                table: "Citations",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsJuvenileDisposition",
                table: "Citations",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsRace",
                table: "Citations",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsResidentStatus",
                table: "Citations",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsSex",
                table: "Citations",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsAge",
                table: "Arrests",
                type: "nvarchar(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsArmedWith",
                table: "Arrests",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsArrestOffenseCode",
                table: "Arrests",
                type: "nvarchar(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsEthnicity",
                table: "Arrests",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsJuvenileDisposition",
                table: "Arrests",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsRace",
                table: "Arrests",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsResidentStatus",
                table: "Arrests",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsSex",
                table: "Arrests",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NibrsTypeOfArrest",
                table: "Arrests",
                type: "nvarchar(1)",
                maxLength: 1,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReportAsArrestee",
                table: "IncidentCitationLinks");

            migrationBuilder.DropColumn(
                name: "ReportAsArrestee",
                table: "IncidentArrestLinks");

            migrationBuilder.DropColumn(
                name: "NibrsAge",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "NibrsArmedWith",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "NibrsArrestOffenseCode",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "NibrsEthnicity",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "NibrsJuvenileDisposition",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "NibrsRace",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "NibrsResidentStatus",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "NibrsSex",
                table: "Citations");

            migrationBuilder.DropColumn(
                name: "NibrsAge",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "NibrsArmedWith",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "NibrsArrestOffenseCode",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "NibrsEthnicity",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "NibrsJuvenileDisposition",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "NibrsRace",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "NibrsResidentStatus",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "NibrsSex",
                table: "Arrests");

            migrationBuilder.DropColumn(
                name: "NibrsTypeOfArrest",
                table: "Arrests");
        }
    }
}
