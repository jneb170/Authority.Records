using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Roadmap 1.1 PR 7: supervisor review of arrest reports, on the arrest aggregate ("Arrests" in
/// Documents/specs/1.1-report-approval.md). The handlers add the setting, the author set and the reviewer scope.
/// </summary>
public sealed class ArrestReviewTests
{
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);

    private static readonly ReportReviewPolicy Supervisor = ReportReviewPolicy.Defaults;
    private static readonly ReportReviewPolicy SelfApproval = ReportReviewPolicy.Defaults with { Mode = ReportApprovalModes.SelfApproval };

    [Fact]
    public void A_new_arrest_starts_not_submitted_and_opening_it_directly_needs_no_review()
    {
        var arrest = NewDraft();
        Assert.Equal(ReviewStatuses.NotSubmitted, arrest.ReviewStatus);

        arrest.Open(Ctx(Officer), Lifecycle());

        Assert.Equal(RecordStatus.Open, arrest.Status);
        Assert.Equal(ReviewStatuses.NotRequired, arrest.ReviewStatus);
    }

    [Fact]
    public void Only_an_approval_opens_a_draft_while_the_agency_reviews_arrests()
    {
        var arrest = NewDraft();
        Assert.True(arrest.OpenNeedsApproval(approvalRequiredNow: true));
        Assert.False(arrest.OpenNeedsApproval(approvalRequiredNow: false));
    }

    [Fact]
    public void Submitting_records_the_submission_releases_the_lock_and_freezes_the_arrest()
    {
        var arrest = NewDraft();
        arrest.AcquireLock(Ctx(Officer), LockTimeout);

        var review = arrest.SubmitForReview(Ctx(Officer), LockTimeout);

        Assert.Equal(ReviewStatuses.Pending, arrest.ReviewStatus);
        Assert.Same(review, arrest.PendingReview);
        Assert.False(arrest.IsLocked);
        Assert.Single(arrest.DomainEvents.OfType<LockReleasedDomainEvent<Arrest>>());
        Assert.Equal(Officer, Assert.Single(arrest.DomainEvents.OfType<ArrestReviewSubmittedDomainEvent>()).UserId);

        Assert.Equal("arrest.review.pending", Assert.Throws<DomainException>(() => arrest.AcquireLock(Ctx(Officer), LockTimeout)).Code);
        Assert.Equal("arrest.review.pending",
            Assert.Throws<DomainException>(() => arrest.AcquireLock(Ctx(Sergeant, canOverrideLocks: true), LockTimeout)).Code);
        Assert.Equal("arrest.review.pending",
            Assert.Throws<DomainException>(() => arrest.UpdateDetails(null, DateTime.UtcNow.AddDays(-1), null, "AR-1", null, Ctx(Officer))).Code);
        Assert.Equal("arrest.review.pending", Assert.Throws<DomainException>(() => arrest.Open(Ctx(Officer), Lifecycle())).Code);
        Assert.Equal("arrest.review.pending", Assert.Throws<DomainException>(() => arrest.Delete(Officer, LockTimeout)).Code);
    }

    [Fact]
    public void Submitting_is_refused_while_someone_else_holds_the_lock()
    {
        var arrest = NewDraft();
        arrest.AcquireLock(Ctx(Sergeant), LockTimeout);

        Assert.Equal("record.locked", Assert.Throws<DomainException>(() => arrest.SubmitForReview(Ctx(Officer), LockTimeout)).Code);
    }

    [Fact]
    public void A_pending_or_unreviewed_arrest_cannot_be_submitted()
    {
        Assert.Equal("arrest.review.pending",
            Assert.Throws<DomainException>(() => Pending().SubmitForReview(Ctx(Officer), LockTimeout)).Code);

        var opened = NewDraft();
        opened.Open(Ctx(Officer), Lifecycle());
        Assert.Equal("arrest.review.not-required",
            Assert.Throws<DomainException>(() => opened.SubmitForReview(Ctx(Officer), LockTimeout)).Code);
    }

    [Fact]
    public void Approval_opens_the_draft_and_stamps_the_approval_but_does_not_finalize()
    {
        var arrest = Pending();

        arrest.ApproveReport(arrest.PendingReview!.Id, Ctx(Sergeant), Supervisor, Lifecycle(), Authors(Officer), "Good report");

        Assert.Equal(RecordStatus.Open, arrest.Status);
        Assert.Equal(ReviewStatuses.Approved, arrest.ReviewStatus);
        Assert.Equal(Sergeant, arrest.ApprovedByUserId);
        Assert.NotNull(arrest.ApprovedAtUtc);
        Assert.False(arrest.ApprovalWasSelf);
        Assert.False(arrest.IsFinalized);
        var review = Assert.Single(arrest.Reviews);
        Assert.Equal((ReviewOutcomes.Approved, "Good report"), (review.Outcome, review.Comments));
        var evt = Assert.Single(arrest.DomainEvents.OfType<ArrestReviewApprovedDomainEvent>());
        Assert.True(evt.OpenedReport);
        Assert.Single(arrest.DomainEvents.OfType<LifecycleStatusChangedDomainEvent<Arrest>>());
    }

    [Fact]
    public void An_author_approves_only_under_self_approval_and_only_as_a_writer()
    {
        var arrest = Pending();
        Assert.Equal("arrest.review.self-approval", Assert.Throws<DomainException>(() =>
            arrest.ApproveReport(arrest.PendingReview!.Id, Ctx(Officer), Supervisor, Lifecycle(), Authors(Officer), null)).Code);

        // The submitter who didn't write it never approves it, even under self-approval.
        var submittedForAnother = NewDraft();
        submittedForAnother.SubmitForReview(Ctx(Sergeant), LockTimeout);
        Assert.Equal("arrest.review.submitter-approval", Assert.Throws<DomainException>(() =>
            submittedForAnother.ApproveReport(submittedForAnother.PendingReview!.Id, Ctx(Sergeant), SelfApproval, Lifecycle(), Authors(Officer), null)).Code);

        arrest.ApproveReport(arrest.PendingReview!.Id, Ctx(Officer), SelfApproval, Lifecycle(), Authors(Officer), null);
        Assert.True(arrest.ApprovalWasSelf);
        Assert.True(Assert.Single(arrest.DomainEvents.OfType<ArrestReviewApprovedDomainEvent>()).IsSelfApproval);
    }

    [Fact]
    public void A_contributor_is_an_author_who_may_not_approve()
    {
        var arrest = Pending();
        Assert.Equal("arrest.review.self-approval", Assert.Throws<DomainException>(() =>
            arrest.ApproveReport(arrest.PendingReview!.Id, Ctx(Sergeant), Supervisor, Lifecycle(), Authors(Officer, Sergeant), null)).Code);
    }

    [Fact]
    public void A_return_needs_comments_from_a_non_author_and_can_be_resubmitted()
    {
        var arrest = Pending();
        var id = arrest.PendingReview!.Id;

        Assert.Equal("arrest.review.self-return", Assert.Throws<DomainException>(() =>
            arrest.ReturnReport(id, Ctx(Officer), Authors(Officer), "fix it")).Code);
        Assert.Equal("arrest.review.comments-required", Assert.Throws<DomainException>(() =>
            arrest.ReturnReport(id, Ctx(Sergeant), Authors(Officer), "  ")).Code);
        Assert.Equal("arrest.review.comments-too-long", Assert.Throws<DomainException>(() =>
            arrest.ReturnReport(id, Ctx(Sergeant), Authors(Officer), new string('x', ReportReviewRules.MaxCommentsLength + 1))).Code);

        arrest.ReturnReport(id, Ctx(Sergeant), Authors(Officer), "Add the charge");

        Assert.Equal(ReviewStatuses.Returned, arrest.ReviewStatus);
        Assert.Equal(RecordStatus.Draft, arrest.Status);
        Assert.Single(arrest.DomainEvents.OfType<ArrestReviewReturnedDomainEvent>());
        arrest.AcquireLock(Ctx(Officer), LockTimeout);
        arrest.SubmitForReview(Ctx(Officer), LockTimeout);
        Assert.Equal(2, arrest.Reviews.Count);
    }

    [Fact]
    public void A_stale_review_id_is_refused()
    {
        var arrest = Pending();
        Assert.Equal("arrest.review.stale", Assert.Throws<DomainException>(() =>
            arrest.ApproveReport(Guid.NewGuid(), Ctx(Sergeant), Supervisor, Lifecycle(), Authors(Officer), null)).Code);
    }

    [Fact]
    public void Only_the_creator_or_submitter_withdraws_and_a_withdrawal_restores_the_state_before()
    {
        var arrest = Pending();
        var id = arrest.PendingReview!.Id;
        Assert.Equal("arrest.review.withdraw-denied", Assert.Throws<DomainException>(() => arrest.WithdrawReview(id, Ctx(Sergeant))).Code);

        arrest.WithdrawReview(id, Ctx(Officer));
        Assert.Equal(ReviewStatuses.NotSubmitted, arrest.ReviewStatus);
        Assert.Single(arrest.DomainEvents.OfType<ArrestReviewWithdrawnDomainEvent>());

        // After a return, a withdrawn resubmission goes back to Returned: its comments still need addressing.
        arrest.SubmitForReview(Ctx(Officer), LockTimeout);
        arrest.ReturnReport(arrest.PendingReview!.Id, Ctx(Sergeant), Authors(Officer), "fix");
        arrest.SubmitForReview(Ctx(Officer), LockTimeout);
        arrest.WithdrawReview(arrest.PendingReview!.Id, Ctx(Officer));
        Assert.Equal(ReviewStatuses.Returned, arrest.ReviewStatus);
    }

    [Fact]
    public void Close_and_finalize_wait_for_the_review_and_force_does_not_skip_it()
    {
        var arrest = Pending();
        Assert.Equal("arrest.review.pending",
            Assert.Throws<DomainException>(() => arrest.Finalize(approvalRequiredNow: false)).Code);

        var amended = Approved();
        ChangeInAmendment(amended, sendBack: true);
        Assert.Equal(ReviewStatuses.Amended, amended.ReviewStatus);
        Assert.Single(amended.DomainEvents.OfType<ArrestAmendedDomainEvent>());
        Assert.True(amended.CloseNeedsApproval(approvalRequiredNow: true));
        Assert.Equal("arrest.review.not-approved",
            Assert.Throws<DomainException>(() => amended.Close(Ctx(Officer), Lifecycle(), force: true, approvalRequiredNow: true)).Code);
        Assert.Equal("arrest.review.not-approved",
            Assert.Throws<DomainException>(() => amended.Finalize(approvalRequiredNow: true)).Code);

        // Once the agency no longer reviews arrests, nothing is trapped.
        amended.Finalize(approvalRequiredNow: false);
        amended.Close(Ctx(Officer), Lifecycle(), approvalRequiredNow: false);
        Assert.True(amended.IsFinalized);
        Assert.Equal(RecordStatus.Closed, amended.Status);
    }

    [Fact]
    public void An_approved_arrest_closes_and_finalizes()
    {
        var arrest = Approved();
        arrest.Finalize(approvalRequiredNow: true);
        arrest.Close(Ctx(Officer), Lifecycle(), approvalRequiredNow: true);
        Assert.True(arrest.IsFinalized);
        Assert.Equal(RecordStatus.Closed, arrest.Status);
    }

    [Fact]
    public void A_change_after_approval_stays_approved_unless_reapproval_is_required()
    {
        var audited = Approved();
        ChangeInAmendment(audited, sendBack: false);
        Assert.Equal(ReviewStatuses.Approved, audited.ReviewStatus);
        Assert.Empty(audited.DomainEvents.OfType<ArrestAmendedDomainEvent>());

        // A closed arrest changed under the supervisor's override is not sent back: it can't be submitted again.
        var closed = Approved();
        closed.Close(Ctx(Officer), Lifecycle(), approvalRequiredNow: true);
        ChangeInAmendment(closed, sendBack: true);
        Assert.Equal(ReviewStatuses.Approved, closed.ReviewStatus);
    }

    [Fact]
    public void An_amended_arrest_is_resubmitted_and_a_withdrawal_leaves_it_amended()
    {
        var arrest = Approved();
        ChangeInAmendment(arrest, sendBack: true);

        arrest.SubmitForReview(Ctx(Officer), LockTimeout);
        arrest.WithdrawReview(arrest.PendingReview!.Id, Ctx(Officer));
        Assert.Equal(ReviewStatuses.Amended, arrest.ReviewStatus);

        arrest.SubmitForReview(Ctx(Officer), LockTimeout);
        arrest.ApproveReport(arrest.PendingReview!.Id, Ctx(Sergeant), Supervisor, Lifecycle(), Authors(Officer), null);
        Assert.Equal(ReviewStatuses.Approved, arrest.ReviewStatus);
        Assert.False(Assert.Single(arrest.DomainEvents.OfType<ArrestReviewApprovedDomainEvent>()).OpenedReport);
    }

    [Fact]
    public void A_closed_arrest_is_neither_submitted_nor_decided()
    {
        var arrest = Approved();
        arrest.Close(Ctx(Officer), Lifecycle(), approvalRequiredNow: true);
        Assert.Equal("arrest.review.status", Assert.Throws<DomainException>(() => arrest.SubmitForReview(Ctx(Officer), LockTimeout)).Code);
    }

    private static Arrest NewDraft()
    {
        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), null, DateTime.UtcNow.AddDays(-1), "AR-2026-000001", null);
        arrest.ClearDomainEvents();
        return arrest;
    }

    private static Arrest Pending()
    {
        var arrest = NewDraft();
        arrest.SubmitForReview(Ctx(Officer), LockTimeout);
        arrest.ClearDomainEvents();
        return arrest;
    }

    /// <summary>The officer takes the approved arrest for editing with a reason and saves a change in it (#501).</summary>
    private static void ChangeInAmendment(Arrest arrest, bool sendBack)
    {
        arrest.StartAmendment(Ctx(Officer, canOverrideLocks: true), "Corrected the charge.", LockTimeout);
        arrest.NoteAmendmentChange(Officer, sendBack);
    }

    private static Arrest Approved()
    {
        var arrest = Pending();
        arrest.ApproveReport(arrest.PendingReview!.Id, Ctx(Sergeant), Supervisor, Lifecycle(), Authors(Officer), null);
        arrest.ClearDomainEvents();
        return arrest;
    }

    private static IReadOnlyCollection<Guid> Authors(params Guid[] users) => users;

    private static IModificationContext Ctx(Guid userId, bool canOverrideLocks = false) => new TestContext(userId, canOverrideLocks);

    private static ILifecyclePolicy<Arrest> Lifecycle() =>
        new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>());

    private sealed record TestContext(Guid UserId, bool CanOverrideLocks) : IModificationContext
    {
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
