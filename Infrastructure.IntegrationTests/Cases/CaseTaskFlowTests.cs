using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.AssignCaseTask;
using Modules.Records.Application.Cases.Commands.CancelCaseTask;
using Modules.Records.Application.Cases.Commands.ChangeCaseStatus;
using Modules.Records.Application.Cases.Commands.ChangeCaseTask;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.CompleteCaseTask;
using Modules.Records.Application.Cases.Commands.SuspendCase;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCaseload;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Cases.Queries.GetMyCaseTasks;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>Step 5 of case management: tasks, due dates, overdue queues and the progress-supplement interval.</summary>
public sealed partial class CaseManagementFlowTests
{
    /// <summary>Today in the default agency zone (Central), which due dates are measured in.</summary>
    private static DateOnly AgencyToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

    [Fact]
    public async Task Investigator_hands_a_task_to_a_patrol_officer_who_completes_it_by_logging_the_work()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        var due = AgencyToday().AddDays(2);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var taskId = await Send(new AssignCaseTaskCommand(caseId, "Canvass", "Canvass Elm St for doorbell video; ask for Mrs. Alvarez at 412.", ReportingOfficer, due));

        var detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        var task = Assert.Single(detail.Tasks);
        Assert.Equal((taskId, "Canvass", ReportingOfficer, due, "Open", false), (task.Id, task.TypeCode, task.AssigneeUserId, task.DueOn, task.Status, task.IsOverdue));
        Assert.Equal("Neighborhood canvass", task.TypeLabel);
        Assert.Equal((1, due), (detail.Summary.OpenTaskCount, detail.Summary.NextTaskDueOn));
        Assert.False(detail.Summary.HasOverdueTask);

        // The officer sees it in their own list without being the case's investigator.
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        var mine = Assert.Single(await Send(new GetMyCaseTasksQuery()));
        Assert.Equal((taskId, incident.RecordNumber), (mine.Task.Id, mine.IncidentRecordNumber));
        var counts = await Send(new GetCaseQueueCountsQuery());
        Assert.Equal((1, 0), (counts.MyTasks, counts.MyOverdueTasks));

        var performed = DateTime.UtcNow.AddHours(-1);
        var activityId = await Send(new CompleteCaseTaskCommand(taskId, performed, "Two cameras; footage requested."));

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        task = Assert.Single(detail.Tasks);
        Assert.Equal(("Done", activityId), (task.Status, task.CompletedActivityId));
        var entry = Assert.Single(detail.Activities);
        Assert.Equal((activityId, "Canvass", ReportingOfficer), (entry.Id, entry.TypeCode, entry.PerformedByUserId));
        Assert.Equal((0, (DateOnly?)null), (detail.Summary.OpenTaskCount, detail.Summary.NextTaskDueOn));
        AssertClose(performed, detail.Summary.LastActivityAtUtc);

        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        Assert.Empty(await Send(new GetMyCaseTasksQuery()));

        // The instructions name a witness; the audit trail carries the type and due date, and them only among its values, for who may open the case.
        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "TaskAssigned");
        Assert.DoesNotContain("Alvarez", AuditLogValues.WithoutValues(audit.Payload));
        Assert.Contains("Alvarez", audit.Payload);
        Assert.DoesNotContain("Alvarez", audit.Message);
        Assert.Contains("Canvass", audit.Message);
        Assert.True(await db.AuditLogReadModels.IgnoreQueryFilters().AnyAsync(a => a.ActionType == "TaskCompleted"));
    }

    [Fact]
    public async Task Who_may_assign_complete_change_and_cancel_tasks()
    {
        var (_, caseId) = await AssignedCaseAsync(DetectiveA);
        var today = AgencyToday();

        // Only the case's investigator or a supervisor assigns.
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new AssignCaseTaskCommand(caseId, "Canvass", "Not my case", DetectiveB, today)));

        // The assignee must be someone in the agency who can work cases.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        _directory.Add(OtherAgencySergeant, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AssignCaseTaskCommand(caseId, "Canvass", "Other agency", OtherAgencySergeant, today)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AssignCaseTaskCommand(caseId, "Seance", "Unknown type", DetectiveB, today)));
        await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AssignCaseTaskCommand(caseId, "Canvass", "Yesterday", DetectiveB, today.AddDays(-1))));

        var taskId = await Send(new AssignCaseTaskCommand(caseId, "WitnessInterview", "Interview the clerk", DetectiveB, today.AddDays(1)));

        // The assignee can do the task but not drop it or move it.
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new CancelCaseTaskCommand(taskId, "Too busy")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ChangeCaseTaskCommand(taskId, DetectiveB, today.AddDays(30))));

        // Someone with no part in it can't do it.
        ActAs(Dispatcher, AgencyA, RoleNames.Dispatcher);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new CompleteCaseTaskCommand(taskId, DateTime.UtcNow, "Done")));

        // Another agency doesn't see it at all.
        ActAs(OtherAgencySergeant, AgencyB, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CancelCaseTaskCommand(taskId, "Not ours")));

        // The investigator moves it; a supervisor cancels it.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new ChangeCaseTaskCommand(taskId, ReportingOfficer, today.AddDays(5)));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CancelCaseTaskCommand(taskId, "Clerk interviewed by patrol on scene."));

        await using var db = CreateDb();
        var task = await db.CaseTasks.IgnoreQueryFilters().SingleAsync(t => t.Id == taskId);
        Assert.Equal((CaseTaskStatus.Cancelled, ReportingOfficer, today.AddDays(5)), (task.Status, task.AssigneeUserId, task.DueOn));
        Assert.Equal("Clerk interviewed by patrol on scene.", task.CancelReason);

        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new CompleteCaseTaskCommand(taskId, DateTime.UtcNow, "Late")));
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        await Assert.ThrowsAsync<DomainException>(() => Send(new CompleteCaseTaskCommand(taskId, DateTime.UtcNow, "Late")));
    }

    [Fact]
    public async Task Overdue_tasks_surface_to_the_assignee_and_the_supervisor_until_done()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        var (_, onTimeId) = await AssignedCaseAsync(DetectiveA);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var lateTask = await Send(new AssignCaseTaskCommand(caseId, "LabSubmission", "Submit the swabs", DetectiveA, AgencyToday()));
        await Send(new AssignCaseTaskCommand(onTimeId, "PawnCheck", "Check pawn shops", DetectiveA, AgencyToday().AddDays(3)));
        await MakeOverdueAsync(lateTask, days: 3);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var overdue = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Overdue)));
        Assert.Equal(caseId, overdue.Id);
        Assert.True(overdue.HasOverdueTask);
        Assert.True(overdue.IsOverdue);
        Assert.Equal(1, (await Send(new GetCaseQueueCountsQuery())).Overdue);
        Assert.Equal(1, (await Send(new GetCaseloadQuery())).Single(r => r.InvestigatorUserId == DetectiveA).Overdue);

        var task = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.Tasks.Single();
        Assert.Equal((true, 3), (task.IsOverdue, task.DaysOverdue));

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var mine = await Send(new GetMyCaseTasksQuery());
        Assert.Equal(lateTask, mine[0].Task.Id); // most overdue first
        Assert.Equal((2, 1), ((await Send(new GetCaseQueueCountsQuery())).MyTasks, (await Send(new GetCaseQueueCountsQuery())).MyOverdueTasks));

        await Send(new CompleteCaseTaskCommand(lateTask, DateTime.UtcNow, "Swabs submitted to the DPS lab."));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Overdue)));
        Assert.Equal(0, (await Send(new GetCaseQueueCountsQuery())).Overdue);
    }

    [Fact]
    public async Task A_case_with_open_tasks_cannot_be_suspended_or_closed_and_takes_no_tasks_once_closed()
    {
        var (_, caseId) = await AssignedCaseAsync(DetectiveA);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var taskId = await Send(new AssignCaseTaskCommand(caseId, "VictimContact", "Tell the victim the outcome", DetectiveA, AgencyToday()));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Equal("case.open-tasks", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SuspendCaseCommand(caseId, CaseDispositions.LeadsExhausted, "No leads.")))).Code);
        Assert.Equal("case.open-tasks", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.Unfounded, "No offense occurred.")))).Code);

        await Send(new CancelCaseTaskCommand(taskId, "Victim told in person at the close-out meeting."));
        await Send(new CloseCaseCommand(caseId, CaseDispositions.Unfounded, "No offense occurred."));

        Assert.Equal("case.task.not-open", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AssignCaseTaskCommand(caseId, "Canvass", "Too late", DetectiveA, AgencyToday())))).Code);
    }

    [Fact]
    public async Task Reassigning_a_case_hands_over_the_previous_investigators_open_tasks_only()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        var due = AgencyToday().AddDays(4);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var own = await Send(new AssignCaseTaskCommand(caseId, "SuspectInterview", "Interview the suspect", DetectiveA, due));
        var patrol = await Send(new AssignCaseTaskCommand(caseId, "Canvass", "Canvass the block", ReportingOfficer, due));
        var done = await Send(new AssignCaseTaskCommand(caseId, "PawnCheck", "Check pawn", DetectiveA, due));
        await Send(new CompleteCaseTaskCommand(done, DateTime.UtcNow, "No hits."));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(caseId, DetectiveB, null, "Detective A transferred to Narcotics."));

        var tasks = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.Tasks.ToDictionary(t => t.Id);
        Assert.Equal((DetectiveB, due), (tasks[own].AssigneeUserId, tasks[own].DueOn));
        Assert.Equal(ReportingOfficer, tasks[patrol].AssigneeUserId);
        Assert.Equal(DetectiveA, tasks[done].AssigneeUserId);
    }

    [Fact]
    public async Task Active_cases_owe_a_progress_supplement_every_interval_and_pending_statuses_stop_the_clock()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        await SetConfigAsync(ConfigurationKeys.CaseSupplementIntervalDays, "10");
        await BackdateCaseAsync(caseId, days: 15);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var row = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Overdue)));
        Assert.True(row.IsSupplementOverdue);
        Assert.False(row.HasOverdueTask);
        Assert.Equal(DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow.AddDays(-15), AgencyTimeZone.FromConfigValue(null))).AddDays(10), row.SupplementDueOn);
        Assert.Equal(10, (await Send(new GetCaseQueueCountsQuery())).SupplementIntervalDays);

        // Waiting on the lab stops the clock.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new ChangeCaseStatusCommand(caseId, CaseStatus.PendingLab, "Swabs at the lab."));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Overdue)));
        Assert.Null((await Send(new GetCasesQuery(CaseQueue.Open))).Single().SupplementDueOn);

        // Back to Active starts it again from today.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new ChangeCaseStatusCommand(caseId, CaseStatus.Active, "Lab result back."));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Overdue)));
        Assert.Equal(AgencyToday().AddDays(10), (await Send(new GetCasesQuery(CaseQueue.Open))).Single().SupplementDueOn);

        // A supplement resets it too; an activity-log entry doesn't.
        var (other, otherId) = await AssignedCaseAsync(DetectiveB);
        await BackdateCaseAsync(otherId, days: 12);
        Assert.Contains(await Send(new GetCasesQuery(CaseQueue.Overdue)), r => r.Id == otherId);
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, other.Id, "Progress supplement", "Still working leads."));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.DoesNotContain(await Send(new GetCasesQuery(CaseQueue.Overdue)), r => r.Id == otherId);

        // 0 turns the requirement off.
        await BackdateCaseAsync(caseId, days: 40);
        Assert.Contains(await Send(new GetCasesQuery(CaseQueue.Overdue)), r => r.Id == caseId);
        await SetConfigAsync(ConfigurationKeys.CaseSupplementIntervalDays, "0");
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Overdue)));
        Assert.Null((await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.Summary.SupplementDueOn);
    }

    [Fact]
    public async Task Rebuild_reproduces_task_counts_due_dates_and_the_supplement_clock()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        var (_, otherId) = await AssignedCaseAsync(DetectiveB);
        var today = AgencyToday();

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new AssignCaseTaskCommand(caseId, "Canvass", "Canvass", DetectiveA, today.AddDays(6)));
        await Send(new AssignCaseTaskCommand(caseId, "PawnCheck", "Pawn", ReportingOfficer, today.AddDays(2)));
        var cancelled = await Send(new AssignCaseTaskCommand(caseId, "VideoReview", "Video", DetectiveA, today));
        await Send(new CancelCaseTaskCommand(cancelled, "No cameras."));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Progress."));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var before = (await Send(new GetCasesQuery(CaseQueue.All))).OrderBy(r => r.Id).ToList();
        var mine = before.Single(r => r.Id == caseId);
        Assert.Equal((2, today.AddDays(2)), (mine.OpenTaskCount, mine.NextTaskDueOn));
        Assert.NotNull(mine.LastSupplementAtUtc);
        Assert.Equal(0, before.Single(r => r.Id == otherId).OpenTaskCount);

        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());

        var after = (await Send(new GetCasesQuery(CaseQueue.All))).OrderBy(r => r.Id).ToList();
        Assert.Equal(
            before.Select(r => (r.Id, r.OpenTaskCount, r.NextTaskDueOn, r.LastSupplementAtUtc, r.SupplementDueOn, r.IsOverdue)),
            after.Select(r => (r.Id, r.OpenTaskCount, r.NextTaskDueOn, r.LastSupplementAtUtc, r.SupplementDueOn, r.IsOverdue)));
    }

    // ---- helpers ----

    /// <summary>Moves an open task's due date back, as if it had been due <paramref name="days"/> days ago.</summary>
    private async Task MakeOverdueAsync(Guid taskId, int days)
    {
        var due = AgencyToday().AddDays(-days);
        await using var db = CreateDb();
        var task = await db.CaseTasks.IgnoreQueryFilters().SingleAsync(t => t.Id == taskId);
        db.Entry(task).Property(nameof(CaseTask.DueOn)).CurrentValue = due;
        var rm = await db.CaseReadModels.IgnoreQueryFilters().SingleAsync(c => c.Id == task.CaseId);
        db.Entry(rm).Property("NextTaskDueOn").CurrentValue = (DateOnly?)due;
        await db.SaveChangesAsync();
    }

    private async Task SetConfigAsync(string key, string value)
    {
        await using var db = CreateDb();
        var existing = await db.AgencyConfigurations.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.AgencyId == AgencyA && c.Key == key);
        if (existing is not null)
            db.AgencyConfigurations.Remove(existing);
        await db.SaveChangesAsync();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }
}
