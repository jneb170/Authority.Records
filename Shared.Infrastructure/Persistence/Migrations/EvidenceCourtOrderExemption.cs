namespace Shared.Infrastructure.Persistence.Migrations;

/// <summary>
/// The checked exemption of roadmap 1.11, D6 and D28, which 3.3's executor needs (roadmap 1.20 PR 4d): the triggers of
/// <see cref="EvidenceAppendOnlyTriggers"/> go on refusing every <c>UPDATE</c> and <c>TRUNCATE</c>, and admit a <c>DELETE</c> of a row only
/// when both hold. (1) The transaction says that it carries out a court order: <see cref="Marker"/>, set for the transaction alone, holds an
/// order's id. (2) The report the row belongs to is gone: no incident, arrest or citation has the id the row leads to. For an item that is the
/// report it was taken in on; for a custody event, a count's line, and an item's place, sign-offs, decisions and outcomes on a disposition
/// request, the report of their item; for a hold or a release, the report or the item it names, or for a release the hold it ends; for a
/// disposition request and its terms, the report of every item still on it.
/// </summary>
/// <remarks>
/// <para>
/// The condition reads no court order: a removal repeated after a restored backup can be of an order the backup does not have (3.3, D29), and
/// a marker alone could be set by any session. That the report is gone takes more than a setting: a report is deleted for good only by the
/// executor, which deletes the reports first and the evidence rows after them, in one transaction, and clears the marker when it is done. A
/// count (<c>EvidenceInventories</c>) is never deleted: it has no exemption.
/// </para>
/// <para>
/// As before, the triggers stop bugs and casual SQL, not the owner of the database, who can also point an item at a report that is not there:
/// nothing watches an item's <c>UPDATE</c> (the application's guard does). PostgreSQL only; on SQLite, the tests' database, nothing
/// refuses a delete, and the source scan (<c>EvidenceAppendOnlyArchitectureTests</c>) and the executor's own checks stand in.
/// </para>
/// <para>
/// <b>Frozen once merged,</b> as <see cref="EvidenceAppendOnlyTriggers"/> is: a migration that has shipped calls this. A change is a new
/// method and a new migration.
/// </para>
/// </remarks>
internal static class EvidenceCourtOrderExemption
{
    /// <summary>The setting a removal sets for its transaction to the order's id, and empties when its deletes are done.</summary>
    public const string Marker = "authority.court_order_removal";

    /// <summary>Sets <see cref="Marker"/> for the current transaction: <c>@order</c> is the order's id as text, or empty to clear it.</summary>
    public const string SetMarker = "SELECT set_config('authority.court_order_removal', @order, true)";

    private const string Refused = EvidenceAppendOnlyTriggers.RefusedSqlState;

    private const string ItemGone = """public.evidence_item_report_gone(OLD."EvidenceItemId")""";

    private const string RequestGoes = """public.evidence_request_goes(OLD."{0}")""";

    /// <summary>Each table that has the exemption: whether its rows are insert-only (or only never deleted), and when a delete of one is admitted.</summary>
    private static readonly (string Table, bool AppendOnly, string Admitted)[] Tables =
    [
        ("EvidenceItems", false, """public.evidence_report_gone(OLD."OwnerId")"""),
        ("EvidenceCustodyEvents", true, ItemGone),
        ("EvidenceInventoryLines", true, ItemGone),
        ("EvidenceHolds", true, $"""public.evidence_report_gone(OLD."OwnerId") OR {ItemGone}"""),
        ("EvidenceHoldReleases", true,
            $"""
            public.evidence_report_gone(OLD."OwnerId") OR {ItemGone}
                        OR EXISTS (SELECT 1 FROM public."EvidenceHolds" AS h WHERE h."Id" = OLD."EvidenceHoldId"
                            AND (public.evidence_report_gone(h."OwnerId") OR public.evidence_item_report_gone(h."EvidenceItemId")))
            """),
        ("EvidenceDispositionRequests", false, string.Format(System.Globalization.CultureInfo.InvariantCulture, RequestGoes, "Id")),
        ("EvidenceDispositionTerms", true, string.Format(System.Globalization.CultureInfo.InvariantCulture, RequestGoes, "EvidenceDispositionRequestId")),
        ("EvidenceDispositionItems", false, ItemGone),
        ("EvidenceSignOffs", true, ItemGone),
        ("EvidenceDispositionDecisions", true, ItemGone),
        ("EvidenceDispositionOutcomes", true, ItemGone),
    ];

    /// <summary>The tables whose triggers admit a court order's delete, for the tests.</summary>
    public static IReadOnlyList<string> ExemptTables => Tables.Select(t => t.Table).ToList();

    /// <summary>Those of them whose rows are never changed either, for the tests.</summary>
    public static IReadOnlyList<string> InsertOnlyTables => Tables.Where(t => t.AppendOnly).Select(t => t.Table).ToList();

    /// <summary>The functions the conditions ask, and each table's trigger function with the exemption in it. The triggers themselves stay.</summary>
    public static string Create() =>
        $$"""
        CREATE FUNCTION public.evidence_removal_order() RETURNS uuid LANGUAGE plpgsql AS $body$
        DECLARE
            marker text := current_setting('{{Marker}}', true);
        BEGIN
            IF marker IS NULL OR marker !~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$' THEN
                RETURN NULL;
            END IF;
            RETURN marker::uuid;
        END
        $body$;
        CREATE FUNCTION public.evidence_report_gone(report uuid) RETURNS boolean LANGUAGE sql AS $body$
            SELECT report IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM public."Incidents" WHERE "Id" = report)
                AND NOT EXISTS (SELECT 1 FROM public."Arrests" WHERE "Id" = report)
                AND NOT EXISTS (SELECT 1 FROM public."Citations" WHERE "Id" = report)
        $body$;
        CREATE FUNCTION public.evidence_item_report_gone(item uuid) RETURNS boolean LANGUAGE sql AS $body$
            SELECT EXISTS (SELECT 1 FROM public."EvidenceItems" AS i WHERE i."Id" = item AND public.evidence_report_gone(i."OwnerId"))
        $body$;
        CREATE FUNCTION public.evidence_request_goes(request uuid) RETURNS boolean LANGUAGE sql AS $body$
            SELECT request IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM public."EvidenceDispositionItems" AS d
                JOIN public."EvidenceItems" AS i ON i."Id" = d."EvidenceItemId"
                WHERE d."EvidenceDispositionRequestId" = request AND NOT public.evidence_report_gone(i."OwnerId"))
        $body$;
        {{string.Join("\n", Tables.Select(t => Function(t.Table, t.AppendOnly, t.Admitted)))}}
        """;

    /// <summary>Puts back each table's trigger function as <see cref="EvidenceAppendOnlyTriggers"/> made it, and drops the functions of the conditions.</summary>
    public static string Drop() =>
        $"""
        {string.Join("\n", Tables.Select(t => Function(t.Table, t.AppendOnly, admitted: null)))}
        DROP FUNCTION public.evidence_request_goes(uuid);
        DROP FUNCTION public.evidence_item_report_gone(uuid);
        DROP FUNCTION public.evidence_report_gone(uuid);
        DROP FUNCTION public.evidence_removal_order();
        """;

    /// <summary>
    /// The trigger function of <paramref name="table"/>, replaced in place: the row and statement triggers that call it stay as they are. The
    /// condition is asked for a <c>DELETE</c> alone, in a statement of its own: the same function serves the <c>TRUNCATE</c> trigger, which has no row.
    /// </summary>
    private static string Function(string table, bool appendOnly, string? admitted)
    {
        var (suffix, says) = appendOnly
            ? ("append_only", "its rows are written once and never changed or removed")
            : ("never_deleted", "its rows are never deleted");
        var exemption = admitted is null
            ? string.Empty
            : $"""

                  IF TG_OP = 'DELETE' THEN
                      IF public.evidence_removal_order() IS NOT NULL AND ({admitted}) THEN
                          RETURN OLD;
                      END IF;
                  END IF;
              """;
        return $$"""
            CREATE OR REPLACE FUNCTION "{{table}}_{{suffix}}"() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN{{exemption}}
                RAISE EXCEPTION '% on "{{table}}" is refused: {{says}} (roadmap 1.11, D6).', TG_OP
                    USING ERRCODE = '{{Refused}}';
            END
            $body$;
            """;
    }
}
