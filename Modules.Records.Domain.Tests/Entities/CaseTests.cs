using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

public sealed partial class CaseTests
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
        c.Close(CaseDispositions.Unfounded, "Victim recanted.", false, Sergeant, Now.AddDays(2), openTaskCount: 0);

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

        Assert.Throws<DomainException>(() => c.Suspend(CaseDispositions.Unfounded, "x", Sergeant, Now, openTaskCount: 0));
        Assert.Throws<DomainException>(() => c.Suspend(CaseDispositions.LeadsExhausted, "", Sergeant, Now, openTaskCount: 0));

        c.Suspend(CaseDispositions.LeadsExhausted, "Canvass and pawn checks negative.", Sergeant, Now.AddDays(10), openTaskCount: 0);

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
        Assert.Throws<DomainException>(() => c.Suspend(CaseDispositions.LeadsExhausted, "No leads", Sergeant, Now, openTaskCount: 0));
    }

    [Fact]
    public void Close_ClearedByArrest_RequiresLinkedArrest()
    {
        var c = AssignedCase();

        var ex = Assert.Throws<DomainException>(() =>
            c.Close(CaseDispositions.ClearedByArrest, "Suspect arrested on warrant.", incidentHasLinkedArrest: false, Sergeant, Now, openTaskCount: 0));
        Assert.Equal("case.close.no-arrest", ex.Code);

        c.Close(CaseDispositions.ClearedByArrest, "Suspect arrested on warrant.", incidentHasLinkedArrest: true, Sergeant, Now.AddDays(5), openTaskCount: 0);

        Assert.Equal(CaseStatus.Closed, c.Status);
        Assert.Equal(Now.AddDays(5), c.ClosedAtUtc);
        var evt = Assert.IsType<CaseStatusChangedDomainEvent>(c.DomainEvents.Last());
        Assert.Equal(CaseDispositions.ClearedByArrest, evt.Disposition);
    }

    [Fact]
    public void Close_ClearedExceptionally_NeedsTheClearance_AndOnlyThatDispositionTakesOne()
    {
        var clearance = CaseExceptionalClearance.Create("b", new DateOnly(2026, 11, 19));
        Assert.Equal("B", clearance.Code);

        var missing = Assert.Throws<DomainException>(() =>
            AssignedCase().Close(CaseDispositions.ClearedExceptionally, "The DA declined.", false, Sergeant, Now, openTaskCount: 0));
        Assert.Equal("case.close.clearance-required", missing.Code);

        var wrong = Assert.Throws<DomainException>(() =>
            AssignedCase().Close(CaseDispositions.ProsecutionDeclined, "The DA declined.", false, Sergeant, Now, openTaskCount: 0, exceptionalClearance: clearance));
        Assert.Equal("case.close.clearance-disposition", wrong.Code);

        var request = Assert.Throws<DomainException>(() =>
            AssignedCase(DetectiveA).RequestClosure(CaseDispositions.ClearedExceptionally, "The DA declined.", false, DetectiveA, Now, openTaskCount: 0));
        Assert.Equal("case.close.clearance-required", request.Code);

        var c = AssignedCase();
        c.Close(CaseDispositions.ClearedExceptionally, "The DA declined.", false, Sergeant, Now, openTaskCount: 0, exceptionalClearance: clearance);
        Assert.Equal(CaseStatus.Closed, c.Status);
        Assert.Equal(clearance, Assert.Single(c.ClosureRequests).ExceptionalClearance);
    }

    [Theory]
    [InlineData("N")]
    [InlineData("F")]
    public void CaseExceptionalClearance_RefusesACodeOtherThanAToE(string code)
    {
        var ex = Assert.Throws<DomainException>(() => CaseExceptionalClearance.Create(code, new DateOnly(2026, 11, 19)));
        Assert.Equal("case.close.clearance-code", ex.Code);
    }

    [Fact]
    public void Close_AtIntake_IsLeftToScreening()
    {
        var ex = Assert.Throws<DomainException>(() =>
            OpenCase().Close(CaseDispositions.ClosedAtIntake, "No solvability factors.", false, Sergeant, Now, openTaskCount: 0));
        Assert.Equal("case.close.intake-screen", ex.Code);
    }

    [Fact]
    public void Close_WithSuspensionCode_Throws()
    {
        var c = AssignedCase();
        Assert.Throws<DomainException>(() => c.Close(CaseDispositions.LeadsExhausted, "x", false, Sergeant, Now, openTaskCount: 0));
    }

    [Fact]
    public void Reopen_WhenInvestigatorStillActive_ReturnsToThemAsActive()
    {
        var c = AssignedCase(DetectiveA);
        c.Suspend(CaseDispositions.SuspectUnidentified, "No suspect.", Sergeant, Now.AddDays(3), openTaskCount: 0);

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
        c.Close(CaseDispositions.ProsecutionDeclined, "DA declined.", false, Sergeant, Now.AddDays(3), openTaskCount: 0);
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
        c.Suspend(CaseDispositions.VictimUnreachable, "Three attempts, letter sent.", Sergeant, Now.AddDays(3), openTaskCount: 0);
        c.Reopen("Victim called back.", true, Sergeant, Now.AddDays(4));
        c.Close(CaseDispositions.ClearedByArrest, "Arrested.", true, Sergeant, Now.AddDays(5), openTaskCount: 0);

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
            c.Suspend(CaseDispositions.LeadsExhausted, new string('x', Case.MaxReasonLength + 1), Sergeant, Now, openTaskCount: 0));
        Assert.Equal("case.reason.length", ex.Code);
    }

    private sealed class Context(Guid userId) : IModificationContext
    {
        public Guid UserId => userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }

    // ---- Activity log ----

    [Fact]
    public void LogActivity_CreatesEntryWithoutChangingTheCase()
    {
        var c = AssignedCase();
        var version = c.Version;
        var performed = Now.AddHours(-3);

        var entry = c.LogActivity("  VictimContact ", performed, "  Called the victim; no new information. ", null, DetectiveA, Now);

        Assert.Equal(c.Id, entry.CaseId);
        Assert.Equal(c.IncidentId, entry.IncidentId);
        Assert.Equal(c.AgencyId, entry.AgencyId);
        Assert.Equal(c.JurisdictionId, entry.JurisdictionId);
        Assert.Equal("VictimContact", entry.TypeCode);
        Assert.Equal("Called the victim; no new information.", entry.Summary);
        Assert.Equal(performed, entry.PerformedOnUtc);
        Assert.Equal(Now, entry.LoggedOnUtc);
        Assert.Equal(DetectiveA, entry.PerformedByUserId);
        Assert.Equal(DetectiveA, entry.LoggedByUserId);
        Assert.False(entry.IsStruck);

        var logged = Assert.IsType<CaseActivityLoggedDomainEvent>(Assert.Single(entry.DomainEvents));
        Assert.Equal(entry.Id, logged.ActivityId);
        Assert.Equal(c.Id, logged.CaseId);
        Assert.Equal("VictimContact", logged.TypeCode);
        Assert.Equal(DetectiveA, logged.ChangedByUserId);

        // The case is not modified, so concurrent logging never conflicts on it.
        Assert.Empty(c.DomainEvents);
        Assert.Equal(version, c.Version);
        Assert.Equal(CaseStatus.Active, c.Status);
    }

    [Fact]
    public void LogActivity_EventCarriesNoSummaryText()
    {
        var entry = AssignedCase().LogActivity("Canvass", Now, "Spoke to Jane Roe at 12 Elm St", null, DetectiveA, Now);

        var props = entry.DomainEvents.Single().GetType().GetProperties().Select(p => p.Name);
        Assert.DoesNotContain("Summary", props);
    }

    [Fact]
    public void LogActivity_OnSuspendedOrUnassignedCase_IsAllowed()
    {
        var unassigned = OpenCase();
        Assert.NotNull(unassigned.LogActivity("Other", Now, "Screened by sergeant.", null, Sergeant, Now));

        var suspended = AssignedCase();
        suspended.Suspend(CaseDispositions.LeadsExhausted, "Nothing more to do.", Sergeant, Now, openTaskCount: 0);
        Assert.NotNull(suspended.LogActivity("VictimContact", Now, "Victim called back; nothing new.", null, DetectiveA, Now));
    }

    [Fact]
    public void LogActivity_OnClosedCase_Throws()
    {
        var c = AssignedCase();
        c.Close(CaseDispositions.Unfounded, "No offense occurred.", false, Sergeant, Now, openTaskCount: 0);

        var ex = Assert.Throws<DomainException>(() => c.LogActivity("Other", Now, "Late note", null, DetectiveA, Now));
        Assert.Equal("case.activity.closed", ex.Code);
    }

    [Theory]
    [InlineData("", "Summary", "case.activity.type")]
    [InlineData("Canvass", "  ", "case.activity.summary")]
    public void LogActivity_RequiresTypeAndSummary(string type, string summary, string code)
    {
        var ex = Assert.Throws<DomainException>(() => AssignedCase().LogActivity(type, Now, summary, null, DetectiveA, Now));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void LogActivity_SummaryOverLimit_Throws()
    {
        var ex = Assert.Throws<DomainException>(() => AssignedCase().LogActivity(
            "Canvass", Now, new string('x', CaseActivity.MaxSummaryLength + 1), null, DetectiveA, Now));
        Assert.Equal("case.activity.summary-length", ex.Code);
    }

    [Fact]
    public void LogActivity_InTheFuture_Throws_ButSmallClockSkewIsAccepted()
    {
        var c = AssignedCase();
        Assert.NotNull(c.LogActivity("Canvass", Now.AddMinutes(2), "Door knock", null, DetectiveA, Now));

        var ex = Assert.Throws<DomainException>(() => c.LogActivity("Canvass", Now.AddHours(1), "Door knock", null, DetectiveA, Now));
        Assert.Equal("case.activity.future", ex.Code);
    }

    [Fact]
    public void Strike_KeepsTheEntryAndRecordsWhoAndWhy()
    {
        var entry = AssignedCase().LogActivity("Canvass", Now, "Wrong case", null, DetectiveA, Now);
        entry.ClearDomainEvents();

        entry.Strike("  Logged on the wrong case. ", Sergeant, Now.AddMinutes(5));

        Assert.True(entry.IsStruck);
        Assert.Equal("Wrong case", entry.Summary);
        Assert.Equal(Sergeant, entry.StruckByUserId);
        Assert.Equal(Now.AddMinutes(5), entry.StruckOnUtc);
        Assert.Equal("Logged on the wrong case.", entry.StrikeReason);
        var struck = Assert.IsType<CaseActivityStruckDomainEvent>(Assert.Single(entry.DomainEvents));
        Assert.Equal(entry.Id, struck.ActivityId);
        Assert.Equal(Sergeant, struck.ChangedByUserId);
    }

    [Fact]
    public void Strike_Twice_OrWithoutReason_Throws()
    {
        var entry = AssignedCase().LogActivity("Canvass", Now, "Door knock", null, DetectiveA, Now);

        Assert.Equal("case.activity.strike-reason",
            Assert.Throws<DomainException>(() => entry.Strike(" ", DetectiveA, Now)).Code);

        entry.Strike("Duplicate", DetectiveA, Now);
        Assert.Equal("case.activity.already-struck",
            Assert.Throws<DomainException>(() => entry.Strike("Again", DetectiveA, Now)).Code);
    }

    // ---- Tasks ----

    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);

    [Fact]
    public void AssignTask_CreatesOpenTaskWithoutChangingTheCase()
    {
        var c = AssignedCase();
        var version = c.Version;

        var task = c.AssignTask(" VictimContact ", "  Call the victim about the stolen laptop. ", DetectiveB, Today.AddDays(3), DetectiveA, Now, Today);

        Assert.Equal(version, c.Version);
        Assert.Empty(c.DomainEvents);
        Assert.Equal(c.Id, task.CaseId);
        Assert.Equal(c.IncidentId, task.IncidentId);
        Assert.Equal(c.AgencyId, task.AgencyId);
        Assert.Equal("VictimContact", task.TypeCode);
        Assert.Equal("Call the victim about the stolen laptop.", task.Instructions);
        Assert.Equal(DetectiveB, task.AssigneeUserId);
        Assert.Equal(Today.AddDays(3), task.DueOn);
        Assert.Equal(CaseTaskStatus.Open, task.Status);
        Assert.Equal(DetectiveA, task.AssignedByUserId);
        Assert.Equal(Now, task.AssignedOnUtc);

        var assigned = Assert.IsType<CaseTaskAssignedDomainEvent>(Assert.Single(task.DomainEvents));
        Assert.Equal(task.Id, assigned.TaskId);
        Assert.Equal(DetectiveB, assigned.AssigneeUserId);
        Assert.Equal(Today.AddDays(3), assigned.DueOn);
        Assert.DoesNotContain(assigned.GetType().GetProperties(), p => p.Name.Contains("Instruction"));
    }

    [Fact]
    public void AssignTask_DueToday_IsAllowed_InThePast_OrTooFarAhead_Throws()
    {
        var c = AssignedCase();

        Assert.True(c.AssignTask("Canvass", "Knock doors", DetectiveA, Today, DetectiveA, Now, Today).IsOpen);
        Assert.Equal("case.task.due-past",
            Assert.Throws<DomainException>(() => c.AssignTask("Canvass", "x", DetectiveA, Today.AddDays(-1), DetectiveA, Now, Today)).Code);
        Assert.Equal("case.task.due-far",
            Assert.Throws<DomainException>(() => c.AssignTask("Canvass", "x", DetectiveA, Today.AddDays(CaseTask.MaxDaysAhead + 1), DetectiveA, Now, Today)).Code);
    }

    [Theory]
    [InlineData("", "Do it", "case.task.type")]
    [InlineData("Canvass", " ", "case.task.instructions")]
    public void AssignTask_RequiresTypeAndInstructions(string type, string instructions, string code)
    {
        Assert.Equal(code,
            Assert.Throws<DomainException>(() => AssignedCase().AssignTask(type, instructions, DetectiveA, Today, DetectiveA, Now, Today)).Code);
    }

    [Fact]
    public void AssignTask_RequiresAnAssigneeAndShortInstructions()
    {
        var c = AssignedCase();
        Assert.Equal("case.task.assignee",
            Assert.Throws<DomainException>(() => c.AssignTask("Canvass", "x", Guid.Empty, Today, DetectiveA, Now, Today)).Code);
        Assert.Equal("case.task.instructions-length",
            Assert.Throws<DomainException>(() => c.AssignTask("Canvass", new string('x', CaseTask.MaxInstructionsLength + 1), DetectiveA, Today, DetectiveA, Now, Today)).Code);
    }

    [Fact]
    public void AssignTask_OnUnassignedCase_IsAllowed_OnSuspendedOrClosed_Throws()
    {
        Assert.True(OpenCase().AssignTask("VictimContact", "First contact", DetectiveA, Today, Sergeant, Now, Today).IsOpen);

        var suspended = AssignedCase();
        suspended.Suspend(CaseDispositions.LeadsExhausted, "Nothing more to do.", Sergeant, Now, openTaskCount: 0);
        Assert.Equal("case.task.not-open",
            Assert.Throws<DomainException>(() => suspended.AssignTask("Canvass", "x", DetectiveA, Today, Sergeant, Now, Today)).Code);

        var closed = AssignedCase();
        closed.Close(CaseDispositions.Unfounded, "No offense occurred.", false, Sergeant, Now, openTaskCount: 0);
        Assert.Equal("case.task.not-open",
            Assert.Throws<DomainException>(() => closed.AssignTask("Canvass", "x", DetectiveA, Today, Sergeant, Now, Today)).Code);
    }

    [Fact]
    public void CompleteTask_LogsTheActivityWithTheTasksTypeAndLinksIt()
    {
        var c = AssignedCase();
        var task = c.AssignTask("LabSubmission", "Submit the swabs", DetectiveB, Today.AddDays(2), DetectiveA, Now, Today);
        task.ClearDomainEvents();

        var entry = c.CompleteTask(task, Now.AddHours(-1), " Swabs taken to the DPS lab. ", null, DetectiveB, Now);

        Assert.Equal("LabSubmission", entry.TypeCode);
        Assert.Equal("Swabs taken to the DPS lab.", entry.Summary);
        Assert.Equal(DetectiveB, entry.PerformedByUserId);
        Assert.Equal(Now.AddHours(-1), entry.PerformedOnUtc);
        Assert.Equal(CaseTaskStatus.Done, task.Status);
        Assert.Equal(entry.Id, task.CompletedActivityId);
        Assert.Equal(DetectiveB, task.CompletedByUserId);
        Assert.Equal(Now, task.CompletedOnUtc);
        Assert.False(task.IsOverdueOn(Today.AddDays(10)));

        var completed = Assert.IsType<CaseTaskCompletedDomainEvent>(Assert.Single(task.DomainEvents));
        Assert.Equal(entry.Id, completed.ActivityId);
        Assert.IsType<CaseActivityLoggedDomainEvent>(Assert.Single(entry.DomainEvents));
    }

    [Fact]
    public void CompleteTask_Twice_OrFromAnotherCase_OrCancelled_Throws()
    {
        var c = AssignedCase();
        var task = c.AssignTask("Canvass", "Knock doors", DetectiveA, Today, DetectiveA, Now, Today);
        c.CompleteTask(task, Now, "Done", null, DetectiveA, Now);
        Assert.Equal("case.task.not-open",
            Assert.Throws<DomainException>(() => c.CompleteTask(task, Now, "Again", null, DetectiveA, Now)).Code);

        var other = AssignedCase().AssignTask("Canvass", "Elsewhere", DetectiveA, Today, DetectiveA, Now, Today);
        Assert.Equal("case.task.other-case",
            Assert.Throws<DomainException>(() => c.CompleteTask(other, Now, "Done", null, DetectiveA, Now)).Code);

        var cancelled = c.AssignTask("PawnCheck", "Check pawn", DetectiveA, Today, DetectiveA, Now, Today);
        cancelled.Cancel("Property recovered.", Sergeant, Now);
        Assert.Equal("case.task.not-open",
            Assert.Throws<DomainException>(() => c.CompleteTask(cancelled, Now, "Done", null, DetectiveA, Now)).Code);
    }

    [Fact]
    public void CompleteTask_NeedsASummary_AndLeavesTheTaskOpenWhenItFails()
    {
        var c = AssignedCase();
        var task = c.AssignTask("Canvass", "Knock doors", DetectiveA, Today, DetectiveA, Now, Today);

        Assert.Equal("case.activity.summary",
            Assert.Throws<DomainException>(() => c.CompleteTask(task, Now, " ", null, DetectiveA, Now)).Code);
        Assert.True(task.IsOpen);
    }

    [Fact]
    public void Cancel_KeepsTheTaskAndRecordsWhoAndWhy()
    {
        var task = AssignedCase().AssignTask("PawnCheck", "Check the pawn database", DetectiveA, Today, DetectiveA, Now, Today);
        task.ClearDomainEvents();

        Assert.Equal("case.task.cancel-reason",
            Assert.Throws<DomainException>(() => task.Cancel(" ", Sergeant, Now)).Code);

        task.Cancel(" Property recovered by the owner. ", Sergeant, Now.AddHours(2));

        Assert.Equal(CaseTaskStatus.Cancelled, task.Status);
        Assert.Equal("Property recovered by the owner.", task.CancelReason);
        Assert.Equal(Sergeant, task.CancelledByUserId);
        Assert.Equal(Now.AddHours(2), task.CancelledOnUtc);
        Assert.IsType<CaseTaskCancelledDomainEvent>(Assert.Single(task.DomainEvents));
        Assert.Equal("case.task.not-open",
            Assert.Throws<DomainException>(() => task.Cancel("Again", Sergeant, Now)).Code);
    }

    [Fact]
    public void Change_MovesAssigneeAndDueDate_AndIsANoOpWhenNothingChanges()
    {
        var task = AssignedCase().AssignTask("Canvass", "Knock doors", DetectiveA, Today.AddDays(1), DetectiveA, Now, Today);
        task.ClearDomainEvents();

        task.Change(DetectiveA, Today.AddDays(1), Sergeant, Now, Today);
        Assert.Empty(task.DomainEvents);

        task.Change(DetectiveB, Today.AddDays(5), Sergeant, Now, Today);

        Assert.Equal(DetectiveB, task.AssigneeUserId);
        Assert.Equal(Today.AddDays(5), task.DueOn);
        var changed = Assert.IsType<CaseTaskChangedDomainEvent>(Assert.Single(task.DomainEvents));
        Assert.Equal(DetectiveA, changed.PreviousAssigneeUserId);
        Assert.Equal(Today.AddDays(1), changed.PreviousDueOn);
    }

    [Fact]
    public void Change_OverdueTask_CanMoveToSomeoneElseKeepingItsDate_ButNotToANewPastDate()
    {
        var task = AssignedCase().AssignTask("Canvass", "Knock doors", DetectiveA, Today, DetectiveA, Now, Today);
        var later = Today.AddDays(3);
        Assert.True(task.IsOverdueOn(later));

        task.Change(DetectiveB, Today, Sergeant, Now, later);
        Assert.Equal(DetectiveB, task.AssigneeUserId);
        Assert.True(task.IsOverdueOn(later));

        Assert.Equal("case.task.due-past",
            Assert.Throws<DomainException>(() => task.Change(DetectiveB, later.AddDays(-1), Sergeant, Now, later)).Code);
    }

    [Fact]
    public void IsOverdue_FromTheDayAfterTheDueDate()
    {
        var task = AssignedCase().AssignTask("Canvass", "Knock doors", DetectiveA, Today, DetectiveA, Now, Today);

        Assert.False(task.IsOverdueOn(Today));
        Assert.True(task.IsOverdueOn(Today.AddDays(1)));
    }

    [Fact]
    public void SuspendOrClose_WithOpenTasks_Throws()
    {
        var c = AssignedCase();

        Assert.Equal("case.open-tasks",
            Assert.Throws<DomainException>(() => c.Suspend(CaseDispositions.LeadsExhausted, "No leads.", Sergeant, Now, openTaskCount: 1)).Code);
        var close = Assert.Throws<DomainException>(() => c.Close(CaseDispositions.Unfounded, "No offense.", false, Sergeant, Now, openTaskCount: 2));
        Assert.Equal("case.open-tasks", close.Code);
        Assert.Contains("2 open tasks", close.Message);
        Assert.Equal(CaseStatus.Active, c.Status);
    }
}
