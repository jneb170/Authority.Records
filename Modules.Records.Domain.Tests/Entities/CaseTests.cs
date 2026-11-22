using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class CaseTests
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyId = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid DetectiveA = Guid.NewGuid();
    private static readonly Guid DetectiveB = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 20, 15, 0, 0, DateTimeKind.Utc);

    private static Incident CreateIncident(bool open = true)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyId,
            Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Burglary of a business", CFSNum = "" },
        });

        if (open)
            incident.Open(new Context(Sergeant), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));

        incident.ClearDomainEvents();
        return incident;
    }

    private static Case OpenCase()
    {
        var c = CaseFactory.Open(CreateIncident(), Sergeant, Now);
        c.ClearDomainEvents();
        return c;
    }

    private static Case AssignedCase(Guid? to = null)
    {
        var c = OpenCase();
        c.Assign(to ?? DetectiveA, unitId: null, reason: null, Sergeant, Now.AddHours(1));
        c.ClearDomainEvents();
        return c;
    }

    // ---- Opening ----

    [Fact]
    public void Open_OnOpenIncident_StartsUnassignedWithOpeningHistoryAndEvent()
    {
        var incident = CreateIncident();

        var c = CaseFactory.Open(incident, Sergeant, Now);

        Assert.Equal(CaseStatus.Unassigned, c.Status);
        Assert.Equal(incident.Id, c.IncidentId);
        Assert.Equal(AgencyId, c.AgencyId);
        Assert.Equal(JurisdictionId, c.JurisdictionId);
        Assert.Null(c.PrimaryInvestigatorUserId);
        Assert.Equal(Now, c.OpenedAtUtc);

        var opening = Assert.Single(c.StatusChanges);
        Assert.Null(opening.FromStatus);
        Assert.Equal(CaseStatus.Unassigned, opening.ToStatus);
        Assert.Equal(Sergeant, opening.ByUserId);

        var evt = Assert.IsType<CaseOpenedDomainEvent>(Assert.Single(c.DomainEvents));
        Assert.Equal(c.Id, evt.CaseId);
        Assert.Equal(incident.Id, evt.IncidentId);
        Assert.Equal(c.Id, evt.AggregateId);
    }

    [Fact]
    public void Open_OnDraftIncident_Throws()
    {
        var ex = Assert.Throws<DomainException>(() => CaseFactory.Open(CreateIncident(open: false), Sergeant, Now));
        Assert.Equal("case.open.incident-draft", ex.Code);
    }

    // ---- Assignment ----

    [Fact]
    public void Assign_UnassignedCase_SetsInvestigatorActivatesAndRecordsHistory()
    {
        var c = OpenCase();
        var unit = Guid.NewGuid();

        c.Assign(DetectiveA, unit, "Property crimes rotation", Sergeant, Now.AddHours(1));

        Assert.Equal(CaseStatus.Active, c.Status);
        Assert.Equal(DetectiveA, c.PrimaryInvestigatorUserId);
        Assert.Equal(unit, c.AssignedUnitId);
        Assert.Equal(Now.AddHours(1), c.AssignedAtUtc);

        var row = Assert.Single(c.Assignments);
        Assert.Null(row.FromUserId);
        Assert.Equal(DetectiveA, row.ToUserId);
        Assert.Equal("Property crimes rotation", row.Reason);
        Assert.Equal(Sergeant, row.ByUserId);

        Assert.Collection(c.DomainEvents,
            e => Assert.Equal(DetectiveA, Assert.IsType<CaseAssignedDomainEvent>(e).InvestigatorUserId),
            e =>
            {
                var s = Assert.IsType<CaseStatusChangedDomainEvent>(e);
                Assert.Equal(CaseStatus.Unassigned, s.PreviousStatus);
                Assert.Equal(CaseStatus.Active, s.NewStatus);
            });
    }

    [Fact]
    public void Reassign_AppendsHistoryAndKeepsPreviousRow()
    {
        var c = AssignedCase(DetectiveA);

        c.Assign(DetectiveB, unitId: null, "Transfer to day shift", Sergeant, Now.AddDays(1));

        Assert.Equal(DetectiveB, c.PrimaryInvestigatorUserId);
        Assert.Equal(CaseStatus.Active, c.Status);
        Assert.Equal(2, c.Assignments.Count);
        Assert.Equal(DetectiveA, c.Assignments[0].ToUserId);
        Assert.Equal(DetectiveA, c.Assignments[1].FromUserId);
        Assert.Equal(DetectiveB, c.Assignments[1].ToUserId);

        var evt = Assert.IsType<CaseAssignedDomainEvent>(Assert.Single(c.DomainEvents));
        Assert.Equal(DetectiveA, evt.PreviousInvestigatorUserId);
    }

    [Fact]
    public void Assign_SameInvestigatorAndUnit_Throws()
    {
        var c = AssignedCase(DetectiveA);

        var ex = Assert.Throws<DomainException>(() => c.Assign(DetectiveA, null, null, Sergeant, Now));
        Assert.Equal("case.assign.unchanged", ex.Code);
    }

    [Fact]
    public void Assign_ClosedCase_Throws()
    {
        var c = AssignedCase();
        c.Close(CaseDispositions.Unfounded, "Victim recanted.", false, Sergeant, Now.AddDays(2));

        var ex = Assert.Throws<DomainException>(() => c.Assign(DetectiveB, null, null, Sergeant, Now.AddDays(3)));
        Assert.Equal("case.assign.not-open", ex.Code);
    }

    [Fact]
    public void Unassign_ReturnsToQueue_KeepsUnitAndRequiresReason()
    {
        var c = OpenCase();
        var unit = Guid.NewGuid();
        c.Assign(DetectiveA, unit, null, Sergeant, Now);
        c.ClearDomainEvents();

        Assert.Throws<DomainException>(() => c.Unassign("  ", Sergeant, Now));

        c.Unassign("Detective on leave", Sergeant, Now.AddDays(1));

        Assert.Equal(CaseStatus.Unassigned, c.Status);
        Assert.Null(c.PrimaryInvestigatorUserId);
        Assert.Equal(unit, c.AssignedUnitId);
        Assert.Null(c.Assignments[^1].ToUserId);
        Assert.Equal(DetectiveA, c.Assignments[^1].FromUserId);
        Assert.Contains(c.DomainEvents, e => e is CaseUnassignedDomainEvent);
    }

    // ---- Status ----

    [Fact]
    public void ChangeStatus_UnassignedCase_RequiresInvestigatorFirst()
    {
        var c = OpenCase();

        var ex = Assert.Throws<DomainException>(() => c.ChangeStatus(CaseStatus.PendingLab, null, Sergeant, Now));
        Assert.Equal("case.status.not-working", ex.Code);
    }

    [Fact]
    public void ChangeStatus_BetweenWorkingStatuses_RecordsHistory()
    {
        var c = AssignedCase();

        c.ChangeStatus(CaseStatus.PendingLab, "Latent prints submitted", DetectiveA, Now.AddDays(1));

        Assert.Equal(CaseStatus.PendingLab, c.Status);
        Assert.Equal(Now.AddDays(1), c.StatusChangedAtUtc);
        var row = c.StatusChanges[^1];
        Assert.Equal(CaseStatus.Active, row.FromStatus);
        Assert.Equal(CaseStatus.PendingLab, row.ToStatus);
        Assert.Equal("Latent prints submitted", row.Reason);
        Assert.Equal(DetectiveA, row.ByUserId);
    }

    [Theory]
    [InlineData(CaseStatus.Suspended)]
    [InlineData(CaseStatus.Closed)]
    [InlineData(CaseStatus.Unassigned)]
    public void ChangeStatus_ToNonWorkingStatus_Throws(CaseStatus target)
    {
        var c = AssignedCase();

        var ex = Assert.Throws<DomainException>(() => c.ChangeStatus(target, null, Sergeant, Now));
        Assert.Equal("case.status.invalid-target", ex.Code);
    }

    // ---- Suspension, closure, reopening ----

    [Fact]
    public void Suspend_RequiresSuspensionCodeAndReason()
    {
        var c = AssignedCase();

        Assert.Throws<DomainException>(() => c.Suspend(CaseDispositions.Unfounded, "x", Sergeant, Now));
        Assert.Throws<DomainException>(() => c.Suspend(CaseDispositions.LeadsExhausted, "", Sergeant, Now));

        c.Suspend(CaseDispositions.LeadsExhausted, "Canvass and pawn checks negative.", Sergeant, Now.AddDays(10));

        Assert.Equal(CaseStatus.Suspended, c.Status);
        Assert.Equal(CaseDispositions.LeadsExhausted, c.Disposition);
        Assert.Equal("Canvass and pawn checks negative.", c.DispositionReason);
        Assert.Equal(DetectiveA, c.PrimaryInvestigatorUserId);
        Assert.Equal(CaseDispositions.LeadsExhausted, c.StatusChanges[^1].Disposition);
    }

    [Fact]
    public void Suspend_UnassignedCase_Throws()
    {
        var c = OpenCase();
        Assert.Throws<DomainException>(() => c.Suspend(CaseDispositions.LeadsExhausted, "No leads", Sergeant, Now));
    }

    [Fact]
    public void Close_ClearedByArrest_RequiresLinkedArrest()
    {
        var c = AssignedCase();

        var ex = Assert.Throws<DomainException>(() =>
            c.Close(CaseDispositions.ClearedByArrest, "Suspect arrested on warrant.", incidentHasLinkedArrest: false, Sergeant, Now));
        Assert.Equal("case.close.no-arrest", ex.Code);

        c.Close(CaseDispositions.ClearedByArrest, "Suspect arrested on warrant.", incidentHasLinkedArrest: true, Sergeant, Now.AddDays(5));

        Assert.Equal(CaseStatus.Closed, c.Status);
        Assert.Equal(Now.AddDays(5), c.ClosedAtUtc);
        var evt = Assert.IsType<CaseStatusChangedDomainEvent>(c.DomainEvents.Last());
        Assert.Equal(CaseDispositions.ClearedByArrest, evt.Disposition);
    }

    [Fact]
    public void Close_AtIntake_OnlyForUnassignedCase()
    {
        var assigned = AssignedCase();
        var ex = Assert.Throws<DomainException>(() =>
            assigned.Close(CaseDispositions.ClosedAtIntake, "No solvability factors.", false, Sergeant, Now));
        Assert.Equal("case.close.intake-assigned", ex.Code);

        var unassigned = OpenCase();
        unassigned.Close(CaseDispositions.ClosedAtIntake, "No solvability factors; victim notified by letter.", false, Sergeant, Now);
        Assert.Equal(CaseStatus.Closed, unassigned.Status);
        Assert.Null(unassigned.PrimaryInvestigatorUserId);
    }

    [Fact]
    public void Close_WithSuspensionCode_Throws()
    {
        var c = AssignedCase();
        Assert.Throws<DomainException>(() => c.Close(CaseDispositions.LeadsExhausted, "x", false, Sergeant, Now));
    }

    [Fact]
    public void Reopen_WhenInvestigatorStillActive_ReturnsToThemAsActive()
    {
        var c = AssignedCase(DetectiveA);
        c.Suspend(CaseDispositions.SuspectUnidentified, "No suspect.", Sergeant, Now.AddDays(3));

        c.Reopen("Pawn hit on stolen laptop.", previousInvestigatorCanHoldCases: true, Sergeant, Now.AddDays(30));

        Assert.Equal(CaseStatus.Active, c.Status);
        Assert.Equal(DetectiveA, c.PrimaryInvestigatorUserId);
        Assert.Null(c.Disposition);
        Assert.Null(c.DispositionReason);
        Assert.Null(c.ClosedAtUtc);
        Assert.Equal("Pawn hit on stolen laptop.", c.StatusChanges[^1].Reason);
    }

    [Fact]
    public void Reopen_WhenInvestigatorInactive_GoesToUnassignedQueue()
    {
        var c = AssignedCase(DetectiveA);
        c.Close(CaseDispositions.ProsecutionDeclined, "DA declined.", false, Sergeant, Now.AddDays(3));
        c.ClearDomainEvents();

        c.Reopen("New witness came forward.", previousInvestigatorCanHoldCases: false, Sergeant, Now.AddDays(60));

        Assert.Equal(CaseStatus.Unassigned, c.Status);
        Assert.Null(c.PrimaryInvestigatorUserId);
        Assert.Equal(DetectiveA, c.Assignments[^1].FromUserId);
        Assert.Null(c.Assignments[^1].ToUserId);
        Assert.Contains(c.DomainEvents, e => e is CaseUnassignedDomainEvent);
    }

    [Fact]
    public void Reopen_OpenCase_Throws()
    {
        var c = AssignedCase();
        Assert.Throws<DomainException>(() => c.Reopen("why", true, Sergeant, Now));
    }

    [Fact]
    public void History_IsAppendOnlyAcrossTheLifecycle()
    {
        var c = OpenCase();
        c.Assign(DetectiveA, null, null, Sergeant, Now);
        c.ChangeStatus(CaseStatus.PendingWarrant, "Warrant issued", DetectiveA, Now.AddDays(1));
        c.Assign(DetectiveB, null, "Workload", Sergeant, Now.AddDays(2));
        c.Suspend(CaseDispositions.VictimUnreachable, "Three attempts, letter sent.", Sergeant, Now.AddDays(3));
        c.Reopen("Victim called back.", true, Sergeant, Now.AddDays(4));
        c.Close(CaseDispositions.ClearedByArrest, "Arrested.", true, Sergeant, Now.AddDays(5));

        Assert.Equal(
            [CaseStatus.Unassigned, CaseStatus.Active, CaseStatus.PendingWarrant, CaseStatus.Suspended, CaseStatus.Active, CaseStatus.Closed],
            c.StatusChanges.Select(s => s.ToStatus));
        Assert.Equal(2, c.Assignments.Count);
    }

    [Fact]
    public void Reason_LongerThanLimit_Throws()
    {
        var c = AssignedCase();
        var ex = Assert.Throws<DomainException>(() =>
            c.Suspend(CaseDispositions.LeadsExhausted, new string('x', Case.MaxReasonLength + 1), Sergeant, Now));
        Assert.Equal("case.reason.length", ex.Code);
    }

    private sealed class Context(Guid userId) : IModificationContext
    {
        public Guid UserId => userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
