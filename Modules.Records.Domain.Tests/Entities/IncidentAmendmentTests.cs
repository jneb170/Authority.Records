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
/// Roadmap 1.1 PR 3: an approved report is taken for editing only in an amendment that records who, when and why
/// (Documents/specs/1.1-report-approval.md, "Amendments"). The save-time freeze refuses a change without one; these
/// tests hold the rules on the aggregate.
/// </summary>
public sealed class IncidentAmendmentTests
{
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid Investigator = Guid.NewGuid();
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);

    [Fact]
    public void An_approved_report_is_not_locked_without_a_reason()
    {
        var incident = ApprovedOpen();

        var refused = Assert.Throws<DomainException>(() => incident.AcquireLock(Ctx(Officer), LockTimeout));

        Assert.Equal("incident.amendment.required", refused.Code);
        Assert.False(incident.IsLocked);
        Assert.Empty(incident.Amendments);
    }

    [Fact]
    public void Starting_an_amendment_takes_the_lock_and_records_who_when_and_why()
    {
        var incident = ApprovedOpen();

        var amendment = incident.StartAmendment(Ctx(Officer), "  Correct the victim's age.  ", LockTimeout);

        Assert.Equal(Officer, incident.LockedByUserId);
        Assert.Same(amendment, Assert.Single(incident.Amendments));
        Assert.Equal(Officer, amendment.UserId);
        Assert.Equal("Correct the victim's age.", amendment.Reason);
        Assert.Null(amendment.EndedAtUtc);
        Assert.Same(amendment, incident.OpenAmendmentOf(Officer));
        Assert.Equal(ReviewStatuses.Approved, incident.ReviewStatus);
        var started = Assert.Single(incident.DomainEvents.OfType<IncidentAmendmentStartedDomainEvent>());
        Assert.Equal((incident.Id, amendment.Id, Officer, "Correct the victim's age."),
            (started.IncidentId, started.AmendmentId, started.UserId, started.Reason));
        Assert.Single(incident.DomainEvents.OfType<LockAcquiredDomainEvent<Incident>>());
    }

    [Theory]
    [InlineData("", "incident.amendment.reason-required")]
    [InlineData("   ", "incident.amendment.reason-required")]
    public void An_amendment_needs_a_reason(string reason, string code)
    {
        var incident = ApprovedOpen();

        Assert.Equal(code, Assert.Throws<DomainException>(() => incident.StartAmendment(Ctx(Officer), reason, LockTimeout)).Code);
        Assert.False(incident.IsLocked);
    }

    [Fact]
    public void An_amendment_reason_is_at_most_500_characters()
    {
        var incident = ApprovedOpen();

        Assert.Equal("incident.amendment.reason-too-long", Assert.Throws<DomainException>(
            () => incident.StartAmendment(Ctx(Officer), new string('x', ReportReviewRules.MaxAmendmentReasonLength + 1), LockTimeout)).Code);
        incident.StartAmendment(Ctx(Officer), new string('x', ReportReviewRules.MaxAmendmentReasonLength), LockTimeout);
    }

    [Fact]
    public void Only_an_approved_report_is_amended()
    {
        var draft = NewDraft();
        Assert.Equal("incident.amendment.not-approved",
            Assert.Throws<DomainException>(() => draft.StartAmendment(Ctx(Officer), "Fix", LockTimeout)).Code);

        // A draft and a report that needs no approval are locked as before.
        draft.AcquireLock(Ctx(Officer), LockTimeout);
        Assert.Equal(Officer, draft.LockedByUserId);
    }

    [Fact]
    public void Someone_else_holding_the_lock_stops_an_amendment_as_it_stops_a_lock()
    {
        var incident = ApprovedOpen();
        incident.StartAmendment(Ctx(Officer), "Correct the address.", LockTimeout);

        Assert.Equal("record.locked", Assert.Throws<DomainException>(
            () => incident.StartAmendment(Ctx(Investigator), "Add the vehicle.", LockTimeout)).Code);
        Assert.Single(incident.Amendments);
    }

    [Fact]
    public void The_holder_takes_the_lock_again_in_the_same_amendment()
    {
        var incident = ApprovedOpen();
        var amendment = incident.StartAmendment(Ctx(Officer), "Correct the address.", LockTimeout);

        // A reload or "Modify again" after a lapse acquires again: no new reason is asked while the amendment is open.
        incident.AcquireLock(Ctx(Officer), LockTimeout);

        Assert.Same(amendment, Assert.Single(incident.Amendments));
        Assert.Null(amendment.EndedAtUtc);
    }

    [Fact]
    public void Releasing_the_lock_ends_the_amendment_and_the_next_edit_needs_a_reason_again()
    {
        var incident = ApprovedOpen();
        var amendment = incident.StartAmendment(Ctx(Officer), "Correct the address.", LockTimeout);

        incident.ReleaseLock(Ctx(Officer));

        Assert.NotNull(amendment.EndedAtUtc);
        Assert.Null(incident.OpenAmendmentOf(Officer));
        Assert.Equal("incident.amendment.required",
            Assert.Throws<DomainException>(() => incident.AcquireLock(Ctx(Officer), LockTimeout)).Code);
    }

    [Fact]
    public void Taking_over_the_lock_ends_the_holders_amendment_and_opens_one_with_the_take_over_reason()
    {
        var incident = ApprovedOpen();
        var first = incident.StartAmendment(Ctx(Officer), "Correct the address.", LockTimeout);
        incident.ClearDomainEvents();

        incident.TakeOverLock(Ctx(Sergeant, canOverrideLocks: true), "Officer is off shift; finishing the correction.", LockTimeout);

        Assert.NotNull(first.EndedAtUtc);
        var second = incident.OpenAmendmentOf(Sergeant);
        Assert.NotNull(second);
        Assert.Equal("Officer is off shift; finishing the correction.", second!.Reason);
        Assert.Null(incident.OpenAmendmentOf(Officer));
        Assert.Single(incident.DomainEvents.OfType<IncidentAmendmentStartedDomainEvent>());
    }

    [Fact]
    public void While_someone_else_holds_the_approved_report_a_plain_lock_is_the_lock_conflict_naming_them()
    {
        var incident = ApprovedOpen();
        incident.StartAmendment(Ctx(Investigator), "Add the vehicle.", LockTimeout);

        // The conflict first, as anywhere, so the screens can offer to take the lock over; the reason comes with that.
        Assert.Equal("record.locked",
            Assert.Throws<DomainException>(() => incident.AcquireLock(Ctx(Officer), LockTimeout)).Code);
        Assert.Equal(Investigator, incident.LockedByUserId);
    }

    [Fact]
    public void An_amendment_whose_lock_lapsed_is_never_revived()
    {
        var incident = ApprovedOpen();
        var amendment = incident.StartAmendment(Ctx(Officer), "Correct the address.", LockTimeout);

        // The lock lapsed (a zero timeout treats it as expired): another user edits only in an amendment of their own,
        // which ends the officer's.
        Assert.Equal("incident.amendment.required",
            Assert.Throws<DomainException>(() => incident.AcquireLock(Ctx(Investigator), TimeSpan.Zero)).Code);
        incident.StartAmendment(Ctx(Investigator), "Add the vehicle.", TimeSpan.Zero);
        Assert.NotNull(amendment.EndedAtUtc);
        incident.ReleaseLock(Ctx(Investigator));

        // Days later the officer's plain lock is refused: Monday's reason doesn't cover Friday's change.
        Assert.Equal("incident.amendment.required",
            Assert.Throws<DomainException>(() => incident.AcquireLock(Ctx(Officer), LockTimeout)).Code);
        Assert.Equal("incident.amendment.required",
            Assert.Throws<DomainException>(() => incident.NoteAmendmentChange(Officer, requiresReapproval: false)).Code);
        Assert.Null(amendment.FirstChangedAtUtc);
    }

    [Fact]
    public void A_change_is_noted_once_and_the_report_stays_approved_where_amendments_are_audited()
    {
        var incident = ApprovedOpen();
        var amendment = incident.StartAmendment(Ctx(Officer), "Correct the address.", LockTimeout);
        Assert.False(incident.ChangedAfterApproval);

        incident.NoteAmendmentChange(Officer, requiresReapproval: false);
        var first = amendment.FirstChangedAtUtc;
        incident.NoteAmendmentChange(Officer, requiresReapproval: false);

        Assert.NotNull(first);
        Assert.Equal(first, amendment.FirstChangedAtUtc);
        Assert.Equal(ReviewStatuses.Approved, incident.ReviewStatus);
        Assert.True(incident.ChangedAfterApproval);
        Assert.Empty(incident.DomainEvents.OfType<IncidentAmendedDomainEvent>());
    }

    [Fact]
    public void Where_the_agency_requires_re_approval_the_first_change_sends_the_report_back()
    {
        var incident = ApprovedOpen();
        var amendment = incident.StartAmendment(Ctx(Officer), "Add the second victim.", LockTimeout);

        incident.NoteAmendmentChange(Officer, requiresReapproval: true);

        Assert.Equal(ReviewStatuses.Amended, incident.ReviewStatus);
        var amended = Assert.Single(incident.DomainEvents.OfType<IncidentAmendedDomainEvent>());
        Assert.Equal((incident.Id, amendment.Id, Officer), (amended.IncidentId, amended.AmendmentId, amended.UserId));

        // It needs approval again before it closes, and is submitted from Amended.
        Assert.True(incident.CloseNeedsApproval(approvalRequiredNow: true));
        Assert.True(ReviewStatuses.CanSubmitFrom(incident.ReviewStatus));
    }

    [Fact]
    public void A_change_without_an_open_amendment_is_refused()
    {
        var incident = ApprovedOpen();

        Assert.Equal("incident.amendment.required",
            Assert.Throws<DomainException>(() => incident.NoteAmendmentChange(Officer, requiresReapproval: false)).Code);

        incident.StartAmendment(Ctx(Officer), "Correct the address.", LockTimeout);
        Assert.Equal("incident.amendment.required",
            Assert.Throws<DomainException>(() => incident.NoteAmendmentChange(Investigator, requiresReapproval: false)).Code);
    }

    [Fact]
    public void An_amended_report_submitted_and_withdrawn_is_amended_again_and_its_amendment_has_ended()
    {
        var incident = ApprovedOpen();
        var amendment = incident.StartAmendment(Ctx(Officer), "Add the second victim.", LockTimeout);
        incident.NoteAmendmentChange(Officer, requiresReapproval: true);

        var review = incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);

        Assert.NotNull(amendment.EndedAtUtc);
        Assert.False(incident.IsLocked);
        incident.WithdrawReview(review.Id, Ctx(Officer));
        Assert.Equal(ReviewStatuses.Amended, incident.ReviewStatus);
    }

    [Fact]
    public void Closing_voiding_and_reopening_an_approved_report_need_no_amendment()
    {
        var incident = ApprovedOpen();

        incident.Close(Ctx(Sergeant), Lifecycle(), lockTimeout: LockTimeout, approvalRequiredNow: true);

        Assert.Equal(RecordStatus.Closed, incident.Status);
        Assert.Empty(incident.Amendments);
    }

    // ---- Helpers ----

    private static Incident NewDraft()
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Burglary", CFSNum = "" },
        });
        incident.ClearDomainEvents();
        return incident;
    }

    private static Incident ApprovedOpen()
    {
        var incident = NewDraft();
        var review = incident.SubmitForReview(Ctx(Officer), 0, 0, LockTimeout);
        incident.ApproveReport(review.Id, Ctx(Sergeant), ReportReviewPolicy.Defaults, Lifecycle(), [Officer], 0, null);
        incident.ClearDomainEvents();
        return incident;
    }

    private static IModificationContext Ctx(Guid userId, bool canOverrideLocks = false) => new TestContext(userId, canOverrideLocks);

    private static ILifecyclePolicy<Incident> Lifecycle() =>
        new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>());

    private sealed record TestContext(Guid UserId, bool CanOverrideLocks) : IModificationContext
    {
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
