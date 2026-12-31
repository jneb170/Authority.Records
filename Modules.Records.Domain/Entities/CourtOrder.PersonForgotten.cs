using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>A line of this order whose record a later order took somebody out of.</summary>
/// <param name="IsCertain">That one is the person this order is about. Otherwise it may be them, and somebody has to say.</param>
public sealed record CourtOrderPersonOut(Guid LineId, bool IsCertain);

/// <summary>What the carried-out journal says of the person of an order (<see cref="CourtOrder.PersonAsJournaled"/>).</summary>
/// <param name="JournalEntryId">The entry that says so.</param>
/// <param name="Out">The lines on whose records the person is not any more.</param>
/// <param name="InDoubt">The lines of which somebody still had to say so.</param>
/// <param name="Forgotten">How the order had ended, where the register had forgotten whom it was about; null where it still knew.</param>
public sealed record CourtOrderPersonSaid(
    Guid JournalEntryId, IReadOnlyCollection<Guid> Out, IReadOnlyCollection<Guid> InDoubt, CourtOrderEnded? Forgotten);

/// <summary>
/// What becomes of an order when a later one takes its person out of a record that stays (roadmap 1.20 PR 10c; specification 3.3, D28 and amendment B11 (4);
/// the owner's decision of 30 December 2026). It goes on restricting or sealing that record, and can still be lifted, but the register forgets whom it was about.
/// </summary>
/// <remarks>
/// <b>What stays</b> is what a lift needs: the register's own number of the order (<see cref="DisplayNumber"/>: the year and a count), its kind, the days it was
/// received, was due, was carried out and was verified, and its lines, each with its record. <b>What goes</b> is the name, the date of birth, the court and the
/// court's own number of the case (<see cref="CauseNumber"/>), with everything else that D28 takes from an order that ended.
/// </remarks>
public sealed partial class CourtOrder
{
    /// <summary>What the trail says of all of this. It does not say what changed: that would tell of the later order (D25).</summary>
    private const string KeptChanged = "what the register keeps of it changed";

    /// <summary>
    /// When the register forgot whom the order was about, while it still restricts or seals a record. Null while it knows, and for one that has no record left to
    /// lift, which is reduced instead (<see cref="IsReduced"/>).
    /// </summary>
    public DateTime? PersonForgottenAtUtc { get; private set; }

    /// <summary>The register no longer knows whom the order was about, and the order is in force or was lifted: it can still be lifted, by the register's own number.</summary>
    public bool IsPersonForgotten => PersonForgottenAtUtc is not null;

    /// <summary>
    /// The latest entry of the carried-out journal that says on which of the order's records its person is not any more, and whether the register forgot them:
    /// a restored backup that has the order from before is put right by it (D29).
    /// </summary>
    public Guid? PersonJournalEntryId { get; private set; }

    /// <summary>What the journal has to say of the order's person changed in this save, and no entry says so yet. Not stored.</summary>
    public bool PersonStateToJournal { get; private set; }

    /// <summary>The order had records, and nothing of its person is on any of them now: each was removed, or a later order took the person out of it.</summary>
    public bool HasNobodyLeft => _scopeLines.Count > 0 && _scopeLines.TrueForAll(l => l.IsEndedAsRemoved || l.IsPersonOut);

    /// <summary>
    /// A later order took the person out of the record of <paramref name="line"/>, or their name record is gone. Of an open order only one that marks its records, or
    /// lets somebody see them: nothing tells whoever works it that the person is not there, and at its end it would go on naming them. One that takes a record or a
    /// person away is told by its own steps, and is reduced at its end. Nor of a line that took somebody out itself: its own order's end empties it (D28).
    /// </summary>
    private bool CanLosePerson(CourtOrderScopeLine line) =>
        !line.IsEndedAsRemoved && !line.IsPersonOut && (CarriedOutAtUtc is null ? !IsOpen || IsToldWhileOpen : !CourtOrders.TakesAway(line.Disposition));

    /// <summary>A later order that takes its person out of a record tells this one while it is still open: none of its own steps would.</summary>
    private bool IsToldWhileOpen => MarksRecords || IsInspection;

    /// <summary>
    /// Whom the open order, or this line of it, is about was corrected. That a later order took them out was said of whoever it named before, so it is not certain
    /// any more of whom it names now: somebody has to look, or the register would forget the wrong person.
    /// </summary>
    private void PersonCorrected(IEnumerable<CourtOrderScopeLine> lines)
    {
        foreach (var line in lines.Where(l => l.IsPersonOut).ToList())
        {
            line.PersonDoubted();
            PersonStateToJournal = true;
        }
    }

    /// <summary>
    /// The order was closed by hand, and a later order had taken its person out of each of its records while it was open: it is not one that the register has to go on
    /// knowing whom it was about. The caller saves with the journal, as whoever verifies one.
    /// </summary>
    public void ForgetOnceClosed(bool keepsCourtReference, Guid byUserId, DateTime nowUtc)
    {
        if (!IsOpen && !IsReduced)
            ForgetWhereNobodyIsLeft(keepsCourtReference, byUserId, nowUtc);
    }

    private bool LosePerson(CourtOrderScopeLine line, bool isCertain)
    {
        if (!CanLosePerson(line) || (!isCertain && line.IsPersonInDoubt))
            return false;
        if (isCertain)
            line.PersonOut(keepName: CarriedOutAtUtc is null);
        else
            line.PersonDoubted();
        return PersonStateToJournal = true;
    }

    /// <summary>
    /// What the line kept of these names (B7) is given up: their numbers were emptied because of what the record said of them, and a later order took them out of
    /// it. What it keeps of anybody else on the record stays, and goes back at the lift. No answer of an order in force shows these values, so its version stays.
    /// </summary>
    public void GiveUpNameFields(Guid lineId, IReadOnlySet<Guid> names) => _scopeLines.Single(l => l.Id == lineId).GiveUp(names);

    /// <summary>
    /// Somebody looked at the record of a line of which the system could not tell whether the order's own person was taken out of it, and says whether they are
    /// still on it.
    /// </summary>
    /// <param name="stillOnRecord">The person the order is about is on the record: the order goes on knowing them.</param>
    /// <remarks>
    /// That they are still there changes nothing that anybody reads: only the journal has it, as it has the doubt, and neither the version nor the trail moves (D25). An
    /// order that is reduced can be waiting for it too, on a record it let the agency keep.
    /// </remarks>
    public void SettlePerson(Guid lineId, bool stillOnRecord, bool keepsCourtReference, Guid byUserId, DateTime nowUtc)
    {
        if (_scopeLines.Find(l => l.Id == lineId) is not { IsPersonInDoubt: true } line)
            throw new DomainException(CourtOrders.PersonCode, "There is nothing to check about the person on this record.");
        PersonStateToJournal = true;
        if (stillOnRecord)
        {
            line.PersonStillOn();
            return;
        }
        line.PersonOut(keepName: CarriedOutAtUtc is null);
        MarkContentChanged();
        AddDomainEvent(Changed(KeptChanged));
        ForgetWhereNobodyIsLeft(keepsCourtReference, byUserId, nowUtc);
    }

    /// <summary>
    /// Forgets the person where none of the order's records has them any more. One that restricts or seals a record that stays keeps what a lift needs
    /// (<see cref="ForgetWhom"/>); any other is reduced (D28), since nothing can be done with it again: one left with no record, one that let somebody look at the
    /// person's records, and one that was withdrawn. An order that was carried out and is not verified waits: the letter it still owes needs the name and the court.
    /// </summary>
    private void ForgetWhereNobodyIsLeft(bool keepsCourtReference, Guid? byUserId, DateTime nowUtc)
    {
        if (IsReduced)
        {
            ForgetAuthority();
            ForgetRetentionOfThoseOut();
            return;
        }
        if (!HasNobodyLeft)
            return;
        // What was asked for can no longer be done, and what the journal says of a lift has no record to be done to.
        if (HasNoRecordLeft && !IsLifted)
            Lift = null;
        // There is nothing of the person left to show (B12), as when the seal comes off the last record it lists, whether or not it was opened (SealLifted).
        if (IsInspection && IsOpen)
            CloseAs(Status == CourtOrders.CarriedOut ? CourtOrders.Verified : CourtOrders.Withdrawn, null, byUserId, nowUtc);
        if (Status == CourtOrders.Verified && MarksRecords && !HasNoRecordLeft)
            ForgetWhom(keepsCourtReference, nowUtc);
        else if (Status is CourtOrders.Verified or CourtOrders.Withdrawn)
            Reduce(CourtOrderReduction.Of(keepsCourtReference));
    }

    /// <summary>
    /// The register forgets whom the order was about, and the order stays in force. Everything that <see cref="Reduce"/> takes goes, but for what the lift needs:
    /// each line keeps its record, with its number, and what it did; the law the order rests on stays for the prints of those records; and what was typed for a
    /// lift that waits stays until somebody has confirmed it.
    /// </summary>
    private void ForgetWhom(bool keepsCourtReference, DateTime nowUtc)
    {
        if (IsPersonForgotten)
            return;
        ForgetSubject(keepsCourtReference);
        _setAsides.Clear();
        foreach (var line in _scopeLines)
            line.ForgetTyped();
        PersonForgottenAtUtc = nowUtc;
        PersonStateToJournal = true;
        ForgetLiftAuthority();
        MarkContentChanged();
    }

    /// <summary>
    /// A record that an order let the agency keep stays on the order whole once it is reduced (D28), with what was typed of the retention. Not once a later order has taken
    /// the person out of that record too.
    /// </summary>
    private void ForgetRetentionOfThoseOut()
    {
        if (IsReduced)
            _scopeLines.FindAll(l => l.IsPersonOut && l.Disposition == CourtOrders.Retain).ForEach(l => l.ForgetRetention());
    }

    /// <summary>What was typed for a lift cites a court's paper about the person. Once it is confirmed nobody compares it any more, so it goes (D28).</summary>
    private void ForgetLiftAuthority()
    {
        if (IsPersonForgotten && IsLifted)
            Lift!.Reduce();
    }

    /// <summary>The carried-out journal says this in this entry: named with the change, in its save, so that an entry no order names is known for an attempt that was undone.</summary>
    public void PersonStateSaidBy(Guid journalEntryId)
    {
        if (!PersonStateToJournal || journalEntryId == Guid.Empty)
            throw new InvalidOperationException("Nothing about the order's person changed.");
        (PersonJournalEntryId, PersonStateToJournal) = (journalEntryId, false);
    }

    /// <summary>
    /// A restored backup has the order as it was before a later one took its person out of a record, and the carried-out journal says what became of it (D29).
    /// The caller first ends the lines whose record is gone, as the removal did.
    /// </summary>
    /// <returns>Whether the order says less than it did. That somebody still has to look at a record is for the journal alone, as when it was first so (D25).</returns>
    public bool PersonAsJournaled(CourtOrderPersonSaid said, bool keepsCourtReference, DateTime nowUtc)
    {
        // An open order that marks records, or lets somebody see them, can have lost its person; it has forgotten nobody yet.
        if ((CarriedOutAtUtc is null && IsOpen && !(IsToldWhileOpen && said.Forgotten is null)) || IsFinishedBySystem)
            throw new InvalidOperationException("The order is not one whose person a later order can have taken out of a record.");
        var saysLess = false;
        foreach (var line in _scopeLines.Where(l => !l.IsEndedAsRemoved))
            if (said.Out.Contains(line.Id))
            {
                saysLess |= !line.IsPersonOut;
                line.PersonOut(keepName: CarriedOutAtUtc is null);
            }
            // The entry is the last word: an order that was corrected to somebody else since (PersonCorrected) is not about whoever the backup has as gone.
            else if (said.InDoubt.Contains(line.Id))
                line.PersonDoubted();
            else if (line.PersonGone is not null)
                line.PersonStillOn();
        // One whose every record went since is reduced by the entry that says so (EndAgain).
        if (said.Forgotten is { } ended && !IsReduced && !HasNoRecordLeft)
        {
            if (!MarksRecords || !HasNobodyLeft || ended.Status != CourtOrders.Verified)
                throw new InvalidOperationException("The order still has a record that the person is on.");
            if (Status == CourtOrders.CarriedOut)
                (Status, ClosedAtUtc, ClosedByUserId) = (CourtOrders.Verified, ended.AtUtc, ended.ByUserId);
            SetLettersAsJournaled(ended);
            ReceivedOn = ended.ReceivedOn ?? ReceivedOn;
            saysLess |= !IsPersonForgotten;
            ForgetWhom(keepsCourtReference, nowUtc);
            // A removal done again before this can have forgotten them by the setting the backup has: the journal says what was kept.
            if (!keepsCourtReference && (Court ?? CauseNumber) is not null)
            {
                (Court, CauseNumber) = (null, null);
                saysLess = true;
            }
        }
        PersonStateToJournal = true;
        PersonStateSaidBy(said.JournalEntryId);
        if (!saysLess)
            return false;
        ForgetRetentionOfThoseOut();
        MarkContentChanged();
        AddDomainEvent(Changed(KeptChanged));
        return true;
    }

    /// <summary>Refuses the list of the copies that left once it went with the person (D28): an empty one would say that nothing left.</summary>
    public void EnsureCopiesListed()
    {
        EnsureNotReduced();
        if (IsPersonForgotten)
            throw new DomainException(CourtOrders.ReducedCode,
                "The register no longer keeps whom this order was about, nor the list of the copies that left. The order can still be lifted.");
    }

    /// <summary>Refuses what can only be made of an order whose person the register knows.</summary>
    private void EnsurePersonKnown()
    {
        if (IsPersonForgotten)
            throw new DomainException(CourtOrders.ReducedCode,
                "The register no longer keeps whom this order was about, so no letter or certificate can be made of it. It can still be lifted.");
    }
}
