using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddNameIndexDetail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "EthnicityId",
                table: "Names",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FingerprintClassification",
                table: "Names",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsUnidentified",
                table: "Names",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ModusOperandi",
                table: "Names",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SkinToneId",
                table: "Names",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EthnicityId",
                table: "NameReadModels",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FingerprintClassification",
                table: "NameReadModels",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsUnidentified",
                table: "NameReadModels",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ModusOperandi",
                table: "NameReadModels",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SkinToneId",
                table: "NameReadModels",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NameAdditionalDatesOfBirth",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DateOfBirth = table.Column<DateTime>(type: "datetime2", nullable: false),
                    NameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameAdditionalDatesOfBirth", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameAdditionalDatesOfBirth_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameAddresses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AddressTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FromDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ToDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    NameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameAddresses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameAddresses_Locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NameAddresses_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameAliases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AliasTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LastOrBusinessName = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    FirstName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    MiddleName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    NameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameAliases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameAliases_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameDescriptorHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HeightInches = table.Column<int>(type: "int", nullable: true),
                    WeightLbs = table.Column<int>(type: "int", nullable: true),
                    HairColorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EyeColorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SkinToneId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EffectiveDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameDescriptorHistory", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameDescriptorHistory_Names_SubjectId",
                        column: x => x.SubjectId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameEmails",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Address = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                    NameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameEmails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameEmails_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameEmployers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployerName = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    EmployerNameId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Occupation = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    FromDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ToDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    NameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameEmployers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameEmployers_Names_EmployerNameId",
                        column: x => x.EmployerNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NameEmployers_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameIdentifiers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IdentifierTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Value = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    IssuingAuthority = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    NameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameIdentifiers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameIdentifiers_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameScarsMarksTattoos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    BodyLocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    NameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameScarsMarksTattoos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameScarsMarksTattoos_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NameAdditionalDatesOfBirth_NameId",
                table: "NameAdditionalDatesOfBirth",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameAddresses_LocationId",
                table: "NameAddresses",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_NameAddresses_NameId",
                table: "NameAddresses",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameAliases_NameId",
                table: "NameAliases",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameDescriptorHistory_JurisdictionId_SubjectId_EffectiveDate",
                table: "NameDescriptorHistory",
                columns: new[] { "JurisdictionId", "SubjectId", "EffectiveDate" });

            migrationBuilder.CreateIndex(
                name: "IX_NameDescriptorHistory_SubjectId",
                table: "NameDescriptorHistory",
                column: "SubjectId");

            migrationBuilder.CreateIndex(
                name: "IX_NameEmails_NameId",
                table: "NameEmails",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameEmployers_EmployerNameId",
                table: "NameEmployers",
                column: "EmployerNameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameEmployers_NameId",
                table: "NameEmployers",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameIdentifiers_NameId",
                table: "NameIdentifiers",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameScarsMarksTattoos_NameId",
                table: "NameScarsMarksTattoos",
                column: "NameId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NameAdditionalDatesOfBirth");

            migrationBuilder.DropTable(
                name: "NameAddresses");

            migrationBuilder.DropTable(
                name: "NameAliases");

            migrationBuilder.DropTable(
                name: "NameDescriptorHistory");

            migrationBuilder.DropTable(
                name: "NameEmails");

            migrationBuilder.DropTable(
                name: "NameEmployers");

            migrationBuilder.DropTable(
                name: "NameIdentifiers");

            migrationBuilder.DropTable(
                name: "NameScarsMarksTattoos");

            migrationBuilder.DropColumn(
                name: "EthnicityId",
                table: "Names");

            migrationBuilder.DropColumn(
                name: "FingerprintClassification",
                table: "Names");

            migrationBuilder.DropColumn(
                name: "IsUnidentified",
                table: "Names");

            migrationBuilder.DropColumn(
                name: "ModusOperandi",
                table: "Names");

            migrationBuilder.DropColumn(
                name: "SkinToneId",
                table: "Names");

            migrationBuilder.DropColumn(
                name: "EthnicityId",
                table: "NameReadModels");

            migrationBuilder.DropColumn(
                name: "FingerprintClassification",
                table: "NameReadModels");

            migrationBuilder.DropColumn(
                name: "IsUnidentified",
                table: "NameReadModels");

            migrationBuilder.DropColumn(
                name: "ModusOperandi",
                table: "NameReadModels");

            migrationBuilder.DropColumn(
                name: "SkinToneId",
                table: "NameReadModels");
        }
    }
}
