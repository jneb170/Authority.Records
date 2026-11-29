using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Supplement review (roadmap 1.1 PR 6, "Supplements" in Documents/specs/1.1-report-approval.md): a supplement's state,
/// submissions and writers on its link, and the rules on it.
/// </summary>
public sealed class SupplementReviewTests
{
    private static readonly Guid Investigator = Guid.NewGuid();
    private static readonly Guid Detective = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid Lieutenant = Guid.NewGuid();

    private static NarrativeLink Supplement(bool reviewed = true)
    {
        var link = new NarrativeLink(Guid.NewGuid(), Guid.NewGuid(), NarrativeOwnerTypes.Incident, Guid.NewGuid(), Investigator, 2, isSupplement: true);
        if (reviewed)
            link.RequireSupplementReview();
        link.ClearDomainEvents();
        return link;
    }

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    [Fact]
    public void A_supplement_written_while_the_agency_reviews_supplements_starts_not_submitted_and_others_need_no_review()
    {
        Assert.Equal(ReviewStatuses.NotSubmitted, Supplement().ReviewStatus);
        var unreviewed = Supplement(reviewed: false);
        Assert.Equal(ReviewStatuses.NotRequired, unreviewed.ReviewStatus);
        Assert.Equal("supplement.review.not-required", Code(() => unreviewed.SubmitSupplementForReview(Investigator)));
        unreviewed.EnsureSupplementTextMayChange(); // as before review existed
    }

    [Fact]
    public void A_report_narrative_has_no_review_of_its_own()
    {
        var link = new NarrativeLink(Guid.NewGuid(), Guid.NewGuid(), NarrativeOwnerTypes.Incident, Guid.NewGuid(), Investigator, 1);
        Assert.Throws<InvalidOperationException>(() => link.RequireSupplementReview());
        Assert.Throws<InvalidOperationException>(() => link.SubmitSupplementForReview(Investigator));
        Assert.Equal(ReviewStatuses.NotRequired, link.ReviewStatus);
        link.EnsureSupplementTextMayChange();
    }

    [Fact]
    public void Submitted_it_is_frozen_until_a_reviewer_approves_it_and_then_it_is_fixed()
    {
        var link = Supplement();
        var review = link.SubmitSupplementForReview(Investigator);

        Assert.Equal(ReviewStatuses.Pending, link.ReviewStatus);
        var submitted = Assert.Single(link.DomainEvents.OfType<SupplementReviewSubmittedDomainEvent>());
        Assert.Equal((link.OwnerId, link.Id, link.NarrativeId, review.Id, Investigator),
            (submitted.IncidentId, submitted.NarrativeLinkId, submitted.NarrativeId, submitted.ReviewId, submitted.UserId));
        Assert.Equal("supplement.review.pending", Code(link.EnsureSupplementTextMayChange));
        Assert.Equal("supplement.review.pending", Code(() => link.SubmitSupplementForReview(Investigator)));

        link.ApproveSupplement(review.Id, Sergeant, allowsSelfApproval: false, note: "  Good.  ");

        Assert.Equal(ReviewStatuses.Approved, link.ReviewStatus);
        Assert.Equal(Sergeant, link.ApprovedByUserId);
        Assert.NotNull(link.ApprovedAtUtc);
        Assert.False(link.ApprovalWasSelf);
        Assert.Equal("Good.", Assert.Single(link.SupplementReviews).Comments);
        Assert.Single(link.DomainEvents.OfType<SupplementReviewApprovedDomainEvent>());
        // Fixed: a correction is a new supplement.
        Assert.Equal("incident.supplement.approved", Code(link.EnsureSupplementTextMayChange));
        Assert.Equal("incident.supplement.approved", Code(() => link.SubmitSupplementForReview(Investigator)));
    }

    [Fact]
    public void Returned_with_comments_it_can_change_and_be_submitted_again()
    {
        var link = Supplement();
        var first = link.SubmitSupplementForReview(Investigator);

        Assert.Equal("supplement.review.comments-required", Code(() => link.ReturnSupplement(first.Id, Sergeant, "  ")));
        Assert.Equal("supplement.review.comments-too-long",
            Code(() => link.ReturnSupplement(first.Id, Sergeant, new string('x', ReportReviewRules.MaxCommentsLength + 1))));
        link.ReturnSupplement(first.Id, Sergeant, "Add the witness's phone call.");

        Assert.Equal(ReviewStatuses.Returned, link.ReviewStatus);
        Assert.Single(link.DomainEvents.OfType<SupplementReviewReturnedDomainEvent>());
        link.EnsureSupplementTextMayChange();

        var second = link.SubmitSupplementForReview(Investigator);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, link.SupplementReviews.Count);
    }

    [Fact]
    public void Only_its_author_or_submitter_withdraws_it_and_it_goes_back_to_where_it_was()
    {
        var link = Supplement();
        var first = link.SubmitSupplementForReview(Investigator);
        link.ReturnSupplement(first.Id, Sergeant, "Add the time.");
        var second = link.SubmitSupplementForReview(Detective);

        Assert.Equal("supplement.review.withdraw-denied", Code(() => link.WithdrawSupplementReview(second.Id, Sergeant)));
        link.WithdrawSupplementReview(second.Id, Investigator);

        // The earlier return's comments still need addressing.
        Assert.Equal(ReviewStatuses.Returned, link.ReviewStatus);
        Assert.Single(link.DomainEvents.OfType<SupplementReviewWithdrawnDomainEvent>());
        Assert.Equal(ReviewOutcomes.Withdrawn, link.SupplementReviews.Single(r => r.Id == second.Id).Outcome);

        var fresh = Supplement();
        var only = fresh.SubmitSupplementForReview(Investigator);
        fresh.WithdrawSupplementReview(only.Id, Investigator);
        Assert.Equal(ReviewStatuses.NotSubmitted, fresh.ReviewStatus);
    }

    [Fact]
    public void Its_writers_and_submitter_do_not_decide_it_unless_the_agency_allows_self_approval()
    {
        var link = Supplement();
        link.NoteSupplementWriter(Detective, DateTime.UtcNow);
        link.NoteSupplementWriter(Detective, DateTime.UtcNow); // once each
        Assert.Single(link.SupplementWriters);
        Assert.Equal(new HashSet<Guid> { Investigator, Detective }, link.SupplementWritersOf());

        var review = link.SubmitSupplementForReview(Lieutenant);
        Assert.Contains(Lieutenant, link.SupplementAuthorsOf());

        // Creator, writer, submitter: none approves or returns it.
        foreach (var author in new[] { Investigator, Detective, Lieutenant })
        {
            Assert.Equal("supplement.review.self-approval", Code(() => link.ApproveSupplement(review.Id, author, allowsSelfApproval: false, note: null)));
            Assert.Equal("supplement.review.self-return", Code(() => link.ReturnSupplement(review.Id, author, "Fix it.")));
        }

        // Under self-approval a writer may approve, recorded as such; someone who only submitted it still may not.
        Assert.Equal("supplement.review.submitter-approval", Code(() => link.ApproveSupplement(review.Id, Lieutenant, allowsSelfApproval: true, note: null)));
        link.ApproveSupplement(review.Id, Detective, allowsSelfApproval: true, note: null);
        Assert.True(link.ApprovalWasSelf);
        Assert.True(Assert.Single(link.SupplementReviews).IsSelfApproval);
        Assert.True(Assert.Single(link.DomainEvents.OfType<SupplementReviewApprovedDomainEvent>()).IsSelfApproval);
    }

    [Fact]
    public void A_decision_names_the_pending_submission_and_a_stale_or_settled_one_is_refused()
    {
        var link = Supplement();
        Assert.Equal("supplement.review.not-pending", Code(() => link.ApproveSupplement(Guid.NewGuid(), Sergeant, false, null)));

        var first = link.SubmitSupplementForReview(Investigator);
        link.WithdrawSupplementReview(first.Id, Investigator);
        var second = link.SubmitSupplementForReview(Investigator);

        Assert.Equal("supplement.review.stale", Code(() => link.ApproveSupplement(first.Id, Sergeant, false, null)));
        Assert.Equal("supplement.review.stale", Code(() => link.ReturnSupplement(first.Id, Sergeant, "Fix it.")));
        Assert.Equal("supplement.review.stale", Code(() => link.WithdrawSupplementReview(first.Id, Investigator)));
        link.ApproveSupplement(second.Id, Sergeant, false, null);
        Assert.Equal("supplement.review.not-pending", Code(() => link.ReturnSupplement(second.Id, Lieutenant, "Too late.")));
    }

    [Fact]
    public void Writers_are_recorded_only_on_a_supplement()
    {
        var report = new NarrativeLink(Guid.NewGuid(), Guid.NewGuid(), NarrativeOwnerTypes.Incident, Guid.NewGuid(), Investigator, 1);
        report.NoteSupplementWriter(Detective, DateTime.UtcNow);
        Assert.Empty(report.SupplementWriters);
    }
}
