using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A record that an order to destroy lets the agency keep, closed to ordinary use (roadmap 1.20 PR 7b-3; specification 3.3, D16 and amendment B3). Its line is
/// carried out with the others of its order and seals its record; it says what lifts the retention and when a custodian of records looks at it again;
/// and it ends in a recorded step that one person asks for and a second confirms (D32). "Ended as lifted" takes the seal off. A record that has to go in
/// the end is a removal with everything a removal owes: an order of its own in the register, logged from the line (PR 7b-4, <see cref="OfRetainedLineId"/>).
/// Carrying that one out ends the line.
/// </summary>
public sealed partial class CourtOrder
{
    /// <summary>The order lets the agency keep a record closed: carrying it out seals that record, so the whole order waits for a custodian of records (B15 j).</summary>
    public bool HasClosedRetainedLine => _scopeLines.Any(l => l.IsRetainedClosed);

    /// <summary>
    /// Whether <paramref name="line"/> of this order holds the court's seal on its record now (B11): a line that seals, of an order that seals, carried out
    /// and not lifted; or a record retained and closed whose line was carried out and has not ended. While one holder is left, the seal stays on the record.
    /// A line whose record another order removed holds none.
    /// </summary>
    public bool HoldsSeal(CourtOrderScopeLine line) =>
        CarriedOutAtUtc is not null
        && (line.Disposition == CourtOrders.Seal ? Effect == CourtOrders.Seal && !IsLifted && !line.IsEndedAsRemoved : line.KeepsClosed);

    /// <summary>
    /// The line of an earlier order of the register that kept a record closed, where this order was logged to destroy that record (PR 7b-4, B3 (4)). It is
    /// what makes this order a custodian's of records alone from its logging and for good, also once it is withdrawn or reduced: it says that the agency
    /// still had a record a court had ordered away. Never changed, and it names no order: a restored backup can bring this one back without that one.
    /// </summary>
    public Guid? OfRetainedLineId { get; private set; }

    /// <summary>
    /// Refuses an order to destroy the record of a line that does not keep it closed any more, whose end is already asked for, or that ended before a
    /// backup was restored (PR 7b-4). A line whose person a later order took out has nothing of the person left to destroy: it ends as lifted.
    /// </summary>
    public void EnsureRetainedLineCanBeRemoved(Guid lineId)
    {
        var line = KeptClosed(lineId);
        if (line.EndAskedAtUtc is not null || line.IsEndToRepeat)
            throw new DomainException("court-order.status",
                "The end of this line, which puts the record back into ordinary use, waits for a custodian of records. Take it back first, or confirm it.");
        if (line.IsPersonOut)
            throw new DomainException(CourtOrders.RetainedLineCode,
                "A later order took the person out of this record, so nothing of the person is left in it to destroy. End the line, and the record goes back into ordinary use.");
    }

    /// <summary>
    /// Says, before the order is carried out, what lifts the retention of a record retained and closed, and the day it is looked at again or that the
    /// order's clause gives none (B3). It is part of the scope: a scope that was declared complete or confirmed is open again.
    /// </summary>
    /// <param name="reviewOn">The day from the clause, for example the day a limitations period ends. Null with <paramref name="noReviewDate"/>.</param>
    public void SetRetainedLineTerms(Guid lineId, string? liftCondition, DateOnly? reviewOn, bool noReviewDate)
    {
        EnsureBeforeCarryOut();
        var line = Line(lineId);
        if (!line.IsRetainedClosed)
            throw new DomainException(CourtOrders.RetainedLineCode, "Only a record that is retained and closed says what lifts its retention.");
        var condition = Clean(liftCondition, CourtOrders.LiftConditionMaxLength, CourtOrders.RetainedLineCode)
            ?? throw new DomainException(CourtOrders.RetainedLineCode, "Say what lifts the retention, as the order or the law it cites has it.");
        EnsureReviewSaid(reviewOn, noReviewDate);
        if (line.SetTerms(condition, reviewOn, noReviewDate))
            ScopeChanged("scope line changed");
    }

    /// <summary>
    /// Refuses a scope in which a record retained and closed does not say what lifts its retention, or when it is looked at again: a record must not be
    /// left sealed with nobody able to say why or until when (D16).
    /// </summary>
    public void EnsureRetainedTermsSaid()
    {
        if (_scopeLines.Any(l => l.IsRetainedClosed && (l.LiftCondition is null || (l.ReviewOn is null && !l.NoReviewDate))))
            throw new DomainException(CourtOrders.RetainedLineCode,
                "A record on this order is retained and closed. Say on its line what lifts the retention, and the day it is looked at again or that the order gives none.");
    }

    /// <summary>
    /// A custodian of records looked at a record retained and closed and sets the next day to look, or says that there is none (B3). The scope is as it
    /// was carried out: nothing else on the line changes.
    /// </summary>
    public void SetRetainedLineReview(Guid lineId, DateOnly? reviewOn, bool noReviewDate)
    {
        var line = KeptClosed(lineId);
        EnsureReviewSaid(reviewOn, noReviewDate);
        if (!line.SetReview(reviewOn, noReviewDate))
            return;
        MarkContentChanged();
        AddDomainEvent(Changed("day to look at a retained record again set"));
    }

    /// <summary>
    /// Asks for the end of a retained line (D16). Nothing changes until a second person confirms it (<see cref="ConfirmRetainedLineEnd"/>). Asked again
    /// while one waits, it takes the place of that one.
    /// </summary>
    /// <param name="endAs">One of <see cref="CourtOrders.RetainedLineEndings"/>.</param>
    /// <param name="authority">What brings the ending about: the new arrest or charge, or the later order. It names nobody.</param>
    public void AskRetainedLineEnd(Guid lineId, string endAs, string authority, Guid byUserId, DateTime nowUtc)
    {
        var line = KeptClosed(lineId);
        if (!CourtOrders.RetainedLineEndings.Contains(endAs))
            throw new DomainException(CourtOrders.RetainedLineCode, $"Use one of: {string.Join(", ", CourtOrders.RetainedLineEndings)}.");
        if (endAs == CourtOrders.EndedAsRemoved)
            throw new DomainException(CourtOrders.RetainedLineCode,
                "Log an order to destroy the record from this line. The line ends when that order is carried out, and until then the record stays closed.");
        var text = Clean(authority, CourtOrders.LiftAuthorityMaxLength, CourtOrders.RetainedLineAuthorityCode)
            ?? throw new DomainException(CourtOrders.RetainedLineAuthorityCode, "Say what lifts the retention: the new arrest or charge, or the later order.");
        line.AskEnd(endAs, text, byUserId, nowUtc);
        MarkContentChanged();
        AddDomainEvent(Changed("end of a retained line asked for"));
    }

    /// <summary>Takes back the end of a retained line that waits for its confirmation.</summary>
    public void CancelRetainedLineEnd(Guid lineId)
    {
        var line = WithEndWaiting(lineId);
        line.TakeEndBack();
        MarkContentChanged();
        AddDomainEvent(Changed("end of a retained line taken back"));
    }

    /// <summary>Refuses the confirmation of a retained line's end: none waits, or it is for somebody else to confirm (D32).</summary>
    public void EnsureRetainedLineEndCanBeConfirmed(Guid lineId, Guid byUserId, bool anotherUserRequired)
    {
        var line = WithEndWaiting(lineId);
        if (anotherUserRequired && byUserId == line.EndAskedByUserId)
            throw new DomainException("court-order.second-person", "The end of a retained line must be confirmed by someone other than the person who asked for it.");
    }

    /// <summary>
    /// A second person confirms the end of a retained line, in the transaction that takes the seal off its record. The line keeps nothing of a name any
    /// more (B7): each value was put back, went to another order that still seals a record of that name, or gave way to what the name holds since.
    /// </summary>
    /// <param name="journalEntryId">The entry of the carried-out journal that says so.</param>
    public void ConfirmRetainedLineEnd(Guid lineId, Guid byUserId, bool anotherUserRequired, Guid journalEntryId, DateTime nowUtc)
    {
        EnsureRetainedLineEndCanBeConfirmed(lineId, byUserId, anotherUserRequired);
        if (journalEntryId == Guid.Empty)
            throw new ArgumentException("The end of a retained line has its entry in the carried-out journal.", nameof(journalEntryId));
        Line(lineId).End(byUserId, nowUtc, journalEntryId);
        ForgetRetentionOfThoseOut();
        if (IsReduced)
            ForgetAuthority();
        MarkContentChanged();
        AddDomainEvent(Changed("retained line ended"));
    }

    /// <summary>
    /// A restored backup brought the order back as it stood before it was carried out, and the system carried it out again on the word of the carried-out
    /// journal (<see cref="CarryOutAgain"/>), which leaves a retained line without an entry. The check sealed the record of this one again (B6): the
    /// line says so as the journal has it, with what the check emptied of a name again.
    /// </summary>
    /// <returns>False when the line names that entry already.</returns>
    public bool NoteRetainedLineSealedAgain(Guid lineId, CourtOrderLineRemoval said)
    {
        var line = _scopeLines.Find(l => l.Id == lineId);
        if (line is not { KeepsClosed: true } || CarriedOutAtUtc is null || said.JournalEntryId == Guid.Empty)
            throw new InvalidOperationException("Only a record retained and closed, whose line is in force, is sealed again.");
        if (line.JournalEntryId == said.JournalEntryId)
            return false;
        line.KeptClosedAgain(said);
        MarkContentChanged();
        AddDomainEvent(Changed("a record retained and closed was sealed again after a restored backup"));
        return true;
    }

    /// <summary>
    /// The carried-out journal says that this retained line ended as lifted, and a restored backup has it in force (B6). Nothing is lifted on the
    /// journal's word: the record is sealed, the line says that its end is to be done again, and a custodian of records does it by the paper (D16).
    /// </summary>
    /// <returns>False when the line says so already.</returns>
    public bool NoteRetainedLineEndToRepeat(Guid lineId, Guid journalEntryId)
    {
        var line = _scopeLines.Find(l => l.Id == lineId);
        if (line is not { KeepsClosed: true } || CarriedOutAtUtc is null || journalEntryId == Guid.Empty)
            throw new InvalidOperationException("Only a record retained and closed, whose line is in force, has an end to do again.");
        if (line.EndJournalEntryId == journalEntryId)
            return false;
        line.EndSaidBy(journalEntryId);
        MarkContentChanged();
        AddDomainEvent(Changed("the end of a retained line is to be done again after a restored backup"));
        return true;
    }

    /// <summary>The line of a record retained and closed, carried out and not ended: the only one that has a day to look again, or an end.</summary>
    private CourtOrderScopeLine KeptClosed(Guid lineId)
    {
        var line = Line(lineId);
        if (CarriedOutAtUtc is null || Status is not (CourtOrders.CarriedOut or CourtOrders.Verified))
            throw new DomainException("court-order.status", "Only once the order was carried out does a retained line have an end, or a day to look again.");
        if (!line.IsRetainedClosed)
            throw new DomainException(CourtOrders.RetainedLineCode, "Only a record that is retained and closed has an end, or a day to look again.");
        if (line.EndedAtUtc is not null)
            throw new DomainException("court-order.status", "The retained line has already ended.");
        return line;
    }

    private CourtOrderScopeLine WithEndWaiting(Guid lineId)
    {
        var line = KeptClosed(lineId);
        if (line.EndAskedAtUtc is null)
            throw new DomainException("court-order.status", "No end of this retained line waits to be confirmed.");
        return line;
    }

    private static void EnsureReviewSaid(DateOnly? reviewOn, bool noReviewDate)
    {
        if (reviewOn is null != noReviewDate)
            throw new DomainException(CourtOrders.RetainedLineCode,
                "Give the day the retained record is looked at again, or say that the order gives none. Not both.");
    }
}
