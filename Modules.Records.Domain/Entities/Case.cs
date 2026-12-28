using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The investigative file opened on an incident: who is accountable for follow-up, where the
/// work stands, and how it ended. Separate from the incident report, which stays the approved
/// account of the event and is not changed by assigning or working the case.
/// <para>
/// One case per incident. It has its own lifecycle (<see cref="CaseStatus"/>) rather than the
/// report's <see cref="RecordStatus"/>, and it is not pessimistically locked: assignment and
/// status changes are small, single-step commands guarded by optimistic concurrency, so a
/// supervisor reassigning a case never has to wait for an investigator's edit lock.
/// </para>
/// <para>
/// Invariants enforced here, not in handlers: a working status (Active, Pending) always has a
/// primary investigator; Unassigned never does; suspension and closure record a coded reason and
/// a written explanation, and are approved by someone other than the case's investigator unless
/// the agency allows self-approval; every assignment, status change and closure request appends a
/// history row that is never changed or removed.
/// </para>
/// </summary>
public sealed class Case : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int MaxReasonLength = 1000;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The incident this case investigates. Unique: one case per incident.</summary>
    public Guid IncidentId { get; private set; }

    public CaseStatus Status { get; private set; }

    /// <summary>The one person accountable for the case now. Null only while <see cref="CaseStatus.Unassigned"/>.</summary>
    public Guid? PrimaryInvestigatorUserId { get; private set; }

    /// <summary>The investigative unit (picklist item) the case is routed to. Optional; kept when the case is unassigned.</summary>
    public Guid? AssignedUnitId { get; private set; }

    public DateTime OpenedAtUtc { get; private set; }
    public DateTime? AssignedAtUtc { get; private set; }
    public DateTime StatusChangedAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    /// <summary>Suspension reason or closing disposition code (<see cref="CaseDispositions"/>). Null while open.</summary>
    public string? Disposition { get; private set; }

    /// <summary>The written explanation recorded with the suspension or closure.</summary>
    public string? DispositionReason { get; private set; }

    /// <summary>
    /// The screening decision (<see cref="CaseScreening.Accepted"/> or <see cref="CaseScreening.Declined"/>),
    /// when one was recorded. A case assigned straight from intake skips screening and has none.
    /// </summary>
    public string? ScreeningDecision { get; private set; }

    /// <summary>Why a declined case was not assigned (<see cref="CaseScreening.DeclineReasons"/>).</summary>
    public string? ScreeningDeclineReason { get; private set; }

    public DateTime? ScreenedAtUtc { get; private set; }
    public Guid? ScreenedByUserId { get; private set; }

    /// <summary>
    /// Waiting for the screening decision: unassigned, never assigned and not yet screened. A
    /// small agency that assigns straight from intake never sees a case here.
    /// </summary>
    public bool AwaitingScreening =>
        Status == CaseStatus.Unassigned && ScreeningDecision is null && _assignments.Count == 0;

    private readonly List<CaseAssignment> _assignments = [];
    public IReadOnlyList<CaseAssignment> Assignments => _assignments.AsReadOnly();

    private readonly List<CaseStatusChange> _statusChanges = [];
    public IReadOnlyList<CaseStatusChange> StatusChanges => _statusChanges.AsReadOnly();

    private readonly List<CaseClosureRequest> _closureRequests = [];

    /// <summary>Every suspension and closure request on the case, including the ones approved at once.</summary>
    public IReadOnlyList<CaseClosureRequest> ClosureRequests => _closureRequests.AsReadOnly();

    /// <summary>The request waiting for a supervisor, if any. There is at most one.</summary>
    public CaseClosureRequest? PendingClosureRequest => _closureRequests.FirstOrDefault(r => r.IsPending);

    /// <summary>The most recent request, whatever its outcome.</summary>
    public CaseClosureRequest? LatestClosureRequest => _closureRequests.MaxBy(r => r.RequestedAtUtc);

    /// <summary>
    /// The latest request when a supervisor returned it, the case is still open and the investigator
    /// who asked still holds it; null otherwise. A return is feedback to that investigator, so it does
    /// not follow the case to whoever is assigned next.
    /// </summary>
    public CaseClosureRequest? ReturnedClosureRequest =>
        LatestClosureRequest is { Outcome: CaseClosureRequests.Returned } latest &&
        CaseStatuses.IsOpen(Status) &&
        latest.RequestedByUserId == PrimaryInvestigatorUserId
            ? latest
            : null;

    private Case() { } // EF Core materialization: must not raise events.

    internal Case(Guid jurisdictionId, Guid agencyId, Guid incidentId, Guid openedByUserId, DateTime nowUtc)
    {
        Id                 = Guid.NewGuid();
        JurisdictionId     = jurisdictionId;
        AgencyId           = agencyId;
        IncidentId         = incidentId;
        Status             = CaseStatus.Unassigned;
        OpenedAtUtc        = nowUtc;
        StatusChangedAtUtc = nowUtc;

        _statusChanges.Add(new CaseStatusChange(Id, null, CaseStatus.Unassigned, null, null, openedByUserId, nowUtc));
        AddDomainEvent(new CaseOpenedDomainEvent(Id, IncidentId, openedByUserId));
    }

    // -------------------------------------------------------
    // Assignment
    // -------------------------------------------------------

    /// <summary>
    /// Makes <paramref name="investigatorUserId"/> the primary investigator (assignment, or
    /// reassignment when someone already holds the case). An unassigned case becomes Active.
    /// Whether the user may hold cases is checked by the caller against the user directory.
    /// </summary>
    public void Assign(Guid investigatorUserId, Guid? unitId, string? reason, Guid byUserId, DateTime nowUtc)
    {
        if (investigatorUserId == Guid.Empty)
            throw new DomainException("case.assign.no-user", "Choose the investigator to assign.");

        if (!CaseStatuses.IsOpen(Status))
            throw new DomainException(
                "case.assign.not-open",
                "A suspended or closed case can't be assigned. Reopen it first.");

        if (PrimaryInvestigatorUserId == investigatorUserId && AssignedUnitId == unitId)
            throw new DomainException(
                "case.assign.unchanged",
                "The case is already assigned to this investigator and unit.");

        var previous = PrimaryInvestigatorUserId;
        if (previous is not null && previous != investigatorUserId)
            WithdrawPendingRequest("The case was reassigned.", byUserId, nowUtc);

        _assignments.Add(new CaseAssignment(Id, previous, investigatorUserId, unitId, NormalizeOptional(reason), byUserId, nowUtc));

        PrimaryInvestigatorUserId = investigatorUserId;
        AssignedUnitId            = unitId;
        AssignedAtUtc             = nowUtc;

        AddDomainEvent(new CaseAssignedDomainEvent(Id, IncidentId, previous, investigatorUserId, unitId, byUserId));

        if (Status == CaseStatus.Unassigned)
            TransitionTo(CaseStatus.Active, disposition: null, reason: null, byUserId, nowUtc);
    }

    /// <summary>
    /// Removes the primary investigator and returns the case to the unassigned queue (and its
    /// unit, which is kept). For a transfer, leave or a mistaken assignment; a reason is required
    /// so the case is never silently dropped.
    /// </summary>
    public void Unassign(string reason, Guid byUserId, DateTime nowUtc)
    {
        if (!CaseStatuses.IsWorking(Status) || PrimaryInvestigatorUserId is null)
            throw new DomainException(
                "case.unassign.not-assigned",
                "Only an assigned, open case can be returned to the unassigned queue.");

        var text = RequireReason(reason, "Say why the case is being returned to the queue.");
        var previous = PrimaryInvestigatorUserId.Value;
        WithdrawPendingRequest("The case was returned to the queue.", byUserId, nowUtc);

        _assignments.Add(new CaseAssignment(Id, previous, null, AssignedUnitId, text, byUserId, nowUtc));
        PrimaryInvestigatorUserId = null;
        AssignedAtUtc             = null;

        AddDomainEvent(new CaseUnassignedDomainEvent(Id, IncidentId, previous, byUserId));
        TransitionTo(CaseStatus.Unassigned, disposition: null, reason: text, byUserId, nowUtc);
    }

    // -------------------------------------------------------
    // Status
    // -------------------------------------------------------

    /// <summary>
    /// Moves an assigned case between Active and the Pending statuses. Not for suspending,
    /// closing or reopening, which carry their own rules.
    /// </summary>
    public void ChangeStatus(CaseStatus newStatus, string? reason, Guid byUserId, DateTime nowUtc)
    {
        if (!CaseStatuses.IsWorking(newStatus))
            throw new DomainException(
                "case.status.invalid-target",
                $"Use the suspend, close or reopen actions to move a case to {CaseStatuses.Label(newStatus)}.");

        if (!CaseStatuses.IsWorking(Status))
            throw new DomainException(
                "case.status.not-working",
                Status == CaseStatus.Unassigned
                    ? "Assign an investigator before changing the case status."
                    : "Reopen the case before changing its status.");

        if (newStatus == Status)
            return;

        TransitionTo(newStatus, disposition: null, NormalizeOptional(reason), byUserId, nowUtc);
    }

    /// <summary>
    /// Stops work on a case with no workable leads, in one step: whoever does this is the approver.
    /// The investigator stays recorded, so a reopen returns the case to them.
    /// </summary>
    /// <param name="openTaskCount">Tasks on the case still open. A suspended case is not being worked, so it has none.</param>
    /// <param name="selfApprovalAllowed">
    /// The agency lets an investigator approve their own suspension (<see cref="ConfigurationKeys.CaseClosureApproval"/>).
    /// Without it the case's own investigator has to use <see cref="RequestSuspension"/>.
    /// </param>
    /// <param name="openFilingCount">Filings still a draft or waiting for the prosecutor's decision (<see cref="CaseFiling.IsOpen"/>).</param>
    public void Suspend(string suspensionReason, string reason, Guid byUserId, DateTime nowUtc, int openTaskCount, bool selfApprovalAllowed = false, int openFilingCount = 0)
    {
        var text = ValidateSuspension(suspensionReason, reason, openTaskCount, openFilingCount);
        EnsureNoPendingRequest();
        EnsureMayApprove(requestedByUserId: null, approverUserId: byUserId, selfApprovalAllowed);

        var request = new CaseClosureRequest(Id, CaseClosureRequests.Suspend, suspensionReason, text, byUserId, nowUtc);
        request.Decide(CaseClosureRequests.Approved, byUserId, nowUtc, note: null);
        _closureRequests.Add(request);

        ApplySuspension(suspensionReason, text, byUserId, nowUtc);
    }

    /// <summary>
    /// Ends the case with a disposition, in one step: whoever does this is the approver. "Closed at
    /// intake" is not one of them here: it is what <see cref="ScreenOut"/> records. "Cleared by
    /// arrest" needs an arrest linked to the incident.
    /// </summary>
    /// <param name="openTaskCount">Tasks on the case still open. Each must be done or cancelled first.</param>
    /// <param name="selfApprovalAllowed">
    /// The agency lets an investigator approve their own closure. Without it the case's own
    /// investigator has to use <see cref="RequestClosure"/>.
    /// </param>
    /// <param name="openFilingCount">Filings still a draft or waiting for the prosecutor's decision (<see cref="CaseFiling.IsOpen"/>).</param>
    /// <param name="exceptionalClearance">
    /// Required with <see cref="CaseDispositions.ClearedExceptionally"/> and refused with any other
    /// disposition. The caller applies it to the incident in the same save.
    /// </param>
    public void Close(string disposition, string reason, bool incidentHasLinkedArrest, Guid byUserId, DateTime nowUtc, int openTaskCount, bool selfApprovalAllowed = false, int openFilingCount = 0,
        CaseExceptionalClearance? exceptionalClearance = null)
    {
        var text = ValidateClosure(disposition, reason, incidentHasLinkedArrest, openTaskCount, openFilingCount, exceptionalClearance);
        EnsureNoPendingRequest();
        EnsureMayApprove(requestedByUserId: null, approverUserId: byUserId, selfApprovalAllowed);

        var request = new CaseClosureRequest(Id, CaseClosureRequests.Close, disposition, text, byUserId, nowUtc, exceptionalClearance);
        request.Decide(CaseClosureRequests.Approved, byUserId, nowUtc, note: null);
        _closureRequests.Add(request);

        CloseWith(disposition, text, byUserId, nowUtc);
    }

    // -------------------------------------------------------
    // Suspension and closure requests
    // -------------------------------------------------------

    /// <summary>
    /// The investigator asks for the case to be suspended. Nothing changes until a supervisor
    /// approves (<see cref="ApproveClosureRequest"/>); the case stays in their list meanwhile.
    /// Whether the user is the case's investigator is checked by the caller.
    /// </summary>
    public CaseClosureRequest RequestSuspension(string suspensionReason, string reason, Guid byUserId, DateTime nowUtc, int openTaskCount, int openFilingCount = 0)
    {
        var text = ValidateSuspension(suspensionReason, reason, openTaskCount, openFilingCount);
        return AddRequest(CaseClosureRequests.Suspend, suspensionReason, text, byUserId, nowUtc);
    }

    /// <summary>
    /// The investigator asks for the case to be closed with <paramref name="disposition"/>. The same
    /// rules as closing apply now, and again when the request is approved.
    /// </summary>
    public CaseClosureRequest RequestClosure(string disposition, string reason, bool incidentHasLinkedArrest, Guid byUserId, DateTime nowUtc, int openTaskCount, int openFilingCount = 0,
        CaseExceptionalClearance? exceptionalClearance = null)
    {
        var text = ValidateClosure(disposition, reason, incidentHasLinkedArrest, openTaskCount, openFilingCount, exceptionalClearance);
        if (PrimaryInvestigatorUserId is null)
            throw new DomainException(
                "case.request.no-investigator",
                "Only a case with an investigator takes a closure request. A supervisor closes an unassigned case.");
        return AddRequest(CaseClosureRequests.Close, disposition, text, byUserId, nowUtc, exceptionalClearance);
    }

    /// <summary>
    /// Approves the waiting request and suspends or closes the case with what was asked for. The
    /// approver may not be the case's investigator or whoever asked, unless the agency allows
    /// self-approval. The rules are checked again as the case stands now: a task added since the
    /// request, or an arrest unlinked, stops the approval.
    /// </summary>
    public void ApproveClosureRequest(
        string? note,
        Guid approverUserId,
        bool selfApprovalAllowed,
        bool incidentHasLinkedArrest,
        int openTaskCount,
        DateTime nowUtc,
        int openFilingCount = 0,
        Guid? expectedRequestId = null)
    {
        var request = RequirePendingRequest(expectedRequestId);
        EnsureMayApprove(request.RequestedByUserId, approverUserId, selfApprovalAllowed);
        var text = NormalizeOptional(note);

        if (request.Kind == CaseClosureRequests.Suspend)
        {
            ValidateSuspension(request.Disposition, request.Reason, openTaskCount, openFilingCount);
            Decide(request, CaseClosureRequests.Approved, approverUserId, nowUtc, text);
            ApplySuspension(request.Disposition, request.Reason, approverUserId, nowUtc);
        }
        else
        {
            ValidateClosure(request.Disposition, request.Reason, incidentHasLinkedArrest, openTaskCount, openFilingCount, request.ExceptionalClearance);
            Decide(request, CaseClosureRequests.Approved, approverUserId, nowUtc, text);
            CloseWith(request.Disposition, request.Reason, approverUserId, nowUtc);
        }
    }

    /// <summary>
    /// Sends the waiting request back to the investigator with what still has to be done. The case
    /// stays as it is; they can ask again.
    /// </summary>
    public void ReturnClosureRequest(string note, Guid byUserId, DateTime nowUtc, Guid? expectedRequestId = null)
    {
        var request = RequirePendingRequest(expectedRequestId);
        if (byUserId == request.RequestedByUserId)
            throw new DomainException("case.request.own", "This is your own request: withdraw it instead.");

        var text = RequireReason(note, $"Say what still has to be done before the {CaseClosureRequests.KindLabel(request.Kind)} can be approved.");
        Decide(request, CaseClosureRequests.Returned, byUserId, nowUtc, text);
    }

    /// <summary>The investigator takes back their waiting request (a new lead, a mistake).</summary>
    public void WithdrawClosureRequest(Guid byUserId, DateTime nowUtc)
        => Decide(RequirePendingRequest(), CaseClosureRequests.Withdrawn, byUserId, nowUtc, note: null);

    private CaseClosureRequest AddRequest(string kind, string disposition, string text, Guid byUserId, DateTime nowUtc,
        CaseExceptionalClearance? exceptionalClearance = null)
    {
        EnsureNoPendingRequest();

        var request = new CaseClosureRequest(Id, kind, disposition, text, byUserId, nowUtc, exceptionalClearance);
        _closureRequests.Add(request);
        AddDomainEvent(new CaseClosureRequestedDomainEvent(Id, IncidentId, request.Id, kind, disposition, byUserId));
        return request;
    }

    private void Decide(CaseClosureRequest request, string outcome, Guid byUserId, DateTime nowUtc, string? note)
    {
        request.Decide(outcome, byUserId, nowUtc, note);
        AddDomainEvent(new CaseClosureRequestDecidedDomainEvent(Id, IncidentId, request.Id, request.Kind, outcome, request.Disposition, byUserId));
    }

    /// <summary>A waiting request ends when the case moves on without it: reassigned, returned to the queue or reopened.</summary>
    private void WithdrawPendingRequest(string note, Guid byUserId, DateTime nowUtc)
    {
        if (PendingClosureRequest is { } pending)
            Decide(pending, CaseClosureRequests.Withdrawn, byUserId, nowUtc, note);
    }

    private CaseClosureRequest RequirePendingRequest(Guid? expectedRequestId = null)
    {
        EnsurePendingRequestIs(expectedRequestId);
        return PendingClosureRequest
               ?? throw new DomainException("case.request.none", "There is no suspension or closure request waiting on this case.");
    }

    /// <summary>
    /// A decision names the request it decides (1.25 slice D, the conductor's ruling): one read, then withdrawn and asked
    /// again with another disposition, is not the one waiting, and approving or returning it is refused as a change
    /// made since it was read (<see cref="RecordVersionConflictException"/>, the API's 409 <c>concurrency</c>), so a
    /// supervisor never approves a request they did not see. Null names none (the demo seeder, older callers).
    /// </summary>
    public void EnsurePendingRequestIs(Guid? expectedRequestId)
    {
        if (expectedRequestId is { } id && PendingClosureRequest?.Id != id)
            throw new RecordVersionConflictException("request");
    }

    private void EnsureNoPendingRequest()
    {
        if (PendingClosureRequest is { } pending)
            throw new DomainException(
                "case.request.pending",
                $"A request for {CaseClosureRequests.KindLabel(pending.Kind)} is waiting. Approve, return or withdraw it first.");
    }

    /// <summary>
    /// Separation of duties: whoever works a case does not approve its end, and nobody approves
    /// their own request, unless the agency has turned that off because there is nobody else.
    /// </summary>
    /// <param name="requestedByUserId">Whoever asked; null when the approver is acting in one step.</param>
    private void EnsureMayApprove(Guid? requestedByUserId, Guid approverUserId, bool selfApprovalAllowed)
    {
        if (selfApprovalAllowed)
            return;

        if (approverUserId == PrimaryInvestigatorUserId)
            throw new DomainException(
                "case.approve.own-case",
                "You are this case's investigator, so another supervisor has to approve. Ask for approval instead.");

        if (approverUserId == requestedByUserId)
            throw new DomainException(
                "case.approve.own-request",
                "Someone other than whoever asked has to approve this request.");
    }

    private string ValidateSuspension(string suspensionReason, string reason, int openTaskCount, int openFilingCount)
    {
        if (!CaseStatuses.IsWorking(Status))
            throw new DomainException(
                "case.suspend.not-working",
                "Only an assigned, open case can be suspended.");

        EnsureNoOpenTasks(openTaskCount, "suspending");
        EnsureNoOpenFilings(openFilingCount, "suspending");

        if (!CaseDispositions.IsSuspensionReason(suspensionReason))
            throw new DomainException("case.suspend.reason-code", "Choose a suspension reason.");

        return RequireReason(reason, "Describe what was done before suspending the case.");
    }

    private string ValidateClosure(string disposition, string reason, bool incidentHasLinkedArrest, int openTaskCount, int openFilingCount,
        CaseExceptionalClearance? exceptionalClearance)
    {
        if (Status == CaseStatus.Closed)
            throw new DomainException("case.close.already-closed", "The case is already closed.");

        EnsureNoOpenTasks(openTaskCount, "closing");
        EnsureNoOpenFilings(openFilingCount, "closing");

        if (!CaseDispositions.IsClosingDisposition(disposition))
            throw new DomainException("case.close.disposition", "Choose a closing disposition.");

        if (disposition == CaseDispositions.ClosedAtIntake)
            throw new DomainException(
                "case.close.intake-screen",
                "\"Closed at intake\" is recorded by screening: choose \"Don't assign\" with a reason.");

        if (disposition == CaseDispositions.ClearedByArrest && !incidentHasLinkedArrest)
            throw new DomainException(
                "case.close.no-arrest",
                "\"Cleared by arrest\" needs an arrest linked to the incident and reported as its arrestee.");

        if (disposition == CaseDispositions.ClearedExceptionally && exceptionalClearance is null)
            throw new DomainException(
                "case.close.clearance-required",
                "\"Cleared by exceptional means\" needs the reason (A to E) and the date the incident was cleared.");

        if (disposition != CaseDispositions.ClearedExceptionally && exceptionalClearance is not null)
            throw new DomainException(
                "case.close.clearance-disposition",
                "An exceptional clearance goes only with the disposition \"Cleared by exceptional means\".");

        return RequireReason(reason, "Describe the outcome before closing the case.");
    }

    private void ApplySuspension(string suspensionReason, string text, Guid byUserId, DateTime nowUtc)
    {
        Disposition       = suspensionReason;
        DispositionReason = text;
        TransitionTo(CaseStatus.Suspended, suspensionReason, text, byUserId, nowUtc);
    }

    private void CloseWith(string disposition, string text, Guid byUserId, DateTime nowUtc)
    {
        Disposition       = disposition;
        DispositionReason = text;
        ClosedAtUtc       = nowUtc;
        TransitionTo(CaseStatus.Closed, disposition, text, byUserId, nowUtc);
    }

    /// <summary>
    /// Reopens a suspended or closed case. It goes back to its last primary investigator when
    /// that person can still hold cases, otherwise to the unassigned queue.
    /// </summary>
    public void Reopen(string reason, bool previousInvestigatorCanHoldCases, Guid byUserId, DateTime nowUtc)
    {
        if (CaseStatuses.IsOpen(Status))
            throw new DomainException("case.reopen.open", "Only a suspended or closed case can be reopened.");

        var text = RequireReason(reason, "Say why the case is being reopened.");
        // A suspended case can carry a waiting request to close it; reopening answers it.
        WithdrawPendingRequest("The case was reopened.", byUserId, nowUtc);

        Disposition       = null;
        DispositionReason = null;
        ClosedAtUtc       = null;

        // A case screened out at intake comes back to be screened again: whatever reopened it
        // (a lead, recovered property) is what the screener now has to weigh. The earlier
        // decision stays in the status history.
        if (ScreeningDecision == CaseScreening.Declined)
        {
            ScreeningDecision      = null;
            ScreeningDeclineReason = null;
            ScreenedAtUtc          = null;
            ScreenedByUserId       = null;
        }

        if (PrimaryInvestigatorUserId is not null && previousInvestigatorCanHoldCases)
        {
            TransitionTo(CaseStatus.Active, disposition: null, text, byUserId, nowUtc);
            return;
        }

        if (PrimaryInvestigatorUserId is { } departed)
        {
            _assignments.Add(new CaseAssignment(
                Id, departed, null, AssignedUnitId,
                "Previous investigator can no longer hold cases; returned to the queue on reopen.",
                byUserId, nowUtc));
            PrimaryInvestigatorUserId = null;
            AssignedAtUtc             = null;
            AddDomainEvent(new CaseUnassignedDomainEvent(Id, IncidentId, departed, byUserId));
        }

        TransitionTo(CaseStatus.Unassigned, disposition: null, text, byUserId, nowUtc);
    }

    // -------------------------------------------------------
    // Screening and solvability
    // -------------------------------------------------------

    /// <summary>
    /// Records which solvability factors are present (every other factor is "no"). The case
    /// itself is not changed: the answer is its own row (see <see cref="CaseSolvabilityAssessment"/>),
    /// which the caller adds to the context. Who may answer (the reporting officer, the
    /// investigator, a supervisor) is checked by the caller. A closed case is not reassessed;
    /// reopen it first.
    /// </summary>
    public CaseSolvabilityAssessment AssessSolvability(IEnumerable<string> presentFactorCodes, Guid byUserId, DateTime nowUtc)
    {
        if (Status == CaseStatus.Closed)
            throw new DomainException(
                "case.solvability.closed",
                "A closed case's solvability factors can't be changed. Reopen it first.");

        if (!SolvabilityFactors.TryNormalize(presentFactorCodes, out var codes, out var unknown))
            throw new DomainException("case.solvability.unknown", $"\"{unknown}\" is not a solvability factor.");

        return new CaseSolvabilityAssessment(this, codes, byUserId, nowUtc);
    }

    /// <summary>
    /// Screens the case in: it is worth follow-up. It stays unassigned (optionally routed to
    /// <paramref name="unitId"/>) until someone is given it; the caller assigns an investigator in
    /// the same step when the screener names one.
    /// </summary>
    public void ScreenIn(Guid? unitId, Guid byUserId, DateTime nowUtc)
    {
        EnsureAwaitingScreening();

        ScreeningDecision = CaseScreening.Accepted;
        ScreenedAtUtc     = nowUtc;
        ScreenedByUserId  = byUserId;
        if (unitId is not null)
            AssignedUnitId = unitId;

        AddDomainEvent(new CaseScreenedDomainEvent(Id, IncidentId, CaseScreening.Accepted, null, AssignedUnitId, byUserId));
    }

    /// <summary>
    /// Screens the case out: it will not be assigned. It closes at intake with the coded reason and
    /// the written explanation, so the decision is part of the record and the case counts as
    /// "closed at intake", not as forgotten.
    /// </summary>
    /// <param name="openTaskCount">Tasks on the case still open. Each must be done or cancelled first.</param>
    public void ScreenOut(string declineReason, string explanation, Guid byUserId, DateTime nowUtc, int openTaskCount)
    {
        EnsureAwaitingScreening();

        if (!CaseScreening.IsDeclineReason(declineReason))
            throw new DomainException("case.screen.reason-code", "Choose why the case is not being assigned.");

        var text = RequireReason(explanation, "Explain why the case is not being assigned.");
        EnsureNoOpenTasks(openTaskCount, "closing");

        ScreeningDecision      = CaseScreening.Declined;
        ScreeningDeclineReason = declineReason;
        ScreenedAtUtc          = nowUtc;
        ScreenedByUserId       = byUserId;

        AddDomainEvent(new CaseScreenedDomainEvent(Id, IncidentId, CaseScreening.Declined, declineReason, AssignedUnitId, byUserId));
        CloseWith(CaseDispositions.ClosedAtIntake, text, byUserId, nowUtc);
    }

    private void EnsureAwaitingScreening()
    {
        if (AwaitingScreening)
            return;

        throw new DomainException(
            "case.screen.not-awaiting",
            ScreeningDecision is not null && Status == CaseStatus.Unassigned
                ? "This case has already been screened in. Assign it to an investigator."
                : Status == CaseStatus.Unassigned
                    ? "This case was assigned before; assign it again or close it."
                    : "Only a new, unassigned case can be screened.");
    }

    // -------------------------------------------------------
    // Activity log
    // -------------------------------------------------------

    /// <summary>
    /// Creates an activity-log entry for this case. The case itself is not changed: the entry is
    /// its own row (see <see cref="CaseActivity"/>), which the caller adds to the context. A closed
    /// case takes no new entries; reopen it first. Whether the type code is one of the agency's
    /// activity types, and whether the narrative belongs to this case's incident, are checked by
    /// the caller.
    /// </summary>
    public CaseActivity LogActivity(
        string typeCode,
        DateTime performedOnUtc,
        string summary,
        Guid? narrativeId,
        Guid byUserId,
        DateTime nowUtc)
    {
        if (Status == CaseStatus.Closed)
            throw new DomainException(
                "case.activity.closed",
                "A closed case takes no new activity. Reopen it first.");

        if (string.IsNullOrWhiteSpace(typeCode))
            throw new DomainException("case.activity.type", "Choose the type of activity.");

        var code = typeCode.Trim();
        if (code.Length > CaseActivity.MaxTypeCodeLength)
            throw new DomainException("case.activity.type", "Choose the type of activity.");

        if (string.IsNullOrWhiteSpace(summary))
            throw new DomainException("case.activity.summary", "Describe what was done.");

        var text = summary.Trim();
        if (text.Length > CaseActivity.MaxSummaryLength)
            throw new DomainException(
                "case.activity.summary-length",
                $"Keep the summary under {CaseActivity.MaxSummaryLength} characters. Put a longer account in a supplement and link it.");

        if (performedOnUtc.Kind == DateTimeKind.Local)
            performedOnUtc = performedOnUtc.ToUniversalTime();
        if (performedOnUtc > nowUtc + CaseActivity.AllowedClockSkew)
            throw new DomainException("case.activity.future", "The activity can't be in the future.");

        if (narrativeId == Guid.Empty)
            narrativeId = null;

        return new CaseActivity(this, code, performedOnUtc, text, narrativeId, byUserId, nowUtc);
    }

    // -------------------------------------------------------
    // Tasks
    // -------------------------------------------------------

    /// <summary>
    /// Creates a task on this case for <paramref name="assigneeUserId"/>, due by the end of
    /// <paramref name="dueOn"/> in the agency's calendar. The case itself is not changed: the task
    /// is its own row (see <see cref="CaseTask"/>), which the caller adds to the context. A
    /// suspended or closed case is not being worked and takes no tasks. Whether the type code is
    /// one of the agency's activity types and whether the assignee can work cases are checked by
    /// the caller.
    /// </summary>
    public CaseTask AssignTask(
        string typeCode,
        string instructions,
        Guid assigneeUserId,
        DateOnly dueOn,
        Guid byUserId,
        DateTime nowUtc,
        DateOnly agencyToday)
    {
        if (!CaseStatuses.IsOpen(Status))
            throw new DomainException(
                "case.task.not-open",
                Status == CaseStatus.Closed
                    ? "A closed case takes no new tasks. Reopen it first."
                    : "A suspended case takes no new tasks. Reopen it first.");

        if (string.IsNullOrWhiteSpace(typeCode) || typeCode.Trim().Length > CaseActivity.MaxTypeCodeLength)
            throw new DomainException("case.task.type", "Choose the type of task.");

        if (string.IsNullOrWhiteSpace(instructions))
            throw new DomainException("case.task.instructions", "Say what is to be done.");

        var text = instructions.Trim();
        if (text.Length > CaseTask.MaxInstructionsLength)
            throw new DomainException(
                "case.task.instructions-length",
                $"Keep the instructions under {CaseTask.MaxInstructionsLength} characters.");

        if (assigneeUserId == Guid.Empty)
            throw new DomainException("case.task.assignee", "Choose who is to do the task.");

        CaseTask.EnsureDueOn(dueOn, agencyToday);

        return new CaseTask(this, typeCode.Trim(), text, assigneeUserId, dueOn, byUserId, nowUtc);
    }

    /// <summary>
    /// Completes an open task on this case by logging what was done. The entry takes the task's
    /// type and is recorded as performed by <paramref name="byUserId"/>; the task points to it.
    /// Returns the new entry, which the caller adds to the context.
    /// </summary>
    public CaseActivity CompleteTask(
        CaseTask task,
        DateTime performedOnUtc,
        string summary,
        Guid? narrativeId,
        Guid byUserId,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.CaseId != Id)
            throw new DomainException("case.task.other-case", "That task belongs to another case.");
        if (!task.IsOpen)
            throw new DomainException(
                "case.task.not-open",
                task.Status == CaseTaskStatus.Done
                    ? "This task is already done and can't be completed."
                    : "This task was cancelled and can't be completed.");

        var entry = LogActivity(task.TypeCode, performedOnUtc, summary, narrativeId, byUserId, nowUtc);
        task.MarkDone(entry, byUserId, nowUtc);
        return entry;
    }

    // -------------------------------------------------------
    // Filing with the prosecutor
    // -------------------------------------------------------

    /// <summary>
    /// Starts a filing (a draft) for one defendant. The case must be assigned and open: a filing moves
    /// the case to "Pending: prosecution", which needs an investigator. Whether the defendant, the
    /// arrest, the office and the charges belong to this case and agency is checked by the caller,
    /// which also gives the next <paramref name="number"/>. Returns the filing, which the caller adds
    /// to the context.
    /// </summary>
    /// <param name="refiles">The returned filing this one sends again, when it is a refiling.</param>
    /// <param name="alreadyRefiled">Another filing that isn't discarded already refiles <paramref name="refiles"/>.</param>
    public CaseFiling StartFiling(int number, CaseFilingDetails details, Guid byUserId, DateTime nowUtc, CaseFiling? refiles = null, bool alreadyRefiled = false)
    {
        EnsureCanFile();

        if (refiles is not null)
        {
            if (refiles.CaseId != Id)
                throw new DomainException("case.filing.other-case", "That filing belongs to another case.");
            if (refiles.Status != CaseFilings.Returned)
                throw new DomainException("case.filing.refile-status", "Only a filing the prosecutor returned is refiled.");
            if (alreadyRefiled)
                throw new DomainException(
                    "case.filing.already-refiled",
                    "That filing has already been refiled. Work on the refiling, or discard its draft first.");
        }

        return new CaseFiling(this, number, details, refiles?.Id, byUserId, nowUtc);
    }

    /// <summary>
    /// Sends a draft filing to the prosecutor with its first disclosure: the narratives, activity
    /// entries and files in <paramref name="items"/>, as they are now. <paramref name="certified"/> is the
    /// filing officer's statement that everything required to be disclosed has been, but for what the packet
    /// says is not in it (Texas CCP art. 2A.209). The case moves to "Pending: prosecution" unless it is already there.
    /// </summary>
    /// <param name="checklistBlocks">The agency's checklist mode is "Block": every item must be answered first.</param>
    /// <returns>The disclosure, whose number the caller uses to store the packet as sent.</returns>
    public CaseFilingDisclosure File(
        CaseFiling filing,
        string method,
        string? prosecutorCaseNumber,
        bool certified,
        IReadOnlyCollection<CaseDisclosedItemRef> items,
        bool checklistBlocks,
        Guid byUserId,
        DateTime nowUtc)
    {
        EnsureOwnFiling(filing);
        EnsureCanFile();
        EnsureCertified(certified);

        var disclosure = filing.MarkFiled(method, prosecutorCaseNumber, items, checklistBlocks, byUserId, nowUtc);

        if (Status != CaseStatus.PendingProsecution)
            TransitionTo(CaseStatus.PendingProsecution, disposition: null, "Filed with the prosecutor.", byUserId, nowUtc);

        return disclosure;
    }

    /// <summary>
    /// Sends material found or written after filing to the prosecutor, with a new certification:
    /// the continuing duty to disclose. The filing must be with the prosecutor (filed or accepted).
    /// The case's status does not change, and a closed case can still disclose.
    /// </summary>
    public CaseFilingDisclosure DiscloseToProsecutor(
        CaseFiling filing,
        bool certified,
        IReadOnlyCollection<CaseDisclosedItemRef> items,
        Guid byUserId,
        DateTime nowUtc)
    {
        EnsureOwnFiling(filing);
        EnsureCertified(certified);
        return filing.DiscloseMore(items, byUserId, nowUtc);
    }

    /// <summary>
    /// Records the prosecutor's answer to a filing. Accepted leaves the case pending prosecution, with
    /// the charges as accepted kept beside those filed. Returned (what to do is required) and declined
    /// (a coded reason) put a case that was pending prosecution back to Active, so the investigator
    /// works it or asks to close it, unless another filing is still with the prosecutor.
    /// </summary>
    /// <param name="otherFilingsWithProsecutor">Another filing on the case is filed or accepted.</param>
    public void RecordFilingDecision(
        CaseFiling filing,
        string decision,
        string? declineReason,
        string? note,
        string? prosecutorCaseNumber,
        IReadOnlyList<CaseFilingChargeDetails>? acceptedCharges,
        bool otherFilingsWithProsecutor,
        Guid byUserId,
        DateTime nowUtc)
    {
        EnsureOwnFiling(filing);
        filing.Decide(decision, declineReason, note, prosecutorCaseNumber, acceptedCharges, byUserId, nowUtc);

        if (decision is CaseFilings.Returned or CaseFilings.Declined &&
            Status == CaseStatus.PendingProsecution &&
            !otherFilingsWithProsecutor)
        {
            TransitionTo(
                CaseStatus.Active,
                disposition: null,
                decision == CaseFilings.Returned
                    ? "The prosecutor returned the filing for more work."
                    : $"The prosecutor declined the filing ({CaseFilings.DeclineReasonLabel(declineReason)}).",
                byUserId,
                nowUtc);
        }
    }

    private void EnsureCanFile()
    {
        if (CaseStatuses.IsWorking(Status))
            return;

        throw new DomainException(
            "case.filing.not-working",
            Status == CaseStatus.Unassigned
                ? "Assign an investigator before filing the case."
                : "Reopen the case before filing it.");
    }

    private void EnsureOwnFiling(CaseFiling filing)
    {
        ArgumentNullException.ThrowIfNull(filing);
        if (filing.CaseId != Id)
            throw new DomainException("case.filing.other-case", "That filing belongs to another case.");
    }

    private static void EnsureCertified(bool certified)
    {
        if (!certified)
            throw new DomainException(
                "case.filing.certify",
                "Confirm the statement of what is given to the prosecutor.");
    }

    private static void EnsureNoOpenFilings(int openFilingCount, string action)
    {
        if (openFilingCount > 0)
            throw new DomainException(
                "case.open-filings",
                $"Record the prosecutor's decision, or discard the draft filing, before {action} the case.");
    }

    // -------------------------------------------------------
    // Helpers
    // -------------------------------------------------------

    private static void EnsureNoOpenTasks(int openTaskCount, string action)
    {
        if (openTaskCount > 0)
            throw new DomainException(
                "case.open-tasks",
                openTaskCount == 1
                    ? $"Complete or cancel the open task before {action} the case."
                    : $"Complete or cancel the {openTaskCount} open tasks before {action} the case.");
    }

    private void TransitionTo(CaseStatus newStatus, string? disposition, string? reason, Guid byUserId, DateTime nowUtc)
    {
        var previous = Status;
        _statusChanges.Add(new CaseStatusChange(Id, previous, newStatus, disposition, reason, byUserId, nowUtc));
        Status             = newStatus;
        StatusChangedAtUtc = nowUtc;

        AddDomainEvent(new CaseStatusChangedDomainEvent(Id, IncidentId, previous, newStatus, disposition, byUserId));
    }

    private static string RequireReason(string? reason, string message)
    {
        var text = NormalizeOptional(reason);
        if (text is null)
            throw new DomainException("case.reason.required", message);
        return text;
    }

    private static string? NormalizeOptional(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return null;

        var text = reason.Trim();
        if (text.Length > MaxReasonLength)
            throw new DomainException(
                "case.reason.length",
                $"The reason must not exceed {MaxReasonLength} characters.");
        return text;
    }
}

/// <summary>One row of a case's assignment history: from whom, to whom, by whom, when and why. Never changed.</summary>
public sealed class CaseAssignment
{
    public Guid Id { get; private set; }
    public Guid CaseId { get; private set; }

    /// <summary>Previous primary investigator; null for a first assignment.</summary>
    public Guid? FromUserId { get; private set; }

    /// <summary>New primary investigator; null when the case was returned to the queue.</summary>
    public Guid? ToUserId { get; private set; }

    public Guid? UnitId { get; private set; }
    public string? Reason { get; private set; }
    public Guid ByUserId { get; private set; }
    public DateTime OnUtc { get; private set; }

    private CaseAssignment() { } // EF

    internal CaseAssignment(Guid caseId, Guid? fromUserId, Guid? toUserId, Guid? unitId, string? reason, Guid byUserId, DateTime onUtc)
    {
        Id         = Guid.NewGuid();
        CaseId     = caseId;
        FromUserId = fromUserId;
        ToUserId   = toUserId;
        UnitId     = unitId;
        Reason     = reason;
        ByUserId   = byUserId;
        OnUtc      = onUtc;
    }
}

/// <summary>One row of a case's status history. The first row (no <see cref="FromStatus"/>) records the opening. Never changed.</summary>
public sealed class CaseStatusChange
{
    public Guid Id { get; private set; }
    public Guid CaseId { get; private set; }
    public CaseStatus? FromStatus { get; private set; }
    public CaseStatus ToStatus { get; private set; }
    public string? Disposition { get; private set; }
    public string? Reason { get; private set; }
    public Guid ByUserId { get; private set; }
    public DateTime OnUtc { get; private set; }

    private CaseStatusChange() { } // EF

    internal CaseStatusChange(Guid caseId, CaseStatus? fromStatus, CaseStatus toStatus, string? disposition, string? reason, Guid byUserId, DateTime onUtc)
    {
        Id          = Guid.NewGuid();
        CaseId      = caseId;
        FromStatus  = fromStatus;
        ToStatus    = toStatus;
        Disposition = disposition;
        Reason      = reason;
        ByUserId    = byUserId;
        OnUtc       = onUtc;
    }
}
