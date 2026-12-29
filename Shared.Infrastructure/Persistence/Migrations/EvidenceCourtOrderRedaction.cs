namespace Shared.Infrastructure.Persistence.Migrations;

/// <summary>
/// The second checked exemption of roadmap 1.11, D6, which 3.3's executor needs to take a person out of a record that stays (roadmap 1.20
/// PR 4d, second part): the triggers of the insert-only evidence tables that hold typed words go on refusing every <c>UPDATE</c>, but one that
/// holds all three. (1) The transaction says that it carries out a court order, as <see cref="EvidenceCourtOrderExemption"/> has it
/// (<see cref="EvidenceCourtOrderExemption.Marker"/>). (2) Nothing of the row changes but its typed words (<see cref="Texts"/>) and, where it
/// has one, its pointer at a name record (<see cref="Pointers"/>). (3) A text that changes becomes the text that was there with a redaction's mark
/// (<see cref="Mark"/>) in the place of one or more parts of it, and a pointer that changes becomes empty; an <c>UPDATE</c> that changes nothing is
/// refused as any other. A <c>DELETE</c> is admitted as before, and a <c>TRUNCATE</c> never.
/// </summary>
/// <remarks>
/// <para>
/// So under the marker no id, time, kind, person of the agency or place of a row can be written over, no word can be added to a text, no mark
/// can be put where nothing was taken out (each stands for one character at least), and a row cannot be pointed at somebody else. What stands
/// between two marks has to be in the text that was there, in the same order: whether a part was rightly taken out is not the database's to say. As with the delete, the condition reads no court
/// order: a redaction repeated after a restored backup can be of an order the backup does not have (3.3, D29).
/// </para>
/// <para>
/// The never-deleted tables (<c>EvidenceItems</c>, <c>EvidenceDispositionRequests</c>, <c>EvidenceDispositionItems</c>) have no
/// <c>UPDATE</c> trigger: the application's guard judges what of them may change, and <see cref="RedactedWithoutATrigger"/> says which of
/// their fixed texts the executor may redact. What an item says of who holds it now is not among them: it has to read as its chain does.
/// </para>
/// <para>
/// <b>Frozen once merged,</b> as <see cref="EvidenceCourtOrderExemption"/> is: a migration that has shipped calls this. A text column
/// added to one of these tables is a new method and a new migration (<c>CourtOrderEvidenceRedactionTests</c> fails until then).
/// </para>
/// </remarks>
internal static class EvidenceCourtOrderRedaction
{
    /// <summary>What a redaction leaves where it took something out (<c>CourtOrderTexts.Mark</c>).</summary>
    public const string Mark = "[redacted]";

    private const string Refused = EvidenceAppendOnlyTriggers.RefusedSqlState;

    private const string ItemGone = """public.evidence_item_report_gone(OLD."EvidenceItemId")""";

    /// <summary>
    /// Each insert-only table with typed words: the columns a redaction may write, the pointer it may empty, and when a delete of a row is
    /// admitted, as <see cref="EvidenceCourtOrderExemption"/> has it for that table.
    /// </summary>
    private static readonly (string Table, string[] Texts, string[] Pointers, string DeleteAdmitted)[] Tables =
    [
        ("EvidenceCustodyEvents", ["Reason", "FromPartyPersonName", "ToPartyPersonName", "RecipientName", "ReceivedByName"], [], ItemGone),
        ("EvidenceHolds", ["Note", "OrderNumber"], [], $"""public.evidence_report_gone(OLD."OwnerId") OR {ItemGone}"""),
        ("EvidenceHoldReleases", ["Reason", "Reference"], [],
            $"""
            public.evidence_report_gone(OLD."OwnerId") OR {ItemGone}
                        OR EXISTS (SELECT 1 FROM public."EvidenceHolds" AS h WHERE h."Id" = OLD."EvidenceHoldId"
                            AND (public.evidence_report_gone(h."OwnerId") OR public.evidence_item_report_gone(h."EvidenceItemId")))
            """),
        ("EvidenceDispositionTerms", ["Reason", "PartyReference", "OrderNumber", "OrderCondition", "RecipientName", "RelinkReason"], ["RecipientNameId"],
            """public.evidence_request_goes(OLD."EvidenceDispositionRequestId")"""),
        ("EvidenceSignOffs", ["DocumentReference"], [], ItemGone),
        ("EvidenceDispositionDecisions", ["Note"], [], ItemGone),
    ];

    /// <summary>The insert-only tables whose triggers admit a court order's redaction, each with the columns it may write.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Texts { get; } =
        Tables.ToDictionary(t => t.Table, t => (IReadOnlyList<string>)t.Texts, StringComparer.Ordinal);

    /// <summary>Of those, the ones with a pointer at a name record that a court order may empty, each with its column.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Pointers { get; } =
        Tables.Where(t => t.Pointers.Length > 0).ToDictionary(t => t.Table, t => (IReadOnlyList<string>)t.Pointers, StringComparer.Ordinal);

    /// <summary>
    /// The fixed texts of the never-deleted tables that the executor may redact, by column, where no trigger watches an <c>UPDATE</c>: what
    /// was recorded of an item at intake, and why a request was cancelled.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> RedactedWithoutATrigger { get; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        ["EvidenceItems"] = ["IntakeCopy_Description"],
        ["EvidenceDispositionRequests"] = ["CancelReason"],
    };

    /// <summary>Whether a court order's redaction may write <paramref name="column"/> of <paramref name="table"/>, fixed as it is otherwise.</summary>
    public static bool Admits(string table, string column) =>
        (Texts.TryGetValue(table, out var texts) && texts.Contains(column))
        || (RedactedWithoutATrigger.TryGetValue(table, out var others) && others.Contains(column));

    /// <summary>Whether a court order may empty <paramref name="column"/> of <paramref name="table"/>, or of a never-deleted table that has the same pointer.</summary>
    public static bool AdmitsEmptying(string table, string column) =>
        column == "RecipientNameId" && table is "EvidenceDispositionTerms" or "EvidenceDispositionRequests";

    /// <summary>Whether a trigger watches the updates of <paramref name="table"/>, so that the transaction has to say it carries out an order.</summary>
    public static bool IsWatched(string table) => Texts.ContainsKey(table);

    /// <summary>The function the condition asks, and each table's trigger function with both exemptions in it. The triggers themselves stay.</summary>
    public static string Create() =>
        $$"""
        CREATE FUNCTION public.evidence_redaction_admitted(was jsonb, becomes jsonb, texts text[], pointers text[]) RETURNS boolean LANGUAGE plpgsql AS $body$
        DECLARE
            col text;
        BEGIN
            IF was = becomes OR (was - texts - pointers) IS DISTINCT FROM (becomes - texts - pointers) THEN
                RETURN false;
            END IF;
            FOREACH col IN ARRAY texts LOOP
                IF (was -> col) IS DISTINCT FROM (becomes -> col)
                    AND (jsonb_typeof(was -> col) IS DISTINCT FROM 'string' OR jsonb_typeof(becomes -> col) IS DISTINCT FROM 'string'
                        OR position('{{Mark}}' in (becomes ->> col)) = 0
                        OR (was ->> col) NOT LIKE replace(replace(replace(replace(becomes ->> col, '!', '!!'), '%', '!%'), '_', '!_'), '{{Mark}}', '_%') ESCAPE '!') THEN
                    RETURN false;
                END IF;
            END LOOP;
            FOREACH col IN ARRAY pointers LOOP
                IF (was -> col) IS DISTINCT FROM (becomes -> col) AND jsonb_typeof(becomes -> col) IS DISTINCT FROM 'null' THEN
                    RETURN false;
                END IF;
            END LOOP;
            RETURN true;
        END
        $body$;
        {{string.Join("\n", Tables.Select(t => Function(t.Table, t.DeleteAdmitted, t.Texts, t.Pointers)))}}
        """;

    /// <summary>Puts back each table's trigger function as <see cref="EvidenceCourtOrderExemption"/> made it, and drops the function of the condition.</summary>
    public static string Drop() =>
        $"""
        {string.Join("\n", Tables.Select(t => Function(t.Table, t.DeleteAdmitted, texts: null, pointers: null)))}
        DROP FUNCTION public.evidence_redaction_admitted(jsonb, jsonb, text[], text[]);
        """;

    /// <summary>Each table's trigger function as it was before this, for the test that holds it against <see cref="EvidenceCourtOrderExemption.Create"/>.</summary>
    public static IReadOnlyList<string> FunctionsBefore => Tables.Select(t => Function(t.Table, t.DeleteAdmitted, texts: null, pointers: null)).ToList();

    /// <summary>
    /// The trigger function of <paramref name="table"/>, replaced in place. Without <paramref name="texts"/> it is, to the letter, what
    /// <see cref="EvidenceCourtOrderExemption"/> wrote for an insert-only table.
    /// </summary>
    private static string Function(string table, string deleteAdmitted, string[]? texts, string[]? pointers)
    {
        var redaction = texts is null
            ? string.Empty
            : $"""

                  IF TG_OP = 'UPDATE' THEN
                      IF public.evidence_removal_order() IS NOT NULL
                          AND public.evidence_redaction_admitted(to_jsonb(OLD), to_jsonb(NEW), {Array(texts)}, {Array(pointers ?? [])}) THEN
                          RETURN NEW;
                      END IF;
                  END IF;
              """;
        var exemption = $"""

                  IF TG_OP = 'DELETE' THEN
                      IF public.evidence_removal_order() IS NOT NULL AND ({deleteAdmitted}) THEN
                          RETURN OLD;
                      END IF;
                  END IF;
              """;
        return $$"""
            CREATE OR REPLACE FUNCTION "{{table}}_append_only"() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN{{redaction}}{{exemption}}
                RAISE EXCEPTION '% on "{{table}}" is refused: its rows are written once and never changed or removed (roadmap 1.11, D6).', TG_OP
                    USING ERRCODE = '{{Refused}}';
            END
            $body$;
            """;
    }

    private static string Array(string[] columns) =>
        columns.Length == 0 ? "ARRAY[]::text[]" : $"ARRAY[{string.Join(", ", columns.Select(c => $"'{c}'"))}]";
}
