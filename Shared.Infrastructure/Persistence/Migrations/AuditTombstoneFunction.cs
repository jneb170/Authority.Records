namespace Shared.Infrastructure.Persistence.Migrations;

/// <summary>
/// The PostgreSQL function that empties an audit entry (roadmap 1.20 PR 9; <c>Documents/rulings/1.20.md</c>, 23 December 2026): the one way content of
/// the audit trail is replaced. PostgreSQL only, as the migration set is; on SQLite, the tests' database, <c>AuditTombstoner</c> writes the same itself.
/// </summary>
/// <remarks>
/// <para>
/// It takes no text: whoever may call it can put the tombstone over parts of an entry, and nothing else over anything. It refuses an entry
/// without an integrity row that names it, authenticated by the application and not yet in a chain, so that each replacement has one of its own.
/// Whether that row is genuine it cannot say, since the key is not in the database: the verifier does, and reports an entry emptied on the word of a
/// planted row as altered. It refuses integrity rows themselves, but for the one kind that names a record: a file that failed its check.
/// </para>
/// <para>
/// It runs as its owner. Where the application has roles of its own (1.6 PR 13), those may neither update the audit tables nor own this: the step that
/// makes them gives it to a role that nobody signs in as, and grants them EXECUTE. Until then the application's role owns it and the tables both, and it only
/// keeps the rule in one place. Nothing in it is looked up by a search path, which a caller could set.
/// </para>
/// <para>
/// <b>Frozen once merged,</b> as <see cref="EvidenceAppendOnlyTriggers"/> is: a migration that has shipped calls this. A change is a new method and a new
/// migration, which gives the function to its role again.
/// </para>
/// </remarks>
internal static class AuditTombstoneFunction
{
    /// <summary>The SQLSTATE of a refusal, <c>restrict_violation</c>, as the evidence triggers raise.</summary>
    public const string RefusedSqlState = EvidenceAppendOnlyTriggers.RefusedSqlState;

    private const string Signature = "public.audit_entry_empty(uuid, uuid, integer, integer[])";

    /// <summary>Empties each of <c>@entries</c>: which parts (<c>AuditContentParts</c>), and which places of its list, as an array's text.</summary>
    public const string Call =
        """
        SELECT sum(public.audit_entry_empty(x.entry, x.backing, x.parts, x.listed::integer[]))
        FROM unnest(@entries, @backings, @parts, @listed) AS x(entry, backing, parts, listed)
        """;

    public static string Create() =>
        """
        CREATE FUNCTION public.audit_entry_empty(entry uuid, backing uuid, parts integer, listed integer[]) RETURNS integer
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $body$
        DECLARE
            emptied integer;
        BEGIN
            IF entry IS NULL OR backing IS NULL OR parts IS NULL OR listed IS NULL OR parts NOT BETWEEN 0 AND 15 THEN
                RAISE EXCEPTION 'An audit entry is emptied by its id, the row that backs it, and what of it goes (roadmap 1.20 PR 9).'
                    USING ERRCODE = '23001';
            END IF;
            PERFORM 1 FROM public."AuditTrailEntries" AS b
                WHERE b."Id" = backing AND b."AggregateId" = entry AND b."Category" = 'Integrity' AND b."ActionType" = 'Redaction'
                    AND b."RowMac" IS NOT NULL AND b."ChainSequence" IS NULL;
            IF NOT FOUND THEN
                RAISE EXCEPTION 'An audit entry is emptied only with a new integrity row that backs it (roadmap 1.20 PR 9).' USING ERRCODE = '23001';
            END IF;
            UPDATE public."AuditTrailEntries" AS e SET
                "Message" = CASE WHEN parts & 1 <> 0 THEN 'Content removed.' ELSE e."Message" END,
                "Payload" = CASE WHEN parts & 2 <> 0 THEN '{"contentRemoved":true}' ELSE e."Payload" END,
                "AggregateId" = CASE WHEN parts & 4 <> 0 THEN '00000000-0000-0000-0000-000000000000'::uuid ELSE e."AggregateId" END,
                "RecordNumber" = CASE WHEN parts & 4 <> 0 THEN NULL ELSE e."RecordNumber" END,
                "RestrictedRecordId" = CASE WHEN parts & 8 <> 0 THEN NULL ELSE e."RestrictedRecordId" END
                WHERE e."Id" = entry AND (e."Category" <> 'Integrity' OR e."ActionType" = 'RecordFileMismatch');
            IF NOT FOUND THEN
                RAISE EXCEPTION 'There is no such audit entry to empty (roadmap 1.20 PR 9).' USING ERRCODE = '23001';
            END IF;
            UPDATE public."AuditEntrySubjects" AS s SET "RecordId" = NULL, "RecordNumber" = NULL
                WHERE s."AuditEntryId" = entry AND s."Ordinal" = ANY (listed);
            GET DIAGNOSTICS emptied = ROW_COUNT;
            IF emptied <> cardinality(listed) THEN
                RAISE EXCEPTION 'The audit entry does not list what is to be taken off it (roadmap 1.20 PR 9).' USING ERRCODE = '23001';
            END IF;
            RETURN emptied;
        END
        $body$;
        REVOKE ALL ON FUNCTION public.audit_entry_empty(uuid, uuid, integer, integer[]) FROM PUBLIC;
        """;

    public static string Drop() => $"DROP FUNCTION {Signature};";
}
