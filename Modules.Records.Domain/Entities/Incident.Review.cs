using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

// Supervisor report review and approval (roadmap 1.1, Documents/specs/1.1-report-approval.md).
public sealed partial class Incident
{
    /// <summary>Where the report stands in review: one of <see cref="ReviewStatuses"/>.</summary>
    public string ReviewStatus { get; private set; } = ReviewStatuses.NotSubmitted;

    /// <summary>When the report was last approved (UTC). Null if it never was.</summary>
    public DateTime? ApprovedAtUtc { get; private set; }

    /// <summary>Who last approved the report.</summary>
    public Guid? ApprovedByUserId { get; private set; }

    /// <summary>The last approval was by one of the report's authors (the agency allows self-approval).</summary>
    public bool ApprovalWasSelf { get; private set; }

    private readonly List<IncidentReview> _reviews = [];

    /// <summary>Every submission for review and how it ended, oldest first.</summary>
    public IReadOnlyList<IncidentReview> Reviews => _reviews.AsReadOnly();

    /// <summary>The submission waiting for a reviewer, if any.</summary>
    public IncidentReview? PendingReview => _reviews.FirstOrDefault(r => r.IsPending);

    /// <summary>The most recent submission.</summary>
    public IncidentReview? LatestReview => _reviews.MaxBy(r => r.SubmittedAtUtc);

    public bool IsAwaitingReview => ReviewStatus == ReviewStatuses.Pending;

    /// <summary>
    /// Submits the report for review. Allowed from <see cref="ReviewStatuses.CanSubmitFrom"/> whatever the
    /// agency's setting says now, so a report already in review can finish it. The submitter's own lock is
    /// released and nobody can lock or change the report until it is approved, returned or withdrawn. The
    /// caller checks the agency's required fields and that no report narrative is being edited first.
    /// </summary>
    public IncidentReview SubmitForReview(IModificationContext context, int nibrsErrors, int nibrsWarnings, TimeSpan lockTimeout)
    {
        if (IsDeleted)
            Refuse("incident.review.deleted", "Deleted incidents can't be submitted for review.");
        if (Status is RecordStatus.Voided or RecordStatus.Archived or RecordStatus.Closed)
            Refuse("incident.review.status", $"A {Status.ToString().ToLowerInvariant()} report can't be submitted for review.");
        if (ReviewStatus == ReviewStatuses.Pending)
            Refuse("incident.review.pending", "This report is already waiting for review.");
        if (!ReviewStatuses.CanSubmitFrom(ReviewStatus))
            Refuse("incident.review.not-required", "This report doesn't need review.");

        if (IsLocked && LockedByUserId != context.UserId && LockExpirationStrategy.IsLockActive(this, lockTimeout, Clock))
        {
            throw new DomainException(
                "record.locked",
                "This incident is being edited by another user. It can't be submitted until they release it.");
        }

        // The report is frozen while it waits, so no lock may outlive the submit: not the submitter's own, and
        // not an expired one somebody left behind.
        if (IsLocked)
        {
            LockedByUserId = null;
            LockedAtUtc    = null;
            AddDomainEvent(new LockReleasedDomainEvent<Incident>(Id, context.UserId));
        }
        // An amended report is submitted for re-approval: the amendment it was changed under ends with the lock.
        EndOpenAmendments(Clock.UtcNow);

        var review = new IncidentReview(Id, context.UserId, Clock.UtcNow, nibrsErrors, nibrsWarnings);
        _reviews.Add(review);
        // Submitting is the check of the answers the entry page filled in (roadmap 4.13, entry by type, E14): who and when.
        NoteStateAnswersChecked(context.UserId);
        ReviewStatus = ReviewStatuses.Pending;

        AddDomainEvent(new IncidentReviewSubmittedDomainEvent(Id, review.Id, context.UserId, review.NibrsErrorCount, review.NibrsWarningCount));
        return review;
    }

    /// <summary>
    /// Takes back a pending submission so the report can be changed. Only its creator or its submitter may: a
    /// reviewer who disagrees returns it with comments instead.
    /// </summary>
    public void WithdrawReview(Guid reviewId, IModificationContext context)
    {
        var pending = RequirePending(reviewId);

        if (context.UserId != CreatedBy && context.UserId != pending.SubmittedByUserId)
            Refuse("incident.review.withdraw-denied", "Only the report's author or the person who submitted it can withdraw it. A reviewer returns it instead.");

        pending.Decide(ReviewOutcomes.Withdrawn, context.UserId, Clock.UtcNow, comments: null, isSelfApproval: false);
        ReviewStatus = StatusBeforeSubmit();

        AddDomainEvent(new IncidentReviewWithdrawnDomainEvent(Id, pending.Id, context.UserId, pending.SubmittedByUserId, OnVoid: false));
    }

    /// <summary>
    /// The people who wrote the report: its creator and <paramref name="contributors"/>, everyone who changed it
    /// since its last approval (the persistence layer records them). With the submitter of the pending review they
    /// are its authors.
    /// </summary>
    public IReadOnlySet<Guid> WritersOf(IReadOnlyCollection<Guid> contributors)
    {
        var writers = new HashSet<Guid>(contributors);
        if (CreatedBy != Guid.Empty)
            writers.Add(CreatedBy);
        return writers;
    }

    /// <summary>The report's authors, who don't decide its review: its writers and the submitter of the pending review.</summary>
    public IReadOnlySet<Guid> AuthorsOf(IReadOnlyCollection<Guid> contributors)
    {
        var authors = new HashSet<Guid>(WritersOf(contributors));
        if (PendingReview is { } pending)
            authors.Add(pending.SubmittedByUserId);
        return authors;
    }

    /// <summary>
    /// Approves the pending submission <paramref name="reviewId"/>. A draft is opened by the approval, through
    /// the lifecycle policy, so it becomes part of the record. No author (creator, submitter, or one of
    /// <paramref name="contributors"/>, who changed it since its last approval) approves it unless the agency
    /// allows self-approval; then only someone who wrote it may, recorded as a self-approval. Someone who only
    /// submitted another officer's report never approves it: that would let one person make it official alone.
    /// </summary>
    public void ApproveReport(
        Guid reviewId,
        IModificationContext context,
        ReportReviewPolicy policy,
        ILifecyclePolicy<Incident> lifecyclePolicy,
        IReadOnlyCollection<Guid> contributors,
        int nibrsErrors,
        string? note)
    {
        EnsureDecidable();
        var pending = RequirePending(reviewId);

        var isAuthor = AuthorsOf(contributors).Contains(context.UserId);
        if (isAuthor && !policy.AllowsSelfApproval)
            Refuse("incident.review.self-approval", "You wrote or changed this report, so someone else must approve it.");
        if (isAuthor && !WritersOf(contributors).Contains(context.UserId))
            Refuse("incident.review.submitter-approval", "You submitted a report you didn't write, so someone else must approve it.");

        if (nibrsErrors > 0 && policy.BlocksOnNibrsErrors)
            Refuse("incident.review.nibrs-errors", $"The NIBRS check found {nibrsErrors} error(s). Return the report to be fixed, or fix them before approving.");

        var text = OptionalText(note);
        var openedReport = Status == RecordStatus.Draft;
        if (openedReport)
            ChangeStatus(RecordStatus.Open, context, lifecyclePolicy);

        var now = Clock.UtcNow;
        if (openedReport)
            FirstOpenedAtUtc ??= now;
        pending.Decide(ReviewOutcomes.Approved, context.UserId, now, text, isAuthor);
        ReviewStatus     = ReviewStatuses.Approved;
        ApprovedAtUtc    = now;
        ApprovedByUserId = context.UserId;
        ApprovalWasSelf  = isAuthor;

        AddDomainEvent(new IncidentReviewApprovedDomainEvent(
            Id, pending.Id, context.UserId, pending.SubmittedByUserId, isAuthor, openedReport, Math.Max(0, nibrsErrors)));
    }

    /// <summary>
    /// Returns the pending submission <paramref name="reviewId"/> to its authors with comments they must address.
    /// An author never returns their own report, whatever the mode: they withdraw it.
    /// </summary>
    public void ReturnReport(Guid reviewId, IModificationContext context, IReadOnlyCollection<Guid> contributors, string comments)
    {
        EnsureDecidable();
        var pending = RequirePending(reviewId);

        if (AuthorsOf(contributors).Contains(context.UserId))
            Refuse("incident.review.self-return", "You wrote or changed this report. Withdraw it instead of returning it.");

        var text = comments?.Trim() ?? string.Empty;
        if (text.Length == 0)
            Refuse("incident.review.comments-required", "Say what the author must fix before the report can be approved.");
        if (text.Length > ReportReviewRules.MaxCommentsLength)
            Refuse("incident.review.comments-too-long", $"Comments can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");

        pending.Decide(ReviewOutcomes.Returned, context.UserId, Clock.UtcNow, text, isSelfApproval: false);
        ReviewStatus = ReviewStatuses.Returned;

        AddDomainEvent(new IncidentReviewReturnedDomainEvent(Id, pending.Id, context.UserId, pending.SubmittedByUserId));
    }

    /// <summary>
    /// Whether only an approval can open this report: it is a draft and the agency now requires approval for its type,
    /// so the open command refuses it (<c>incident.review.required</c>). Clients offer Submit instead of Open. A draft
    /// already waiting for review is refused by <see cref="Open"/> whatever this says (<c>incident.review.pending</c>);
    /// clients show it as waiting from its <see cref="ReviewStatus"/>.
    /// </summary>
    public bool OpenNeedsApproval(bool approvalRequiredNow) => approvalRequiredNow && Status == RecordStatus.Draft;

    /// <summary>
    /// Whether this report must be approved, or its pending review decided, before it can be closed: what
    /// <see cref="Close"/> refuses (<c>incident.review.pending</c>, <c>incident.review.not-approved</c>).
    /// </summary>
    public bool CloseNeedsApproval(bool approvalRequiredNow) =>
        ReviewStatus == ReviewStatuses.Pending ||
        (approvalRequiredNow && Status == RecordStatus.Open && ReviewStatuses.AwaitsApproval(ReviewStatus));

    /// <summary>
    /// Close, reopen and delete consult this. While a review is pending nothing changes; a report that still
    /// awaits approval closes only once approval is no longer required for incidents.
    /// </summary>
    private void EnsureReviewAllowsClose(bool approvalRequiredNow)
    {
        if (!CloseNeedsApproval(approvalRequiredNow))
            return;

        if (ReviewStatus == ReviewStatuses.Pending)
            Refuse("incident.review.pending", "This report is waiting for review, so it can't be closed.");

        Refuse("incident.review.not-approved", "This report must be approved before it can be closed. Submit it for review.");
    }

    private void EnsureNotAwaitingReview(string action)
    {
        if (ReviewStatus == ReviewStatuses.Pending)
            Refuse("incident.review.pending", $"This report is waiting for review, so it can't be {action}. Withdraw the submission first.");
    }

    /// <summary>Withdraws a pending submission because the report is being voided (a supervisory act).</summary>
    private void WithdrawPendingOnVoid(IModificationContext context)
    {
        if (PendingReview is not { } pending)
            return;

        pending.Decide(ReviewOutcomes.Withdrawn, context.UserId, Clock.UtcNow, comments: null, isSelfApproval: false);
        ReviewStatus = StatusBeforeSubmit();
        AddDomainEvent(new IncidentReviewWithdrawnDomainEvent(Id, pending.Id, context.UserId, pending.SubmittedByUserId, OnVoid: true));
    }

    // The state before the pending submission: Returned when the last decided submission before it was returned
    // (its comments still need addressing); otherwise a draft goes back to not submitted and an opened report
    // (reopened or amended) still needs approval. Withdrawn submissions are skipped, the one just withdrawn too.
    private string StatusBeforeSubmit()
    {
        // Only this round of review counts: for an opened report, the submissions since it was last reopened, so a
        // draft-era return is not brought back on a reopened report.
        var since = Status == RecordStatus.Draft ? null : ReopenedAtUtc;
        var previous = _reviews
            .Where(r => !r.IsPending && r.Outcome != ReviewOutcomes.Withdrawn && (since == null || r.SubmittedAtUtc >= since))
            .MaxBy(r => r.SubmittedAtUtc);
        if (previous?.Outcome == ReviewOutcomes.Returned)
            return ReviewStatuses.Returned;
        if (Status == RecordStatus.Draft)
            return ReviewStatuses.NotSubmitted;
        // An opened report in review was either reopened or amended after its last approval (PR 3): whichever came last.
        return ApprovedAtUtc is { } approved && (ReopenedAtUtc is not { } reopened || approved > reopened)
            ? ReviewStatuses.Amended
            : ReviewStatuses.Reopened;
    }

    private void EnsureDecidable()
    {
        if (IsDeleted)
            Refuse("incident.review.deleted", "Deleted incidents can't be reviewed.");
        if (Status is RecordStatus.Voided or RecordStatus.Archived)
            Refuse("incident.review.status", $"A {Status.ToString().ToLowerInvariant()} report can't be reviewed.");
    }

    private IncidentReview RequirePending(Guid reviewId)
    {
        var pending = PendingReview;
        if (pending is null || ReviewStatus != ReviewStatuses.Pending)
            Refuse("incident.review.not-pending", "This report isn't waiting for review.");
        if (pending!.Id != reviewId)
            Refuse("incident.review.stale", "This report was submitted again since you opened it. Reload it and review the current submission.");
        return pending;
    }

    private static string? OptionalText(string? note)
    {
        var text = note?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Length > ReportReviewRules.MaxCommentsLength)
            Refuse("incident.review.comments-too-long", $"A note can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");
        return text;
    }

    private static void Refuse(string code, string message) => throw new DomainException(code, message);
}
