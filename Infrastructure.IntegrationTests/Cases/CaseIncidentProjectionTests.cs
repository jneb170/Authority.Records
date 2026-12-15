using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.AssignCaseTask;
using Modules.Records.Application.Cases.Commands.RequestCaseClosure;
using Modules.Records.Application.Cases.Commands.ReturnCaseClosure;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCaseload;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Cases.Queries.GetMyCaseTasks;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>The case row follows its incident: edits, voiding, deletion and restoring.</summary>
public sealed partial class CaseManagementFlowTests
{
    private async Task<(Incident Incident, Guid CaseId)> CaseWithTaskForDetectiveAAsync()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var taskId = await Send(new AssignCaseTaskCommand(caseId, "Canvass", "Canvass Elm St.", DetectiveA, AgencyToday().AddDays(1)));
        await MakeOverdueAsync(taskId, days: 3);
        return (incident, caseId);
    }

    private async Task AssertCaseListedAsync(bool listed)
    {
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        Assert.Equal(listed ? 1 : 0, (await Send(new GetCasesQuery(CaseQueue.Mine))).Count);
        Assert.Equal(listed ? 1 : 0, (await Send(new GetMyCaseTasksQuery())).Count);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Equal(listed ? 1 : 0, (await Send(new GetCasesQuery(CaseQueue.All))).Count);
        Assert.Equal(listed ? 1 : 0, (await Send(new GetCasesQuery(CaseQueue.Overdue))).Count);
        Assert.Equal(listed ? 1 : 0, (await Send(new GetCaseloadQuery())).Sum(r => r.Total));
        var counts = await Send(new GetCaseQueueCountsQuery());
        Assert.Equal(listed ? 1 : 0, counts.Open);
        Assert.Equal(listed ? 1 : 0, counts.Overdue);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        counts = await Send(new GetCaseQueueCountsQuery());
        Assert.Equal((listed ? 1 : 0, listed ? 1 : 0, listed ? 1 : 0), (counts.Mine, counts.MyTasks, counts.MyOverdueTasks));
    }

    [Fact]
    public async Task Voiding_the_incident_takes_its_case_out_of_every_queue_count_and_task_list()
    {
        var (incident, _) = await CaseWithTaskForDetectiveAAsync();
        await AssertCaseListedAsync(listed: true);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new VoidIncidentCommand(incident.Id, "Duplicate of another report"));
        await AssertCaseListedAsync(listed: false);

        // The case is still reachable from the voided incident.
        Assert.NotNull(await Send(new GetCaseByIncidentQuery(incident.RecordNumber)));

        // The rebuild reads the same facts.
        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());
        await AssertCaseListedAsync(listed: false);
    }

    [Fact]
    public async Task Deleting_the_incident_hides_its_case_and_restoring_it_brings_the_case_back()
    {
        var (incident, _) = await CaseWithTaskForDetectiveAAsync();

        // Opened incidents can't be deleted through the app; this covers data deleted some other way.
        await using (var db = CreateDb())
        {
            var tracked = await db.Incidents.SingleAsync(i => i.Id == incident.Id);
            tracked.SoftDelete(Sergeant);
            await db.SaveChangesAsync();
        }
        await AssertCaseListedAsync(listed: false);

        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());
        await AssertCaseListedAsync(listed: false);

        await using (var db = CreateDb())
        {
            var tracked = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).SingleAsync(i => i.Id == incident.Id);
            tracked.Restore(Sergeant);
            await db.SaveChangesAsync();
        }
        await AssertCaseListedAsync(listed: true);
    }

    [Fact]
    public async Task Editing_the_incident_updates_the_number_and_summary_in_the_case_queues()
    {
        var (incident, _) = await AssignedToDetectiveAAsync();

        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        await Send(new AcquireIncidentLockCommand(incident.Id));
        await Send(new UpdateIncidentDetailsCommand(incident.Id, new IncidentDetails
        {
            IncidentNum = incident.IncidentNum,
            LocalNum = "",
            Description = "Burglary of a business, rear door pried",
            CFSNum = "",
        }));
        await Send(new ReleaseIncidentLockCommand(incident.Id));
        // The number changes only through Correct incident number (the owner's ruling of 14 December 2026).
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Records);
        await Send(new CorrectIncidentNumberCommand(incident.Id, "26-EDITED", "The CAD number was typed for it."));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var row = Assert.Single(await Send(new GetCasesQuery(CaseQueue.All)));
        Assert.Equal(("26-EDITED", "Burglary of a business, rear door pried"), (row.IncidentNum, row.IncidentSummary));
    }

    [Fact]
    public async Task A_returned_request_stays_with_the_investigator_who_asked()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.Unfounded, "Victim recanted."));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ReturnCaseClosureCommand(caseId, "Get the recantation in writing."));

        // Reassigned: the new investigator sees no returned request, badge or pre-filled reason.
        await Send(new AssignCaseCommand(caseId, DetectiveB, null, null));
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        var mine = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Mine)));
        Assert.Null(mine.RequestReturnedAtUtc);
        Assert.Equal(0, (await Send(new GetCaseQueueCountsQuery())).MyReturnedRequests);
        Assert.Null((await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.Approval!.Returned);

        // Back with the detective who asked, the supervisor's note is there again.
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(caseId, DetectiveA, null, null));
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        Assert.Equal("Get the recantation in writing.",
            (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.Approval!.Returned!.DecisionNote);
    }
}
