using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// An author's request to reopen a closed incident report, and how it ended (roadmap 1.1 PR 8): approved by someone who
/// may reopen reports, which reopens the report with the request's reason; declined with a reason; or withdrawn. Owned
/// by <see cref="Incident"/> and changed only through its methods; part of the report's history and never removed,
/// except by sealing and expunction (1.20), which must reach <see cref="Reason"/> and <see cref="DeclineReason"/>.
/// </summary>
public sealed class IncidentReopenRequest
{
    public Guid Id { get; private set; }
    public Guid IncidentId { get; private set; }

    public Guid RequestedByUserId { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }

    /// <summary>Why the report should be reopened. Becomes the report's reopen reason when the request is approved.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>One of <see cref="ReopenRequestOutcomes"/>.</summary>
    public string Outcome { get; private set; } = ReopenRequestOutcomes.Pending;

    public Guid? DecidedByUserId { get; private set; }
    public DateTime? DecidedAtUtc { get; private set; }

    /// <summary>Why the request was declined (required then; null otherwise). Shown only to its requester and to those who may reopen reports.</summary>
    public string? DeclineReason { get; private set; }

    public bool IsPending => Outcome == ReopenRequestOutcomes.Pending;

    private IncidentReopenRequest() { } // EF

    internal IncidentReopenRequest(Guid incidentId, Guid requestedByUserId, DateTime nowUtc, string reason)
    {
        Id                = Guid.NewGuid();
        IncidentId        = incidentId;
        RequestedByUserId = requestedByUserId;
        RequestedAtUtc    = nowUtc;
        Reason            = reason;
        Outcome           = ReopenRequestOutcomes.Pending;
    }

    internal void Decide(string outcome, Guid byUserId, DateTime nowUtc, string? declineReason)
    {
        Outcome         = outcome;
        DecidedByUserId = byUserId;
        DecidedAtUtc    = nowUtc;
        DeclineReason   = declineReason;
    }
}
