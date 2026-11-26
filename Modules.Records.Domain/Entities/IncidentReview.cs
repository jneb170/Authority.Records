using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One submission of an incident report for supervisor review and how it ended: approved, returned with
/// comments, or withdrawn (roadmap 1.1). Owned by <see cref="Incident"/> and changed only through its review
/// methods; part of the report's history and never removed, except by sealing and expunction (1.20).
/// </summary>
public sealed class IncidentReview
{
    public Guid Id { get; private set; }
    public Guid IncidentId { get; private set; }

    public Guid SubmittedByUserId { get; private set; }
    public DateTime SubmittedAtUtc { get; private set; }

    /// <summary>One of <see cref="ReviewOutcomes"/>.</summary>
    public string Outcome { get; private set; } = ReviewOutcomes.Pending;

    public Guid? DecidedByUserId { get; private set; }
    public DateTime? DecidedAtUtc { get; private set; }

    /// <summary>
    /// What the author must address (a return; required), or the reviewer's note (an approval; optional).
    /// Shown only to the report's authors and to reviewers.
    /// </summary>
    public string? Comments { get; private set; }

    /// <summary>The decider was one of the report's authors; possible only where the agency allows self-approval.</summary>
    public bool IsSelfApproval { get; private set; }

    /// <summary>NIBRS errors the incident check found at submission, so the history says what the reviewer saw.</summary>
    public int NibrsErrorCount { get; private set; }

    /// <summary>NIBRS warnings the incident check found at submission.</summary>
    public int NibrsWarningCount { get; private set; }

    public bool IsPending => Outcome == ReviewOutcomes.Pending;

    private IncidentReview() { } // EF

    internal IncidentReview(Guid incidentId, Guid submittedByUserId, DateTime nowUtc, int nibrsErrors, int nibrsWarnings)
    {
        Id                = Guid.NewGuid();
        IncidentId        = incidentId;
        SubmittedByUserId = submittedByUserId;
        SubmittedAtUtc    = nowUtc;
        Outcome           = ReviewOutcomes.Pending;
        NibrsErrorCount   = Math.Max(0, nibrsErrors);
        NibrsWarningCount = Math.Max(0, nibrsWarnings);
    }

    internal void Decide(string outcome, Guid byUserId, DateTime nowUtc, string? comments, bool isSelfApproval)
    {
        Outcome         = outcome;
        DecidedByUserId = byUserId;
        DecidedAtUtc    = nowUtc;
        Comments        = comments;
        IsSelfApproval  = isSelfApproval;
    }
}
