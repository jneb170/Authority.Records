using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

// Supervisor review of arrest reports (roadmap 1.1 PR 7, "Arrests" in Documents/specs/1.1-report-approval.md). Off by
// default: an agency turns it on by adding Arrest to ReportApprovalRequired. It governs the arrest report as an RMS
// record only. Nothing here is consulted by booking, fingerprinting, criminal-history reporting (Texas CCP ch. 66) or
// taking the person before a magistrate (CCP art. 15.17), and none of those waits for it.
public sealed partial class Arrest
{
    /// <summary>
    /// Where the arrest report stands in review: one of <see cref="ReviewStatuses"/> (NotSubmitted, Pending, Returned,
    /// Approved, Amended, NotRequired). An arrest is never reopened, so it is never <see cref="ReviewStatuses.Reopened"/>.
    /// </summary>
    public string ReviewStatus { get; private set; } = ReviewStatuses.NotSubmitted;

    /// <summary>When the arrest report was last approved (UTC). Null if it never was.</summary>
    public DateTime? ApprovedAtUtc { get; private set; }

    /// <summary>Who last approved the arrest report.</summary>
    public Guid? ApprovedByUserId { get; private set; }

    /// <summary>The last approval was by one of the report's writers (the agency allows self-approval).</summary>
    public bool ApprovalWasSelf { get; private set; }

    private readonly List<ArrestReview> _reviews = [];

    /// <summary>Every submission for review and how it ended, oldest first.</summary>
    public IReadOnlyList<ArrestReview> Reviews => _reviews.AsReadOnly();

    /// <summary>The submission waiting for a reviewer, if any.</summary>
    public ArrestReview? PendingReview => _reviews.FirstOrDefault(r => r.IsPending);

    public bool IsAwaitingReview => ReviewStatus == ReviewStatuses.Pending;

    /// <summary>The states an arrest report is submitted from: never approved, returned, or sent back by a change after approval.</summary>
    public static bool CanSubmitFrom(string status) =>
        status is ReviewStatuses.NotSubmitted or ReviewStatuses.Returned or ReviewStatuses.Amended;

    /// <summary>
    /// Submits the arrest report for review, from <see cref="CanSubmitFrom"/> whatever the agency's setting says now, so
    /// a report already in review can finish it. Only a draft or open arrest. The submitter's own lock (or an expired
    /// one) is released, and nobody can lock or change the arrest until it is approved, returned or withdrawn.
    /// </summary>
    public ArrestReview SubmitForReview(IModificationContext context, TimeSpan lockTimeout)
    {
        if (IsDeleted)
            Refuse("arrest.review.deleted", "Deleted arrests can't be submitted for review.");
        if (Status is not (RecordStatus.Draft or RecordStatus.Open))
            Refuse("arrest.review.status", $"A {Status.ToString().ToLowerInvariant()} arrest can't be submitted for review.");
        if (ReviewStatus == ReviewStatuses.Pending)
            Refuse("arrest.review.pending", "This arrest report is already waiting for review.");
        if (!CanSubmitFrom(ReviewStatus))
            Refuse("arrest.review.not-required", "This arrest report doesn't need review.");

        if (IsLocked && LockedByUserId != context.UserId && IsLockActive(lockTimeout))
        {
            throw new DomainException(
                "record.locked",
                "This arrest is being edited by another user. It can't be submitted until they release it.");
        }

        // The arrest is frozen while it waits, so no lock may outlive the submit: not the submitter's own, and not an
        // expired one somebody left behind.
        if (IsLocked)
        {
            LockedByUserId = null;
            LockedAtUtc    = null;
            AddDomainEvent(new LockReleasedDomainEvent<Arrest>(Id, context.UserId));
        }

        var review = new ArrestReview(Id, context.UserId, Clock.UtcNow);
        _reviews.Add(review);
        ReviewStatus = ReviewStatuses.Pending;

        AddDomainEvent(new ArrestReviewSubmittedDomainEvent(Id, review.Id, context.UserId));
        return review;
    }

    /// <summary>
    /// Takes back a pending submission so the arrest can be changed. Only its creator or its submitter may: a reviewer
    /// who disagrees returns it with comments instead.
    /// </summary>
    public void WithdrawReview(Guid reviewId, IModificationContext context)
    {
        var pending = RequirePending(reviewId);

        if (context.UserId != CreatedBy && context.UserId != pending.SubmittedByUserId)
            Refuse("arrest.review.withdraw-denied", "Only the arrest's author or the person who submitted it can withdraw it. A reviewer returns it instead.");

        pending.Decide(ReviewOutcomes.Withdrawn, context.UserId, Clock.UtcNow, comments: null, isSelfApproval: false);
        ReviewStatus = StatusBeforeSubmit();

        AddDomainEvent(new ArrestReviewWithdrawnDomainEvent(Id, pending.Id, context.UserId, pending.SubmittedByUserId));
    }

    /// <summary>
    /// The people who wrote the arrest report: its creator and <paramref name="contributors"/>, everyone who changed it
    /// since its last approval (the persistence layer records them).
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
    /// Approves the pending submission <paramref name="reviewId"/>. A draft arrest is opened by the approval, through the
    /// lifecycle policy, so it becomes part of the record. No author approves it unless the agency allows
    /// self-approval; then only someone who wrote it may, recorded as a self-approval. Someone who only submitted
    /// another officer's arrest never approves it. Approval does not finalize the arrest: that stays its own step.
    /// </summary>
    public void ApproveReport(
        Guid reviewId,
        IModificationContext context,
        ReportReviewPolicy policy,
        ILifecyclePolicy<Arrest> lifecyclePolicy,
        IReadOnlyCollection<Guid> contributors,
        string? note)
    {
        EnsureDecidable();
        var pending = RequirePending(reviewId);

        var isAuthor = AuthorsOf(contributors).Contains(context.UserId);
        if (isAuthor && !policy.AllowsSelfApproval)
            Refuse("arrest.review.self-approval", "You wrote or changed this arrest report, so someone else must approve it.");
        if (isAuthor && !WritersOf(contributors).Contains(context.UserId))
            Refuse("arrest.review.submitter-approval", "You submitted an arrest report you didn't write, so someone else must approve it.");

        var text = OptionalNote(note);
        var openedReport = Status == RecordStatus.Draft;
        if (openedReport)
            ChangeStatus(RecordStatus.Open, context, lifecyclePolicy);

        var now = Clock.UtcNow;
        pending.Decide(ReviewOutcomes.Approved, context.UserId, now, text, isAuthor);
        ReviewStatus     = ReviewStatuses.Approved;
        ApprovedAtUtc    = now;
        ApprovedByUserId = context.UserId;
        ApprovalWasSelf  = isAuthor;

        AddDomainEvent(new ArrestReviewApprovedDomainEvent(Id, pending.Id, context.UserId, pending.SubmittedByUserId, isAuthor, openedReport));
    }

    /// <summary>
    /// Returns the pending submission <paramref name="reviewId"/> to its authors with comments they must address. An
    /// author never returns their own arrest report, whatever the mode: they withdraw it.
    /// </summary>
    public void ReturnReport(Guid reviewId, IModificationContext context, IReadOnlyCollection<Guid> contributors, string? comments)
    {
        EnsureDecidable();
        var pending = RequirePending(reviewId);

        if (AuthorsOf(contributors).Contains(context.UserId))
            Refuse("arrest.review.self-return", "You wrote or changed this arrest report. Withdraw it instead of returning it.");

        var text = comments?.Trim() ?? string.Empty;
        if (text.Length == 0)
            Refuse("arrest.review.comments-required", "Say what the author must fix before the arrest report can be approved.");
        if (text.Length > ReportReviewRules.MaxCommentsLength)
            Refuse("arrest.review.comments-too-long", $"Comments can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");

        pending.Decide(ReviewOutcomes.Returned, context.UserId, Clock.UtcNow, text, isSelfApproval: false);
        ReviewStatus = ReviewStatuses.Returned;

        AddDomainEvent(new ArrestReviewReturnedDomainEvent(Id, pending.Id, context.UserId, pending.SubmittedByUserId));
    }

    /// <summary>
    /// Whether only an approval can open this arrest: it is a draft and the agency now reviews arrest reports, so the
    /// open command refuses it (<c>arrest.review.required</c>).
    /// </summary>
    public bool OpenNeedsApproval(bool approvalRequiredNow) => approvalRequiredNow && Status == RecordStatus.Draft;

    /// <summary>
    /// Whether this arrest must be approved, or its pending review decided, before it is closed or finalized: what
    /// <see cref="Close"/> and <see cref="Finalize"/> refuse (<c>arrest.review.pending</c>, <c>arrest.review.not-approved</c>).
    /// An open arrest awaits approval only once it was in review since it opened: returned, or changed after approval
    /// where re-approval is required. One that is open and <see cref="ReviewStatuses.NotSubmitted"/> was opened by the
    /// image before arrest review, during a deploy, and is treated as opened without review, never trapped.
    /// </summary>
    public bool CloseNeedsApproval(bool approvalRequiredNow) =>
        ReviewStatus == ReviewStatuses.Pending ||
        (approvalRequiredNow && Status == RecordStatus.Open && ReviewStatus is ReviewStatuses.Returned or ReviewStatuses.Amended);

    /// <summary>
    /// A change saved to the approved arrest's content after its approval (the save-time freeze calls this). Where the
    /// agency reviews arrest reports and asks for re-approval after a change (<c>ReportAmendmentMode</c> =
    /// <c>RequiresReapproval</c>), an open arrest goes back for approval (<see cref="ReviewStatuses.Amended"/>) and must
    /// be approved again before it closes or is finalized. Otherwise it stays approved, and the change is in the audit
    /// trail as every change to an arrest is.
    /// </summary>
    public void NoteChangeAfterApproval(Guid userId, bool sendBack)
    {
        if (ReviewStatus != ReviewStatuses.Approved || !sendBack || Status != RecordStatus.Open)
            return;

        ReviewStatus = ReviewStatuses.Amended;
        AddDomainEvent(new ArrestAmendedDomainEvent(Id, userId));
    }

    /// <summary>Close and finalize consult this: never while a review is pending, nor unapproved while approval is required.</summary>
    private void EnsureReviewAllows(bool approvalRequiredNow, string becoming)
    {
        if (!CloseNeedsApproval(approvalRequiredNow))
            return;

        if (ReviewStatus == ReviewStatuses.Pending)
            Refuse("arrest.review.pending", $"This arrest report is waiting for review, so it can't be {becoming}.");

        Refuse("arrest.review.not-approved", $"This arrest report must be approved before it can be {becoming}. Submit it for review.");
    }

    private void EnsureNotAwaitingReview(string action)
    {
        if (ReviewStatus == ReviewStatuses.Pending)
            Refuse("arrest.review.pending", $"This arrest report is waiting for review, so it can't be {action}. Withdraw the submission first.");
    }

    // The state before the pending submission: Returned when the last decided submission before it was returned (its
    // comments still need addressing); otherwise a draft goes back to not submitted and an open arrest, which was
    // approved and changed since, to Amended. Withdrawn submissions are skipped, the one just withdrawn too.
    private string StatusBeforeSubmit()
    {
        var since = Status == RecordStatus.Draft ? null : ApprovedAtUtc;
        var previous = _reviews
            .Where(r => !r.IsPending && r.Outcome != ReviewOutcomes.Withdrawn && (since == null || r.SubmittedAtUtc > since))
            .MaxBy(r => r.SubmittedAtUtc);
        if (previous?.Outcome == ReviewOutcomes.Returned)
            return ReviewStatuses.Returned;
        if (Status == RecordStatus.Draft || ApprovedAtUtc is null)
            return ReviewStatuses.NotSubmitted;
        return ReviewStatuses.Amended;
    }

    private void EnsureDecidable()
    {
        if (IsDeleted)
            Refuse("arrest.review.deleted", "Deleted arrests can't be reviewed.");
        if (Status is not (RecordStatus.Draft or RecordStatus.Open))
            Refuse("arrest.review.status", $"A {Status.ToString().ToLowerInvariant()} arrest can't be reviewed.");
    }

    private ArrestReview RequirePending(Guid reviewId)
    {
        var pending = PendingReview;
        if (pending is null || ReviewStatus != ReviewStatuses.Pending)
            Refuse("arrest.review.not-pending", "This arrest report isn't waiting for review.");
        if (pending!.Id != reviewId)
            Refuse("arrest.review.stale", "This arrest report was submitted again since you opened it. Reload it and review the current submission.");
        return pending;
    }

    private static string? OptionalNote(string? note)
    {
        var text = note?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Length > ReportReviewRules.MaxCommentsLength)
            Refuse("arrest.review.comments-too-long", $"A note can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");
        return text;
    }

    private static void Refuse(string code, string message) => throw new DomainException(code, message);
}
