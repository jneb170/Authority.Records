using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>A record that is gone, by its type and internal id, and what the removal found of it just before.</summary>
/// <param name="WasRestricted">Not everyone could open it, or it was not there any more to be asked.</param>
/// <param name="WasSealed">It was under a court's seal.</param>
public sealed record CourtOrderGoneRecord(string RecordType, Guid RecordId, bool WasRestricted, bool WasSealed);

/// <summary>
/// What becomes of an order when another one removes a record that it names (roadmap 1.20 PR 10b; specification 3.3, amendment B11 (4)). An order that sealed
/// or restricted its records, and one that keeps a record closed, is never reduced as an order to destroy is, so it would go on naming the person, and what
/// the agency was told to destroy, for good.
/// </summary>
public sealed partial class CourtOrder
{
    /// <summary>The order had records, and another order removed every one of them: it does nothing any more, and there is nothing left to lift.</summary>
    public bool HasNoRecordLeft => _scopeLines.Count > 0 && _scopeLines.TrueForAll(l => l.IsEndedAsRemoved);

    /// <summary>
    /// The lines that <see cref="RecordsRemovedElsewhere"/> ends when these records are gone. What such a line keeps of a name (B7) is given up before it is
    /// ended (<see cref="GiveUpNameFields"/>), once whoever still seals a record of that name has it.
    /// </summary>
    public IReadOnlyList<CourtOrderScopeLine> LinesEndedWith(IReadOnlyCollection<CourtOrderGoneRecord> records) =>
        IsFinishedBySystem || CarriedOutAtUtc is null ? [] : _scopeLines.FindAll(l => records.Any(r => r.RecordType == l.RecordType && r.RecordId == l.RecordId) && CanEndAsRemoved(l));

    /// <summary>
    /// The record of <paramref name="lineId"/> is gone, and what the line kept of a name has gone to another order that still seals a record of that name, or
    /// goes: it is never put back on the name, as at a lift.
    /// </summary>
    public void GiveUpNameFields(Guid lineId) => _scopeLines.Single(l => l.Id == lineId).GiveBack();

    /// <summary>Not one that took a person out of its record: its own order's end empties it (D28).</summary>
    private static bool CanEndAsRemoved(CourtOrderScopeLine line) => !line.IsEndedAsRemoved && !CourtOrders.TakesAway(line.Disposition);

    /// <summary>
    /// The name record of whom the line concerns, on a record that stays, is one of <paramref name="gone"/>: nobody is on that record under it any more.
    /// </summary>
    private bool NamesPersonOf(CourtOrderScopeLine line, IReadOnlyDictionary<(string, Guid), CourtOrderGoneRecord> gone) =>
        line.PersonNameId is { } person && gone.ContainsKey((CourtOrders.NameRecord, person)) && CanLosePerson(line);

    /// <summary>
    /// Another order removed records of the agency. Each line of this one that names such a record, and did not itself take a person out of it, ends as removed and is
    /// emptied: it keeps the record's type and internal id, which the carried-out journal is compared with, and what was done. So is a line of an order that
    /// ended without being carried out, of which nothing was done that could end. What was set aside of such a record goes. An order that is left with no record
    /// forgets its person as an order to destroy does (D28), at once where somebody had verified it, and otherwise when somebody does: the letter it still owes needs
    /// the name and the court. A line whose own record stays, a shared report among them, loses the person when their name record went, or when the later order took
    /// them out of that record (<paramref name="people"/>), and the order goes on: it still marks or seals that record. Once none of its records has the person any
    /// more, the register forgets whom it was about, by the same rule (PR 10c).
    /// </summary>
    /// <remarks>
    /// An open order that was not carried out keeps its lines: whoever carries it out is told that the record is gone, and takes the line off. So does one that the
    /// system is finishing after a restored backup, which is compared line by line with the journal. An open order that marks its records is still told that
    /// <paramref name="people"/> are gone from a record that stays, since nothing tells whoever carries it out.
    /// </remarks>
    /// <param name="keepsCourtReference">The agency keeps the court and the cause number of an order that is reduced.</param>
    /// <param name="byUserId">Who carried the other order out; null for the check after a restore. Only an inspection order that closes says so.</param>
    /// <param name="people">The lines of this order on whose record, which stays, the other order's person was; null for the check after a restore, which goes by the journal.</param>
    /// <returns>Whether anything of the order changed.</returns>
    public bool RecordsRemovedElsewhere(
        IReadOnlyCollection<CourtOrderGoneRecord> records, bool keepsCourtReference, Guid? byUserId, DateTime nowUtc, IReadOnlyCollection<CourtOrderPersonOut>? people = null)
    {
        if (IsFinishedBySystem)
            return false;
        var gone = records.ToDictionary(r => (r.RecordType, r.RecordId));
        var removed = _setAsides.RemoveAll(a => gone.ContainsKey((a.RecordType, a.RecordId))) > 0;
        var (lostPerson, inDoubt) = (false, false);
        foreach (var line in _scopeLines)
        {
            // An open order keeps the id: a later order that takes the person off a record says so of the line by itself.
            if ((CarriedOutAtUtc is not null || !IsOpen) && NamesPersonOf(line, gone))
                removed |= LosePerson(line, isCertain: true);
            if (!gone.TryGetValue((line.RecordType, line.RecordId), out var record))
            {
                if (people?.FirstOrDefault(p => p.LineId == line.Id) is not { } person || !LosePerson(line, person.IsCertain))
                    continue;
                lostPerson |= person.IsCertain;
                inDoubt |= !person.IsCertain;
            }
            else if (CarriedOutAtUtc is null)
            {
                removed |= !IsOpen && line.Empty();
                // Nothing was done of such an order that could end, so the line says that nobody is left on its record as one does whose record stays. An open one
                // keeps the line as it is, for whoever carries it out to take off.
                removed |= !IsOpen && LosePerson(line, isCertain: true);
            }
            else if (CanEndAsRemoved(line))
            {
                line.EndAsRemoved(record.WasRestricted, record.WasSealed, nowUtc);
                removed = true;
            }
        }
        // That somebody has to look is told to those alone who may be asked. The trail and the version are open to others, and would tell them that something happened to
        // the person of this order, and when (D25).
        if (!removed && !lostPerson)
            return inDoubt;
        MarkContentChanged();
        AddDomainEvent(Changed(removed ? "a record it named was removed" : KeptChanged));
        ForgetWhereNobodyIsLeft(keepsCourtReference, byUserId, nowUtc);
        return true;
    }
}
