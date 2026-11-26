using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A request to suspend or close a case (<see cref="CaseClosureRequests.Suspend"/> or
/// <see cref="CaseClosureRequests.Close"/>) and how it ended: approved, returned with a note, or
/// withdrawn. Part of the case's history, owned by <see cref="Case"/>, never removed.
/// <para>
/// Every suspension and closure has one. When the person suspending or closing is also the
/// approver (a supervisor not working the case, or an investigator where the agency allows
/// self-approval), the request is recorded already approved by them, at the same moment.
/// </para>
/// </summary>
public sealed class CaseClosureRequest
{
    public Guid Id { get; private set; }
    public Guid CaseId { get; private set; }

    /// <summary><see cref="CaseClosureRequests.Suspend"/> or <see cref="CaseClosureRequests.Close"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The suspension reason or closing disposition asked for (<see cref="CaseDispositions"/>).</summary>
    public string Disposition { get; private set; } = string.Empty;

    /// <summary>What was done and why the case should stop; becomes the case's disposition reason when approved.</summary>
    public string Reason { get; private set; } = string.Empty;

    public Guid RequestedByUserId { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }

    /// <summary>One of <see cref="CaseClosureRequests.Pending"/>, Approved, Returned, Withdrawn.</summary>
    public string Outcome { get; private set; } = CaseClosureRequests.Pending;

    public Guid? DecidedByUserId { get; private set; }
    public DateTime? DecidedAtUtc { get; private set; }

    /// <summary>The approver's comment, or what still has to be done when the request was returned.</summary>
    public string? DecisionNote { get; private set; }

    /// <summary>
    /// With <see cref="CaseDispositions.ClearedExceptionally"/>: the NIBRS DE 4 reason (A to E) and
    /// DE 5 date asked for, so the approver approves exactly that. Null for any other disposition.
    /// </summary>
    public string? ExceptionalClearanceCode { get; private set; }

    public DateOnly? ExceptionalClearanceDate { get; private set; }

    public CaseExceptionalClearance? ExceptionalClearance =>
        ExceptionalClearanceCode is { } code && ExceptionalClearanceDate is { } date ? new CaseExceptionalClearance(code, date) : null;

    public bool IsPending => Outcome == CaseClosureRequests.Pending;

    /// <summary>Approved by whoever asked, at once: a one-step suspension or closure.</summary>
    public bool WasSelfDecided => Outcome == CaseClosureRequests.Approved && DecidedByUserId == RequestedByUserId
                                  && DecidedAtUtc == RequestedAtUtc;

    private CaseClosureRequest() { } // EF

    internal CaseClosureRequest(Guid caseId, string kind, string disposition, string reason, Guid byUserId, DateTime nowUtc,
        CaseExceptionalClearance? exceptionalClearance = null)
    {
        Id                = Guid.NewGuid();
        CaseId            = caseId;
        Kind              = kind;
        Disposition       = disposition;
        Reason            = reason;
        RequestedByUserId = byUserId;
        RequestedAtUtc    = nowUtc;
        Outcome           = CaseClosureRequests.Pending;
        ExceptionalClearanceCode = exceptionalClearance?.Code;
        ExceptionalClearanceDate = exceptionalClearance?.Date;
    }

    internal void Decide(string outcome, Guid byUserId, DateTime nowUtc, string? note)
    {
        Outcome         = outcome;
        DecidedByUserId = byUserId;
        DecidedAtUtc    = nowUtc;
        DecisionNote    = note;
    }
}
