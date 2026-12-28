using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>Who asked. Personal information: never in an event, an audit message or a release copy (decision D3).</summary>
/// <param name="Kind">One of <see cref="ReleaseRequests.RequesterKinds"/>; for the agency's own reporting only.</param>
public sealed record ReleaseRequester(string Name, string? Organization, string? Contact, string Kind);

/// <summary>How and when a request arrived (decision D4).</summary>
/// <param name="ReceivedOn">The agency calendar date the clock counts from.</param>
/// <param name="Via">One of <see cref="ReleaseRequests.ReceivedVia"/>.</param>
/// <param name="PostmarkedOn">For a mailed request whose receipt date could not be established: the postmark.</param>
public sealed record ReleaseReceipt(DateTime ReceivedAtUtc, DateOnly ReceivedOn, string Via, DateOnly? PostmarkedOn);

/// <summary>A record in this system that a request names (an incident the requester identified).</summary>
public sealed class ReleaseRequestRecordLink
{
    public Guid Id { get; private set; }
    public Guid RequestId { get; private set; }

    /// <summary>"Incident" in this item (decision D22).</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    private ReleaseRequestRecordLink() { }

    internal ReleaseRequestRecordLink(Guid requestId, string recordType, Guid recordId)
    {
        Id = Guid.NewGuid();
        RequestId = requestId;
        RecordType = recordType;
        RecordId = recordId;
    }
}

/// <summary>A dated step on a request: what the law asks for and the clerk did, with who and when (decision D7).</summary>
public sealed class ReleaseRequestEntry
{
    public Guid Id { get; private set; }
    public Guid RequestId { get; private set; }

    /// <summary>One of the entry kinds in <see cref="ReleaseRequests"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The day the step was taken or the date it set (a certified production date), in the agency's calendar.</summary>
    public DateOnly? OnDate { get; private set; }

    public string? Note { get; private set; }
    public DateTime AtUtc { get; private set; }
    public Guid ByUserId { get; private set; }

    private ReleaseRequestEntry() { }

    internal ReleaseRequestEntry(Guid requestId, string kind, DateOnly? onDate, string? note, DateTime atUtc, Guid byUserId)
    {
        Id = Guid.NewGuid();
        RequestId = requestId;
        Kind = kind;
        OnDate = onDate;
        Note = note;
        AtUtc = atUtc;
        ByUserId = byUserId;
    }
}

/// <summary>
/// A public information request (roadmap 1.19): who asked, what for, when it arrived, its dates, where it stands and
/// what was released. Numbered per agency and year (<c>R-2026-000012</c>). The deadlines are worked out when it is
/// logged (<see cref="ReleaseDeadlinePolicy"/>) and stored, so they move only when the received date is corrected, the
/// clerk restarts the clock on a clarification answer, or a deposit's arrival is written down or reversed, never because the
/// calendar or a setting changed later.
/// Nothing is removed: entries are added, a closed request is reopened with a reason.
/// </summary>
public sealed class ReleaseRequest : AggregateRoot, IMultiTenant, IAgencyOwned, IContentVersioned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    public int Year { get; private set; }
    public long Number { get; private set; }

    public string RequesterName { get; private set; } = string.Empty;
    public string? RequesterOrganization { get; private set; }
    public string? RequesterContact { get; private set; }
    public string RequesterKind { get; private set; } = ReleaseRequests.PublicRequester;

    public DateTime ReceivedAtUtc { get; private set; }
    public DateOnly ReceivedOn { get; private set; }
    public string ReceivedVia { get; private set; } = ReleaseRequests.Email;
    public DateOnly? PostmarkedOn { get; private set; }

    /// <summary>What was asked for, in the requester's terms. Free text: never in an event.</summary>
    public string Description { get; private set; } = string.Empty;

    /// <summary>
    /// The day the deadlines count from: <see cref="ReceivedOn"/>, or, when later, the date of a clarification answer the clerk
    /// restarted the clock on or the day a deposit arrived (<see cref="RecordDepositReceived"/>).
    /// </summary>
    public DateOnly ClockStartsOn { get; private set; }

    /// <summary>The law's date where the state's law is on file (Texas: 10th business day, 552.301(b)), from <see cref="ClockStartsOn"/>.</summary>
    public DateOnly? StatutoryDueOn { get; private set; }

    /// <summary>The law's date as first worked out from the receipt, kept when the clerk restarts the clock (D6).</summary>
    public DateOnly? OriginalStatutoryDueOn { get; private set; }

    /// <summary>The production date where the law sets one (Texas: 552.221(d), (f), (g)), from the earliest possible receipt.</summary>
    public DateOnly? ProductionDueOn { get; private set; }

    /// <summary>The date and hour certified to the requester as when the information will be available (Texas: 552.221(d)).</summary>
    public DateOnly? ProductionPromisedOn { get; private set; }

    /// <summary>
    /// The agency's own target (<c>ReleaseResponseDays</c>, never later than the law's dates), worked out with the other
    /// dates and stored, so a later settings change never moves it (D6).
    /// </summary>
    public DateOnly? TargetDueOn { get; private set; }

    /// <summary>A due date the clerk set by hand, never later than <see cref="StatutoryDueOn"/>.</summary>
    public DateOnly? DueOnSetByHand { get; private set; }

    /// <summary>The date the request is due: the earliest of the statutory date, the agency's target and the clerk's date.</summary>
    public DateOnly? DueOn { get; private set; }

    /// <summary>Set when a ruling is requested (Texas: 15th business day, 552.301(e)).</summary>
    public DateOnly? RulingSubmissionDueOn { get; private set; }

    public DateOnly? ClarificationSentOn { get; private set; }

    /// <summary>One of <see cref="ReleaseRequests.ClarificationMethods"/>.</summary>
    public string? ClarificationMethod { get; private set; }

    /// <summary>Considered withdrawn if no written answer arrives by this day (Texas: 552.222(d)).</summary>
    public DateOnly? ClarificationWithdrawalOn { get; private set; }

    public string Status { get; private set; } = ReleaseRequests.Open;
    public string? Disposition { get; private set; }

    /// <summary>On closing: what was released, including anything outside this system (video, 911 audio).</summary>
    public string? ClosingSummary { get; private set; }

    public DateTime? ClosedAtUtc { get; private set; }
    public Guid? AssignedToUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }

    /// <inheritdoc />
    public Guid ContentVersion { get; private set; }

    private readonly List<ReleaseRequestEntry> _entries = [];
    public IReadOnlyList<ReleaseRequestEntry> Entries => _entries.AsReadOnly();

    private readonly List<ReleaseRequestRecordLink> _recordLinks = [];
    public IReadOnlyList<ReleaseRequestRecordLink> RecordLinks => _recordLinks.AsReadOnly();

    public string DisplayNumber => ReleaseRequests.FormatNumber(Year, Number);

    /// <summary>The earliest day the request could have arrived: the postmark of a mailed request whose receipt is unknown.</summary>
    public DateOnly EarliestReceipt => PostmarkedOn is { } postmark && postmark < ReceivedOn ? postmark : ReceivedOn;
    public bool IsClosed => Status == ReleaseRequests.Closed;

    /// <summary>A ruling was requested (an entry, so it holds where no ruling submission date is on file).</summary>
    public bool RulingWasRequested => _entries.Any(e => e.Kind == ReleaseRequests.RulingRequestedEntry);

    private DateOnly? RulingRequestedOn => _entries.FirstOrDefault(e => e.Kind == ReleaseRequests.RulingRequestedEntry)?.OnDate;

    /// <summary>The latest clarification request has no answer recorded after it.</summary>
    public bool ClarificationIsUnanswered =>
        _entries.Where(e => e.Kind is ReleaseRequests.ClarificationSent or ReleaseRequests.ClarificationAnswered)
            .OrderBy(e => e.AtUtc).LastOrDefault()?.Kind == ReleaseRequests.ClarificationSent;

    private ReleaseRequest() { } // EF Core materialization: must not raise events.

    /// <summary>Logs a request that arrived.</summary>
    /// <param name="today">Today on the agency's calendar: a request cannot be received later than today.</param>
    public static ReleaseRequest Log(
        Guid jurisdictionId, Guid agencyId, int year, long number, ReleaseRequester requester, ReleaseReceipt receipt,
        string description, IReadOnlyCollection<(string RecordType, Guid RecordId)> recordLinks, DateOnly? dueOnSetByHand,
        ReleaseDeadlinePolicy policy, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        if (jurisdictionId == Guid.Empty) throw new ArgumentException("A request belongs to a jurisdiction.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty) throw new ArgumentException("A request belongs to an agency.", nameof(agencyId));
        if (number < 1) throw new ArgumentOutOfRangeException(nameof(number), "Request numbers start at 1.");
        ArgumentNullException.ThrowIfNull(policy);

        var request = new ReleaseRequest
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Year = year,
            Number = number,
            CreatedAtUtc = nowUtc,
            CreatedByUserId = byUserId,
        };
        request.SetRequester(requester);
        request.SetDescription(description);
        request.SetReceipt(receipt, policy, today, nowUtc);
        request.SetLinks(recordLinks);
        request.SetDueOnByHand(dueOnSetByHand);
        request.MarkContentChanged();
        request.AddDomainEvent(new ReleaseRequestLoggedDomainEvent(
            request.Id, year, number, request.ReceivedOn, request.StatutoryDueOn, request.DueOn));
        return request;
    }

    /// <summary>Corrects the request's details. A corrected received date recomputes the deadlines from it (D6).</summary>
    public void Correct(
        ReleaseRequester requester, ReleaseReceipt receipt, string description,
        IReadOnlyCollection<(string RecordType, Guid RecordId)> recordLinks, DateOnly? dueOnSetByHand,
        ReleaseDeadlinePolicy policy, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        EnsureNotClosed();
        ArgumentNullException.ThrowIfNull(policy);

        var receivedBefore = ReceivedOn;
        var dueBefore = DueOn;
        SetRequester(requester);
        SetDescription(description);
        // Recomputes the stored dates only when the received date or the postmark changed; a new channel or time of day
        // on the same date moves nothing, and a clock restarted on a clarification answer stays restarted.
        SetReceipt(receipt, policy, today, nowUtc);
        // A corrected channel changes whether an e-mailed clarification counts toward withdrawal (552.222(g)). A date
        // was given only when the consequence was stated, so it is worked out again; none is added.
        if (Status == ReleaseRequests.AwaitingClarification && ClarificationWithdrawalOn is not null
            && ClarificationSentOn is { } sent && ClarificationMethod is { } method)
            ClarificationWithdrawalOn = policy.ClarificationWithdrawalOn(sent, method, consequenceStated: true, ReceivedVia);
        SetLinks(recordLinks);
        SetDueOnByHand(dueOnSetByHand);

        var what = receivedBefore != ReceivedOn ? $"received date corrected to {ReceivedOn:MM/dd/yyyy}"
            : dueBefore != DueOn ? "due date changed"
            : "details corrected";
        AddEntry(ReleaseRequests.Corrected, null, null, byUserId, nowUtc);
        Changed(what);
    }

    /// <summary>A written request for clarification or narrowing was sent (Texas: 552.222(b)). The original dates stay.</summary>
    /// <param name="method">One of <see cref="ReleaseRequests.ClarificationMethods"/>, for the 552.222(f) and (g) rules.</param>
    /// <param name="consequenceStated">It stated what happens if the requester does not answer (552.222(e)).</param>
    public void RecordClarificationSent(
        DateOnly sentOn, string method, bool consequenceStated, string? note, ReleaseDeadlinePolicy policy, DateOnly today,
        Guid byUserId, DateTime nowUtc)
    {
        if (!ReleaseRequests.ClarificationMethods.Contains(method))
            throw new DomainException("release.clarification.method", $"'{method}' is not a way a clarification request is sent.");
        EnsureNotClosed();
        if (Status == ReleaseRequests.AwaitingClarification)
            throw new DomainException("release.clarification.pending", "A clarification request is already waiting for an answer.");
        EnsureDay(sentOn, today, "sent");
        if (sentOn < ReceivedOn)
            throw new DomainException("release.clarification.before-received", "A clarification request cannot be sent before the request was received.");

        ClarificationSentOn = sentOn;
        ClarificationMethod = method;
        ClarificationWithdrawalOn = policy.ClarificationWithdrawalOn(sentOn, method, consequenceStated, ReceivedVia);
        Status = ReleaseRequests.AwaitingClarification;
        var how = $"Sent by {method switch { ReleaseRequests.CertifiedMailToRequester => "certified mail", ReleaseRequests.EmailToRequester => "e-mail", _ => "another way" }}" +
                  (consequenceStated ? ", stating the consequence of no answer." : ".");
        AddEntry(ReleaseRequests.ClarificationSent, sentOn, Trim(Join(how, note), ReleaseRequests.EntryNoteMaxLength), byUserId, nowUtc);
        Changed("clarification requested");
    }

    /// <summary>
    /// The requester's written answer arrived. The request is open again (or back with the ruling authority). With
    /// <paramref name="restartClock"/> the deadlines count again from the answer's date: an explicit step with a
    /// required note, because the statute text does not say so (decision D6).
    /// </summary>
    public void RecordClarificationAnswered(
        DateOnly answeredOn, bool restartClock, string? note, ReleaseDeadlinePolicy policy, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        if (Status != ReleaseRequests.AwaitingClarification || ClarificationSentOn is not { } sent)
            throw new DomainException("release.clarification.none", "No clarification request is waiting for an answer.");
        EnsureDay(answeredOn, today, "answered");
        if (answeredOn < sent)
            throw new DomainException("release.clarification.before-sent", "The answer cannot arrive before the clarification request was sent.");
        var trimmed = Trim(note, ReleaseRequests.EntryNoteMaxLength);
        if (restartClock && trimmed is null)
            throw new DomainException("release.clarification.restart-note", "Say why the deadlines count again from the answer.");

        // The clock never moves back: a deposit that arrived after this answer keeps its day.
        var restarted = RestartedNote;
        if (restartClock && answeredOn >= ClockStartsOn)
            CountFrom(answeredOn, policy);
        else if (restartClock)
            restarted = $"{RestartedNote} They count from {ClockStartsOn:MM/dd/yyyy} all the same, which is later.";
        Status = RulingWasRequested ? ReleaseRequests.RulingRequested : ReleaseRequests.Open;
        ClarificationWithdrawalOn = null;
        AddEntry(ReleaseRequests.ClarificationAnswered, answeredOn,
            restartClock ? Trim(Join(restarted, trimmed), ReleaseRequests.EntryNoteMaxLength) : trimmed, byUserId, nowUtc);
        Changed(restartClock ? "clarification received, deadlines restarted" : "clarification received");
    }

    /// <summary>A ruling was requested on what the agency wishes to withhold (Texas: the Attorney General, 552.301(b)).</summary>
    public void RecordRulingRequested(DateOnly requestedOn, string? note, ReleaseDeadlinePolicy policy, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        EnsureNotClosed();
        if (RulingWasRequested)
            throw new DomainException("release.ruling.pending", "A ruling has already been requested.");
        if (Status == ReleaseRequests.AwaitingClarification)
            throw new DomainException("release.clarification.pending", "Record the clarification answer first.");
        EnsureDay(requestedOn, today, "requested");
        if (requestedOn < ReceivedOn)
            throw new DomainException("release.ruling.before-received", "A ruling cannot be requested before the request was received.");

        // A deposit that arrived after the ruling was requested moves no date, in whichever order the two are written down.
        var depositAfter = StandingDepositDays().Any(d => d > requestedOn);
        AddEntry(ReleaseRequests.RulingRequestedEntry, requestedOn,
            Trim(depositAfter ? Join("The deposit that arrived after this date moves no deadline.", note) : note, ReleaseRequests.EntryNoteMaxLength), byUserId, nowUtc);
        if (depositAfter)
            CountFrom(ClockDay(), policy);
        RulingSubmissionDueOn = policy.RulingSubmissionDueOn(ClockStartsOn);
        Status = ReleaseRequests.RulingRequested;
        Changed("ruling requested");
    }

    /// <summary>Records a step the clerk took by hand (<see cref="ReleaseRequests.ClerkEntryKinds"/>).</summary>
    public void RecordStep(string kind, DateOnly? onDate, string? note, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        if (!ReleaseRequests.ClerkEntryKinds.Contains(kind))
            throw new DomainException("release.entry.kind", $"'{kind}' is not a step a clerk records.");
        if (kind != ReleaseRequests.Note)
            EnsureNotClosed();
        var trimmed = Trim(note, ReleaseRequests.EntryNoteMaxLength);
        if (kind == ReleaseRequests.Note && trimmed is null)
            throw new DomainException("release.entry.note", "A note needs text.");
        if (kind == ReleaseRequests.ProductionDateCertified && onDate is null)
            throw new DomainException("release.entry.date", "Give the date the information will be available.");
        if (onDate is { } day && kind != ReleaseRequests.ProductionDateCertified)
            EnsureDay(day, today, "taken");
        if (kind == ReleaseRequests.ProductionDateCertified
            && (onDate < EarliestReceipt || onDate > today.AddDays(ReleaseRequests.MaxProductionPromiseDays)))
            throw new DomainException("release.entry.date",
                $"The date the information will be available is after the request arrived and within {ReleaseRequests.MaxProductionPromiseDays} days of today.");

        if (kind == ReleaseRequests.ProductionDateCertified)
            ProductionPromisedOn = onDate;
        if (kind == ReleaseRequests.PreviousDetermination && trimmed is null)
            throw new DomainException("release.entry.note", "Name the previous determination relied on.");

        AddEntry(kind, onDate, trimmed, byUserId, nowUtc);
        Changed(ReleaseRequests.EntryLabel(kind, StateProfile.Unknown).ToLowerInvariant());
    }

    /// <summary>
    /// Saves the address a clerk typed on a letter as the requester's contact (roadmap 3.4): a correction of that one field, with
    /// its entry, so the next letter starts from it.
    /// </summary>
    public void CorrectRequesterContact(string? contact, Guid byUserId, DateTime nowUtc)
    {
        EnsureNotClosed();
        var trimmed = Trim(contact, ReleaseRequests.RequesterContactMaxLength);
        if (trimmed == RequesterContact)
            return;
        RequesterContact = trimmed;
        AddEntry(ReleaseRequests.Corrected, null, null, byUserId, nowUtc);
        Changed("details corrected");
    }

    /// <summary>
    /// Writes a step about the request's cost (roadmap 3.4; <see cref="ReleaseRequests.FeeEntryKinds"/>). It moves no date:
    /// only a deposit's arrival does (<see cref="RecordDepositReceived"/>). Money taken or given back is also written on a closed request.
    /// </summary>
    /// <param name="audited">
    /// What the audit trail says of the step beside its kind: the amount and the statement it is on. This entry's own row can be
    /// changed in the database; the audit row is sealed, so an amount that was told, paid or waived is in both. Never a word
    /// somebody typed, a receipt number or who paid.
    /// </param>
    public void RecordFeeStep(string kind, DateOnly? onDate, string? note, string? audited, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        if (!ReleaseRequests.FeeEntryKinds.Contains(kind) || kind is ReleaseRequests.DepositReceived or ReleaseRequests.DepositReversed)
            throw new DomainException("release.entry.kind", $"'{kind}' is not a cost step.");
        if (!ReleaseRequests.FeeEntryKindsOnClosed.Contains(kind))
            EnsureNotClosed();
        if (onDate is { } day)
            EnsureFeeDay(day, today);
        AddEntry(kind, onDate, Trim(note, ReleaseRequests.EntryNoteMaxLength), byUserId, nowUtc);
        Changed(With(ReleaseRequests.EntryLabel(kind, StateProfile.Unknown).ToLowerInvariant(), audited));
    }

    /// <summary>The requester's change in answer to a deposit request was already logged as a separate request (Texas: 552.263(e-1)).</summary>
    public bool WasChangedIntoNewRequest => _entries.Any(e => e.Kind == ReleaseRequests.ChangedIntoNewRequest);

    /// <summary>A day given for a step about the cost: not in the future, nor before the request. Checked before any day is counted from it.</summary>
    public void EnsureFeeDay(DateOnly day, DateOnly today)
    {
        EnsureDay(day, today, "billed");
        if (day < EarliestReceipt)
            throw new DomainException("release.fees.before-received", "That day is before the request was received.");
    }

    /// <summary>
    /// The deposit asked for under the state's law arrived (Texas: Gov't Code 552.263(e)): the request counts as received that
    /// day for the charges and for asking for a ruling, so <see cref="ClockStartsOn"/> moves to it and the statutory date and the
    /// agency's target are worked out again, the first statutory date kept. The production date counts from the receipt and
    /// does not move (552.263(e) names subchapters F and G, not E). A deposit that arrived after a ruling was requested is only
    /// written down: the day the comments are due would move with the clock. The two dates decide that, not which was written
    /// down first. The clock never moves back.
    /// </summary>
    /// <param name="audited">The amount and the statement, for the audit trail (<see cref="RecordFeeStep"/>).</param>
    public void RecordDepositReceived(DateOnly receivedOn, string? note, string? audited, ReleaseDeadlinePolicy policy, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureNotClosed();
        EnsureDay(receivedOn, today, "paid a deposit");
        if (receivedOn < ReceivedOn)
            throw new DomainException("release.fees.before-received", "A deposit cannot arrive before the request was received.");

        var moves = false;
        string effect;
        if (!MovesTheClock(receivedOn))
        {
            effect = "A ruling was already requested: the dates stay.";
        }
        else if (receivedOn > ClockStartsOn && policy.State.ReleaseFeeRules is { } rules)
        {
            moves = true;
            CountFrom(receivedOn, policy);
            effect = $"The request counts as received on this date ({rules.DepositReceivedCitation}); the production date is unchanged.";
        }
        else
        {
            effect = "The dates stay.";
        }
        AddEntry(ReleaseRequests.DepositReceived, receivedOn, Trim(Join(effect, note), ReleaseRequests.EntryNoteMaxLength), byUserId, nowUtc);
        Changed(With(moves ? "deposit received and deadlines restarted" : "deposit received", audited));
    }

    private const string RestartedNote = "Deadlines restarted from this date.";

    /// <summary>
    /// The day the deadlines count from, worked out from what stands on the request: the day of receipt as it reads now, a later
    /// clarification answer they were restarted on, or a later deposit that moves them (<see cref="MovesTheClock"/>).
    /// </summary>
    /// <param name="without">The day of a deposit being taken back, which no longer counts.</param>
    private DateOnly ClockDay(DateOnly? without = null)
    {
        var deposits = StandingDepositDays();
        if (without is { } reversed)
            deposits.Remove(reversed);
        return _entries
            .Where(e => e.Kind == ReleaseRequests.ClarificationAnswered && e.Note?.StartsWith(RestartedNote, StringComparison.Ordinal) == true)
            .Select(e => e.OnDate ?? ReceivedOn)
            .Concat(deposits.Where(MovesTheClock))
            .Append(ReceivedOn)
            .Max();
    }

    /// <summary>The days of the deposits on the request, those taken back left out; a day twice where two came on it.</summary>
    private List<DateOnly> StandingDepositDays()
    {
        List<DateOnly> DaysOf(string kind) => _entries.Where(e => e.Kind == kind).Select(e => e.OnDate).OfType<DateOnly>().ToList();
        var days = DaysOf(ReleaseRequests.DepositReceived);
        foreach (var reversed in DaysOf(ReleaseRequests.DepositReversed))
            days.Remove(reversed);
        return days;
    }

    /// <summary>A deposit moves the clock unless a ruling was requested on a day before it arrived.</summary>
    private bool MovesTheClock(DateOnly depositArrivedOn) => RulingRequestedOn is not { } asked || depositArrivedOn <= asked;

    private void CountFrom(DateOnly day, ReleaseDeadlinePolicy policy)
    {
        ClockStartsOn = day;
        RecomputeDeadlines(policy, keepOriginal: true);
    }

    /// <summary>
    /// A deposit's arrival was entered by mistake and is taken back: the clock counts from the day it would without that entry
    /// (<see cref="ClockDay"/>). Also after a ruling was requested: the deposit never came, so the law's dates are those without
    /// it, and a ruling asked for after them shows as late, until the arrival is entered again as it should have been.
    /// </summary>
    public void ReverseDepositReceived(DateOnly receivedOn, string reason, string? audited, ReleaseDeadlinePolicy policy, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var trimmed = Trim(reason, ReleaseRequests.ReasonMaxLength)
            ?? throw new DomainException("release.fees.reason", "Say why the entry is reversed.");
        var day = ClockDay(without: receivedOn);
        var restored = day != ClockStartsOn;
        if (restored)
            CountFrom(day, policy);
        AddEntry(ReleaseRequests.DepositReversed, receivedOn,
            $"The deposit's arrival was entered by mistake. {(restored ? "The deadlines count again as before it. " : "")}{trimmed}", byUserId, nowUtc);
        Changed(With(restored ? "deposit entry reversed and deadlines restored" : "deposit entry reversed", audited));
    }

    private static string With(string what, string? audited) => audited is null ? what : $"{what}: {audited}";

    /// <summary>Notes on the request that a release copy was issued under it (written by the issue command).</summary>
    public void RecordCopyIssued(int copySequence, string outputNumber, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        // A close that committed while the copy was being drawn wins: the copy is not saved under a closed request.
        EnsureNotClosed();
        AddEntry(ReleaseRequests.CopyIssued, today, $"{NoteOf(copySequence)}{outputNumber}.", byUserId, nowUtc);
        Changed($"release copy {copySequence} issued");
    }

    /// <summary>Whether an entry is the note that this copy was issued (<see cref="RecordCopyIssued"/>).</summary>
    public static bool NotesIssueOf(ReleaseRequestEntry entry, int copySequence) =>
        entry.Kind == ReleaseRequests.CopyIssued && entry.Note?.StartsWith(NoteOf(copySequence), StringComparison.Ordinal) == true;

    private static string NoteOf(int copySequence) => $"Release copy {copySequence}, output ";

    public void Assign(Guid? userId, Guid byUserId, DateTime nowUtc)
    {
        EnsureNotClosed();
        if (AssignedToUserId == userId) return;
        AssignedToUserId = userId;
        Changed(userId is null ? "unassigned" : "assigned");
    }

    /// <summary>
    /// A ruling is needed and not yet asked for (D8): an issued copy withholds something under a code that needs one,
    /// and neither a ruling request nor a previous determination is recorded.
    /// </summary>
    public bool RulingOutstanding(bool issuedCopiesWithholdUnderRuling) =>
        issuedCopiesWithholdUnderRuling && !RulingWasRequested && _entries.All(e => e.Kind != ReleaseRequests.PreviousDetermination);

    /// <summary>The ruling was asked for after the law's date (Texas: the 10th business day, 552.301(b)), if one was.</summary>
    public bool RulingRequestedLate =>
        StatutoryDueOn is { } due && _entries.Any(e => e.Kind == ReleaseRequests.RulingRequestedEntry && e.OnDate > due);

    /// <summary>
    /// Closes the request with its disposition and a summary of what was released (D8). A request whose issued copies
    /// withheld anything is not closed as released in full; while a ruling is outstanding it is closed only as
    /// withdrawn; and where the state's law requires a ruling to withhold (Texas: Gov't Code 552.301(a)), closing as
    /// withheld needs a ruling request or a previous determination on record. Withholding without one presumes the
    /// information public (552.302).
    /// </summary>
    public void Close(string disposition, string summary, Guid byUserId, DateTime nowUtc, ReleaseClosingFacts facts = default)
    {
        EnsureNotClosed();
        if (!ReleaseRequests.Dispositions.Contains(disposition))
            throw new DomainException("release.disposition", $"'{disposition}' is not a disposition.");
        if (disposition == ReleaseRequests.ReleasedInFull && facts.CopiesWithholdAnything)
            throw new DomainException("release.disposition.withheld",
                "An issued copy withholds information. Close the request as released in part.");
        var rulingOnRecord = RulingWasRequested || _entries.Any(e => e.Kind == ReleaseRequests.PreviousDetermination);
        if (disposition != ReleaseRequests.Withdrawn
            && (RulingOutstanding(facts.CopiesWithholdUnderRuling)
                || (disposition == ReleaseRequests.Withheld && facts.RulingRequiredToWithhold && !rulingOnRecord)))
            throw new DomainException("release.ruling.needed",
                "Information is withheld under an exception that needs a ruling. Record the ruling request or the previous determination relied on first.");
        var trimmed = Trim(summary, ReleaseRequests.SummaryMaxLength)
            ?? throw new DomainException("release.summary", "Say what was released or why nothing was.");

        Status = ReleaseRequests.Closed;
        Disposition = disposition;
        ClosingSummary = trimmed;
        ClosedAtUtc = nowUtc;
        AddEntry(ReleaseRequests.ClosedEntry, null, ReleaseRequests.DispositionLabel(disposition), byUserId, nowUtc);
        Changed($"closed: {ReleaseRequests.DispositionLabel(disposition).ToLowerInvariant()}");
    }

    /// <summary>Reopens a request closed in error. Its dates are unchanged.</summary>
    public void Reopen(string reason, Guid byUserId, DateTime nowUtc)
    {
        if (!IsClosed)
            throw new DomainException("release.not-closed", "The request is not closed.");
        var trimmed = Trim(reason, ReleaseRequests.ReasonMaxLength)
            ?? throw new DomainException("release.reopen.reason", "Say why the request is reopened.");

        // Back where it stood: waiting on an unanswered clarification, with the ruling authority, or open.
        Status = ClarificationIsUnanswered ? ReleaseRequests.AwaitingClarification
            : RulingWasRequested ? ReleaseRequests.RulingRequested
            : ReleaseRequests.Open;
        Disposition = null;
        ClosingSummary = null;
        ClosedAtUtc = null;
        AddEntry(ReleaseRequests.Reopened, null, trimmed, byUserId, nowUtc);
        Changed("reopened");
    }

    /// <summary>Refuses a save made against an older version (#278).</summary>
    public void EnsureVersion(Guid? expected)
    {
        if (expected is { } version && version != ContentVersion)
            throw new RecordVersionConflictException("request");
    }

    /// <inheritdoc />
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    public bool IsSavedSeparately(string column) => false;

    private void SetRequester(ReleaseRequester requester)
    {
        ArgumentNullException.ThrowIfNull(requester);
        RequesterName = Trim(requester.Name, ReleaseRequests.RequesterNameMaxLength)
            ?? throw new DomainException("release.requester", "Name the requester.");
        RequesterOrganization = Trim(requester.Organization, ReleaseRequests.RequesterOrganizationMaxLength);
        RequesterContact = Trim(requester.Contact, ReleaseRequests.RequesterContactMaxLength);
        RequesterKind = ReleaseRequests.RequesterKinds.Contains(requester.Kind)
            ? requester.Kind
            : throw new DomainException("release.requester.kind", $"'{requester.Kind}' is not a kind of requester.");
    }

    private void SetDescription(string description) =>
        Description = Trim(description, ReleaseRequests.DescriptionMaxLength)
            ?? throw new DomainException("release.description", "Say what was asked for.");

    /// <summary>
    /// Sets how and when the request arrived. On logging it works out every date; on a correction it recomputes them only
    /// when the received date or the postmark changed (D6), keeping a clock the clerk restarted on a clarification answer.
    /// </summary>
    private void SetReceipt(ReleaseReceipt receipt, ReleaseDeadlinePolicy policy, DateOnly today, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (!ReleaseRequests.ReceivedVia.Contains(receipt.Via))
            throw new DomainException("release.via", $"'{receipt.Via}' is not a way a request arrives.");
        if (receipt.PostmarkedOn is not null && receipt.Via != ReleaseRequests.Mail)
            throw new DomainException("release.postmark", "Only a mailed request has a postmark.");
        var receivedAt = DateTime.SpecifyKind(receipt.ReceivedAtUtc, DateTimeKind.Utc);
        if (receivedAt > nowUtc + ReleaseRequests.ClockSkew)
            throw new DomainException("release.date.future", "A request cannot be received at a time that has not come yet.");

        if (receipt.PostmarkedOn is { } p)
            EnsureDay(p, today, "postmarked");
        else
            EnsureDay(receipt.ReceivedOn, today, "received");

        // Only a new postmark, or for a request without one a new received date, moves the dates: a postmarked request's
        // deemed date depends on the calendar and on when it was in hand, neither of which a correction should re-read.
        var logging = ReceivedOn == default;
        var datesChanged = logging || receipt.PostmarkedOn != PostmarkedOn
            || (receipt.PostmarkedOn is null && receipt.ReceivedOn != ReceivedOn);
        var restarted = !logging && ClockStartsOn != ReceivedOn;

        ReceivedAtUtc = receivedAt;
        ReceivedVia = receipt.Via;
        if (!datesChanged)
            return;

        // 552.301(a-1): a mailed request whose receipt date cannot be established counts from the third business day after
        // the postmark. It was in hand on the day it was recorded as received (and today at the latest), so a deemed date
        // after that would push the deadlines past the law's.
        var receivedOn = receipt.PostmarkedOn is { } postmark ? policy.ReceivedOnFromPostmark(postmark) : receipt.ReceivedOn;
        if (receipt.PostmarkedOn is not null)
        {
            var inHand = receipt.ReceivedOn < today ? receipt.ReceivedOn : today;
            if (receivedOn > inHand)
                receivedOn = inHand;
        }
        if (restarted && receivedOn > ClockStartsOn)
            throw new DomainException("release.received.after-restart",
                $"The request cannot have arrived after {ClockStartsOn:MM/dd/yyyy}, the day its deadlines count from since a clarification answer or a deposit.");

        PostmarkedOn = receipt.PostmarkedOn;
        ReceivedOn = receivedOn;
        if (restarted)
        {
            OriginalStatutoryDueOn = policy.StatutoryDueOn(receivedOn);
            RecomputeDeadlines(policy, keepOriginal: true);
        }
        else
        {
            ClockStartsOn = receivedOn;
            RecomputeDeadlines(policy);
        }
    }

    private void SetDueOnByHand(DateOnly? dueOnSetByHand)
    {
        if (dueOnSetByHand is { } byHand)
        {
            if (byHand < EarliestReceipt)
                throw new DomainException("release.due.before-received", "The due date cannot be before the request was received.");
            if (LawsDate is { } law && byHand > law)
                throw new DomainException("release.due.after-statutory",
                    $"The due date cannot be later than the date the law sets, {law:MM/dd/yyyy}.");
        }
        DueOnSetByHand = dueOnSetByHand;
        DueOn = WorkOutDueOn();
    }

    /// <summary>
    /// The earliest of the stored statutory and production dates, the agency's target and the clerk's date. The law's
    /// dates are the stored ones, so a later calendar or settings change never makes the due date later than they are.
    /// </summary>
    private DateOnly? WorkOutDueOn() =>
        new[] { StatutoryDueOn, ProductionDueOn, TargetDueOn, DueOnSetByHand }
            .Where(d => d is not null)
            .Min();

    /// <summary>The earliest date the law sets: the statutory date or the production date.</summary>
    private DateOnly? LawsDate => new[] { StatutoryDueOn, ProductionDueOn }.Where(d => d is not null).Min();

    private void RecomputeDeadlines(ReleaseDeadlinePolicy policy, bool keepOriginal = false)
    {
        StatutoryDueOn = policy.StatutoryDueOn(ClockStartsOn);
        if (!keepOriginal)
            OriginalStatutoryDueOn = StatutoryDueOn;
        ProductionDueOn = policy.ProductionDueOn(EarliestReceipt);
        TargetDueOn = policy.TargetDueOn(ClockStartsOn);
        if (DueOnSetByHand is { } byHand && (byHand < EarliestReceipt || (LawsDate is { } law && byHand > law)))
            DueOnSetByHand = null; // a hand-set date the corrected receipt makes impossible is dropped, never kept later than the law
        DueOn = WorkOutDueOn();
        if (RulingSubmissionDueOn is not null)
            RulingSubmissionDueOn = policy.RulingSubmissionDueOn(ClockStartsOn);
    }

    private static string? Join(string first, string? second) =>
        string.IsNullOrWhiteSpace(second) ? first : $"{first} {second.Trim()}";

    private void SetLinks(IReadOnlyCollection<(string RecordType, Guid RecordId)> links)
    {
        ArgumentNullException.ThrowIfNull(links);
        var distinct = links.Distinct().ToList();
        if (distinct.Count > ReleaseRequests.MaxRecordLinks)
            throw new DomainException("release.links", $"A request names at most {ReleaseRequests.MaxRecordLinks} records.");
        if (distinct.Any(l => l.RecordType != ReleaseCopies.IncidentRecord || l.RecordId == Guid.Empty))
            throw new DomainException("release.links.type", "A request names incidents only.");

        _recordLinks.RemoveAll(l => !distinct.Contains((l.RecordType, l.RecordId)));
        foreach (var (type, id) in distinct.Where(d => _recordLinks.All(l => (l.RecordType, l.RecordId) != d)))
            _recordLinks.Add(new ReleaseRequestRecordLink(Id, type, id));
    }

    private void AddEntry(string kind, DateOnly? onDate, string? note, Guid byUserId, DateTime nowUtc) =>
        _entries.Add(new ReleaseRequestEntry(Id, kind, onDate, note, nowUtc, byUserId));

    private void Changed(string what)
    {
        MarkContentChanged();
        AddDomainEvent(new ReleaseRequestChangedDomainEvent(Id, Year, Number, what));
    }

    private void EnsureNotClosed()
    {
        if (IsClosed)
            throw new DomainException("release.closed", "The request is closed. Reopen it first.");
    }

    private static void EnsureDay(DateOnly day, DateOnly today, string what)
    {
        if (day > today)
            throw new DomainException("release.date.future", $"A request cannot be {what} on a day that has not come yet.");
        if (day.Year < 2000)
            throw new DomainException("release.date.range", "That date is out of range.");
    }

    private static string? Trim(string? value, int max)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (trimmed is { Length: var length } && length > max)
            throw new DomainException("release.too-long", $"At most {max} characters.");
        return trimmed;
    }
}
