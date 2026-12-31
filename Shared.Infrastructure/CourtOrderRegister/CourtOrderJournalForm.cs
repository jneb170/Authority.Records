using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Attachments;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// What a line of the carried-out journal can say (roadmap 1.20 PR 4c, D29). An order is refused whose removal could not be read
/// back, and the check after a restore deletes nothing on the word of an entry that says anything else: such a one was written by
/// another version, or not by this system.
/// </summary>
internal static class CourtOrderJournalForm
{
    /// <summary>The tables with a rule of their own (A1, A2) of which a removal deletes whole rows; in the others of those rules it edits.</summary>
    private static readonly HashSet<string> OfOwnRules =
        ["PreparedPublicOutputs", "PreparedPublicOutputDecisions", "IssuedPublicOutputFiles", "NibrsSubmissionResults",
            "ReleaseRequests", "ReleaseRequestEntries", "ReleaseLetters", "ReleaseLetterFiles", // a request the person made themselves (D23), with its letters
            "ReleaseFeeStatements", "ReleaseFeeLines", "ReleasePayments"]; // and what it cost

    /// <summary>Whether this version writes such content and can do again what it says.</summary>
    public static bool IsKnown(string disposition, CourtOrderJournalContent content, CourtOrderTables tables) =>
        disposition == CourtOrderJournalEntry.PersonOut ? IsPerson(content)
        : content.Person is not null ? false
        : disposition == CourtOrderJournalEntry.Reduced ? IsReduction(content)
        : content.Reduction is not null ? false
        : disposition == CourtOrders.Seal ? IsSeal(content, tables)
        : IsOfMark(disposition) ? IsMark(disposition, content)
        : IsRemoval(disposition, content, tables);

    /// <summary>An entry of one that marks a record, or takes the marks off, and takes nothing (PR 6b); the lift of an order that sealed is one too (PR 7b-2).</summary>
    public static bool IsOfMark(string disposition) => disposition is CourtOrders.Restrict or CourtOrderJournalEntry.Lifted;

    /// <summary>
    /// An order that ended as one that is reduced can (D28): with its number and kind, what it ended as, and letters as they are recorded, and nothing that went.
    /// An order of any kind can be left with no record and be reduced once it is verified (B11 (4)), or once it was withdrawn (PR 10c); of one that found no records,
    /// only an order that asks for one of those that forget the person then.
    /// </summary>
    private static bool IsReduction(CourtOrderJournalContent content) =>
        content is
        {
            RecordType: AuditSubjects.CourtOrder, Mark: null, Texts: null, Identity: null, Rows.Count: 0, Emptied.Count: 0, Files.Count: 0,
            Reduction: { } said,
        }
        && content.RecordId != Guid.Empty
        && IsEnd(said);

    /// <summary>
    /// What became of the person of an order that was carried out: lines of it, each said once, and where the register forgot them, an order that restricts or seals
    /// and was verified.
    /// </summary>
    private static bool IsPerson(CourtOrderJournalContent content) =>
        content is
        {
            RecordType: AuditSubjects.CourtOrder, Mark: null, Texts: null, Identity: null, Reduction: null, Rows.Count: 0, Emptied.Count: 0, Files.Count: 0,
            Person: { KindCode: { } kind, Out: { } gone, InDoubt: { } inDoubt } said,
        }
        && content.RecordId != Guid.Empty
        && CourtOrderKinds.FindAny(kind)?.Effect is { } effect
        && gone.Concat(inDoubt).Distinct().Count() == gone.Count + inDoubt.Count
        && (said.Forgotten is not { } end
            || (effect is CourtOrders.Restrict or CourtOrders.Seal && inDoubt.Count == 0 && gone.Count > 0 && end.Status == CourtOrders.Verified && end.KindCode == kind && IsEnd(end)));

    private static bool IsEnd(CourtOrderJournalReduction said) =>
        said is { Year: > 0, Number: > 0, KindCode: { } kind, Status: { } status, Letters: { } letters, Lines: { } lines }
        && said.EndedAtUtc != default
        && CourtOrderKinds.FindAny(kind)?.Effect is { } effect
        && (status is CourtOrders.Verified or CourtOrders.Withdrawn || CourtOrders.ForgetsPerson(effect, status))
        && letters.All(l => l is { Kind: { } letter, Method: { } method } && CourtOrders.LetterKinds.Contains(letter) && CourtOrders.Methods.Contains(method))
        && letters.DistinctBy(l => l.Kind).Count() == letters.Count
        && (status == CourtOrders.Verified || lines.Count == 0)
        && (said.OfRetainedLineId is not { } line || (line != Guid.Empty && effect == CourtOrders.Remove));

    /// <summary>
    /// The entry is of an order that seals, by its kind: a line that sealed, or the order's lift. The check after a restore seals again by the one and
    /// never lifts by the other (B6).
    /// </summary>
    public static bool IsOfSealingOrder(CourtOrderJournalContent content) =>
        content.Mark is { KindCode: { } kind } && CourtOrderKinds.FindAny(kind)?.Effect == CourtOrders.Seal;

    /// <summary>
    /// The entry is of an order to destroy, by its kind. In the seal's form it is the line of a record retained and closed (D16), and as a lift the end of
    /// such a line: the check after a restore seals again by the one and never takes a seal off by the other (B6).
    /// </summary>
    public static bool IsOfRetainedLine(CourtOrderJournalContent content) =>
        content.Mark is { KindCode: { } kind } && CourtOrderKinds.FindAny(kind)?.Effect == CourtOrders.Remove;

    /// <summary>
    /// It names a record that such an order can mark, or an order that was lifted, with the order's number and kind, and says that nothing went. The order
    /// that was lifted is one of nondisclosure, or one that sealed.
    /// </summary>
    private static bool IsMark(string disposition, CourtOrderJournalContent content) =>
        content is { Mark: { Year: > 0, Number: > 0, KindCode: { } kind } mark, Texts: null, Identity: null, Rows.Count: 0, Emptied.Count: 0, Files.Count: 0 }
        && content.RecordId != Guid.Empty
        && CourtOrderKinds.FindAny(kind)?.Effect is { } effect
        && (disposition == CourtOrderJournalEntry.Lifted
            // Of an order of nondisclosure or one that sealed, the order's lift; of an order to destroy, the end of a retained line as lifted (PR 7b-3).
            ? effect is CourtOrders.Restrict or CourtOrders.Seal or CourtOrders.Remove && content.RecordType == AuditSubjects.CourtOrder && mark.PersonNameId is null
            : effect == CourtOrders.Restrict
              && CourtOrders.AllowedDispositions(CourtOrders.Restrict, content.RecordType, returnOnly: false).Contains(disposition)
              && CourtOrders.NeedsPerson(disposition, content.RecordType) == mark.PersonNameId is not null);

    /// <summary>
    /// A line that sealed (PR 7b-1b, B6): it names a record that an order to seal can seal, with the order's number and kind, says that nothing went, and
    /// of what it emptied only fields of name records that a seal can empty (B7), never what they held. So is the line of a record that an order to destroy
    /// lets the agency keep closed (D16, PR 7b-3): the same form, under an order whose kind removes, of a record such an order can retain.
    /// </summary>
    private static bool IsSeal(CourtOrderJournalContent content, CourtOrderTables tables) =>
        content is { Mark: { Year: > 0, Number: > 0, KindCode: not null, PersonNameId: null }, Texts: null, Identity: null, Rows.Count: 0, Files.Count: 0 }
        && content.RecordId != Guid.Empty
        && (IsOfSealingOrder(content)
            ? CourtOrders.AllowedDispositions(CourtOrders.Seal, content.RecordType, returnOnly: false).Contains(CourtOrders.Seal)
            : IsOfRetainedLine(content) && CourtOrders.AllowedDispositions(CourtOrders.Remove, content.RecordType, returnOnly: false).Contains(CourtOrders.Retain))
        && content.Emptied.All(e => IsEmptied(e) && e!.Table == "Names" && NameFieldOf(tables, e.Column) is not null);

    /// <summary>Which of a name's own fields a column of the name records is (<see cref="CourtOrders.NameFields"/>); null for any other column.</summary>
    public static string? NameFieldOf(CourtOrderTables tables, string column) =>
        tables.Find("Names") is { } names ? CourtOrders.NameFields.FirstOrDefault(f => names.Column(f) == column) : null;

    private static bool IsRemoval(string disposition, CourtOrderJournalContent content, CourtOrderTables tables) =>
        CourtOrderRemoval.FindTableOf(content.RecordType) is { } subject
        && disposition switch
        {
            CourtOrders.Remove => content.Rows.TryGetValue(subject, out var own) && own?.Contains(content.RecordId.ToString("D")) == true,
            // The record stays, and so does every other whole record (D14).
            CourtOrders.Obliterate => content.RecordType is CourtOrders.IncidentRecord or CourtOrders.CaseRecord
                                      && !content.Rows.Keys.Any(CourtOrderRemoval.SubjectTables.Contains),
            // So does one that named the wrong person (D17).
            CourtOrders.ReIdentify => content.RecordType != CourtOrders.NameRecord && !content.Rows.Keys.Any(CourtOrderRemoval.SubjectTables.Contains),
            _ => false,
        }
        && (disposition == CourtOrders.ReIdentify ? IsIdentity(content) : content.Identity is null)
        && content.Rows.All(t => t.Value is not null && t.Value.All(row => IsRowOf(tables, t.Key, row)))
        && content.Emptied.All(IsEmptied)
        && content.Files.All(IsFile)
        && (content.Texts is null || content.Texts.All(text => IsText(tables, text))
            && content.Texts.DistinctBy(text => (text.Table, text.Column, Guid.Parse(text.Id))).Count() == content.Texts.Count);

    /// <summary>A basis there is, and rows of tables whose rows can go to somebody else, where there is somebody: of those the line took.</summary>
    private static bool IsIdentity(CourtOrderJournalContent content) =>
        content.Identity is { Basis: { } basis, Moved: { } moved } identity
        && CourtOrders.IdentityBases.Contains(basis)
        && (identity.SubstituteNameId is { } name ? name != Guid.Empty : moved.Count == 0)
        && moved.All(t => t.Value is not null && CanMove(t.Key) && content.Rows.TryGetValue(t.Key, out var gone) && t.Value.All(row => Guid.TryParse(row, out _) && gone.Contains(row)));

    private static bool IsEmptied(CourtOrderJournalEmptied? emptied) =>
        emptied is { Table: not null, Column: not null, Ids: { } ids } && ids.All(id => Guid.TryParse(id, out _));

    private static bool CanMove(string table) =>
        table is "NameInvolvements" or "IncidentOffenders" or "IncidentVictims"
        || CourtOrderStoreCatalog.Find(table)?.Class == CourtOrderStoreClass.SourcedDetail;

    /// <summary>A free text of the catalog, in a row with an id, with spans and a digest that can be read.</summary>
    private static bool IsText(CourtOrderTables tables, CourtOrderJournalText? text) =>
        text is { Table: not null, Column: not null, Spans: not null, Digest.Length: 64 }
        && Guid.TryParse(text.Id, out _)
        && tables.Find(text.Table) is { HasOwnId: true } table
        && (!table.Fixed.Contains(text.Column) || text.Spans.Length == 0)
        && CourtOrderStoreCatalog.Find(text.Table) is { } store
        && store.FreeText.SelectMany(table.Columns).Contains(text.Column)
        && CourtOrderTexts.Read(text.Spans) is not null;

    /// <summary>
    /// A row of a table that a removal deletes from: its id, or where the table's rows have none, the id in a column by which they
    /// go with another.
    /// </summary>
    private static bool IsRowOf(CourtOrderTables tables, string name, string? row)
    {
        if (row is null || tables.Find(name) is not { } table || CourtOrderStoreCatalog.Find(name) is not { } store || !IsDeletedFrom(store))
            return false;
        try
        {
            return CourtOrderJournaledLine.Read(name, row).Column is { } column
                ? !table.HasOwnId && store.Keys.Any(k => k.Rule == CourtOrderKeyRule.GoesWith && table.Column(k.Column) == column)
                : table.HasOwnId;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsDeletedFrom(CourtOrderStore store) =>
        OfOwnRules.Contains(store.Table)
        || CourtOrderStoreRules.For(store, CourtOrders.Remove)
            is CourtOrderStoreEffect.Deleted or CourtOrderStoreEffect.DeletedWithLastLink or CourtOrderStoreEffect.Searched;

    private static bool IsFile(CourtOrderJournalFile? file) => file switch
    {
        { Store: CourtOrderPendingFile.MugshotStore } => !string.IsNullOrWhiteSpace(file.Key),
        { Store: CourtOrderPendingFile.RecordFileStore } => RecordFileKeys.IsWellFormed(file.Key),
        _ => false,
    };
}
