using Modules.Records.Domain.Common;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>What carrying out a disposition does to a table (decision D22).</summary>
public enum CourtOrderStoreEffect
{
    /// <summary>Nothing in it can be the record's: untouched.</summary>
    LeftAlone,

    /// <summary>The rows its <see cref="CourtOrderStore.Keys"/> reach are deleted.</summary>
    Deleted,

    /// <summary>A row is deleted when the last row that links to it is.</summary>
    DeletedWithLastLink,

    /// <summary>The rows whose content names a removed row are found by searching it, and deleted.</summary>
    Searched,

    /// <summary>What was reported to the state: emptied of the removed record, by its own rule (A1).</summary>
    StateReports,

    /// <summary>The blotters: emptied of the removed record, by their own rule (A2).</summary>
    PublicOutputs,

    /// <summary>The row stays; what points at a removed record in it is emptied, and what it says in prose waits for a review.</summary>
    Stays,

    /// <summary>
    /// The audit trail: its rows stay, with who did what kind of thing and when, and what they say of the record is replaced
    /// (<c>IAuditTombstones</c>).
    /// </summary>
    Emptied,

    /// <summary>The mark on the record itself is put here (PR 6b, D15). Every other table is left alone.</summary>
    Marked,

    /// <summary>It can hold the record and is not reached: counted, and named on the certificate as not cleared (D27).</summary>
    NotCleared,
}

/// <summary>
/// The rule of every table for every disposition (D22). Pure: the walk asks here and nowhere else, and a table with no rule
/// stops the order (D31), so a table added later is never skipped in silence.
/// </summary>
public static class CourtOrderStoreRules
{
    /// <summary>The table of the marks records carry (<see cref="Domain.Entities.RestrictedRecord"/>).</summary>
    public const string RestrictionMarks = "RestrictedRecords";

    /// <summary>
    /// Of a name record, the rows that say for whom it is closed, by the mark it keeps from a record that is gone (<see cref="Domain.Entities.RestrictedRecord.NameStillClosed"/>)
    /// or by the records it is on. They go with the name record, and no order counts them as found: whoever prints the certificate reads the name as any other once a
    /// live record opens it, and the count would tell them that a closed one stands behind it (PR 7b-4).
    /// </summary>
    public static bool SaysForWhomANameIsClosed(string table) => table is RestrictionMarks or "JuvenileOnlyNameRecords";

    /// <summary>
    /// What an order that seals a record decided of the fields of a name on it, and keeps of them (B7). It goes with the name record, whichever order's line holds it, and no
    /// order counts it: only a custodian finds that other order (D21), and it can be another agency's.
    /// </summary>
    public static bool SaysThereIsAnotherOrder(string table) => table == "CourtOrderLineNameFields";

    /// <summary>
    /// The lists that people have of the records they changed, pinned or opened. A row says in which agency somebody worked with the record: nothing that agency keeps
    /// on it, so it goes with a record the agencies share whoever's order removes it, and that order is not told of another agency's.
    /// </summary>
    public static readonly IReadOnlyList<string> ListsOfPeople = ["UserRecordChanges", "PinnedRecords", "RecentRecords"];

    /// <summary>
    /// Whether the agency in a row that goes with a record is the one the row belongs to, for which another agency's order waits: a file, a print, an entry of its own.
    /// Not so of a name record and its read model, which are the jurisdiction's and say who entered them; of the marks that say for whom a name is closed, which say
    /// whose record closed it or is gone; and of a past value of a name, which is the record's whoever ended it (roadmap 1.29).
    /// </summary>
    public static bool SaysWhoseRowItIs(string table, string agencyColumn) =>
        agencyColumn switch
        {
            "AgencyId" => table is not ("Names" or "NameReadModels") && !SaysForWhomANameIsClosed(table),
            "RecordedByAgencyId" => table != "IndexFacts",
            _ => true,
        };

    /// <summary>The table of the name records: one stays in use when a record it is on is sealed, less what a custodian decided it does not keep (B7).</summary>
    public const string NamesOfSealedRecords = "Names";

    /// <summary>
    /// The table of who is on a report and in which role. The same person can stay on one that they are taken out of, as its victim or a witness (D14): those
    /// entries are counted as found and not cleared.
    /// </summary>
    public const string PeopleOnReports = "NameInvolvements";

    /// <summary>What the disposition does to the table, or null when no rule is written for it: the order is refused.</summary>
    /// <param name="retainClosed">For <see cref="CourtOrders.Retain"/>: the record is kept closed rather than in ordinary use.</param>
    public static CourtOrderStoreEffect? For(CourtOrderStore store, string disposition, bool? retainClosed = false) =>
        disposition switch
        {
            CourtOrders.Remove => OfRemove(store),
            // The person is taken out of a record that stays (D14, D17): what goes, goes as with a removed record, and no whole record does. What a
            // mistaken identity moves to somebody else goes as well, and is there again under them as a row of its own.
            CourtOrders.Obliterate or CourtOrders.ReIdentify => store.Class == CourtOrderStoreClass.Subject ? CourtOrderStoreEffect.Stays : OfRemove(store),
            // Nothing goes and nothing is changed but the mark, which every copy of the record is read through (D14 of 1.3).
            CourtOrders.Restrict => store.Table == RestrictionMarks ? CourtOrderStoreEffect.Marked : CourtOrderStoreEffect.LeftAlone,
            CourtOrders.Retain when retainClosed == false => CourtOrderStoreEffect.LeftAlone,
            // A seal marks the record as well (D18), and empties, on the name records that stay in use, the fields a custodian decided they do not keep
            // (B7): the journal says which. Nothing goes. A record retained and closed is sealed the same way (D16, PR 7b-3).
            CourtOrders.Seal or CourtOrders.Retain => store.Table == RestrictionMarks ? CourtOrderStoreEffect.Marked
                : store.Table == NamesOfSealedRecords ? CourtOrderStoreEffect.Stays
                : CourtOrderStoreEffect.LeftAlone,
            // The court's order does not reach the record (B15 b, e): the line says so, and nothing is written.
            CourtOrders.Exempt => CourtOrderStoreEffect.LeftAlone,
            _ => null,
        };

    /// <summary>True when a line with this disposition can be carried out at all.</summary>
    public static bool IsBuilt(string disposition, bool? retainClosed) =>
        CourtOrders.TakesAway(disposition) || disposition is CourtOrders.Restrict or CourtOrders.Seal or CourtOrders.Exempt
        || (disposition == CourtOrders.Retain && retainClosed is not null);

    private static CourtOrderStoreEffect? OfRemove(CourtOrderStore store)
    {
        if (store.OwnRule is { } own)
            return own;
        var follows = store.Keys.Any(k => k.Rule == CourtOrderKeyRule.GoesWith);
        return store.Class switch
        {
            CourtOrderStoreClass.Subject => CourtOrderStoreEffect.Deleted,
            CourtOrderStoreClass.PartOf or CourtOrderStoreClass.Link or CourtOrderStoreClass.Shared or CourtOrderStoreClass.Copy
                or CourtOrderStoreClass.Log or CourtOrderStoreClass.Sent or CourtOrderStoreClass.SourcedDetail =>
                follows ? CourtOrderStoreEffect.Deleted : null,
            // A row of one of these can still be a removed record's (a field contact's link to it): its keys say so.
            CourtOrderStoreClass.Index or CourtOrderStoreClass.OtherRecord =>
                follows ? CourtOrderStoreEffect.Deleted : CourtOrderStoreEffect.Stays,
            CourtOrderStoreClass.Register => CourtOrderStoreEffect.Stays,
            CourtOrderStoreClass.NoPersonData => CourtOrderStoreEffect.LeftAlone,
            _ => null,
        };
    }
}
