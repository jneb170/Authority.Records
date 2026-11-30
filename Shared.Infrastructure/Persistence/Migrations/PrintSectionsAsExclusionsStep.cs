namespace Shared.Infrastructure.Persistence.Migrations;

/// <summary>
/// The data step of the <c>PrintSectionsAsExclusions</c> migration (#424, option 3). An agency's default print sections
/// were stored as the sections it kept (<c>IncidentPrintSections</c>, <c>ArrestPrintSections</c>,
/// <c>CasePrintSections</c>), so a section added later, such as Property (#424), never reached an agency that had saved
/// its own list. From this migration they are stored as the sections it leaves out (<c>IncidentPrintSectionsOff</c> and
/// the others), so a new section prints for everyone until an agency turns it off. Each stored list moves to its new key
/// with the value <c>LegacyPrintSectionSettings.LeftOut</c> gives: the sections the report had before #424 that the list
/// did not keep, so every agency prints what it printed before, and Property too (the owner's choice). A list the old
/// reader refused (it printed every section) leaves none out.
/// <para>
/// A migration that changes stored settings is the owner's to approve: asked through the demo-prep plan of 30 November
/// 2026 (Brief V), which carries the owner's yes. Not reversed on Down: what each agency stored before is in the audit
/// log, and a rollback restores the database snapshot taken before the deploy.
/// </para>
/// </summary>
/// <remarks>
/// Every row changed gets an audit row first (<see cref="Audit"/>), shaped as a change on the Agency Settings page is
/// (<c>AgencyConfigurationSet</c>, at the row's next version, which <see cref="Convert"/> stores), attributed to the
/// system, so the log alone shows how each agency came to store what it stores. <c>ModifiedAt</c> and
/// <c>ModifiedBy</c> are left as they are: the page's "Changed" date stays the agency's own last choice, and the audit
/// row records this change. Run the audit statement before <see cref="Convert"/>: both select the same rows, and after the conversion
/// none match, so running the pair again changes nothing. A fresh database has no stored settings, so neither statement
/// writes a row there.
/// <para>
/// Only a live row moves: a row reset to the default (soft deleted) means every section under either key, so it is left
/// as it is. A row moves only when the agency has no row under the new key, so the unique index on (JurisdictionId,
/// AgencyId, Key) always holds. The previous image, still running after this migration, finds no old key and prints
/// every section, which the plan accepts.
/// </para>
/// <para>
/// The SQL parses a list as <c>PrintSections.TryParse</c> does: comma-separated codes, each trimmed and matched without
/// regard to case, blank entries skipped, or "none". It trims ASCII white space only, where .NET's <c>Trim</c> also
/// removes Unicode white space such as a no-break space, and folds ASCII letters only (<c>lower</c> under the "C"
/// collation), as <c>OrdinalIgnoreCase</c> matches these ASCII codes; under the database's own locale a Kelvin sign
/// would fold to "k". So a list the SQL accepts is one the reader accepted, with the same codes; a list holding any
/// other character is taken as refused, so it prints every section rather than read as something it is not. Stored
/// lists were saved in their canonical form, so none is expected.
/// <c>PrintSectionsAsExclusionsTests</c> compares the SQL with <c>LegacyPrintSectionSettings.LeftOut</c>. The codes are
/// written out: a migration does not follow a later rename. PostgreSQL only, as the migration set is since the 1.6D
/// cutover.
/// </para>
/// </remarks>
internal static class PrintSectionsAsExclusionsStep
{
    // ASCII white space: space, tab, line feed, vertical tab, form feed, carriage return (.NET's Trim removes Unicode white space too).
    private const string Space = @"E' \t\n\x0B\f\r'";

    // One row for each stored list to move, with its new key and value. Each report's sections before #424 ("known") and
    // now ("allowed"), in report order. No VALUES list: MigrationSetModelTests lets an INSERT through only when it copies
    // from stored rows.
    private const string Converted = $$"""
        SELECT c."Id", c."JurisdictionId", c."AgencyId", c."Version" + 1 AS "Version", c."Key" AS "OldKey", c."Value" AS "OldValue",
               m.new_key AS "NewKey",
               CASE WHEN x.left_out IS NULL OR cardinality(x.left_out) = 0 THEN 'none' ELSE array_to_string(x.left_out, ',') END AS "NewValue"
        FROM "AgencyConfigurations" AS c
        JOIN (
            SELECT 'IncidentPrintSections' AS old_key, 'IncidentPrintSectionsOff' AS new_key,
                   ARRAY['persons', 'offenses', 'narratives', 'links', 'case'] AS known,
                   ARRAY['persons', 'offenses', 'property', 'narratives', 'links', 'case'] AS allowed
            UNION ALL
            SELECT 'ArrestPrintSections', 'ArrestPrintSectionsOff',
                   ARRAY['photo', 'charges', 'incidents', 'narratives'],
                   ARRAY['photo', 'charges', 'incidents', 'narratives']
            UNION ALL
            SELECT 'CasePrintSections', 'CasePrintSectionsOff',
                   ARRAY['screening', 'activities', 'tasks', 'filings'],
                   ARRAY['screening', 'activities', 'tasks', 'filings']
        ) AS m ON c."Key" = m.old_key
        CROSS JOIN LATERAL (
            SELECT lower(btrim(c."Value", {{Space}}) COLLATE "C") AS whole,
                   ARRAY(SELECT lower(btrim(part, {{Space}}) COLLATE "C")
                         FROM unnest(string_to_array(c."Value", ',')) AS part
                         WHERE btrim(part, {{Space}}) <> '') AS kept
        ) AS p
        CROSS JOIN LATERAL (
            SELECT CASE
                       -- "none" kept nothing: every section the report had is left out.
                       WHEN p.whole = 'none' THEN m.known
                       -- A list of the report's codes: the sections it had that the list does not keep.
                       WHEN cardinality(p.kept) > 0 AND p.kept <@ m.allowed THEN
                           ARRAY(SELECT k FROM unnest(m.known) WITH ORDINALITY AS t(k, i) WHERE k <> ALL (p.kept) ORDER BY i)
                       -- Refused by the old reader, which printed every section: none left out.
                       ELSE NULL
                   END AS left_out
        ) AS x
        WHERE c."IsDeleted" = false
          AND NOT EXISTS (
              SELECT 1 FROM "AgencyConfigurations" AS n
              WHERE n."JurisdictionId" = c."JurisdictionId" AND n."AgencyId" = c."AgencyId" AND n."Key" = m.new_key)
        """;

    public const string Audit = $$"""
        INSERT INTO "AuditTrailEntries"
            ("Id", "EventId", "EventType", "Severity", "OccurredOnUtc", "JurisdictionId", "AgencyId", "AggregateId",
             "AggregateVersion", "RecordType", "ActionType", "UserId", "UserDisplayName", "Message", "Payload",
             "Category", "Outcome", "Source")
        SELECT gen_random_uuid(), gen_random_uuid(), 'AgencyConfigurationSet', 'Warning',
               now(), v."JurisdictionId", v."AgencyId", v."Id",
               v."Version", 'Configuration', 'Updated', NULL, 'System',
               CASE WHEN length(v.message) > 512 THEN left(v.message, 509) || '...' ELSE v.message END,
               json_build_object(
                   'AgencyConfigurationId', v."Id", 'JurisdictionId', v."JurisdictionId", 'AgencyId', v."AgencyId",
                   'Key', v."NewKey", 'Value', v."NewValue", 'PreviousKey', v."OldKey", 'PreviousValue', v."OldValue",
                   'Source', 'PrintSectionsAsExclusions migration')::text,
               'Change', 'Succeeded', 'System'
        FROM (
            SELECT s.*,
                   'Configuration ' || s."NewKey" || ' set to "' || s."NewValue" || '" (the sections left out), replacing '
                       || s."OldKey" || ' (the sections kept), so a section added later prints by default. Was "'
                       || s."OldValue" || '".' AS message
            FROM ({{Converted}}) AS s
        ) AS v;
        """;

    public const string Convert = $$"""
        UPDATE "AgencyConfigurations" AS c
        SET "Key" = v."NewKey", "Value" = v."NewValue", "Version" = v."Version"
        FROM ({{Converted}}) AS v
        WHERE c."Id" = v."Id";
        """;
}
