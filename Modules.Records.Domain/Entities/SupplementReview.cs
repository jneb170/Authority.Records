using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One submission of a supplement for supervisor review and how it ended: approved, returned with comments, or
/// withdrawn (roadmap 1.1 PR 6). Owned by the supplement's <see cref="NarrativeLink"/> and changed only through its
/// review methods; part of the supplement's history and never removed, except by sealing and expunction (1.20).
/// </summary>
public sealed class SupplementReview
{
    public Guid Id { get; private set; }
    public Guid NarrativeLinkId { get; private set; }

    public Guid SubmittedByUserId { get; private set; }
    public DateTime SubmittedAtUtc { get; private set; }

    /// <summary>One of <see cref="ReviewOutcomes"/>.</summary>
    public string Outcome { get; private set; } = ReviewOutcomes.Pending;

    public Guid? DecidedByUserId { get; private set; }
    public DateTime? DecidedAtUtc { get; private set; }

    /// <summary>
    /// What the author must address (a return; required), or the reviewer's note (an approval; optional). Shown only
    /// to the supplement's authors and to reviewers.
    /// </summary>
    public string? Comments { get; private set; }

    /// <summary>The decider was one of the supplement's writers; possible only where the agency allows self-approval.</summary>
    public bool IsSelfApproval { get; private set; }

    public bool IsPending => Outcome == ReviewOutcomes.Pending;

    private SupplementReview() { } // EF

    internal SupplementReview(Guid narrativeLinkId, Guid submittedByUserId, DateTime nowUtc)
    {
        Id                = Guid.NewGuid();
        NarrativeLinkId   = narrativeLinkId;
        SubmittedByUserId = submittedByUserId;
        SubmittedAtUtc    = nowUtc;
        Outcome           = ReviewOutcomes.Pending;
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
