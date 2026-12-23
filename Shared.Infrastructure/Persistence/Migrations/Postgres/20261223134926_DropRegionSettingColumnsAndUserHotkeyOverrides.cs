using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Roadmap 3.11 PR 4b-2: deletes what two earlier releases stopped using and left in the database. Eight columns of
    /// JurisdictionConfigurations go (StopUsingRegionSettingColumns; the Maps key stays), and the table UserHotkeyOverrides
    /// (StopUsingUserHotkeyOverrides). Written by hand, since neither is in the model any more. The image before this one runs
    /// without them; one from before either release refuses to start, and is put back with the backup taken before the upgrade.
    ///
    /// Deleting is for good, so it first checks that every value was copied to where it is kept now (<see cref="Check"/>), and
    /// otherwise stops with what to do about it. The check and the deletes are one transaction: stopped, nothing is deleted.
    /// </summary>
    public partial class DropRegionSettingColumnsAndUserHotkeyOverrides : Migration
    {
        private static readonly string[] Shortcuts = ["HotkeyNew", "HotkeyModify", "HotkeySave", "HotkeyRelease"];

        private static readonly string[] Switches =
        [
            "AutoLinkNamesOnDefinitiveIdentifier",
            "MustCloseAllArrests",
            "MustCloseAllCitations",
            "MustCloseArrestsBeforeIncidentClose",
        ];

        /// <summary>
        /// Two start-up steps copied the values, and each left its mark in CompletedDataSteps. This version no longer has them, and
        /// migrations run before start-up steps, so an installation that comes from before them has to stop at a version that has
        /// them. All that is wrong is said at once, with the way out. A region is named by its id and its settings by their titles
        /// on the page; no value and no person is, since this ends up in a log.
        /// <para>
        /// Without the copy's mark a region's value counts where it is not the product's default, compared as the copy did. With it, two do.
        /// One is such a value the region has never had a row for, a reset row counted: it was too long to copy, or was changed on a version
        /// from before the copy that was put back after it. The other was changed there too, where the copy had made the row: nobody has
        /// touched the row since (<c>CreatedBy</c> nobody, never modified), and it says something else. Other rows are not compared, because
        /// the region has chosen since and the columns have not followed. MustCloseAllCitations is not asked for once the copy ran, since no
        /// page can set it, nor MustCloseArrestsBeforeIncidentClose at all: nothing ever read it.
        /// </para>
        /// <para>
        /// A person's shortcut counts where the copy has not run, or where it was set after it, on such a version put back. Some of the
        /// earlier ones were left out on purpose: of two choices for one action, the older. One set after the copy can't be copied any
        /// more: run again, the copy would pass over whoever has one for that action since, and bring back every shortcut somebody has
        /// given up since. So whoever set one chooses it again, and the administrator, not this migration, deletes it.
        /// </para>
        /// The settings' names, titles and defaults are written out as they are today: this has to do the same for ever. So is the version to
        /// install: this migration stays in every later version, whose "version before" has neither copy.
        /// </summary>
        private const string Check =
            """
            LOCK TABLE "JurisdictionConfigurations", "UserHotkeyOverrides" IN ACCESS EXCLUSIVE MODE;
            DO $check$
            DECLARE
                region_copied CONSTANT boolean := EXISTS (SELECT 1 FROM "CompletedDataSteps" WHERE "Key" = '3.11/region-settings-copy');
                people_copied CONSTANT timestamptz := (SELECT "CompletedAtUtc" FROM "CompletedDataSteps" WHERE "Key" = '3.11/own-shortcuts-copy');
                regions text;
                shortcuts bigint;
                people bigint;
                never_copied boolean;
                problems text := '';
            BEGIN
                SELECT string_agg(format('region %s: %s', lost.region, lost.settings), '; ' ORDER BY lost.region) INTO regions
                FROM (
                    SELECT c."JurisdictionId" AS region, string_agg(s.title, ', ' ORDER BY s.place) AS settings
                    FROM "JurisdictionConfigurations" AS c
                    CROSS JOIN LATERAL (VALUES
                        (1, 'HotkeyNew', 'Shortcut: New', c."HotkeyNew", 'Alt+N'),
                        (2, 'HotkeyModify', 'Shortcut: Modify', c."HotkeyModify", 'F2'),
                        (3, 'HotkeySave', 'Shortcut: Save', c."HotkeySave", 'Alt+S'),
                        (4, 'HotkeyRelease', 'Shortcut: Release', c."HotkeyRelease", 'Escape'),
                        (5, 'AutoLinkNamesOnDefinitiveIdentifier', 'Link a new person with a matching FBI number',
                            CASE WHEN c."AutoLinkNamesOnDefinitiveIdentifier" THEN 'On' ELSE 'Off' END, 'Off'),
                        (6, 'MustCloseAllArrests', 'Arrests closed before the incident', CASE WHEN c."MustCloseAllArrests" THEN 'On' ELSE 'Off' END, 'Off'),
                        (7, 'MustCloseAllCitations', 'Citation close rule', CASE WHEN c."MustCloseAllCitations" THEN 'On' ELSE 'Off' END, 'Off')
                    ) AS s(place, key, title, old, standard)
                    LEFT JOIN "JurisdictionSettings" AS r ON region_copied AND r."JurisdictionId" = c."JurisdictionId" AND r."Key" = s.key
                    WHERE NOT (region_copied AND s.key = 'MustCloseAllCitations')
                        AND CASE WHEN r."Id" IS NULL THEN s.old ~ '\S' AND s.old <> s.standard
                            ELSE r."CreatedBy" = '00000000-0000-0000-0000-000000000000' AND r."ModifiedAt" = r."CreatedAt" AND r."Value" IS DISTINCT FROM s.old END
                    GROUP BY c."JurisdictionId"
                ) AS lost;

                SELECT count(*), count(DISTINCT (o."JurisdictionId", o."UserId")) INTO shortcuts, people
                FROM "UserHotkeyOverrides" AS o
                WHERE people_copied IS NULL OR o."UpdatedAtUtc" > people_copied;

                IF regions IS NOT NULL THEN
                    problems := problems || E'\n- Region settings ' || CASE WHEN region_copied
                        THEN 'left out of the copy, as too long or as changed on an older version after it'
                        ELSE 'never copied' END || ' (' || regions || ').';
                END IF;
                IF shortcuts > 0 THEN
                    problems := problems || format(E'\n- Keyboard shortcuts people chose for themselves, %s (shortcuts: %s; people: %s).',
                        CASE WHEN people_copied IS NULL THEN 'never copied' ELSE 'set on an older version after the copy' END, shortcuts, people);
                END IF;
                IF problems = '' THEN
                    RETURN;
                END IF;

                never_copied := (regions IS NOT NULL AND NOT region_copied) OR (shortcuts > 0 AND people_copied IS NULL);
                problems := problems || E'\nWhat to do: ';
                IF shortcuts > 0 AND people_copied IS NOT NULL THEN
                    problems := problems || 'The shortcuts set after the copy can''t be copied any more. Tell people that one they chose on the older version has '
                        'to be chosen again, under My settings. Then, in the records database, run DELETE FROM "UserHotkeyOverrides" WHERE '
                        '"UpdatedAtUtc" > (SELECT "CompletedAtUtc" FROM "CompletedDataSteps" WHERE "Key" = ''3.11/own-shortcuts-copy''); ';
                END IF;
                IF regions IS NOT NULL OR never_copied THEN
                    problems := problems || 'Install the version of 23 December 2026, revision 567c9fc338370b4c1c7f3fae52023eba7939c2db, and start it once'
                        || CASE WHEN never_copied THEN ': it copies what was never copied. ' ELSE '. ' END;
                END IF;
                IF regions IS NOT NULL AND region_copied THEN
                    problems := problems || 'There, as the region''s administrator (the Super user can add one, under Jurisdictions), open Region settings, change each '
                        'setting named above and save, and then set it as the region wants it. ';
                END IF;
                RAISE EXCEPTION USING
                    MESSAGE = 'This version deletes the old places of the region''s settings and of people''s own keyboard shortcuts, and some of what they '
                        'hold is nowhere else. It has not started, and nothing was deleted (roadmap 3.11 PR 4b-2).' || problems || 'Then install this version again.';
            END
            $check$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Check);

            foreach (var column in (string[])[.. Shortcuts, .. Switches])
                migrationBuilder.DropColumn(name: column, table: "JurisdictionConfigurations");

            migrationBuilder.DropTable(name: "UserHotkeyOverrides");
        }

        /// <summary>The columns and the table as they were, and empty: what they held is in a backup or nowhere.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var column in Shortcuts)
                migrationBuilder.AddColumn<string>(name: column, table: "JurisdictionConfigurations", type: "text", nullable: true);
            foreach (var column in Switches)
                migrationBuilder.AddColumn<bool>(name: column, table: "JurisdictionConfigurations", type: "boolean", nullable: false, defaultValue: false);

            migrationBuilder.CreateTable(
                name: "UserHotkeyOverrides",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Binding = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserHotkeyOverrides", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserHotkeyOverrides_JurisdictionId_AgencyId",
                table: "UserHotkeyOverrides",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_UserHotkeyOverrides_UserId_AgencyId_Action",
                table: "UserHotkeyOverrides",
                columns: new[] { "UserId", "AgencyId", "Action" },
                unique: true);
        }
    }
}
