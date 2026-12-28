using System;
using System.Linq;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddInterfaceAcceptanceRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LeftReason",
                table: "InterfaceSuggestions",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LockedSinceUtc",
                table: "InterfaceSuggestions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcceptanceStopReason",
                table: "InterfaceConnections",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AcceptanceStoppedUtc",
                table: "InterfaceConnections",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InterfaceConnectionAcceptances",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Position = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OptionsJson = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    ChangedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CarriedOverFrom = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    ProposedPosition = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ProposedOptionsJson = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ProposedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProposedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ProposedAtRevision = table.Column<int>(type: "integer", nullable: true),
                    ProposedAtMappingId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InterfaceConnectionAcceptances", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InterfaceConnectionAcceptances_InterfaceConnections_Connect~",
                        column: x => x.ConnectionId,
                        principalTable: "InterfaceConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InterfaceConnectionAcceptances_ConnectionId_Kind",
                table: "InterfaceConnectionAcceptances",
                columns: new[] { "ConnectionId", "Kind" },
                unique: true);

            // Moving over from the checkbox and the agency's setting (roadmap 1G.0 PR 22, automatic acceptance, A23 to A25;
            // Documents/specs/1G.0-automatic-acceptance.md, "Moving over from the checkbox"). Each rule written here copies a choice a
            // person made before, says what it was carried over from, and has nobody as who changed it. Every INSERT reads
            // "InterfaceConnections", which no migration fills, so a new database gets no row (MigrationSetModelTests). No audit row is
            // written (the runbook's rule 7): the connection's own history says what was carried over.

            // 1. A connection with "Accept incoming data automatically" ticked accepted both kinds: it keeps both.
            migrationBuilder.Sql(CarriedRule(InterfaceAcceptanceKindKeys.ReportDraft, DraftOptions, FromCheckbox,
                """
                WHERE c."AcceptsAutomatically" = true AND c."IsDeleted" = false
                """));
            migrationBuilder.Sql(CarriedRule(InterfaceAcceptanceKindKeys.ReportCorrection, CorrectionOptions, FromCheckbox,
                """
                WHERE c."AcceptsAutomatically" = true AND c."IsDeleted" = false
                """));

            // 2. The agency's setting "Start a draft report when dispatch says one is needed" (InterfaceCallDrafts), where its live row
            //    says On (not one that was reset): each of the agency's connections that brings calls and is not retired keeps drafts.
            //    The connectors that receive call-for-service in this release, as literals: a migration never changes with the registry
            //    (AcceptanceRulesMigrationTests compares them with it).
            migrationBuilder.Sql(CarriedRule(InterfaceAcceptanceKindKeys.ReportDraft, DraftOptions, FromSetting,
                $"""
                WHERE c."IsDeleted" = false AND c."Status" <> 'Retired' AND c."ConnectorKey" IN ({string.Join(", ", CallConnectors.Select(k => $"'{k}'"))})
                  AND EXISTS (
                      SELECT 1 FROM "AgencyConfigurations" s
                      WHERE s."AgencyId" = c."AgencyId" AND s."Key" = 'InterfaceCallDrafts' AND s."IsDeleted" = false
                        AND lower(btrim(s."Value")) = 'on')
                  AND NOT EXISTS (
                      SELECT 1 FROM "InterfaceConnectionAcceptances" r WHERE r."ConnectionId" = c."Id" AND r."Kind" = '{InterfaceAcceptanceKindKeys.ReportDraft}')
                """));

            // 3. A line in each connection's history per rule carried over, by the system, at the versions after the one it has; the
            //    connection's version moves with them, as it does with every line of its history.
            migrationBuilder.Sql(
                $"""
                INSERT INTO "InterfaceConnectionChanges" ("Id", "AgencyId", "ConnectionId", "ConnectionVersion", "Kind", "Summary", "ChangedByUserId", "ChangedAtUtc")
                SELECT gen_random_uuid(), n."AgencyId", n."ConnectionId", n."Version" + n."N", 'AutomaticAcceptance',
                       CASE n."Kind" WHEN '{InterfaceAcceptanceKindKeys.ReportDraft}' THEN 'Draft reports from calls' ELSE 'Dispatch''s corrections to reports' END
                       || ': set to accept clean ones automatically, carried over by the upgrade from '
                       || CASE n."CarriedOverFrom"
                              WHEN '{FromCheckbox}' THEN 'this connection''s "Accept incoming data automatically".'
                              ELSE 'the agency''s setting "Start a draft report when dispatch says one is needed", which is retired.' END,
                       '00000000-0000-0000-0000-000000000000', r."ChangedAtUtc"
                FROM (
                    SELECT r."Id", r."AgencyId", r."ConnectionId", r."Kind", r."CarriedOverFrom", c."Version",
                           row_number() OVER (PARTITION BY r."ConnectionId" ORDER BY r."Kind" DESC) AS "N"
                    FROM "InterfaceConnections" c
                    JOIN "InterfaceConnectionAcceptances" r ON r."ConnectionId" = c."Id"
                    WHERE r."CarriedOverFrom" IS NOT NULL) n
                JOIN "InterfaceConnectionAcceptances" r ON r."Id" = n."Id";
                """);
            migrationBuilder.Sql(
                """
                UPDATE "InterfaceConnections" c
                SET "Version" = c."Version" + n."Count"
                FROM (
                    SELECT r."ConnectionId", count(*) AS "Count"
                    FROM "InterfaceConnectionAcceptances" r
                    WHERE r."CarriedOverFrom" IS NOT NULL
                    GROUP BY r."ConnectionId") n
                WHERE n."ConnectionId" = c."Id";
                """);

            // 4. The setting is retired onto each connection. Its rows stay, each saying Off, so the release before this one, which still
            //    reads them, makes a draft only where the connection's own column says so (A25). Nothing is dropped.
            migrationBuilder.Sql(
                """
                UPDATE "AgencyConfigurations"
                SET "Value" = 'Off'
                WHERE "Key" = 'InterfaceCallDrafts' AND "Value" <> 'Off';
                """);
        }

        // The names as this migration wrote them, kept here so that it never changes with the code it was written beside.
        private static class InterfaceAcceptanceKindKeys
        {
            public const string ReportDraft = "report-draft";
            public const string ReportCorrection = "report-correction";
        }

        internal const string FromCheckbox = "Checkbox";
        internal const string FromSetting = "AgencySetting";
        internal const string DraftOptions = "{}";
        internal const string CorrectionOptions = "{\"largest-time-change-hours\":24}";

        /// <summary>The connectors that receive calls for service in the release that brought this migration.</summary>
        internal static readonly string[] CallConnectors = ["cad-file-import", "cad-https", "northline-cad"];

        /// <summary>One rule, On, at revision 1, for each connection <paramref name="where"/> selects (alias <c>c</c>).</summary>
        private static string CarriedRule(string kind, string options, string from, string where) =>
            $"""
            INSERT INTO "InterfaceConnectionAcceptances"
                ("Id", "JurisdictionId", "AgencyId", "ConnectionId", "Kind", "Position", "OptionsJson", "Revision", "ChangedByUserId", "ChangedAtUtc", "CarriedOverFrom")
            SELECT gen_random_uuid(), c."JurisdictionId", c."AgencyId", c."Id", '{kind}', 'On', '{options}', 1, NULL, now(), '{from}'
            FROM "InterfaceConnections" c
            {where};
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The rules go with their table and are not put back as a checkbox or a setting; their lines in the connections' history stay.
            // A rollback of the image never runs this (the release before runs on the schema as it is).
            migrationBuilder.DropTable(
                name: "InterfaceConnectionAcceptances");

            migrationBuilder.DropColumn(
                name: "LeftReason",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "LockedSinceUtc",
                table: "InterfaceSuggestions");

            migrationBuilder.DropColumn(
                name: "AcceptanceStopReason",
                table: "InterfaceConnections");

            migrationBuilder.DropColumn(
                name: "AcceptanceStoppedUtc",
                table: "InterfaceConnections");
        }
    }
}
