using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddStateLookups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DeviceName",
                table: "InterfaceConnections",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SystemKind",
                table: "InterfaceConnections",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Unspecified");

            // What each connection there is connects to, by its connector as this release declares it. None is to a state's switch: no connector for one is in it.
            // One that the release before makes in the meantime keeps "Unspecified", which holds it to nothing.
            migrationBuilder.Sql("""
                UPDATE "InterfaceConnections" SET "SystemKind" = CASE "ConnectorKey"
                    WHEN 'cad-file-import' THEN 'Dispatch' WHEN 'cad-https' THEN 'Dispatch' WHEN 'northline-cad' THEN 'Dispatch'
                    WHEN 'jail-https' THEN 'Jail' WHEN 'county-jail' THEN 'Jail'
                    WHEN 'loopback' THEN 'TestBench' WHEN 'test-file' THEN 'TestBench'
                    ELSE 'Unspecified' END;
                """);

            migrationBuilder.CreateTable(
                name: "LookupOperators",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    StateUserId = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    AccessLevel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CriminalHistory = table.Column<bool>(type: "boolean", nullable: false),
                    CertificationEndsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    TrainingCompletedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    EndedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LookupOperators", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Lookups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    AskedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    KindVersion = table.Column<int>(type: "integer", nullable: false),
                    AskedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConnectorKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Ori = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    StateUserId = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    DeviceName = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    RecordType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: true),
                    RunForUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    RunAgainOfId = table.Column<Guid>(type: "uuid", nullable: true),
                    PurposeCode = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    Asked = table.Column<byte[]>(type: "bytea", nullable: true),
                    HandedOverAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Refusal = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lookups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LookupOperatorChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OperatorId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ChangedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Summary = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LookupOperatorChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LookupOperatorChanges_LookupOperators_OperatorId",
                        column: x => x.OperatorId,
                        principalTable: "LookupOperators",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LookupSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LookupId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    EndedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ShownAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ArrivedAfterUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LookupSources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LookupSources_Lookups_LookupId",
                        column: x => x.LookupId,
                        principalTable: "Lookups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LookupTokens",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LookupId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Token = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LookupTokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LookupTokens_Lookups_LookupId",
                        column: x => x.LookupId,
                        principalTable: "Lookups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "UX_InterfaceConnections_OneLiveStateSwitch",
                table: "InterfaceConnections",
                column: "AgencyId",
                unique: true,
                filter: "\"SystemKind\" = 'StateSwitch' AND \"Status\" = 'Live'");

            migrationBuilder.CreateIndex(
                name: "IX_LookupOperatorChanges_OperatorId_ChangedAtUtc",
                table: "LookupOperatorChanges",
                columns: new[] { "OperatorId", "ChangedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "UX_LookupOperators_OnePerson",
                table: "LookupOperators",
                columns: new[] { "AgencyId", "UserId" },
                unique: true,
                filter: "\"EndedAtUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "UX_LookupOperators_OneStateUserId",
                table: "LookupOperators",
                columns: new[] { "AgencyId", "StateUserId" },
                unique: true,
                filter: "\"EndedAtUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Lookups_AgencyId_AskedAtUtc",
                table: "Lookups",
                columns: new[] { "AgencyId", "AskedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Lookups_AgencyId_AskedByUserId_AskedAtUtc",
                table: "Lookups",
                columns: new[] { "AgencyId", "AskedByUserId", "AskedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Lookups_NotEnded",
                table: "Lookups",
                column: "AskedAtUtc",
                filter: "\"Outcome\" = 'Asked'");

            migrationBuilder.CreateIndex(
                name: "IX_Lookups_RecordType_RecordId",
                table: "Lookups",
                columns: new[] { "RecordType", "RecordId" });

            migrationBuilder.CreateIndex(
                name: "IX_LookupSources_LookupId_SourceKey",
                table: "LookupSources",
                columns: new[] { "LookupId", "SourceKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LookupTokens_AgencyId_Token",
                table: "LookupTokens",
                columns: new[] { "AgencyId", "Token" });

            migrationBuilder.CreateIndex(
                name: "IX_LookupTokens_LookupId",
                table: "LookupTokens",
                column: "LookupId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LookupOperatorChanges");

            migrationBuilder.DropTable(
                name: "LookupSources");

            migrationBuilder.DropTable(
                name: "LookupTokens");

            migrationBuilder.DropTable(
                name: "LookupOperators");

            migrationBuilder.DropTable(
                name: "Lookups");

            migrationBuilder.DropIndex(
                name: "UX_InterfaceConnections_OneLiveStateSwitch",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "DeviceName",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "SystemKind",
                table: "InterfaceConnections");
        }
    }
}
