using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The order as the court wrote it (decision D4). The subject's driver licence and social security numbers are on the
/// paper and are not stored here: the clerk searches the name index with them.
/// </summary>
/// <param name="Authority">For a generic kind: the law the order itself cites.</param>
/// <param name="ReturnOnly">The order was entered under a provision that does not allow obliteration (D14).</param>
public sealed record CourtOrderDetails(
    string? Court, string? CauseNumber, string? County, DateOnly? SignedOn, DateOnly? FinalOn,
    string SubjectName, DateOnly? SubjectDateOfBirth, string? Authority, bool ReturnOnly);

/// <summary>When and how the order arrived (decision D5). The statutory dates run from <paramref name="ReceivedOn"/>.</summary>
/// <param name="From">One of <see cref="CourtOrders.Senders"/>.</param>
/// <param name="By">One of <see cref="CourtOrders.Methods"/>.</param>
public sealed record CourtOrderReceipt(DateOnly ReceivedOn, string From, string By);

/// <summary>One matter as the order lists it: an arrest, or an instance of conduct (decision D4).</summary>
public sealed record CourtOrderMatterDetails(
    string Description, DateOnly? ArrestOrConductOn, DateOnly? OffenseOn, string? CaseNumber, string? ArrestingAgency,
    string? StateTrackingNumber);

/// <summary>A matter an order lists. Typed from the order; nothing matches on it by itself.</summary>
public sealed class CourtOrderMatter
{
    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public DateOnly? ArrestOrConductOn { get; private set; }
    public DateOnly? OffenseOn { get; private set; }
    public string? CaseNumber { get; private set; }
    public string? ArrestingAgency { get; private set; }

    /// <summary>The number the state repository gave the arrest (Texas: the DPS incident number, art. 66.251(b)(1)).</summary>
    public string? StateTrackingNumber { get; private set; }

    private CourtOrderMatter() { }

    internal CourtOrderMatter(Guid orderId, CourtOrderMatterDetails details)
    {
        Id = Guid.NewGuid();
        OrderId = orderId;
        Description = details.Description;
        ArrestOrConductOn = details.ArrestOrConductOn;
        OffenseOn = details.OffenseOn;
        CaseNumber = details.CaseNumber;
        ArrestingAgency = details.ArrestingAgency;
        StateTrackingNumber = details.StateTrackingNumber;
    }
}

/// <summary>
/// One record a person decided the order covers, and what is to happen to it (decisions D8, D11). Carrying the order out
/// is the carrying out of its lines; nothing happens to a record that is not on one.
/// </summary>
public sealed class CourtOrderScopeLine
{
    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }

    /// <summary>One of <see cref="CourtOrders.RecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    /// <summary>The record's number when it was added, for the two people who check the scope against the paper.</summary>
    public long? RecordNumber { get; private set; }

    /// <summary>One of <see cref="CourtOrders.Dispositions"/> that the order's effect allows on the record type.</summary>
    public string Disposition { get; private set; } = string.Empty;

    /// <summary>The person the line concerns, where the record stays and holds other people (<see cref="CourtOrders.NeedsPerson"/>).</summary>
    public Guid? PersonNameId { get; private set; }

    /// <summary>The order's retention clause, why the record is exempt, or the adviser's instruction. Never in an event.</summary>
    public string? Note { get; private set; }

    /// <summary>For <see cref="CourtOrders.Retain"/>: true when the retained record is closed to ordinary use (D16); null otherwise.</summary>
    public bool? RetainClosed { get; private set; }

    public Guid AddedByUserId { get; private set; }
    public DateTime AddedAtUtc { get; private set; }

    private CourtOrderScopeLine() { }

    internal CourtOrderScopeLine(Guid orderId, string recordType, Guid recordId, long? recordNumber, Guid byUserId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        OrderId = orderId;
        RecordType = recordType;
        RecordId = recordId;
        RecordNumber = recordNumber;
        AddedByUserId = byUserId;
        AddedAtUtc = nowUtc;
    }

    internal void Decide(string disposition, Guid? personNameId, string? note, bool? retainClosed)
    {
        Disposition = disposition;
        PersonNameId = personNameId;
        Note = note;
        RetainClosed = retainClosed;
    }
}

/// <summary>
/// A court order the agency received about its records (roadmap 1.20 and 3.3,
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>): to destroy the records of an arrest, close them to the public,
/// seal them, or take a wrongly named person out of them. Holds the order as received, the matters it lists, the records a
/// person matched to it and what is to happen to each, and where the work stands. Numbered per agency and year
/// (<c>CO-2026-000012</c>). The register is itself a record about the person, so it holds the least that lets two people
/// check the scope against the paper (D4), and its events carry numbers and statuses only (D25).
/// </summary>
public sealed class CourtOrder : AggregateRoot, IMultiTenant, IAgencyOwned, IContentVersioned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    public int Year { get; private set; }
    public long Number { get; private set; }
    public string DisplayNumber => CourtOrders.FormatNumber(Year, Number);

    /// <summary>The kind's code (<see cref="CourtOrderKinds"/>), fixed when the order is logged.</summary>
    public string KindCode { get; private set; } = string.Empty;

    /// <summary>One of <see cref="CourtOrders.Effects"/>, from the kind.</summary>
    public string Effect { get; private set; } = string.Empty;

    /// <summary>For a generic kind: the law the order itself cites.</summary>
    public string? Authority { get; private set; }

    /// <summary>The court; null only where the state's repository sent the order's information on without it (D4).</summary>
    public string? Court { get; private set; }
    public string? CauseNumber { get; private set; }
    public string? County { get; private set; }
    public DateOnly? SignedOn { get; private set; }
    public DateOnly? FinalOn { get; private set; }

    /// <summary>The subject's full name as the order states it. Never in an event or an audit message.</summary>
    public string SubjectName { get; private set; } = string.Empty;

    public DateOnly? SubjectDateOfBirth { get; private set; }

    /// <summary>Obliteration is not open to this order (D14; Texas: arts. 55A.202 and 55A.203).</summary>
    public bool ReturnOnly { get; private set; }

    /// <summary>The hearing date on a petition notice, while there is no order yet.</summary>
    public DateOnly? HearingOn { get; private set; }

    /// <summary>The agency calendar date the clock counts from; null while only a petition has been noticed.</summary>
    public DateOnly? ReceivedOn { get; private set; }

    public string? ReceivedFrom { get; private set; }
    public string? ReceivedBy { get; private set; }

    /// <summary>The law's date, where the kind's law gives a count (D9); it cannot be moved.</summary>
    public DateOnly? StatutoryDueOn { get; private set; }

    /// <summary>The date the order is worked to: the law's date, an earlier date the clerk set, or the agency's target.</summary>
    public DateOnly? DueOn { get; private set; }

    /// <summary>What <see cref="DueOn"/> rests on: the provision, or <see cref="CourtOrders.AgencyTargetBasis"/>.</summary>
    public string? DueBasis { get; private set; }

    /// <summary>True when the clerk set <see cref="DueOn"/> by hand.</summary>
    public bool DueSetByHand { get; private set; }

    /// <summary>Why the clerk moved the date. Never in an event.</summary>
    public string? DueNote { get; private set; }

    /// <summary>The last day to tell the court the order cannot be matched, or that nothing is held, where the law sets one.</summary>
    public DateOnly? NoticeDueOn { get; private set; }

    /// <summary>One of <see cref="CourtOrders.Statuses"/>.</summary>
    public string Status { get; private set; } = CourtOrders.Received;

    /// <summary>One of <see cref="CourtOrders.HoldReasons"/> while the order is on hold (D7).</summary>
    public string? HoldReason { get; private set; }

    public string? HoldNote { get; private set; }
    public DateTime? HeldAtUtc { get; private set; }
    public Guid? HeldByUserId { get; private set; }
    public bool IsOnHold => HoldReason is not null;

    /// <summary>
    /// Changes with every change to the scope, and with a correction to what the order says (who, which court and
    /// cause, its matters) once the scope is declared; a confirmation names the version it confirms (D32).
    /// </summary>
    public Guid ScopeVersion { get; private set; }

    public DateTime LoggedAtUtc { get; private set; }
    public Guid LoggedByUserId { get; private set; }
    public DateTime? ScopedAtUtc { get; private set; }
    public Guid? ScopedByUserId { get; private set; }
    public DateTime? ConfirmedAtUtc { get; private set; }
    public Guid? ConfirmedByUserId { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public Guid? ClosedByUserId { get; private set; }

    /// <summary>Why the order was closed without an effect. Never in an event.</summary>
    public string? ClosedNote { get; private set; }

    /// <summary>
    /// A close without an effect that someone proposed and a second person has not yet confirmed (D6): one of
    /// <see cref="CourtOrders.ClosingOutcomes"/>.
    /// </summary>
    public string? ProposedOutcome { get; private set; }

    public string? ProposedNote { get; private set; }
    public DateTime? ProposedAtUtc { get; private set; }
    public Guid? ProposedByUserId { get; private set; }

    /// <inheritdoc />
    public Guid ContentVersion { get; private set; }

    private readonly List<CourtOrderMatter> _matters = [];
    public IReadOnlyList<CourtOrderMatter> Matters => _matters.AsReadOnly();

    private readonly List<CourtOrderScopeLine> _scopeLines = [];
    public IReadOnlyList<CourtOrderScopeLine> ScopeLines => _scopeLines.AsReadOnly();

    public bool IsOpen => CourtOrders.IsOpen(Status);

    /// <summary>True while the order's details and scope can still change: nothing has been carried out.</summary>
    public bool IsBeforeCarryOut =>
        Status is CourtOrders.Noticed or CourtOrders.Received or CourtOrders.Scoped or CourtOrders.Confirmed;

    private CourtOrder() { } // EF Core materialization: must not raise events.

    /// <summary>
    /// Logs an order, or with no <paramref name="receipt"/> a petition or hearing notice that came before one (D6).
    /// </summary>
    /// <param name="kind">A kind the agency's state offers.</param>
    /// <param name="targetDays">The agency's target (<c>CourtOrderTargetDays</c>), used where the kind's law gives no count.</param>
    /// <param name="today">Today on the agency's calendar.</param>
    public static CourtOrder Log(
        Guid jurisdictionId, Guid agencyId, int year, long number, CourtOrderKind kind, CourtOrderDetails details,
        CourtOrderReceipt? receipt, DateOnly? hearingOn, IEnumerable<CourtOrderMatterDetails> matters, int targetDays,
        DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("A court order belongs to an agency.");
        if (year <= 0 || number <= 0)
            throw new ArgumentException("A court order needs its number.");

        var order = new CourtOrder
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Year = year,
            Number = number,
            KindCode = kind.Code,
            Effect = kind.Effect,
            Status = receipt is null ? CourtOrders.Noticed : CourtOrders.Received,
            ScopeVersion = Guid.NewGuid(),
            LoggedAtUtc = nowUtc,
            LoggedByUserId = byUserId,
        };
        order.ApplyDetails(kind, details, receipt?.From, today);
        order.HearingOn = hearingOn;
        if (receipt is not null)
            order.ApplyReceipt(kind, receipt, targetDays, today);
        foreach (var matter in matters)
            order.AddMatterCore(matter, today);

        order.MarkContentChanged();
        order.AddDomainEvent(new CourtOrderLoggedDomainEvent(order.Id, year, number, order.Status));
        return order;
    }

    /// <summary>Corrects the order's details as received. The kind is fixed: an order logged under the wrong kind is withdrawn and logged again.</summary>
    public void Update(CourtOrderDetails details, DateOnly? hearingOn, DateOnly today)
    {
        EnsureBeforeCarryOut();
        var kind = Kind();
        if (details.ReturnOnly && _scopeLines.Any(l => l.Disposition == CourtOrders.Obliterate))
            throw new DomainException("court-order.disposition",
                "A record on this order is to be obliterated, which a return-only order does not allow. Change that line first.");
        var before = WhatTheOrderSays();
        ApplyDetails(kind, details, ReceivedFrom, today);
        HearingOn = hearingOn;
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("details corrected"));
        if (before != WhatTheOrderSays())
            WhatTheOrderSaysChanged();
    }

    /// <summary>
    /// Records that the order itself arrived: after a petition notice, or as a corrected order after the court was told
    /// the first could not be matched (D6). The dates run from this receipt.
    /// </summary>
    public void ReceiveOrder(CourtOrderReceipt receipt, int targetDays, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        if (Status is not (CourtOrders.Noticed or CourtOrders.CannotIdentify))
            throw new DomainException("court-order.status", "The order has already been received.");
        RequireCourtFor(receipt.From, Court);
        var from = Status;
        ApplyReceipt(Kind(), receipt, targetDays, today);
        Status = CourtOrders.Received;
        ClosedAtUtc = null;
        ClosedByUserId = null;
        ClosedNote = null;
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(new CourtOrderStatusChangedDomainEvent(Id, Year, Number, from, Status));
    }

    /// <summary>Corrects the day the order was received, or how; the dates are worked out again.</summary>
    public void CorrectReceipt(CourtOrderReceipt receipt, int targetDays, DateOnly today)
    {
        EnsureBeforeCarryOut();
        if (Status == CourtOrders.Noticed)
            throw new DomainException("court-order.status", "No order has been received yet. Record its receipt.");
        RequireCourtFor(receipt.From, Court);
        ApplyReceipt(Kind(), receipt, targetDays, today);
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("receipt corrected"));
    }

    /// <summary>
    /// Sets the date the order is worked to by hand: any date from the day of receipt for an agency target (with the
    /// reason), and only an earlier one where the law sets the date (D9).
    /// </summary>
    public void SetDueOn(DateOnly dueOn, string? note)
    {
        EnsureBeforeCarryOut();
        if (ReceivedOn is not { } received)
            throw new DomainException("court-order.status", "No order has been received yet, so it has no date.");
        if (dueOn < received)
            throw new DomainException("court-order.date", "The date cannot be before the day the order was received.");
        if (StatutoryDueOn is { } law && dueOn > law)
            throw new DomainException("court-order.date", $"The law sets this order's date ({DueBasis}); it can be brought forward, not moved back.");
        var reason = Clean(note, CourtOrders.NoteMaxLength, "court-order.note");
        if (StatutoryDueOn is null && reason is null)
            throw new DomainException("court-order.note", "Say why the target date is moved.");

        DueOn = dueOn;
        DueSetByHand = true;
        DueNote = reason;
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("date set"));
    }

    public Guid AddMatter(CourtOrderMatterDetails details, DateOnly today)
    {
        EnsureBeforeCarryOut();
        var matter = AddMatterCore(details, today);
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("matter added"));
        WhatTheOrderSaysChanged();
        return matter.Id;
    }

    public void RemoveMatter(Guid matterId)
    {
        EnsureBeforeCarryOut();
        var matter = _matters.FirstOrDefault(m => m.Id == matterId)
            ?? throw new DomainException("court-order.matter", "That matter is not on this order.");
        if (_matters.Count == 1 && Status is CourtOrders.Scoped or CourtOrders.Confirmed)
            throw new DomainException("court-order.matter", "A scope that was declared complete needs a matter to be judged against. Reopen the scope, or add the right matter first.");
        _matters.Remove(matter);
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("matter removed"));
        WhatTheOrderSaysChanged();
    }

    /// <summary>
    /// Puts a record in the order's scope with what is to happen to it (D8, D11). A change to the scope after it was
    /// declared complete returns the order to <see cref="CourtOrders.Received"/> and voids the confirmation (D6).
    /// </summary>
    /// <param name="recordNumber">The record's number, shown to the people who check the scope.</param>
    public Guid AddScopeLine(
        string recordType, Guid recordId, long? recordNumber, string disposition, Guid? personNameId, string? note,
        bool? retainClosed, Guid byUserId, DateTime nowUtc)
    {
        EnsureBeforeCarryOut();
        if (recordId == Guid.Empty || !CourtOrders.RecordTypes.Contains(recordType))
            throw new DomainException("court-order.record", "Name the record: an arrest, a citation, an incident, a case or a name record.");
        if (_scopeLines.Any(l => l.RecordType == recordType && l.RecordId == recordId))
            throw new DomainException("court-order.record", "That record is already on this order.");
        if (_scopeLines.Count >= CourtOrders.MaxScopeLines)
            throw new DomainException("court-order.record", $"An order holds at most {CourtOrders.MaxScopeLines} records.");

        var line = new CourtOrderScopeLine(Id, recordType, recordId, recordNumber, byUserId, nowUtc);
        Decide(line, disposition, personNameId, note, retainClosed);
        _scopeLines.Add(line);
        ScopeChanged("record added to scope");
        return line.Id;
    }

    public void ChangeScopeLine(Guid lineId, string disposition, Guid? personNameId, string? note, bool? retainClosed)
    {
        EnsureBeforeCarryOut();
        Decide(Line(lineId), disposition, personNameId, note, retainClosed);
        ScopeChanged("scope line changed");
    }

    public void RemoveScopeLine(Guid lineId)
    {
        EnsureBeforeCarryOut();
        _scopeLines.Remove(Line(lineId));
        ScopeChanged("record taken out of scope");
    }

    /// <summary>The clerk declares that every record the order covers is on it (D6).</summary>
    public void DeclareScopeComplete(Guid byUserId, DateTime nowUtc)
    {
        if (Status != CourtOrders.Received)
            throw new DomainException("court-order.status", "Only a received order whose scope is still open can be declared complete.");
        if (_scopeLines.Count == 0)
            throw new DomainException("court-order.scope", "No record is on this order. If the agency holds none, close it as no records.");
        // A scope is judged against the matters the order lists (D4: one or more), so it cannot be declared without one.
        if (_matters.Count == 0)
            throw new DomainException("court-order.matter", "List the arrest or conduct the order covers before declaring its scope complete.");
        SetStatus(CourtOrders.Scoped);
        ScopedAtUtc = nowUtc;
        ScopedByUserId = byUserId;
    }

    /// <summary>Opens a scope that was declared complete, voiding its confirmation.</summary>
    public void ReopenScope()
    {
        if (Status is not (CourtOrders.Scoped or CourtOrders.Confirmed))
            throw new DomainException("court-order.status", "The scope is not closed.");
        ClearScopeSteps();
        SetStatus(CourtOrders.Received);
    }

    /// <summary>
    /// A second person confirms the scope they were shown (D32): refused when the scope changed since, when the order is
    /// on hold, and, where the agency requires another user, for the person who declared it complete.
    /// </summary>
    public void Confirm(Guid scopeVersion, Guid byUserId, bool anotherUserRequired, DateTime nowUtc)
    {
        if (Status != CourtOrders.Scoped)
            throw new DomainException("court-order.status", "Only a scope that was declared complete can be confirmed.");
        if (IsOnHold)
            throw new DomainException("court-order.hold", "The order is on hold.");
        if (scopeVersion != ScopeVersion)
            throw new DomainException("court-order.scope.stale", "The scope has changed since it was shown. Read it again before confirming.");
        if (anotherUserRequired && byUserId == ScopedByUserId)
            throw new DomainException("court-order.second-person", "The scope must be confirmed by someone other than the person who declared it complete.");
        SetStatus(CourtOrders.Confirmed);
        ConfirmedAtUtc = nowUtc;
        ConfirmedByUserId = byUserId;
    }

    /// <summary>Puts the order on hold (D7): it cannot be confirmed or carried out, and its date keeps counting.</summary>
    public void Hold(string reason, string? note, Guid byUserId, DateTime nowUtc)
    {
        if (!IsOpen)
            throw new DomainException("court-order.status", "The order is closed.");
        if (IsOnHold)
            throw new DomainException("court-order.hold", "The order is already on hold.");
        if (!CourtOrders.HoldReasons.Contains(reason))
            throw new DomainException("court-order.hold", $"Use one of: {string.Join(", ", CourtOrders.HoldReasons)}.");
        var text = Clean(note, CourtOrders.NoteMaxLength, "court-order.note");
        if (reason == CourtOrders.OtherHold && text is null)
            throw new DomainException("court-order.note", "Say why the order is on hold.");
        HoldReason = reason;
        HoldNote = text;
        HeldAtUtc = nowUtc;
        HeldByUserId = byUserId;
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("put on hold"));
    }

    public void ReleaseHold()
    {
        if (!IsOnHold)
            throw new DomainException("court-order.hold", "The order is not on hold.");
        HoldReason = null;
        HoldNote = null;
        HeldAtUtc = null;
        HeldByUserId = null;
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("hold released"));
    }

    /// <summary>
    /// Proposes closing the order without an effect (D6): the agency holds nothing it covers, the court was told the order
    /// does not let the records be found, or it was logged in error, denied or reversed before anything was carried out.
    /// The close takes effect when a second person confirms it (<see cref="ConfirmClose"/>): "no records" on an order
    /// to destroy records is the one answer that makes an order vanish with nothing done. Only a petition notice that
    /// never became an order is withdrawn here, in one step.
    /// </summary>
    public void ProposeClose(string outcome, string? note, Guid byUserId, DateTime nowUtc)
    {
        if (!CourtOrders.ClosingOutcomes.Contains(outcome))
            throw new DomainException("court-order.status", $"Use one of: {string.Join(", ", CourtOrders.ClosingOutcomes)}.");
        var text = Clean(note, CourtOrders.NoteMaxLength, "court-order.note");
        if (outcome == CourtOrders.Withdrawn)
        {
            if (!IsBeforeCarryOut)
                throw new DomainException("court-order.status", "An order can be withdrawn only before anything was carried out.");
            if (text is null)
                throw new DomainException("court-order.note", "Say why the order is withdrawn.");
        }
        else
        {
            if (Status != CourtOrders.Received)
                throw new DomainException("court-order.status", "Only a received order whose scope is still open can be closed this way.");
            if (_scopeLines.Count > 0)
                throw new DomainException("court-order.scope", "Records are on this order. Take them out of its scope first.");
        }

        if (outcome == CourtOrders.Withdrawn && Status == CourtOrders.Noticed)
        {
            CloseAs(outcome, text, byUserId, nowUtc);
            return;
        }

        ProposedOutcome = outcome;
        ProposedNote = text;
        ProposedAtUtc = nowUtc;
        ProposedByUserId = byUserId;
        MarkContentChanged();
        AddDomainEvent(Changed("close proposed"));
    }

    /// <summary>
    /// A second person confirms the close they were shown (D6, D32). <paramref name="outcome"/> is the outcome the
    /// confirmer read; a proposal that changed since, or was cancelled, is refused.
    /// </summary>
    public void ConfirmClose(string outcome, Guid byUserId, bool anotherUserRequired, DateTime nowUtc)
    {
        if (ProposedOutcome is not { } proposed)
            throw new DomainException("court-order.status", "No close is proposed on this order.");
        if (outcome != proposed)
            throw new DomainException("court-order.scope.stale", "The proposed close has changed since it was shown. Read it again before confirming.");
        if (anotherUserRequired && byUserId == ProposedByUserId)
            throw new DomainException("court-order.second-person", "The close must be confirmed by someone other than the person who proposed it.");
        // The order may have moved on since the proposal only through a change, which clears it; this is a second guard.
        if (proposed != CourtOrders.Withdrawn && (Status != CourtOrders.Received || _scopeLines.Count > 0))
            throw new DomainException("court-order.status", "The order can no longer be closed this way.");
        if (proposed == CourtOrders.Withdrawn && !IsBeforeCarryOut)
            throw new DomainException("court-order.status", "An order can be withdrawn only before anything was carried out.");
        CloseAs(proposed, ProposedNote, byUserId, nowUtc);
    }

    /// <summary>Takes back a proposed close.</summary>
    public void CancelProposedClose()
    {
        if (ProposedOutcome is null)
            throw new DomainException("court-order.status", "No close is proposed on this order.");
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("proposed close cancelled"));
    }

    /// <summary>Refuses a change made against an older version (#278).</summary>
    public void EnsureVersion(Guid? expected)
    {
        if (expected is { } version && version != ContentVersion)
            throw new RecordVersionConflictException("court order");
    }

    /// <inheritdoc />
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    public bool IsSavedSeparately(string column) => false;

    private CourtOrderKind Kind() =>
        CourtOrderKinds.FindAny(KindCode) ?? throw new DomainException("court-order.kind", "The order's kind is not known.");

    private void EnsureBeforeCarryOut()
    {
        if (!IsBeforeCarryOut)
            throw new DomainException("court-order.status", "The order can no longer be changed.");
    }

    private CourtOrderScopeLine Line(Guid lineId) =>
        _scopeLines.FirstOrDefault(l => l.Id == lineId)
        ?? throw new DomainException("court-order.record", "That record is not on this order.");

    private void CloseAs(string outcome, string? note, Guid byUserId, DateTime nowUtc)
    {
        HoldReason = null;
        HoldNote = null;
        HeldAtUtc = null;
        HeldByUserId = null;
        ClearProposedClose();
        ClosedAtUtc = nowUtc;
        ClosedByUserId = byUserId;
        ClosedNote = note;
        SetStatus(outcome);
    }

    private void ClearProposedClose()
    {
        ProposedOutcome = null;
        ProposedNote = null;
        ProposedAtUtc = null;
        ProposedByUserId = null;
    }

    private static void RequireCourtFor(string? receivedFrom, string? court)
    {
        if (court is null && CourtOrders.NeedsCourt(receivedFrom))
            throw new DomainException("court-order.court", "Name the court.");
    }

    private void ApplyDetails(CourtOrderKind kind, CourtOrderDetails details, string? receivedFrom, DateOnly today)
    {
        var court = Clean(details.Court, CourtOrders.CourtMaxLength, "court-order.court");
        RequireCourtFor(receivedFrom, court);
        var subject = Clean(details.SubjectName, CourtOrders.SubjectNameMaxLength, "court-order.subject")
            ?? throw new DomainException("court-order.subject", "Give the person's name as the order states it.");
        var authority = Clean(details.Authority, CourtOrders.AuthorityMaxLength, "court-order.authority");
        if (kind.NeedsAuthority && authority is null)
            throw new DomainException("court-order.authority", "Cite the law the order itself cites.");
        if (details.ReturnOnly && kind.Effect != CourtOrders.Remove)
            throw new DomainException("court-order.kind", "Only an order to destroy records can be return-only.");
        foreach (var (date, what) in new[] { (details.SignedOn, "signed"), (details.FinalOn, "final") })
        {
            if (date is { } d && d > today)
                throw new DomainException("court-order.date", $"The order cannot be {what} on a day that has not come yet.");
        }
        if (details.SignedOn is { } signedOn && details.FinalOn is { } finalOn && finalOn < signedOn)
            throw new DomainException("court-order.date", "The order cannot be final before the day it was signed.");
        if (details.SubjectDateOfBirth is { } dob && dob > today)
            throw new DomainException("court-order.date", "The date of birth cannot be in the future.");
        if (ReceivedOn is { } received && details.SignedOn is { } signed && signed > received)
            throw new DomainException("court-order.date", "The order cannot be signed after the day it was received.");

        Court = court;
        CauseNumber = Clean(details.CauseNumber, CourtOrders.CauseNumberMaxLength, "court-order.cause");
        County = Clean(details.County, CourtOrders.CountyMaxLength, "court-order.county");
        SignedOn = details.SignedOn;
        FinalOn = details.FinalOn;
        SubjectName = subject;
        SubjectDateOfBirth = details.SubjectDateOfBirth;
        Authority = kind.NeedsAuthority ? authority : null;
        ReturnOnly = details.ReturnOnly;
    }

    private void ApplyReceipt(CourtOrderKind kind, CourtOrderReceipt receipt, int targetDays, DateOnly today)
    {
        if (receipt.ReceivedOn > today)
            throw new DomainException("court-order.date", "The order cannot be received on a day that has not come yet.");
        if (SignedOn is { } signed && signed > receipt.ReceivedOn)
            throw new DomainException("court-order.date", "The order cannot be received before the day it was signed.");
        if (!CourtOrders.Senders.Contains(receipt.From))
            throw new DomainException("court-order.receipt", $"Say who sent it: {string.Join(", ", CourtOrders.Senders)}.");
        if (!CourtOrders.Methods.Contains(receipt.By))
            throw new DomainException("court-order.receipt", $"Say how it arrived: {string.Join(", ", CourtOrders.Methods)}.");
        if (targetDays < 1)
            throw new ArgumentOutOfRangeException(nameof(targetDays));

        ReceivedOn = receipt.ReceivedOn;
        ReceivedFrom = receipt.From;
        ReceivedBy = receipt.By;

        // D9: the law's date where the kind's law gives a count, else the agency's target, labelled as one. A date the
        // clerk set by hand is kept only while it still fits.
        StatutoryDueOn = CourtOrderDates.StatutoryDueOn(kind.DateRule, receipt.ReceivedOn);
        NoticeDueOn = CourtOrderDates.NoticeDueOn(kind.DateRule, receipt.ReceivedOn);
        var keepHandDate = DueSetByHand && DueOn is { } hand && hand >= receipt.ReceivedOn
                           && (StatutoryDueOn is not { } law || hand <= law);
        if (!keepHandDate)
        {
            DueOn = StatutoryDueOn ?? CourtOrderDates.TargetDueOn(receipt.ReceivedOn, targetDays);
            DueSetByHand = false;
            DueNote = null;
        }
        DueBasis = StatutoryDueOn is null ? CourtOrders.AgencyTargetBasis : kind.DateRule.Basis;
    }

    private CourtOrderMatter AddMatterCore(CourtOrderMatterDetails details, DateOnly today)
    {
        if (_matters.Count >= CourtOrders.MaxMatters)
            throw new DomainException("court-order.matter", $"An order lists at most {CourtOrders.MaxMatters} matters.");
        var description = Clean(details.Description, CourtOrders.MatterDescriptionMaxLength, "court-order.matter")
            ?? throw new DomainException("court-order.matter", "Say what the matter is, as the order lists it.");
        if (details.ArrestOrConductOn is { } on && on > today || details.OffenseOn is { } offense && offense > today)
            throw new DomainException("court-order.date", "A matter's dates cannot be in the future.");

        var matter = new CourtOrderMatter(Id, details with
        {
            Description = description,
            CaseNumber = Clean(details.CaseNumber, CourtOrders.CauseNumberMaxLength, "court-order.matter"),
            ArrestingAgency = Clean(details.ArrestingAgency, CourtOrders.ArrestingAgencyMaxLength, "court-order.matter"),
            StateTrackingNumber = Clean(details.StateTrackingNumber, CourtOrders.TrackingNumberMaxLength, "court-order.matter"),
        });
        _matters.Add(matter);
        return matter;
    }

    private void Decide(CourtOrderScopeLine line, string disposition, Guid? personNameId, string? note, bool? retainClosed)
    {
        var allowed = CourtOrders.AllowedDispositions(Effect, line.RecordType, ReturnOnly);
        if (!allowed.Contains(disposition))
            throw new DomainException("court-order.disposition",
                allowed.Count == 0
                    ? "This kind of order does not reach that kind of record."
                    : $"For this record, use one of: {string.Join(", ", allowed)}.");

        var needsPerson = CourtOrders.NeedsPerson(disposition, line.RecordType);
        if (needsPerson && (personNameId is null || personNameId == Guid.Empty))
            throw new DomainException("court-order.person", "Name the person the order concerns on this record.");

        var text = Clean(note, CourtOrders.NoteMaxLength, "court-order.note");
        if (CourtOrders.NeedsNote(disposition) && text is null)
            throw new DomainException("court-order.note",
                disposition switch
                {
                    CourtOrders.Retain => "Quote the order's retention clause.",
                    CourtOrders.Obliterate => "Say why removing the whole record is impracticable; the court is told so.",
                    _ => "Say why the record is exempt.",
                });
        if (disposition == CourtOrders.Retain && retainClosed is null)
            throw new DomainException("court-order.disposition", "Say whether the retained record is closed or stays in ordinary use.");

        line.Decide(disposition, needsPerson ? personNameId : null, text, disposition == CourtOrders.Retain ? retainClosed : null);
    }

    private void ScopeChanged(string what)
    {
        ClearProposedClose();
        ScopeVersion = Guid.NewGuid();
        MarkContentChanged();
        AddDomainEvent(Changed(what));
        if (Status is CourtOrders.Scoped or CourtOrders.Confirmed)
        {
            ClearScopeSteps();
            var from = Status;
            Status = CourtOrders.Received;
            AddDomainEvent(new CourtOrderStatusChangedDomainEvent(Id, Year, Number, from, Status));
        }
    }

    /// <summary>
    /// What a scope is judged against: who the order is about, which court and cause, the law it cites and whether it
    /// is return-only. The day it became final and a hearing date are not part of it: they are typed later and change
    /// nothing about which records the order reaches.
    /// </summary>
    private (string?, string?, string?, DateOnly?, string, DateOnly?, string?, bool) WhatTheOrderSays() =>
        (Court, CauseNumber, County, SignedOn, SubjectName, SubjectDateOfBirth, Authority, ReturnOnly);

    /// <summary>
    /// The second person confirms a scope against what the order says, so a correction to that, or to its matters,
    /// makes the version they read stale (D32). A scope still waiting stays declared and is read again; a scope
    /// already confirmed loses its confirmation and waits for it again, so nothing is carried out on a confirmation
    /// given for another person or another case.
    /// </summary>
    private void WhatTheOrderSaysChanged()
    {
        if (Status is not (CourtOrders.Scoped or CourtOrders.Confirmed))
            return;
        ScopeVersion = Guid.NewGuid();
        if (Status != CourtOrders.Confirmed)
            return;
        ConfirmedAtUtc = null;
        ConfirmedByUserId = null;
        Status = CourtOrders.Scoped;
        AddDomainEvent(new CourtOrderStatusChangedDomainEvent(Id, Year, Number, CourtOrders.Confirmed, Status));
    }

    private void ClearScopeSteps()
    {
        ScopedAtUtc = null;
        ScopedByUserId = null;
        ConfirmedAtUtc = null;
        ConfirmedByUserId = null;
    }

    private void SetStatus(string status)
    {
        ClearProposedClose();
        var from = Status;
        Status = status;
        MarkContentChanged();
        AddDomainEvent(new CourtOrderStatusChangedDomainEvent(Id, Year, Number, from, status));
    }

    private CourtOrderChangedDomainEvent Changed(string what) => new(Id, Year, Number, what);

    private static string? Clean(string? value, int maxLength, string code)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (trimmed is { Length: var length } && length > maxLength)
            throw new DomainException(code, $"At most {maxLength} characters.");
        return trimmed;
    }
}
