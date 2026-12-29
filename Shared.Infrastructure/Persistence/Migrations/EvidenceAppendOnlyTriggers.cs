namespace Shared.Infrastructure.Persistence.Migrations;

/// <summary>
/// The PostgreSQL triggers of roadmap 1.11, D6: what the save guard (<c>EvidenceAppendOnlyGuard</c>) refuses in the
/// application, refused in the database too, for the bulk and hand-run SQL that never passes through the change tracker
/// (<c>ExecuteUpdate</c>, <c>ExecuteDelete</c>, a support script, a bug). PostgreSQL only, as the migration set is since the
/// 1.6D cutover; the SQLite tests rely on the guard and the source scan (<c>EvidenceAppendOnlyArchitectureTests</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Frozen once merged.</b> A migration that has shipped calls these methods, and it must build the same triggers for ever:
/// a later change to the SQL is a new method, never an edit of one here (attack of 9 December 2026). Each table gets a function
/// of its own, so dropping one table's triggers never touches another's.
/// </para>
/// <para>
/// No exemption here: 1.11 has none. 3.3's executor has a checked one, which a later migration puts into these functions
/// (<see cref="EvidenceCourtOrderExemption"/>, roadmap 1.20 PR 4d-1; D6, D28). The triggers stop bugs and
/// casual SQL, not the owner of the database, who can drop or disable them: tamper evidence is the audit trail's (D21), whose
/// change rows carry each custody event's keyed digest. Superusers are not exempt from a trigger; a session in
/// <c>session_replication_role = replica</c> is, as for every trigger, and so is a table whose triggers its owner disabled.
/// </para>
/// <para>
/// The table names are written into the SQL, so each is checked here to be a plain identifier first; the callers pass
/// literals.
/// </para>
/// </remarks>
internal static class EvidenceAppendOnlyTriggers
{
    /// <summary>
    /// The SQLSTATE every refusal raises: <c>restrict_violation</c>, so a caller can tell it from any other error.
    /// </summary>
    public const string RefusedSqlState = "23001";

    /// <summary>
    /// For an insert-only table (custody events in PR 3a; holds and releases in PR 4; sign-offs, decisions and outcomes in
    /// PR 5a; inventory lines in PR 6): a row trigger refusing every <c>UPDATE</c> and <c>DELETE</c>, and a statement trigger
    /// refusing <c>TRUNCATE</c>.
    /// </summary>
    public static string CreateAppendOnly(string table)
    {
        var name = Checked(table);
        return $$"""
            CREATE FUNCTION "{{name}}_append_only"() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                RAISE EXCEPTION '% on "{{name}}" is refused: its rows are written once and never changed or removed (roadmap 1.11, D6).', TG_OP
                    USING ERRCODE = '{{RefusedSqlState}}';
            END
            $body$;
            CREATE TRIGGER "{{name}}_append_only" BEFORE UPDATE OR DELETE ON "{{name}}"
                FOR EACH ROW EXECUTE FUNCTION "{{name}}_append_only"();
            CREATE TRIGGER "{{name}}_no_truncate" BEFORE TRUNCATE ON "{{name}}"
                FOR EACH STATEMENT EXECUTE FUNCTION "{{name}}_append_only"();
            """;
    }

    /// <summary>Removes what <see cref="CreateAppendOnly"/> made for <paramref name="table"/>, for the migration's <c>Down</c>.</summary>
    public static string DropAppendOnly(string table)
    {
        var name = Checked(table);
        return $"""
            DROP TRIGGER "{name}_no_truncate" ON "{name}";
            DROP TRIGGER "{name}_append_only" ON "{name}";
            DROP FUNCTION "{name}_append_only"();
            """;
    }

    /// <summary>
    /// For a table whose rows are never deleted but whose state columns move (evidence items in PR 3a; disposition requests
    /// in PR 5a; inventories in PR 6): a row trigger refusing every <c>DELETE</c>, and a statement trigger refusing
    /// <c>TRUNCATE</c>. No <c>UPDATE</c> trigger: what of such a row may change is the save guard's to judge (owner, 9 December
    /// 2026, on #648).
    /// </summary>
    public static string CreateNeverDeleted(string table)
    {
        var name = Checked(table);
        return $$"""
            CREATE FUNCTION "{{name}}_never_deleted"() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                RAISE EXCEPTION '% on "{{name}}" is refused: its rows are never deleted (roadmap 1.11, D6).', TG_OP
                    USING ERRCODE = '{{RefusedSqlState}}';
            END
            $body$;
            CREATE TRIGGER "{{name}}_never_deleted" BEFORE DELETE ON "{{name}}"
                FOR EACH ROW EXECUTE FUNCTION "{{name}}_never_deleted"();
            CREATE TRIGGER "{{name}}_no_truncate" BEFORE TRUNCATE ON "{{name}}"
                FOR EACH STATEMENT EXECUTE FUNCTION "{{name}}_never_deleted"();
            """;
    }

    /// <summary>Removes what <see cref="CreateNeverDeleted"/> made for <paramref name="table"/>, for the migration's <c>Down</c>.</summary>
    public static string DropNeverDeleted(string table)
    {
        var name = Checked(table);
        return $"""
            DROP TRIGGER "{name}_no_truncate" ON "{name}";
            DROP TRIGGER "{name}_never_deleted" ON "{name}";
            DROP FUNCTION "{name}_never_deleted"();
            """;
    }

    /// <summary>
    /// A table name as the model names it: letters and digits, starting with a letter, short enough that the longest name made
    /// from it (<c>_never_deleted</c>) stays within PostgreSQL's 63 bytes, which would otherwise cut it silently.
    /// </summary>
    private static string Checked(string table)
    {
        const int Longest = 63 - 14;
        if (string.IsNullOrEmpty(table) || table.Length > Longest || !char.IsAsciiLetter(table[0]) || !table.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException($"Not a table name this helper writes into SQL: '{table}'.", nameof(table));
        return table;
    }
}
