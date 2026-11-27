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
/// Roadmap 1.1 PR 3a: an approved report is taken for editing in an amendment that records who, when and why
/// (Documents/specs/1.1-report-approval.md, "Amendments"). Not enforced yet: a plain lock still works until PR 3c.
/// </summary>
public sealed class IncidentAmendmentTests
{
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid Investigator = Guid.NewGuid();
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);

    [Fact]
    public void Until_it_is_enforced_an_approved_report_is_still_locked_as_before()
    {
        var incident = ApprovedOpen();

        incident.AcquireLock(Ctx(Officer), LockTimeout);

        Assert.Equal(Officer, incident.LockedByUserId);
        Assert.Empty(incident.Amendments);
        Assert.True(incident.EditingNeedsAmendment);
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
    public void Releasing_the_lock_ends_the_amendment()
    {
        var incident = ApprovedOpen();
        var amendment = incident.StartAmendment(Ctx(Officer), "Correct the address.", LockTimeout);

        incident.ReleaseLock(Ctx(Officer));

        Assert.NotNull(amendment.EndedAtUtc);
        Assert.Null(incident.OpenAmendmentOf(Officer));
        // Taking the lock again is a new edit: it is not in the ended amendment.
        incident.AcquireLock(Ctx(Officer), LockTimeout);
        Assert.Null(incident.OpenAmendmentOf(Officer));
    }

    [Fact]
    public void A_plain_lock_after_the_amendments_lock_lapsed_is_a_new_edit_and_never_revives_it()
    {
        var incident = ApprovedOpen();
        var amendment = incident.StartAmendment(Ctx(Officer), "Correct the address.", LockTimeout);

        // The lock lapsed (a zero timeout treats it as expired) and someone else took the report with a plain lock.
        incident.AcquireLock(Ctx(Investigator), TimeSpan.Zero);
        Assert.NotNull(amendment.EndedAtUtc);
        incident.ReleaseLock(Ctx(Investigator));

        // Days later the officer takes it again with a plain lock: Monday's reason doesn't cover Friday's change.
        incident.AcquireLock(Ctx(Officer), LockTimeout);
        Assert.Null(incident.OpenAmendmentOf(Officer));
        incident.NoteAmendmentChange(Officer);
        Assert.Null(amendment.FirstChangedAtUtc);
        Assert.False(incident.ChangedAfterApproval);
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
    public void A_change_is_noted_once_on_the_open_amendment_and_the_report_stays_approved()
    {
        var incident = ApprovedOpen();
        var amendment = incident.StartAmendment(Ctx(Officer), "Correct the address.", LockTimeout);
        Assert.False(incident.ChangedAfterApproval);

        incident.NoteAmendmentChange(Officer);
        var first = amendment.FirstChangedAtUtc;
        incident.NoteAmendmentChange(Officer);

        Assert.NotNull(first);
        Assert.Equal(first, amendment.FirstChangedAtUtc);
        Assert.Equal(ReviewStatuses.Approved, incident.ReviewStatus);
        Assert.True(incident.ChangedAfterApproval);
    }

    [Fact]
    public void A_change_without_an_open_amendment_is_not_noted_on_anyone_elses()
    {
        var incident = ApprovedOpen();
        incident.NoteAmendmentChange(Officer);
        Assert.False(incident.ChangedAfterApproval);

        var amendment = incident.StartAmendment(Ctx(Officer), "Correct the address.", LockTimeout);
        incident.NoteAmendmentChange(Investigator);
        Assert.Null(amendment.FirstChangedAtUtc);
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
