using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Roadmap 1.1: supervisor review and approval on the incident aggregate (Documents/specs/1.1-report-approval.md).
/// The handlers add the settings, the author set and the reviewer scope; these tests hold the rules that live here.
/// </summary>
public sealed class IncidentReviewTests
{
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid OtherSergeant = Guid.NewGuid();
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);

    private static readonly ReportReviewPolicy Supervisor = ReportReviewPolicy.Defaults;
    private static readonly ReportReviewPolicy SelfApproval = ReportReviewPolicy.Defaults with { Mode = ReportApprovalModes.SelfApproval };
    private static readonly ReportReviewPolicy Blocking = ReportReviewPolicy.Defaults with { NibrsMode = ReportApprovalNibrsModes.Block };

    // ---- Submit ----

    [Fact]
    public void A_new_report_starts_not_submitted()
    {
        Assert.Equal(ReviewStatuses.NotSubmitted, NewDraft().ReviewStatus);
    }

    [Fact]
    public void Submitting_records_the_submission_and_freezes_the_report()
    {
        var incident = NewDraft();

        var review = incident.SubmitForReview(Ctx(Officer), nibrsErrors: 1, nibrsWarnings: 2, LockTimeout);

        Assert.Equal(ReviewStatuses.Pending, incident.ReviewStatus);
        Assert.True(incident.IsAwaitingReview);
        Assert.Same(review, incident.PendingReview);
        Assert.Equal(Officer, review.SubmittedByUserId);
        Assert.Equal((1, 2), (review.NibrsErrorCount, review.NibrsWarningCount));
        var evt = Assert.Single(incident.DomainEvents.OfType<IncidentReviewSubmittedDomainEvent>());
        Assert.Equal(Officer, evt.UserId);
    }

    [Fact]
    public void Submitting_releases_the_submitters_lock()
    {
        var incident = NewDraft();
        incident.AcquireLock(Ctx(Officer), LockTimeout);

        incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);

        Assert.False(incident.IsLocked);
        Assert.Single(incident.DomainEvents.OfType<LockReleasedDomainEvent<Incident>>());
    }

    [Fact]
    public void Submitting_is_refused_while_someone_else_holds_the_lock()
    {
        var incident = NewDraft();
        incident.AcquireLock(Ctx(Sergeant), LockTimeout);

        var ex = Assert.Throws<DomainException>(() => incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout));
        Assert.Equal("record.locked", ex.Code);
    }

    [Fact]
    public void A_pending_report_cannot_be_submitted_again()
    {
        var incident = Pending();
        Assert.Equal("incident.review.pending",
            Assert.Throws<DomainException>(() => incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout)).Code);
    }

    [Fact]
    public void A_report_opened_without_review_has_nothing_to_submit()
    {
        var incident = NewDraft();
        incident.Open(Ctx(Officer), Lifecycle());

        Assert.Equal(ReviewStatuses.NotRequired, incident.ReviewStatus);
        Assert.Equal("incident.review.not-required",
            Assert.Throws<DomainException>(() => incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout)).Code);
    }

    // ---- The freeze ----

    [Fact]
    public void Nothing_changes_while_the_report_waits()
    {
        var incident = Pending();

        Assert.Equal("incident.review.pending", Assert.Throws<DomainException>(
            () => incident.UpdateDetails(Details("changed"), null, Ctx(Officer))).Code);
        Assert.Equal("incident.review.pending", Assert.Throws<DomainException>(
            () => incident.SetLocation(Guid.NewGuid(), Ctx(Officer))).Code);
        Assert.Equal("incident.review.pending", Assert.Throws<DomainException>(
            () => incident.AcquireLock(Ctx(Officer), LockTimeout)).Code);
        // Not even with the lock override.
        Assert.Equal("incident.review.pending", Assert.Throws<DomainException>(
            () => incident.AcquireLock(Ctx(Sergeant, canOverrideLocks: true), LockTimeout)).Code);
        Assert.Equal("incident.review.pending", Assert.Throws<DomainException>(
            () => incident.Open(Ctx(Officer), Lifecycle())).Code);
        Assert.Equal("incident.review.pending", Assert.Throws<DomainException>(
            () => incident.Delete(Ctx(Officer), LockTimeout)).Code);
    }

    // ---- Withdraw ----

    [Fact]
    public void The_submitter_withdraws_and_the_draft_can_be_changed_again()
    {
        var incident = Pending();
        var review = incident.PendingReview!;

        incident.WithdrawReview(review.Id, Ctx(Officer));

        Assert.Equal(ReviewStatuses.NotSubmitted, incident.ReviewStatus);
        Assert.Equal(ReviewOutcomes.Withdrawn, review.Outcome);
        incident.UpdateDetails(Details("changed"), null, Ctx(Officer));
    }

    [Fact]
    public void Withdrawing_a_resubmission_goes_back_to_returned()
    {
        var incident = Pending();
        incident.ReturnReport(incident.PendingReview!.Id, Ctx(Sergeant), Authors(Officer), "Add the victim's statement.");
        var again = incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);

        incident.WithdrawReview(again.Id, Ctx(Officer));

        Assert.Equal(ReviewStatuses.Returned, incident.ReviewStatus);
        Assert.Equal(ReviewOutcomes.Withdrawn, again.Outcome);
    }

    [Fact]
    public void Withdrawing_on_a_reopened_report_does_not_bring_back_a_return_from_the_draft()
    {
        var incident = Pending();
        incident.ReturnReport(incident.PendingReview!.Id, Ctx(Sergeant), Authors(Officer), "Fix the time");
        incident.Open(Ctx(Officer), Lifecycle());              // approval turned off meanwhile
        incident.Close(Ctx(Officer), Lifecycle());
        incident.Reopen("Correction", Ctx(Sergeant), LockTimeout, approvalRequired: true);
        incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);

        incident.WithdrawReview(incident.PendingReview!.Id, Ctx(Officer));

        Assert.Equal(ReviewStatuses.Reopened, incident.ReviewStatus);
    }

    [Fact]
    public void A_reviewer_cannot_withdraw_someone_elses_submission()
    {
        var incident = Pending();
        Assert.Equal("incident.review.withdraw-denied", Assert.Throws<DomainException>(
            () => incident.WithdrawReview(incident.PendingReview!.Id, Ctx(Sergeant))).Code);
    }

    // ---- Approve ----

    [Fact]
    public void Approval_opens_the_draft_and_stamps_the_approver()
    {
        var incident = Pending();
        var review = incident.PendingReview!;

        incident.ApproveReport(review.Id, Ctx(Sergeant), Supervisor, Lifecycle(), Authors(Officer), nibrsErrors: 0, note: "Good report.");

        Assert.Equal(RecordStatus.Open, incident.Status);
        Assert.Equal(ReviewStatuses.Approved, incident.ReviewStatus);
        Assert.Equal(Sergeant, incident.ApprovedByUserId);
        Assert.NotNull(incident.ApprovedAtUtc);
        Assert.False(incident.ApprovalWasSelf);
        Assert.Equal(ReviewOutcomes.Approved, review.Outcome);
        Assert.Equal("Good report.", review.Comments);
        Assert.Single(incident.DomainEvents.OfType<LifecycleStatusChangedDomainEvent<Incident>>());
        var evt = Assert.Single(incident.DomainEvents.OfType<IncidentReviewApprovedDomainEvent>());
        Assert.True(evt.OpenedReport);
        Assert.False(evt.IsSelfApproval);
    }

    [Fact]
    public void An_author_cannot_approve_under_the_default_mode()
    {
        var incident = Pending();
        Assert.Equal("incident.review.self-approval", Assert.Throws<DomainException>(
            () => incident.ApproveReport(incident.PendingReview!.Id, Ctx(Officer), Supervisor, Lifecycle(), Authors(Officer), 0, null)).Code);
        Assert.Equal(RecordStatus.Draft, incident.Status);
    }

    [Fact]
    public void A_reviewer_who_changed_the_report_counts_as_an_author()
    {
        var incident = Pending();
        Assert.Equal("incident.review.self-approval", Assert.Throws<DomainException>(
            () => incident.ApproveReport(incident.PendingReview!.Id, Ctx(Sergeant), Supervisor, Lifecycle(), Authors(Officer, Sergeant), 0, null)).Code);
    }

    [Fact]
    public void Self_approval_where_the_agency_allows_it_is_recorded_as_such()
    {
        var incident = Pending();

        incident.ApproveReport(incident.PendingReview!.Id, Ctx(Officer), SelfApproval, Lifecycle(), Authors(Officer), 0, null);

        Assert.True(incident.ApprovalWasSelf);
        Assert.True(incident.Reviews.Single().IsSelfApproval);
        Assert.True(incident.DomainEvents.OfType<IncidentReviewApprovedDomainEvent>().Single().IsSelfApproval);
    }

    [Fact]
    public void Under_self_approval_someone_who_only_submitted_another_officers_report_cannot_approve_it()
    {
        var incident = NewDraft();
        incident.SubmitForReview(Ctx(Sergeant), 0, 0, LockTimeout);

        // The officer wrote it (a contributor); the sergeant only submitted it.
        Assert.Equal("incident.review.submitter-approval", Assert.Throws<DomainException>(
            () => incident.ApproveReport(incident.PendingReview!.Id, Ctx(Sergeant), SelfApproval, Lifecycle(), Authors(Officer), 0, null)).Code);

        // A reviewer who neither wrote nor submitted it may.
        incident.ApproveReport(incident.PendingReview!.Id, Ctx(OtherSergeant), SelfApproval, Lifecycle(), Authors(Officer), 0, null);
        Assert.False(incident.ApprovalWasSelf);
    }

    [Fact]
    public void A_stale_review_id_is_refused()
    {
        var incident = Pending();
        var first = incident.PendingReview!.Id;
        incident.WithdrawReview(first, Ctx(Officer));
        incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);

        Assert.Equal("incident.review.stale", Assert.Throws<DomainException>(
            () => incident.ApproveReport(first, Ctx(Sergeant), Supervisor, Lifecycle(), Authors(Officer), 0, null)).Code);
        Assert.Equal("incident.review.stale", Assert.Throws<DomainException>(
            () => incident.ReturnReport(first, Ctx(Sergeant), Authors(Officer), "Fix it")).Code);
    }

    [Fact]
    public void Nibrs_errors_block_approval_only_where_the_agency_says_so()
    {
        var blocked = Pending();
        Assert.Equal("incident.review.nibrs-errors", Assert.Throws<DomainException>(
            () => blocked.ApproveReport(blocked.PendingReview!.Id, Ctx(Sergeant), Blocking, Lifecycle(), Authors(Officer), 2, null)).Code);

        var warned = Pending();
        warned.ApproveReport(warned.PendingReview!.Id, Ctx(Sergeant), Supervisor, Lifecycle(), Authors(Officer), 2, null);
        Assert.Equal(2, warned.DomainEvents.OfType<IncidentReviewApprovedDomainEvent>().Single().NibrsErrorCount);
    }

    [Fact]
    public void A_deleted_or_voided_report_cannot_be_decided()
    {
        var reopened = ApprovedOpen();
        reopened.Close(Ctx(Officer), Lifecycle());
        reopened.Reopen("Wrong address", Ctx(Sergeant), LockTimeout, approvalRequired: true);
        reopened.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);
        var pendingId = reopened.PendingReview!.Id;

        reopened.Void("Duplicate report", Ctx(Sergeant), LockTimeout);

        Assert.Null(reopened.PendingReview);
        Assert.Equal(ReviewOutcomes.Withdrawn, reopened.Reviews.Single(r => r.Id == pendingId).Outcome);
        Assert.True(reopened.DomainEvents.OfType<IncidentReviewWithdrawnDomainEvent>().Single().OnVoid);
        Assert.Equal("incident.review.status", Assert.Throws<DomainException>(
            () => reopened.ApproveReport(pendingId, Ctx(OtherSergeant), Supervisor, Lifecycle(), Authors(Officer), 0, null)).Code);
    }

    // ---- Return ----

    [Fact]
    public void A_return_keeps_the_comments_and_lets_the_author_fix_and_resubmit()
    {
        var incident = Pending();
        var review = incident.PendingReview!;

        incident.ReturnReport(review.Id, Ctx(Sergeant), Authors(Officer), "  Add the victim's statement.  ");

        Assert.Equal(ReviewStatuses.Returned, incident.ReviewStatus);
        Assert.Equal(RecordStatus.Draft, incident.Status);
        Assert.Equal(ReviewOutcomes.Returned, review.Outcome);
        Assert.Equal("Add the victim's statement.", review.Comments);
        Assert.Equal(Sergeant, review.DecidedByUserId);

        incident.UpdateDetails(Details("with statement"), null, Ctx(Officer));
        incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);
        Assert.Equal(2, incident.Reviews.Count);
        Assert.Equal(ReviewStatuses.Pending, incident.ReviewStatus);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_return_needs_comments(string comments)
    {
        var incident = Pending();
        Assert.Equal("incident.review.comments-required", Assert.Throws<DomainException>(
            () => incident.ReturnReport(incident.PendingReview!.Id, Ctx(Sergeant), Authors(Officer), comments)).Code);
    }

    [Fact]
    public void Return_comments_have_a_limit()
    {
        var incident = Pending();
        Assert.Equal("incident.review.comments-too-long", Assert.Throws<DomainException>(
            () => incident.ReturnReport(incident.PendingReview!.Id, Ctx(Sergeant), Authors(Officer), new string('x', ReportReviewRules.MaxCommentsLength + 1))).Code);
    }

    [Fact]
    public void An_author_never_returns_their_own_report_even_with_self_approval()
    {
        var incident = Pending();
        Assert.Equal("incident.review.self-return", Assert.Throws<DomainException>(
            () => incident.ReturnReport(incident.PendingReview!.Id, Ctx(Officer), Authors(Officer), "Never mind")).Code);
    }

    // ---- Close and reopen ----

    [Fact]
    public void An_approved_report_closes()
    {
        var incident = ApprovedOpen();
        incident.Close(Ctx(Officer), Lifecycle());
        Assert.Equal(RecordStatus.Closed, incident.Status);
    }

    [Fact]
    public void A_reopened_report_needs_approval_again_before_it_closes_even_when_forced()
    {
        var incident = ApprovedOpen();
        incident.Close(Ctx(Officer), Lifecycle());
        incident.Reopen("Victim's address was wrong", Ctx(Sergeant), LockTimeout, approvalRequired: true);

        Assert.Equal(ReviewStatuses.Reopened, incident.ReviewStatus);
        Assert.Equal("incident.review.not-approved", Assert.Throws<DomainException>(
            () => incident.Close(Ctx(Officer), Lifecycle(), force: true)).Code);

        incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);
        Assert.Equal("incident.review.pending", Assert.Throws<DomainException>(
            () => incident.Close(Ctx(Officer), Lifecycle(), approvalRequiredNow: false)).Code);

        incident.ApproveReport(incident.PendingReview!.Id, Ctx(OtherSergeant), Supervisor, Lifecycle(), Authors(Officer), 0, null);
        Assert.Equal(RecordStatus.Open, incident.Status);
        Assert.False(incident.DomainEvents.OfType<IncidentReviewApprovedDomainEvent>().Last().OpenedReport);
        incident.Close(Ctx(Officer), Lifecycle());
        Assert.Equal(RecordStatus.Closed, incident.Status);
    }

    [Fact]
    public void The_open_and_close_flags_say_what_open_and_close_will_refuse()
    {
        var waiting = NewDraft();
        waiting.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);
        Assert.False(waiting.OpenNeedsApproval(approvalRequiredNow: false));   // approval turned off while it waits:
        Assert.Equal("incident.review.pending", Assert.Throws<DomainException>(   // Open is still refused, as pending
            () => waiting.Open(Ctx(Officer), Lifecycle())).Code);

        var draft = NewDraft();
        Assert.True(draft.OpenNeedsApproval(approvalRequiredNow: true));
        Assert.False(draft.OpenNeedsApproval(approvalRequiredNow: false));
        Assert.False(draft.CloseNeedsApproval(approvalRequiredNow: true)); // a draft isn't closed at all; Open comes first

        var incident = ApprovedOpen();
        Assert.False(incident.OpenNeedsApproval(approvalRequiredNow: true));
        Assert.False(incident.CloseNeedsApproval(approvalRequiredNow: true));

        incident.Close(Ctx(Officer), Lifecycle());
        incident.Reopen("Correction", Ctx(Sergeant), LockTimeout, approvalRequired: true);
        Assert.True(incident.CloseNeedsApproval(approvalRequiredNow: true));
        Assert.False(incident.CloseNeedsApproval(approvalRequiredNow: false));
        Assert.Throws<DomainException>(() => incident.Close(Ctx(Officer), Lifecycle(), approvalRequiredNow: true));

        // Pending: refused whatever the setting says now, as Close refuses it.
        incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);
        Assert.True(incident.CloseNeedsApproval(approvalRequiredNow: false));
        Assert.Throws<DomainException>(() => incident.Close(Ctx(Officer), Lifecycle(), approvalRequiredNow: false));

        incident.ApproveReport(incident.PendingReview!.Id, Ctx(OtherSergeant), Supervisor, Lifecycle(), Authors(Officer), 0, null);
        Assert.False(incident.CloseNeedsApproval(approvalRequiredNow: true));
    }

    [Fact]
    public void A_reopened_report_closes_once_the_agency_no_longer_requires_approval()
    {
        var incident = ApprovedOpen();
        incident.Close(Ctx(Officer), Lifecycle());
        incident.Reopen("Correction", Ctx(Sergeant), LockTimeout, approvalRequired: true);

        incident.Close(Ctx(Officer), Lifecycle(), approvalRequiredNow: false);

        Assert.Equal(RecordStatus.Closed, incident.Status);
    }

    [Fact]
    public void Reopening_where_approval_is_off_behaves_as_before_review()
    {
        var incident = ApprovedOpen();
        incident.Close(Ctx(Officer), Lifecycle());

        incident.Reopen("Correction", Ctx(Sergeant), LockTimeout);

        Assert.Equal(ReviewStatuses.NotRequired, incident.ReviewStatus);
        incident.Close(Ctx(Officer), Lifecycle());
    }

    [Fact]
    public void A_report_opened_before_review_closes_as_before()
    {
        var incident = NewDraft();
        incident.Open(Ctx(Officer), Lifecycle());

        incident.Close(Ctx(Officer), Lifecycle());

        Assert.Equal(RecordStatus.Closed, incident.Status);
    }

    [Fact]
    public void A_returned_draft_opens_directly_once_approval_is_turned_off()
    {
        var incident = Pending();
        incident.ReturnReport(incident.PendingReview!.Id, Ctx(Sergeant), Authors(Officer), "Fix the time");

        incident.Open(Ctx(Officer), Lifecycle());

        Assert.Equal(RecordStatus.Open, incident.Status);
        Assert.Equal(ReviewStatuses.NotRequired, incident.ReviewStatus);
    }

    // ---- Settings ----

    [Theory]
    [InlineData(null, true, true, false)]
    [InlineData("", true, true, false)]
    [InlineData("None", false, false, false)]
    [InlineData("none", false, false, false)]
    [InlineData("Incident", true, false, false)]
    [InlineData("Arrest, Supplement", false, true, true)]
    [InlineData("Incident,Bogus", true, true, false)]
    public void Which_report_types_need_approval(string? value, bool incident, bool supplement, bool arrest)
    {
        var types = ReportApprovalTypes.FromConfigValue(value);
        Assert.Equal(incident, types.Contains(ReportApprovalTypes.Incident));
        Assert.Equal(supplement, types.Contains(ReportApprovalTypes.Supplement));
        Assert.Equal(arrest, types.Contains(ReportApprovalTypes.Arrest));
    }

    [Fact]
    public void Unknown_modes_fall_back_to_the_defaults()
    {
        Assert.Equal(ReportApprovalModes.Supervisor, ReportApprovalModes.FromConfigValue("Anyone"));
        Assert.Equal(ReportApprovalModes.SelfApproval, ReportApprovalModes.FromConfigValue(" SelfApproval "));
        Assert.Equal(ReportApprovalNibrsModes.Warn, ReportApprovalNibrsModes.FromConfigValue(null));
        Assert.Equal(ReportApprovalNibrsModes.Block, ReportApprovalNibrsModes.FromConfigValue("Block"));
    }

    // ---- Helpers ----

    // ---- When the report first left Draft (roadmap 1.21, D3) ----

    [Fact]
    public void A_draft_has_not_left_draft()
    {
        Assert.Null(NewDraft().FirstOpenedAtUtc);
        Assert.Null(Pending().FirstOpenedAtUtc);
    }

    [Fact]
    public void Opening_without_review_records_when_the_report_first_left_draft()
    {
        var incident = NewDraft();
        var before = DateTime.UtcNow;

        incident.Open(Ctx(Officer), Lifecycle());

        Assert.NotNull(incident.FirstOpenedAtUtc);
        Assert.InRange(incident.FirstOpenedAtUtc!.Value, before, DateTime.UtcNow);
    }

    [Fact]
    public void The_approval_that_opens_the_draft_records_it_at_the_approval()
    {
        var incident = ApprovedOpen();

        Assert.Equal(incident.ApprovedAtUtc, incident.FirstOpenedAtUtc);
    }

    [Fact]
    public void A_reopen_and_a_later_approval_leave_it_where_it_was()
    {
        var incident = ApprovedOpen();
        var first = incident.FirstOpenedAtUtc;
        incident.Close(Ctx(Sergeant), Lifecycle(), approvalRequiredNow: true);

        incident.Reopen("New evidence.", Ctx(Sergeant), LockTimeout, approvalRequired: true);
        var review = incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);
        incident.ApproveReport(review.Id, Ctx(OtherSergeant), Supervisor, Lifecycle(), Authors(Officer), 0, null);

        Assert.Equal(first, incident.FirstOpenedAtUtc);
        Assert.NotEqual(first, incident.ApprovedAtUtc);
    }

    private static Incident NewDraft()
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = Details("Burglary"),
        });
        incident.ClearDomainEvents();
        return incident;
    }

    private static Incident Pending()
    {
        var incident = NewDraft();
        incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);
        incident.ClearDomainEvents();
        return incident;
    }

    private static Incident ApprovedOpen()
    {
        var incident = Pending();
        incident.ApproveReport(incident.PendingReview!.Id, Ctx(Sergeant), Supervisor, Lifecycle(), Authors(Officer), 0, null);
        incident.ClearDomainEvents();
        return incident;
    }

    private static IncidentDetails Details(string description) =>
        new() { IncidentNum = "26-000001", LocalNum = "", Description = description, CFSNum = "" };

    private static IReadOnlyCollection<Guid> Authors(params Guid[] users) => users;

    private static IModificationContext Ctx(Guid userId, bool canOverrideLocks = false) => new TestContext(userId, canOverrideLocks);

    private static ILifecyclePolicy<Incident> Lifecycle() =>
        new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>());

    private sealed record TestContext(Guid UserId, bool CanOverrideLocks) : IModificationContext
    {
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
