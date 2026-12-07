using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.ApproveCaseClosure;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.RequestCaseClosure;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCaseload;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Cases.Queries.GetMyCaseTasks;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// Access review, roadmap 1.3: what the case commands and queries answer a user who cannot read a record type the case
/// turns on. "Cleared by arrest" depends on whether an arrest is linked, so a user who cannot read arrests cannot
/// choose or approve it, whether one is linked or not; and the case lists are refused, not answered empty, to a role
/// that reads cases but not incidents (a case shows its incident, so <see cref="RecordAccess.CanReadCases"/> needs both).
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    /// <summary>Links an arrest of a new person to the incident, as an arrest made on the report does.</summary>
    private async Task LinkArrestAsync(Incident incident)
    {
        await using var db = CreateDb();
        var suspect = new Name(JurisdictionId, AgencyA, NameTypes.Person, "DOYLE", "MARTIN", "J", null, null,
            new DateTime(1990, 4, 2), "12345678", null, 70, 180, null, null, null, null, null, null, null, true, null);
        db.Names.Add(suspect);
        var arrest = new Arrest(JurisdictionId, AgencyA, suspect.Id, DateTime.UtcNow.AddDays(-1), "A26-0101", incident.Id);
        db.Arrests.Add(arrest);
        db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident.Id, arrest.Id, ReportingOfficer));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Cleared_by_arrest_is_refused_alike_to_a_closer_who_cannot_read_arrests_whether_or_not_one_is_linked()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        _actor.Withheld = [Permissions.ArrestRead];
        var withNone = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedByArrest, "Arrested")));

        await LinkArrestAsync(incident);
        var withOne = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedByArrest, "Arrested")));

        // The same answer either way, so the refusal does not say whether an arrest is linked.
        Assert.Equal(withNone.Message, withOne.Message);
        Assert.Contains("cannot choose \"Cleared by arrest\"", withOne.Message);

        // A reader of arrests may close it as cleared by arrest.
        _actor.Withheld = [];
        await Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedByArrest, "Arrested"));
        var closed = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Closed)));
        Assert.Equal(CaseDispositions.ClearedByArrest, closed.Disposition);
    }

    [Fact]
    public async Task An_investigator_who_cannot_read_arrests_cannot_ask_for_cleared_by_arrest()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        await LinkArrestAsync(incident);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        _actor.Withheld = [Permissions.ArrestRead];
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedByArrest, "Arrested on a warrant.")));
        Assert.Contains("cannot choose \"Cleared by arrest\"", refused.Message);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Approvals)));

        // A reader of arrests may ask for it: an arrest is linked.
        _actor.Withheld = [];
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedByArrest, "Arrested on a warrant."));
    }

    [Fact]
    public async Task A_supervisor_who_cannot_read_arrests_cannot_approve_a_closure_as_cleared_by_arrest()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        await LinkArrestAsync(incident);
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedByArrest, "Arrested on a warrant."));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        _actor.Withheld = [Permissions.ArrestRead];
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ApproveCaseClosureCommand(caseId)));
        Assert.Contains("cannot approve a closure as \"Cleared by arrest\"", refused.Message);
        Assert.Equal(nameof(CaseStatus.Active), (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.Summary.Status);

        _actor.Withheld = [];
        await Send(new ApproveCaseClosureCommand(caseId));
        Assert.Equal(nameof(CaseStatus.Closed), (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.Summary.Status);
    }

    [Fact]
    public async Task A_role_that_reads_cases_but_not_incidents_is_refused_the_case_lists_rather_than_shown_none()
    {
        var (incident, _) = await AssignedToDetectiveAAsync();

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Single(await Send(new GetCasesQuery(CaseQueue.Open))); // the arrangement: there is a case to withhold

        _actor.Withheld = [Permissions.IncidentRead];
        Assert.True(CurrentUserHolds(Permissions.CaseRead)); // refused for want of incident.read alone
        foreach (var refusal in new Func<Task>[]
                 {
                     () => Send(new GetCasesQuery(CaseQueue.Open)),
                     () => Send(new GetCaseQueueCountsQuery()),
                     () => Send(new GetCaseloadQuery()),
                     () => Send(new GetMyCaseTasksQuery()),
                     () => Send(new ExportCaseListCommand(new GetCasesQuery(CaseQueue.Open))),
                 })
        {
            var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(refusal);
            Assert.Contains("incidents", refused.Message);
        }

        // One case, by its incident, reads as not found, as a case they cannot see does.
        Assert.Null(await Send(new GetCaseByIncidentQuery(incident.RecordNumber)));
    }

    [Fact]
    public async Task The_investigators_part_in_a_linked_arrest_ends_when_the_arrest_is_unlinked()
    {
        // Roadmap 1.3, D20: the case's investigator qualifies for the arrests linked to its incident. An arrest unlinked
        // from the incident is no longer the case's, so that part ends on it; the incident stays the case's.
        var (incident, _) = await AssignedToDetectiveAAsync();
        await LinkArrestAsync(incident);

        Guid arrestId;
        await using (var db = CreateDb())
        {
            var link = await db.IncidentArrestLinks.SingleAsync(l => l.IncidentId == incident.Id);
            arrestId = link.ArrestId;
            Assert.True(await db.RecordAccessGrants.AnyAsync(g =>
                g.RecordId == arrestId && g.UserId == DetectiveA && g.Reason == RecordAccessReason.Investigator));

            db.IncidentArrestLinks.Remove(link);
            await db.SaveChangesAsync();
        }

        await using (var db = CreateDb())
        {
            Assert.False(await db.RecordAccessGrants.AnyAsync(g =>
                g.RecordId == arrestId && g.UserId == DetectiveA && g.Reason == RecordAccessReason.Investigator));
            Assert.True(await db.RecordAccessGrants.AnyAsync(g =>
                g.RecordId == incident.Id && g.UserId == DetectiveA && g.Reason == RecordAccessReason.Investigator));
        }
    }

    [Fact]
    public async Task An_activity_entry_on_a_case_the_user_may_not_see_is_not_found_as_one_that_does_not_exist_is()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems.SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var entryId = await Send(new Modules.Records.Application.Cases.Commands.LogCaseActivity.LogCaseActivityCommand(
            caseId, "WitnessInterview", DateTime.UtcNow.AddHours(-1), "Interview", null));

        // The incident is deleted: its case is hidden from a supervisor who may not see deleted incidents (D30).
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.IsDeleted, true));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        _actor.Withheld = [Permissions.IncidentDelete];
        var hidden = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(
            new Modules.Records.Application.Cases.Commands.StrikeCaseActivity.StrikeCaseActivityCommand(entryId, "Entered on the wrong case")));
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(
            new Modules.Records.Application.Cases.Commands.StrikeCaseActivity.StrikeCaseActivityCommand(Guid.NewGuid(), "Entered on the wrong case")));
        Assert.Equal(unknown.Message, hidden.Message);

        await using (var db = CreateDb())
            Assert.False(await db.CaseActivities.IgnoreQueryFilters().Where(a => a.Id == entryId).Select(a => a.StruckOnUtc != null).SingleAsync());
        _actor.Withheld = [];
    }

    private bool CurrentUserHolds(string permission)
    {
        using var scope = _provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ICurrentUserContext>().HasPermission(permission);
    }
}
