using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The end of a carried-out order that marks records and deletes nothing (roadmap 1.20 PR 6b, D20; an order that seals since PR 7b-2): the later order
/// that vacates it, who asked for the lift and who confirmed it (D32). It takes effect when it is confirmed. An order has one.
/// </summary>
public sealed class CourtOrderLift
{
    public Guid OrderId { get; private set; }

    /// <summary>
    /// The later order, as typed: it cites it and names nobody. Null when a restored backup had lost it: only that the order was lifted is
    /// in the carried-out journal (<see cref="CourtOrder.LiftAgain"/>).
    /// </summary>
    public string? Authority { get; private set; }

    public DateTime? AskedAtUtc { get; private set; }
    public Guid? AskedByUserId { get; private set; }

    /// <summary>When a second person confirmed it, and the marks came off. Null while it waits for them.</summary>
    public DateTime? ConfirmedAtUtc { get; private set; }

    /// <summary>Null as well for a lift that the system repeated after a restore: the journal does not say who it was.</summary>
    public Guid? ConfirmedByUserId { get; private set; }

    /// <summary>
    /// The entry of the carried-out journal (D29) that says the order was lifted. Set while the lift is not confirmed only for an order that sealed, after a
    /// restored backup lost its lift (B6): the check does not lift such an order again, and a custodian of records does.
    /// </summary>
    public Guid? JournalEntryId { get; private set; }

    private CourtOrderLift() { }

    internal CourtOrderLift(Guid orderId) => OrderId = orderId;

    internal void Ask(string authority, Guid byUserId, DateTime nowUtc) => (Authority, AskedByUserId, AskedAtUtc) = (authority, byUserId, nowUtc);

    internal void Confirm(Guid? byUserId, DateTime atUtc, Guid journalEntryId) =>
        (ConfirmedByUserId, ConfirmedAtUtc, JournalEntryId) = (byUserId, atUtc, journalEntryId);

    /// <summary>The journal says that the order was lifted, and nobody has lifted it again (<see cref="CourtOrder.NoteLiftToRepeat"/>).</summary>
    internal void SaidBy(Guid journalEntryId) => JournalEntryId = journalEntryId;

    /// <summary>Whoever asked takes it back; what the journal says stays.</summary>
    internal void TakeBack() => (Authority, AskedByUserId, AskedAtUtc) = (null, null, null);

    /// <summary>The order is reduced (D28): what was typed goes, and the steps and the journal's entry stay.</summary>
    internal void Reduce() => Authority = null;
}

/// <summary>A line of an order that marked its record, as the carried-out journal has it (<see cref="CourtOrder.WriteAgain"/>).</summary>
/// <param name="PersonNameId">For an incident or a case under an order of nondisclosure: the name record of the person the order protects.</param>
/// <param name="Marked">The entry that says so, and whether not everyone could open the record just before; of a line that sealed, what was emptied of a name again.</param>
/// <param name="Disposition">
/// What the line did: <see cref="CourtOrders.Restrict"/>, or <see cref="CourtOrders.Seal"/> (B6). Of an order that ended since (<see cref="CourtOrder.EndAgain"/>)
/// also what takes a record away, and <see cref="CourtOrders.Retain"/> for a record that is kept closed.
/// </param>
public sealed record CourtOrderMarkedLine(
    Guid LineId, string RecordType, Guid RecordId, Guid? PersonNameId, CourtOrderLineRemoval Marked, string Disposition = CourtOrders.Restrict);

public sealed partial class CourtOrder
{
    /// <summary>The lift that was asked for, or that took effect; null while the order stands and nobody asked for one.</summary>
    public CourtOrderLift? Lift { get; private set; }

    /// <summary>The order was lifted: its marks are off, and nothing is kept from the public on its account any more.</summary>
    public bool IsLifted => Lift?.ConfirmedAtUtc is not null;

    /// <summary>
    /// The carried-out journal says that this order, which sealed, was lifted, and a restored backup brought it back in force (B6). Its records are sealed,
    /// and stay so until a custodian of records lifts it again, by the paper.
    /// </summary>
    public bool IsLiftToRepeat => Lift is { ConfirmedAtUtc: null, JournalEntryId: not null };

    /// <summary>
    /// Asks for the lift of a carried-out order (D20). Nothing changes until a second person confirms it (<see cref="ConfirmLift"/>). Asked again
    /// while one waits, it takes the place of that one.
    /// </summary>
    /// <param name="authority">The later order that vacates this one. It names nobody.</param>
    public void AskLift(string authority, Guid byUserId, DateTime nowUtc)
    {
        EnsureCanBeLifted();
        var text = Clean(authority, CourtOrders.LiftAuthorityMaxLength, CourtOrders.LiftAuthorityCode)
            ?? throw new DomainException(CourtOrders.LiftAuthorityCode, "Say which later order lifts this one.");
        (Lift ??= new CourtOrderLift(Id)).Ask(text, byUserId, nowUtc);
        MarkContentChanged();
        AddDomainEvent(Changed("lift asked for"));
    }

    /// <summary>Takes back a lift that waits for its confirmation.</summary>
    public void CancelLift()
    {
        EnsureLiftWaits();
        // That the journal has the order as lifted is not the asker's to take back (B6).
        if (IsLiftToRepeat)
            Lift!.TakeBack();
        else
            Lift = null;
        MarkContentChanged();
        AddDomainEvent(Changed("lift taken back"));
    }

    /// <summary>Refuses the confirmation of a lift: none waits, or it is for somebody else to confirm (D32).</summary>
    public void EnsureLiftCanBeConfirmed(Guid byUserId, bool anotherUserRequired)
    {
        EnsureLiftWaits();
        if (anotherUserRequired && byUserId == Lift!.AskedByUserId)
            throw new DomainException("court-order.second-person", "The lift must be confirmed by someone other than the person who asked for it.");
    }

    /// <summary>
    /// A second person confirms the lift, in the transaction that takes the marks off the order's records. Under an order that sealed, its lines keep
    /// nothing of a name any more (B7, B11): each value was put back, went to another order that still seals a record of that name
    /// (<see cref="KeepNameField"/>), or gave way to what the name holds since.
    /// </summary>
    /// <param name="journalEntryId">The entry of the carried-out journal that says so.</param>
    public void ConfirmLift(Guid byUserId, bool anotherUserRequired, Guid journalEntryId, DateTime nowUtc)
    {
        EnsureLiftCanBeConfirmed(byUserId, anotherUserRequired);
        Lift!.Confirm(byUserId, nowUtc, journalEntryId);
        ForgetLiftAuthority();
        foreach (var line in _scopeLines)
            line.GiveBack();
        MarkContentChanged();
        AddDomainEvent(Changed("lifted"));
    }

    /// <summary>
    /// A restored backup brought the order back as it stood before it was lifted, and the carried-out journal says that it was (D29). Who confirmed it
    /// is not in the journal, and neither is what was typed: that is kept only where the backup has the lift as it was asked for.
    /// </summary>
    /// <remarks>Never of an order that sealed: its records stay sealed until a custodian of records lifts it again (B6).</remarks>
    public void LiftAgain(DateTime liftedAtUtc, Guid journalEntryId)
    {
        if (Effect != CourtOrders.Restrict || CarriedOutAtUtc is null || IsLifted)
            throw new InvalidOperationException("The order is not one that can have been lifted since.");
        (Lift ??= new CourtOrderLift(Id)).Confirm(null, liftedAtUtc, journalEntryId);
        ForgetLiftAuthority();
        MarkContentChanged();
        AddDomainEvent(Changed("lifted again after a restored backup"));
    }

    /// <summary>
    /// A restored backup brought the order back as it stood before it was carried out, and its records without their marks (D29). The carried-out journal
    /// says what was carried out, so that is the order's scope now, whatever the backup had: another person on a line, a line more or a line less, a
    /// scope that was open again. Who confirmed it and who carried it out are not in the journal.
    /// </summary>
    /// <param name="lines">Every line the journal has of the order; none only for an order that has none, as all it reaches is handled by hand.</param>
    public void MarkAgain(IReadOnlyCollection<CourtOrderMarkedLine> lines, DateTime carriedOutAtUtc)
    {
        if (Effect != CourtOrders.Restrict || CarriedOutAtUtc is not null || CourtOrders.FinalOutcomes.Contains(Status) || (lines.Count == 0 && _scopeLines.Count > 0)
            || lines.Any(l => l.Disposition != CourtOrders.Restrict))
            throw new InvalidOperationException("The order is not one that can have been carried out since.");
        _scopeLines.RemoveAll(l => !lines.Any(j => j.LineId == l.Id && j.RecordType == l.RecordType && j.RecordId == l.RecordId));
        foreach (var line in lines)
            if (_scopeLines.Find(l => l.Id == line.LineId) is { } there)
                there.MarkedAgain(line, carriedOutAtUtc);
            else
                _scopeLines.Add(CourtOrderScopeLine.WrittenAgain(Id, line, carriedOutAtUtc));
        _setAsides.RemoveAll(a => lines.Any(l => l.RecordType == a.RecordType && l.RecordId == a.RecordId));
        ScopeVersion = Guid.NewGuid();
        ClearHold();
        ClearProposedClose();
        (CarriedOutAtUtc, Status) = (carriedOutAtUtc, CourtOrders.CarriedOut);
        MarkContentChanged();
        AddDomainEvent(Changed("carried out again after a restored backup"));
    }

    /// <summary>
    /// A restored backup brought an order that seals back as it stood before it was carried out, and its records without their seal (D29, B6). The check
    /// sealed them again, and the carried-out journal says which lines sealed: those are the order's lines that seal now, whatever the backup had. A line
    /// that exempts its record has no entry in the journal, and stays as the backup has it unless the journal says that its record was sealed.
    /// </summary>
    /// <param name="lines">Every line the journal has of the order, each with what the check emptied of a name again.</param>
    public void SealAgain(IReadOnlyCollection<CourtOrderMarkedLine> lines, DateTime carriedOutAtUtc)
    {
        if (Effect != CourtOrders.Seal || CarriedOutAtUtc is not null || CourtOrders.FinalOutcomes.Contains(Status) || lines.Count == 0
            || lines.Any(l => l.Disposition != CourtOrders.Seal))
            throw new InvalidOperationException("The order is not one that can have sealed its records since.");
        _scopeLines.RemoveAll(l => !lines.Any(j => j.LineId == l.Id && j.RecordType == l.RecordType && j.RecordId == l.RecordId)
                                   && (l.Disposition != CourtOrders.Exempt || lines.Any(j => j.RecordType == l.RecordType && j.RecordId == l.RecordId)));
        foreach (var line in lines)
            if (_scopeLines.Find(l => l.Id == line.LineId) is { } there)
                there.SealedAgain(line, carriedOutAtUtc);
            else
                _scopeLines.Add(CourtOrderScopeLine.WrittenAgain(Id, line, carriedOutAtUtc));
        foreach (var exempt in _scopeLines.Where(l => l.Disposition == CourtOrders.Exempt))
            exempt.LeftAgain(carriedOutAtUtc);
        _setAsides.RemoveAll(a => lines.Any(l => l.RecordType == a.RecordType && l.RecordId == a.RecordId));
        ScopeVersion = Guid.NewGuid();
        ClearHold();
        ClearProposedClose();
        (CarriedOutAtUtc, Status) = (carriedOutAtUtc, CourtOrders.CarriedOut);
        MarkContentChanged();
        AddDomainEvent(Changed("carried out again after a restored backup"));
    }

    /// <summary>
    /// The carried-out journal says that this order, which sealed, was lifted, and the restored backup has it in force (B6). Nothing is lifted on the
    /// journal's word: the records are sealed, the order says that its lift is to be done again, and a custodian of records does it by the paper (D20).
    /// </summary>
    /// <returns>False when the order says so already.</returns>
    public bool NoteLiftToRepeat(Guid journalEntryId)
    {
        if (Effect != CourtOrders.Seal || CarriedOutAtUtc is null || IsLifted || journalEntryId == Guid.Empty)
            throw new InvalidOperationException("Only an order that sealed, and is in force, has a lift to do again.");
        if (Lift?.JournalEntryId == journalEntryId)
            return false;
        (Lift ??= new CourtOrderLift(Id)).SaidBy(journalEntryId);
        MarkContentChanged();
        AddDomainEvent(Changed("its lift is to be done again after a restored backup"));
        return true;
    }

    /// <summary>
    /// Writes a carried-out order again that a restored backup does not have, by what the carried-out journal says of it (D29): its number, its kind and
    /// its lines, so that what marks its records can be lifted. Who it was about, the court and every date but this one are on the
    /// paper alone. Of an order that sealed, the lines that exempted a record are on the paper alone as well: the journal has none of them (B6).
    /// </summary>
    /// <param name="number">The order's own number, or another where that one was given out again since.</param>
    public static CourtOrder WriteAgain(
        Guid id, Guid jurisdictionId, Guid agencyId, int year, long number, CourtOrderKind kind, IReadOnlyCollection<CourtOrderMarkedLine> lines,
        DateTime carriedOutAtUtc)
    {
        if (id == Guid.Empty || jurisdictionId == Guid.Empty || agencyId == Guid.Empty || year <= 0 || number <= 0 || lines.Count == 0)
            throw new ArgumentException("A court order belongs to an agency, and has its number and its records.");
        if (kind.Effect is not (CourtOrders.Restrict or CourtOrders.Seal))
            throw new ArgumentException("Only an order that marks records and deletes nothing is written again.", nameof(kind));
        if (lines.Any(l => l.Disposition != kind.Effect))
            throw new ArgumentException("Each line did what the order's kind does.", nameof(lines));
        var order = new CourtOrder
        {
            Id = id, JurisdictionId = jurisdictionId, AgencyId = agencyId, Year = year, Number = number, KindCode = kind.Code, Effect = kind.Effect,
            Status = CourtOrders.CarriedOut, ScopeVersion = Guid.NewGuid(), LoggedAtUtc = carriedOutAtUtc, CarriedOutAtUtc = carriedOutAtUtc,
        };
        order._scopeLines.AddRange(lines.Select(l => CourtOrderScopeLine.WrittenAgain(id, l, carriedOutAtUtc)));
        order.MarkContentChanged();
        order.AddDomainEvent(order.Changed("written again after a restored backup"));
        return order;
    }

    /// <summary>
    /// Takes over a value that a lifted order kept of a name (B7, B11): a record this order seals still names that person, so the value is not put back
    /// on the name, and this order's lift decides about it in turn. An older value of that field, kept on any of its lines, gives way to it. The caller asks
    /// first which is the later.
    /// </summary>
    /// <param name="lineId">A line of this order that holds a seal now (<see cref="HoldsSeal"/>): one that seals, or a record retained and closed (PR 7b-3).</param>
    public void KeepNameField(Guid lineId, Guid nameId, string field, string value)
    {
        if (!CourtOrders.NameFields.Contains(field) || string.IsNullOrEmpty(value))
            throw new InvalidOperationException("Only an order that seals, and is in force, keeps what a name held.");
        var line = _scopeLines.Find(l => l.Id == lineId && HoldsSeal(l))
                   ?? throw new InvalidOperationException("The order has no such line that seals, or it is not in force.");
        foreach (var other in _scopeLines.Where(l => l != line))
            other.ForgetNameField(nameId, field);
        line.Keep(nameId, field, value);
        MarkContentChanged();
        AddDomainEvent(Changed(CourtOrderChangedDomainEvent.TookOver));
    }

    /// <summary>
    /// Takes over the past values of a name's field that another order, or another line of this one, had closed (roadmap 1.29, D16): a record this order seals still
    /// names that person, so they stay closed, and this order's lift decides about them in turn. The values are in the name's history, each naming the line;
    /// the line names the field, as for a value it keeps (<see cref="KeepNameField"/>).
    /// </summary>
    /// <param name="lineId">A line of this order that holds a seal now (<see cref="HoldsSeal"/>).</param>
    public void TakeOverPastValues(Guid lineId, Guid nameId, string field)
    {
        if (!CourtOrders.NameFields.Contains(field))
            throw new InvalidOperationException("Only what a custodian decides of a name is closed with a sealed record.");
        var line = _scopeLines.Find(l => l.Id == lineId && HoldsSeal(l))
                   ?? throw new InvalidOperationException("The order has no such line that seals, or it is not in force.");
        if (!line.NotePastValues(nameId, field))
            return;
        MarkContentChanged();
        AddDomainEvent(Changed(CourtOrderChangedDomainEvent.TookOver));
    }

    /// <summary>The order's effect is a mark on its records, which stay whole: it can be lifted. An order that seals is one since PR 7b-2.</summary>
    private bool MarksRecords => Effect is CourtOrders.Restrict or CourtOrders.Seal;

    private void EnsureCanBeLifted()
    {
        if (!MarksRecords)
            throw new DomainException("court-order.status", "What this kind of order does cannot be undone, so it cannot be lifted.");
        if (CarriedOutAtUtc is null || Status is not (CourtOrders.CarriedOut or CourtOrders.Verified))
            throw new DomainException("court-order.status", "Only an order that was carried out can be lifted.");
        if (IsLifted)
            throw new DomainException("court-order.status", "The order has already been lifted.");
        if (HasNoRecordLeft)
            throw new DomainException("court-order.status", "Every record of this order was removed since, so there is nothing left to lift.");
    }

    private void EnsureLiftWaits()
    {
        if (Lift?.AskedAtUtc is null || IsLifted)
            throw new DomainException("court-order.status", "No lift of this order waits to be confirmed.");
    }
}
