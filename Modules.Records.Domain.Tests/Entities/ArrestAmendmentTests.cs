using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The owner's ruling on #501 (6 December 2026): an approved arrest report is taken for editing only in an amendment
/// that records who, when and why, as an incident report is (<see cref="IncidentAmendmentTests"/>). The save-time freeze
/// refuses a change without one; these tests hold the rules on the aggregate.
/// </summary>
public sealed class ArrestAmendmentTests
{
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid Investigator = Guid.NewGuid();
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);

    [Fact]
    public void An_approved_arrest_is_not_locked_without_a_reason()
    {
        var arrest = ApprovedOpen();

        var refused = Assert.Throws<DomainException>(() => arrest.AcquireLock(Ctx(Officer), LockTimeout));

        Assert.Equal("arrest.amendment.required", refused.Code);
        Assert.False(arrest.IsLocked);
        Assert.Empty(arrest.Amendments);
    }

    [Fact]
    public void Starting_an_amendment_takes_the_lock_and_records_who_when_and_why()
    {
        var arrest = ApprovedOpen();

        var amendment = arrest.StartAmendment(Ctx(Officer), "  Correct the arrest time.  ", LockTimeout);

        Assert.Equal(Officer, arrest.LockedByUserId);
        Assert.Same(amendment, Assert.Single(arrest.Amendments));
        Assert.Equal(Officer, amendment.UserId);
        Assert.Equal("Correct the arrest time.", amendment.Reason);
        Assert.Null(amendment.EndedAtUtc);
        Assert.Same(amendment, arrest.OpenAmendmentOf(Officer));
        Assert.Equal(ReviewStatuses.Approved, arrest.ReviewStatus);
        var started = Assert.Single(arrest.DomainEvents.OfType<ArrestAmendmentStartedDomainEvent>());
        Assert.Equal((arrest.Id, amendment.Id, Officer, "Correct the arrest time."),
            (started.ArrestId, started.AmendmentId, started.UserId, started.Reason));
        Assert.Single(arrest.DomainEvents.OfType<LockAcquiredDomainEvent<Arrest>>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_amendment_needs_a_reason(string reason)
    {
        var arrest = ApprovedOpen();

        Assert.Equal("arrest.amendment.reason-required",
            Assert.Throws<DomainException>(() => arrest.StartAmendment(Ctx(Officer), reason, LockTimeout)).Code);
        Assert.False(arrest.IsLocked);
    }

    [Fact]
    public void An_amendment_reason_is_at_most_500_characters()
    {
        var arrest = ApprovedOpen();

        Assert.Equal("arrest.amendment.reason-too-long", Assert.Throws<DomainException>(
            () => arrest.StartAmendment(Ctx(Officer), new string('x', ReportReviewRules.MaxAmendmentReasonLength + 1), LockTimeout)).Code);
        arrest.StartAmendment(Ctx(Officer), new string('x', ReportReviewRules.MaxAmendmentReasonLength), LockTimeout);
    }

    [Fact]
    public void Only_an_approved_arrest_report_is_amended()
    {
        var draft = NewDraft();
        Assert.Equal("arrest.amendment.not-approved",
            Assert.Throws<DomainException>(() => draft.StartAmendment(Ctx(Officer), "Fix", LockTimeout)).Code);

        // A draft, and an arrest that needs no review, are locked as before.
        draft.AcquireLock(Ctx(Officer), LockTimeout);
        Assert.Equal(Officer, draft.LockedByUserId);

        var pending = Pending();
        Assert.Equal("arrest.amendment.not-approved",
            Assert.Throws<DomainException>(() => pending.StartAmendment(Ctx(Officer), "Fix", LockTimeout)).Code);
    }

    [Fact]
    public void Someone_else_holding_the_lock_stops_an_amendment_and_a_plain_lock_is_the_lock_conflict()
    {
        var arrest = ApprovedOpen();
        arrest.StartAmendment(Ctx(Investigator), "Add the vehicle.", LockTimeout);

        Assert.Equal("record.locked", Assert.Throws<DomainException>(
            () => arrest.StartAmendment(Ctx(Officer), "Correct the charge.", LockTimeout)).Code);
        // The conflict first, as anywhere, so the screens can offer to take the lock over.
        Assert.Equal("record.locked", Assert.Throws<DomainException>(() => arrest.AcquireLock(Ctx(Officer), LockTimeout)).Code);
        Assert.Single(arrest.Amendments);
    }

    [Fact]
    public void The_holder_takes_the_lock_again_in_the_same_amendment()
    {
        var arrest = ApprovedOpen();
        var amendment = arrest.StartAmendment(Ctx(Officer), "Correct the charge.", LockTimeout);

        arrest.AcquireLock(Ctx(Officer), LockTimeout);

        Assert.Same(amendment, Assert.Single(arrest.Amendments));
        Assert.Null(amendment.EndedAtUtc);
    }

    [Fact]
    public void Releasing_the_lock_ends_the_amendment_and_the_next_edit_needs_a_reason_again()
    {
        var arrest = ApprovedOpen();
        var amendment = arrest.StartAmendment(Ctx(Officer), "Correct the charge.", LockTimeout);

        arrest.ReleaseLock(Ctx(Officer));

        Assert.NotNull(amendment.EndedAtUtc);
        Assert.Null(arrest.OpenAmendmentOf(Officer));
        Assert.Equal("arrest.amendment.required",
            Assert.Throws<DomainException>(() => arrest.AcquireLock(Ctx(Officer), LockTimeout)).Code);
        Assert.Equal("arrest.amendment.required",
            Assert.Throws<DomainException>(() => arrest.NoteAmendmentChange(Officer, sendBack: false)).Code);
    }

    [Fact]
    public void Taking_over_the_lock_ends_the_holders_amendment_and_opens_one_with_the_take_over_reason()
    {
        var arrest = ApprovedOpen();
        var first = arrest.StartAmendment(Ctx(Officer), "Correct the charge.", LockTimeout);
        arrest.ClearDomainEvents();

        arrest.TakeOverLock(Ctx(Sergeant, canOverrideLocks: true), "Officer is off shift; finishing the correction.", LockTimeout);

        Assert.NotNull(first.EndedAtUtc);
        Assert.Equal("Officer is off shift; finishing the correction.", arrest.OpenAmendmentOf(Sergeant)!.Reason);
        Assert.Null(arrest.OpenAmendmentOf(Officer));
        Assert.Single(arrest.DomainEvents.OfType<ArrestAmendmentStartedDomainEvent>());
    }

    [Fact]
    public void A_change_is_noted_once_and_the_arrest_stays_approved_where_amendments_are_audited()
    {
        var arrest = ApprovedOpen();
        var amendment = arrest.StartAmendment(Ctx(Officer), "Correct the charge.", LockTimeout);
        Assert.False(arrest.ChangedAfterApproval);

        arrest.NoteAmendmentChange(Officer, sendBack: false);
        var first = amendment.FirstChangedAtUtc;
        arrest.NoteAmendmentChange(Officer, sendBack: false);

        Assert.NotNull(first);
        Assert.Equal(first, amendment.FirstChangedAtUtc);
        Assert.Equal(ReviewStatuses.Approved, arrest.ReviewStatus);
        Assert.True(arrest.ChangedAfterApproval);
        Assert.Empty(arrest.DomainEvents.OfType<ArrestAmendedDomainEvent>());
    }

    [Fact]
    public void Where_the_agency_requires_re_approval_the_first_change_sends_the_arrest_back()
    {
        var arrest = ApprovedOpen();
        arrest.StartAmendment(Ctx(Officer), "Add the second charge.", LockTimeout);

        arrest.NoteAmendmentChange(Officer, sendBack: true);

        Assert.Equal(ReviewStatuses.Amended, arrest.ReviewStatus);
        Assert.Single(arrest.DomainEvents.OfType<ArrestAmendedDomainEvent>());
        // Amended: no longer approved, so the next edit is a plain lock, and it is submitted again.
        Assert.False(arrest.EditingNeedsAmendment);
    }

    [Fact]
    public void Submitting_or_deleting_the_arrest_ends_the_amendment_with_the_lock()
    {
        var submitted = ApprovedOpen();
        var amendment = submitted.StartAmendment(Ctx(Officer), "Add the second charge.", LockTimeout);
        submitted.NoteAmendmentChange(Officer, sendBack: true);

        submitted.SubmitForReview(Ctx(Officer), LockTimeout);

        Assert.False(submitted.IsLocked);
        Assert.NotNull(amendment.EndedAtUtc);

        var deleted = ApprovedOpen();
        var held = deleted.StartAmendment(Ctx(Officer), "Correct the charge.", LockTimeout);

        deleted.SoftDelete(Officer);

        Assert.False(deleted.IsLocked);
        Assert.NotNull(held.EndedAtUtc);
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

    /// <summary>Approved by the sergeant, which opens the draft.</summary>
    private static Arrest ApprovedOpen()
    {
        var arrest = Pending();
        arrest.ApproveReport(arrest.PendingReview!.Id, Ctx(Sergeant), ReportReviewPolicy.Defaults,
            new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()), [Officer], null);
        arrest.ClearDomainEvents();
        Assert.Equal(RecordStatus.Open, arrest.Status);
        return arrest;
    }

    private static IModificationContext Ctx(Guid userId, bool canOverrideLocks = false) => new TestContext(userId, canOverrideLocks);

    private sealed record TestContext(Guid UserId, bool CanOverrideLocks) : IModificationContext
    {
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
