using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

// Supplement review (roadmap 1.1 PR 6, "Supplements" in Documents/specs/1.1-report-approval.md). A supplement's review
// lives on its link to the incident: its state, its submissions and its writers. The save-time freeze holds its text
// fixed while it waits for review and once it is approved (EnsureSupplementTextMayChange).
public sealed partial class NarrativeLink
{
    /// <summary>
    /// Where the supplement stands in review: one of <see cref="ReviewStatuses"/> (NotRequired, NotSubmitted, Pending,
    /// Returned, Approved). <see cref="ReviewStatuses.NotRequired"/> for a report narrative, for a supplement written
    /// while the agency reviewed none, and for every supplement written before review existed.
    /// </summary>
    public string ReviewStatus { get; private set; } = ReviewStatuses.NotRequired;

    /// <summary>When the supplement was approved (UTC). Null if it wasn't.</summary>
    public DateTime? ApprovedAtUtc { get; private set; }

    /// <summary>Who approved the supplement.</summary>
    public Guid? ApprovedByUserId { get; private set; }

    /// <summary>The approval was by one of its writers (the agency allows self-approval).</summary>
    public bool ApprovalWasSelf { get; private set; }

    private readonly List<SupplementReview> _supplementReviews = [];
    private readonly List<SupplementWriter> _supplementWriters = [];

    /// <summary>Every submission of the supplement for review, oldest first.</summary>
    public IReadOnlyList<SupplementReview> SupplementReviews => _supplementReviews.AsReadOnly();

    /// <summary>Everyone the freeze recorded saving a change to the supplement's text.</summary>
    public IReadOnlyList<SupplementWriter> SupplementWriters => _supplementWriters.AsReadOnly();

    /// <summary>The submission waiting for a reviewer, if any.</summary>
    public SupplementReview? PendingSupplementReview => _supplementReviews.FirstOrDefault(r => r.IsPending);

    /// <summary>
    /// A supplement written while the agency reviews supplements: it is submitted and approved before it is final.
    /// Called once, by the command that writes it.
    /// </summary>
    public void RequireSupplementReview()
    {
        EnsureSupplement();
        if (ReviewStatus == ReviewStatuses.NotRequired && _supplementReviews.Count == 0)
            ReviewStatus = ReviewStatuses.NotSubmitted;
    }

    /// <summary>Its writers: its creator (who linked it) and everyone who saved a change to its text.</summary>
    public IReadOnlySet<Guid> SupplementWritersOf()
    {
        var writers = new HashSet<Guid>(_supplementWriters.Select(w => w.UserId));
        if (LinkedByUserId != Guid.Empty)
            writers.Add(LinkedByUserId);
        return writers;
    }

    /// <summary>Its authors, who don't decide its review: its writers and the submitter of its pending review.</summary>
    public IReadOnlySet<Guid> SupplementAuthorsOf()
    {
        var authors = new HashSet<Guid>(SupplementWritersOf());
        if (PendingSupplementReview is { } pending)
            authors.Add(pending.SubmittedByUserId);
        return authors;
    }

    /// <summary>The save-time freeze records who changed the supplement's text.</summary>
    public void NoteSupplementWriter(Guid userId, DateTime nowUtc)
    {
        if (!IsSupplement || userId == Guid.Empty || _supplementWriters.Any(w => w.UserId == userId))
            return;
        _supplementWriters.Add(new SupplementWriter(Id, userId, nowUtc));
    }

    /// <summary>
    /// The save-time freeze asks this before a save changes, deletes or restores the supplement's text: nobody changes
    /// it while it waits for review, and an approved one is fixed (a correction is a new supplement).
    /// </summary>
    public void EnsureSupplementTextMayChange()
    {
        if (!IsSupplement)
            return;
        if (ReviewStatus == ReviewStatuses.Pending)
            Refuse("supplement.review.pending",
                "This supplement is waiting for review, so it can't be changed. Its author can withdraw the submission.");
        if (ReviewStatus == ReviewStatuses.Approved)
            Refuse("incident.supplement.approved",
                "This supplement is approved, so it can't be changed. Write a new supplement to add to it or correct it.");
    }

    /// <summary>Refuses submission if this supplement is not in a submittable review state.</summary>
    public void EnsureCanSubmitSupplement()
    {
        EnsureSupplement();
        if (ReviewStatus == ReviewStatuses.Pending)
            Refuse("supplement.review.pending", "This supplement is already waiting for review.");
        if (ReviewStatus == ReviewStatuses.Approved)
            Refuse("incident.supplement.approved", "This supplement is already approved.");
        if (ReviewStatus is not (ReviewStatuses.NotSubmitted or ReviewStatuses.Returned))
            Refuse("supplement.review.not-required", "This supplement doesn't need review.");
    }

    /// <summary>
    /// Submits the supplement for review, from <see cref="ReviewStatuses.NotSubmitted"/> or
    /// <see cref="ReviewStatuses.Returned"/> whatever the agency's setting says now. The caller checks who may submit
    /// it and that its text isn't empty.
    /// </summary>
    public SupplementReview SubmitSupplementForReview(Guid userId)
    {
        EnsureCanSubmitSupplement();

        var review = new SupplementReview(Id, userId, DateTime.UtcNow);
        _supplementReviews.Add(review);
        ReviewStatus = ReviewStatuses.Pending;

        AddDomainEvent(new SupplementReviewSubmittedDomainEvent(OwnerId, Id, NarrativeId, review.Id, userId));
        return review;
    }

    /// <summary>
    /// Takes back the pending submission <paramref name="reviewId"/> so the supplement can be changed. Only its creator or
    /// its submitter may: a reviewer who disagrees returns it with comments instead.
    /// </summary>
    public void WithdrawSupplementReview(Guid reviewId, Guid userId)
    {
        var pending = RequirePendingSupplementReview(reviewId);
        if (userId != LinkedByUserId && userId != pending.SubmittedByUserId)
            Refuse("supplement.review.withdraw-denied",
                "Only the supplement's author or the person who submitted it can withdraw it. A reviewer returns it instead.");

        pending.Decide(ReviewOutcomes.Withdrawn, userId, DateTime.UtcNow, comments: null, isSelfApproval: false);
        ReviewStatus = SupplementStatusBeforeSubmit();

        AddDomainEvent(new SupplementReviewWithdrawnDomainEvent(OwnerId, Id, NarrativeId, pending.Id, userId, pending.SubmittedByUserId));
    }

    /// <summary>Withdraws a pending submission because its incident is being voided (a supervisory act).</summary>
    public void WithdrawPendingSupplementOnVoid(Guid userId)
    {
        if (!IsSupplement || PendingSupplementReview is not { } pending)
            return;

        pending.Decide(ReviewOutcomes.Withdrawn, userId, DateTime.UtcNow, comments: null, isSelfApproval: false);
        ReviewStatus = SupplementStatusBeforeSubmit();

        AddDomainEvent(new SupplementReviewWithdrawnDomainEvent(OwnerId, Id, NarrativeId, pending.Id, userId, pending.SubmittedByUserId));
    }

    /// <summary>
    /// Approves the pending submission <paramref name="reviewId"/>, after which the supplement is fixed. No author
    /// (a writer, or its submitter) approves it unless <paramref name="allowsSelfApproval"/>; then only one of its
    /// writers may, recorded as a self-approval. Someone who only submitted another officer's supplement never approves it.
    /// </summary>
    public void ApproveSupplement(Guid reviewId, Guid userId, bool allowsSelfApproval, string? note)
    {
        var pending = RequirePendingSupplementReview(reviewId);

        var isAuthor = SupplementAuthorsOf().Contains(userId);
        if (isAuthor && !allowsSelfApproval)
            Refuse("supplement.review.self-approval", "You wrote or changed this supplement, so someone else must approve it.");
        if (isAuthor && !SupplementWritersOf().Contains(userId))
            Refuse("supplement.review.submitter-approval", "You submitted a supplement you didn't write, so someone else must approve it.");

        var now = DateTime.UtcNow;
        pending.Decide(ReviewOutcomes.Approved, userId, now, SupplementNote(note), isAuthor);
        ReviewStatus     = ReviewStatuses.Approved;
        ApprovedAtUtc    = now;
        ApprovedByUserId = userId;
        ApprovalWasSelf  = isAuthor;

        AddDomainEvent(new SupplementReviewApprovedDomainEvent(OwnerId, Id, NarrativeId, pending.Id, userId, pending.SubmittedByUserId, isAuthor));
    }

    /// <summary>
    /// Returns the pending submission <paramref name="reviewId"/> to its authors with comments they must address. An
    /// author never returns their own supplement, whatever the mode: they withdraw it.
    /// </summary>
    public void ReturnSupplement(Guid reviewId, Guid userId, string? comments)
    {
        var pending = RequirePendingSupplementReview(reviewId);
        if (SupplementAuthorsOf().Contains(userId))
            Refuse("supplement.review.self-return", "You wrote or changed this supplement. Withdraw it instead of returning it.");

        var text = comments?.Trim() ?? string.Empty;
        if (text.Length == 0)
            Refuse("supplement.review.comments-required", "Say what the author must fix before the supplement can be approved.");
        if (text.Length > ReportReviewRules.MaxCommentsLength)
            Refuse("supplement.review.comments-too-long", $"Comments can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");

        pending.Decide(ReviewOutcomes.Returned, userId, DateTime.UtcNow, text, isSelfApproval: false);
        ReviewStatus = ReviewStatuses.Returned;

        AddDomainEvent(new SupplementReviewReturnedDomainEvent(OwnerId, Id, NarrativeId, pending.Id, userId, pending.SubmittedByUserId));
    }

    // Returned when the last decided submission before the one withdrawn was returned (its comments still need
    // addressing); otherwise not submitted.
    private string SupplementStatusBeforeSubmit()
    {
        var previous = _supplementReviews
            .Where(r => !r.IsPending && r.Outcome != ReviewOutcomes.Withdrawn)
            .MaxBy(r => r.SubmittedAtUtc);
        return previous?.Outcome == ReviewOutcomes.Returned ? ReviewStatuses.Returned : ReviewStatuses.NotSubmitted;
    }

    private SupplementReview RequirePendingSupplementReview(Guid reviewId)
    {
        EnsureSupplement();
        var pending = PendingSupplementReview;
        if (pending is null || ReviewStatus != ReviewStatuses.Pending)
            Refuse("supplement.review.not-pending", "This supplement isn't waiting for review.");
        if (pending!.Id != reviewId)
            Refuse("supplement.review.stale",
                "This supplement was submitted again since you opened it. Reload it and review the current submission.");
        return pending;
    }

    private void EnsureSupplement()
    {
        if (!IsSupplement)
            throw new InvalidOperationException("Only a supplement has a review of its own; a report narrative is reviewed with its report.");
    }

    private static string? SupplementNote(string? note)
    {
        var text = note?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Length > ReportReviewRules.MaxCommentsLength)
            Refuse("supplement.review.comments-too-long", $"A note can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");
        return text;
    }

    private static void Refuse(string code, string message) => throw new DomainException(code, message);
}
