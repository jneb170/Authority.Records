using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestIncident;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>Exceptional clearance (DE 4, DE 5) and cargo theft (DE 2A) on the incident (roadmap 1.2).</summary>
public sealed class IncidentClearanceTests
{
    private static readonly DateOnly Today = new(2026, 11, 26);
    private static readonly DateOnly ClearedOn = new(2026, 11, 20);
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);
    private static readonly DefaultLifecyclePolicy<Incident> Lifecycle = new(new DefaultClosePolicy<Incident>());

    private static void Clear(Incident incident, string code = "B", DateOnly? date = null, bool confirmed = true, string? reason = null, Guid? caseId = null, Domain.Abstractions.IModificationContext? context = null) =>
        incident.ClearExceptionally(code, date ?? ClearedOn, confirmed, reason, caseId, Today, context ?? Context, LockTimeout);

    private static Incident Opened()
    {
        var incident = Create();
        incident.Open(Context, Lifecycle);
        return incident;
    }

    private static Incident Closed()
    {
        var incident = Opened();
        incident.AcquireLock(Context, LockTimeout);
        incident.Close(Context, Lifecycle);
        incident.ReleaseLock(Context);
        incident.ClearDomainEvents();
        return incident;
    }

    [Fact]
    public void ClearExceptionally_SetsTheCodeAndDate_AndRaisesTheEvent()
    {
        var incident = Create();
        var caseId = Guid.NewGuid();

        Clear(incident, code: "c", caseId: caseId);

        Assert.Equal(("C", ClearedOn), (incident.ExceptionalClearance, incident.ExceptionalClearanceDate));
        Assert.True(incident.IsClearedExceptionally);
        var e = Assert.IsType<IncidentExceptionalClearanceChangedDomainEvent>(Assert.Single(incident.DomainEvents));
        Assert.Equal((null, null, "C", ClearedOn, true, caseId, UserId), (e.PreviousCode, e.PreviousDate, e.Code, e.Date, e.ConditionsConfirmed, e.CaseId, e.UserId));
    }

    [Theory]
    [InlineData("N")]
    [InlineData("F")]
    [InlineData("")]
    public void ClearExceptionally_RefusesACodeOtherThanAToE(string code)
    {
        var ex = Assert.Throws<DomainException>(() => Clear(Create(), code: code));
        Assert.Equal("nibrs.clearance.code", ex.Code);
    }

    [Fact]
    public void ClearExceptionally_RefusesADateAfterToday()
    {
        var ex = Assert.Throws<DomainException>(() => Clear(Create(), date: Today.AddDays(1)));
        Assert.Equal("nibrs.clearance.future-date", ex.Code);
    }

    [Fact]
    public void ClearExceptionally_AcceptsToday()
    {
        var incident = Create();
        Clear(incident, date: Today);
        Assert.Equal(Today, incident.ExceptionalClearanceDate);
    }

    [Fact]
    public void ClearExceptionally_RequiresTheFourConditionsConfirmed()
    {
        var incident = Create();
        var ex = Assert.Throws<DomainException>(() => Clear(incident, confirmed: false));
        Assert.Equal("nibrs.clearance.conditions", ex.Code);
        Assert.Null(incident.ExceptionalClearance);
    }

    [Fact]
    public void ClearExceptionally_ReplacingAClearance_NeedsAReason()
    {
        var incident = Create();
        Clear(incident, code: "B");

        var ex = Assert.Throws<DomainException>(() => Clear(incident, code: "D"));
        Assert.Equal("nibrs.clearance.reason-required", ex.Code);

        Clear(incident, code: "D", reason: "The prosecutor's decline was for lack of probable cause; the victim refused to cooperate.");
        Assert.Equal("D", incident.ExceptionalClearance);
    }

    [Fact]
    public void ClearExceptionally_TheSameClearanceAgain_NeedsNoReasonAndChangesNothing()
    {
        var incident = Create();
        Clear(incident, code: "B");
        incident.ClearDomainEvents();

        Clear(incident, code: "B");

        Assert.Equal("B", incident.ExceptionalClearance);
        Assert.Empty(incident.DomainEvents);
    }

    [Fact]
    public void ClearExceptionally_RefusesAReasonTooLong()
    {
        var ex = Assert.Throws<DomainException>(() => Clear(Create(), reason: new string('x', Incident.ClearanceReasonMaxLength + 1)));
        Assert.Equal("nibrs.clearance.reason-too-long", ex.Code);
    }

    [Fact]
    public void ClearExceptionally_IsAllowedOnAnOpenIncident_WithoutTheLock()
    {
        var incident = Opened();
        Clear(incident);
        Assert.True(incident.IsClearedExceptionally);
    }

    [Fact]
    public void ClearExceptionally_IsAllowedOnAClosedIncident_WithoutTheLock()
    {
        var incident = Closed();
        Clear(incident);
        Assert.True(incident.IsClearedExceptionally);
    }

    [Fact]
    public void ClearExceptionally_IsRefused_WhileAnotherUserHasTheIncidentOpen()
    {
        var incident = Opened();
        incident.AcquireLock(Context, LockTimeout);

        var ex = Assert.Throws<DomainException>(() => Clear(incident, context: new UserModificationContext(Guid.NewGuid())));

        Assert.Equal("record.locked", ex.Code);
        Assert.Null(incident.ExceptionalClearance);
    }

    [Fact]
    public void ClearExceptionally_IsAllowed_WhenAnotherUsersLockHasExpired()
    {
        var incident = Opened();
        incident.AcquireLock(Context, LockTimeout);

        // With a zero timeout the other user's lock is already past it, so it is treated as free.
        incident.ClearExceptionally("B", ClearedOn, true, null, null, Today, new UserModificationContext(Guid.NewGuid()), TimeSpan.Zero);

        Assert.True(incident.IsClearedExceptionally);
    }

    [Fact]
    public void ClearExceptionally_IsAllowed_ForTheUserWhoHoldsTheLock()
    {
        var incident = Opened();
        incident.AcquireLock(Context, LockTimeout);

        Clear(incident);

        Assert.True(incident.IsClearedExceptionally);
    }

    [Fact]
    public void ClearExceptionally_IsRefused_OnAVoidedIncident()
    {
        var incident = Opened();
        incident.Void("Duplicate report", Context, LockTimeout);

        var ex = Assert.Throws<DomainException>(() => Clear(incident));
        Assert.Equal("record.voided", ex.Code);
    }

    [Fact]
    public void ClearExceptionally_IsRefused_OnAnArchivedIncident()
    {
        var incident = Closed();
        incident.AcquireLock(new SupervisorContext(UserId), LockTimeout);
        incident.Archive(new SupervisorContext(UserId), Lifecycle);

        var ex = Assert.Throws<DomainException>(() => Clear(incident));
        Assert.Equal("record.archived", ex.Code);
    }

    [Fact]
    public void ClearExceptionally_IsRefused_OnADeletedIncident()
    {
        var incident = Create();
        incident.Delete(Context, LockTimeout);

        var ex = Assert.Throws<DomainException>(() => Clear(incident));
        Assert.Equal("record.deleted", ex.Code);
    }

    [Fact]
    public void RemoveExceptionalClearance_NeedsAReason_AndRaisesTheEvent()
    {
        var incident = Create();
        Clear(incident, code: "A");
        incident.ClearDomainEvents();

        var ex = Assert.Throws<DomainException>(() => incident.RemoveExceptionalClearance(" ", Context, LockTimeout));
        Assert.Equal("nibrs.clearance.reason-required", ex.Code);

        incident.RemoveExceptionalClearance("The offender was found alive.", Context, LockTimeout);

        Assert.Equal((null, null), (incident.ExceptionalClearance, incident.ExceptionalClearanceDate));
        var e = Assert.IsType<IncidentExceptionalClearanceChangedDomainEvent>(Assert.Single(incident.DomainEvents));
        Assert.Equal(("A", ClearedOn, null, null, "The offender was found alive."), (e.PreviousCode, e.PreviousDate, e.Code, e.Date, e.Reason));
    }

    [Fact]
    public void RemoveExceptionalClearance_OnAnIncidentNotCleared_DoesNothing()
    {
        var incident = Create();
        incident.RemoveExceptionalClearance("Nothing to remove", Context, LockTimeout);
        Assert.Empty(incident.DomainEvents);
    }

    [Fact]
    public void SetCargoTheft_FollowsTheNibrsEditRules()
    {
        var draft = Create();
        draft.SetCargoTheft(true, Context);
        Assert.True(draft.CargoTheft);
        var e = Assert.IsType<IncidentNibrsSegmentChangedDomainEvent>(Assert.Single(draft.DomainEvents));
        Assert.Equal(IncidentNibrsSegments.Administrative, e.Segment);

        var opened = Opened();
        Assert.Throws<DomainException>(() => opened.SetCargoTheft(false, Context));
        opened.AcquireLock(Context, LockTimeout);
        opened.SetCargoTheft(false, Context);
        Assert.False(opened.CargoTheft);
    }

    private sealed class SupervisorContext(Guid userId) : Domain.Abstractions.IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks => true;
        public bool CanModifyClosedRecords => true;
        public bool IsSystem => false;
    }
}
