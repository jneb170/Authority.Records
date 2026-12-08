using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Cases.Commands.ApproveCaseClosure;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.ReopenCase;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Commands.RequestCaseClosure;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// Closing a case as "Cleared by exceptional means" clears its incident exceptionally (NIBRS DE 4
/// and DE 5) in the same save, only for someone who may set clearances (roadmap 1.2).
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    private static readonly DateOnly ClearedOn = new(2026, 7, 1);

    private static CaseClearanceInput Declined => new("B", ClearedOn, ConditionsConfirmed: true);

    /// <summary>What the incident's NIBRS view tells the acting user about changing its clearance directly.</summary>
    private async Task<(string? Set, string? Remove)> ClearanceRefusalsAsync(Guid incidentId)
    {
        var admin = (await Send(new GetIncidentNibrsQuery(incidentId))).Administrative;
        return (admin.ClearanceSetRefusal, admin.ClearanceRemoveRefusal);
    }

    private async Task<Incident> IncidentAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
    }

    [Fact]
    public async Task A_supervisor_closing_as_cleared_exceptionally_clears_the_incident()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedExceptionally, "The DA declined: the victim moved out of state.", Declined));

        var cleared = await IncidentAsync(incident.Id);
        Assert.Equal(("B", ClearedOn), (cleared.ExceptionalClearance, cleared.ExceptionalClearanceDate));

        await using var db = CreateDb();
        var request = Assert.Single((await db.Cases.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == caseId)).ClosureRequests);
        Assert.Equal(("B", ClearedOn), (request.ExceptionalClearanceCode, request.ExceptionalClearanceDate));
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.AggregateId == incident.Id && a.ActionType == "ExceptionalClearanceSet");
        Assert.Contains("by closing its case", audit.Message);
        Assert.Equal(Sergeant, audit.UserId);
    }

    [Fact]
    public async Task Cleared_exceptionally_needs_the_reason_and_date_and_no_other_disposition_takes_them()
    {
        var (_, caseId) = await AssignedToDetectiveAAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedExceptionally, "Declined.")));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ProsecutionDeclined, "Declined.", Declined)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedExceptionally, "Declined.", Declined with { ConditionsConfirmed = false })));
    }

    [Fact]
    public async Task Under_self_approval_an_investigator_without_the_clearance_permission_must_ask()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.CaseClosureApproval, CaseClosureApprovalModes.SelfApproval));
            await db.SaveChangesAsync();
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedExceptionally, "The offender died.", Declined with { Code = "A" })));
        Assert.Null((await IncidentAsync(incident.Id)).ExceptionalClearance);

        // Asking needs no clearance permission; approving does.
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedExceptionally, "The offender died.", Declined with { Code = "A" }));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ApproveCaseClosureCommand(caseId));

        var cleared = await IncidentAsync(incident.Id);
        Assert.Equal(("A", ClearedOn), (cleared.ExceptionalClearance, cleared.ExceptionalClearanceDate));
    }

    [Fact]
    public async Task Approving_a_request_applies_the_clearance_asked_for()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedExceptionally, "The victim refused to testify.", Declined with { Code = "D" }));
        Assert.Null((await IncidentAsync(incident.Id)).ExceptionalClearance);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ApproveCaseClosureCommand(caseId));

        var cleared = await IncidentAsync(incident.Id);
        Assert.Equal(("D", ClearedOn), (cleared.ExceptionalClearance, cleared.ExceptionalClearanceDate));
    }

    [Fact]
    public async Task Closing_as_cleared_exceptionally_is_refused_with_nothing_changed_when_the_incident_cannot_be_cleared()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var future = Declined with { Date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3) };
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedExceptionally, "Declined.", future)));
        Assert.Equal("nibrs.clearance.future-date", ex.Code);

        await using var db = CreateDb();
        var unchanged = await db.Cases.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == caseId);
        Assert.NotEqual(CaseStatus.Closed, unchanged.Status);
        Assert.Null((await IncidentAsync(incident.Id)).ExceptionalClearance);
    }

    [Fact]
    public async Task Asking_to_close_with_a_clearance_dated_after_today_is_refused()
    {
        var (_, caseId) = await AssignedToDetectiveAAsync();

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var future = Declined with { Date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3) };
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedExceptionally, "Declined.", future)));
        Assert.Equal("nibrs.clearance.future-date", ex.Code);

        await using var db = CreateDb();
        var unchanged = await db.Cases.IgnoreQueryFilters().AsNoTracking().Include(c => c.ClosureRequests).SingleAsync(c => c.Id == caseId);
        Assert.Null(unchanged.PendingClosureRequest);
    }

    [Fact]
    public async Task A_long_closure_reason_stays_on_the_case_and_out_of_the_clearance()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        var reason = "The district attorney declined to prosecute. " + new string('x', 900);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedExceptionally, reason, Declined));

        Assert.Equal("B", (await IncidentAsync(incident.Id)).ExceptionalClearance);
        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.AggregateId == incident.Id && a.ActionType == "ExceptionalClearanceSet");
        Assert.DoesNotContain("district attorney", audit.Message);
    }

    [Fact]
    public async Task While_the_case_is_open_the_incident_is_cleared_through_the_case_not_directly()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();

        ActAs(Sergeant, AgencyA, RoleNames.Records);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetExceptionalClearanceCommand(incident.Id, "D", ClearedOn, true, "The victim refused to testify.")));
        Assert.Equal("nibrs.clearance.case-open", ex.Code);
        // The incident's NIBRS view says so beforehand, so the page does not offer the form.
        Assert.Equal((ex.Message, (string?)null), await ClearanceRefusalsAsync(incident.Id));

        // A reader who may not clear is told nothing: the page offers them nothing to refuse.
        ActAsWithPermissions(Sergeant, AgencyA,
            RolePermissions.For(RoleNames.Records).Where(p => p != Permissions.IncidentClear), RoleNames.Records);
        Assert.Equal((null, null), await ClearanceRefusalsAsync(incident.Id));

        // Once the case is closed, the records unit can correct the clearance directly.
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CloseCaseCommand(caseId, CaseDispositions.ProsecutionDeclined, "The DA declined."));
        ActAs(Sergeant, AgencyA, RoleNames.Records);
        Assert.Equal((null, null), await ClearanceRefusalsAsync(incident.Id));
        await Send(new SetExceptionalClearanceCommand(incident.Id, "B", ClearedOn, true, "The DA declined for a reason other than probable cause."));
        Assert.Equal("B", (await IncidentAsync(incident.Id)).ExceptionalClearance);
    }

    [Fact]
    public async Task The_cases_own_investigator_does_not_change_the_clearance_directly()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedExceptionally, "Declined by the DA.", Declined));

        // Detective A holds incident.clear as well as working the case.
        ActAs(DetectiveA, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RemoveExceptionalClearanceCommand(incident.Id, "Changed my mind.")));
        Assert.Equal("nibrs.clearance.own-case", ex.Code);
        Assert.Equal((ex.Message, ex.Message), await ClearanceRefusalsAsync(incident.Id));
        Assert.Equal("B", (await IncidentAsync(incident.Id)).ExceptionalClearance);
    }

    [Fact]
    public async Task The_cases_own_investigator_does_not_set_the_clearance_directly_on_a_closed_case()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CloseCaseCommand(caseId, CaseDispositions.ProsecutionDeclined, "The DA declined."));

        ActAs(DetectiveA, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetExceptionalClearanceCommand(incident.Id, "B", ClearedOn, true, "The DA declined for a reason other than probable cause.")));
        Assert.Equal("nibrs.clearance.own-case", ex.Code);
        Assert.Null((await IncidentAsync(incident.Id)).ExceptionalClearance);
    }

    [Fact]
    public async Task Under_self_approval_the_cases_own_investigator_changes_the_clearance_and_the_audit_says_so()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.CaseClosureApproval, CaseClosureApprovalModes.SelfApproval));
            await db.SaveChangesAsync();
        }

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CloseCaseCommand(caseId, CaseDispositions.ProsecutionDeclined, "The DA declined."));

        ActAs(DetectiveA, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new SetExceptionalClearanceCommand(incident.Id, "B", ClearedOn, true, "The DA declined for a reason other than probable cause."));
        await Send(new RemoveExceptionalClearanceCommand(incident.Id, "Entered on the wrong incident."));
        Assert.Null((await IncidentAsync(incident.Id)).ExceptionalClearance);

        await using var read = CreateDb();
        var audits = await read.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == incident.Id && a.ActionType.StartsWith("ExceptionalClearance"))
            .ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.Contains("Self-approved", a.Message));
    }

    [Fact]
    public async Task A_clearance_set_by_someone_other_than_the_investigator_is_not_marked_self_approved()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CloseCaseCommand(caseId, CaseDispositions.ProsecutionDeclined, "The DA declined."));

        ActAs(Sergeant, AgencyA, RoleNames.Records);
        await Send(new SetExceptionalClearanceCommand(incident.Id, "B", ClearedOn, true, "The DA declined for a reason other than probable cause."));

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.AggregateId == incident.Id && a.ActionType == "ExceptionalClearanceSet");
        Assert.DoesNotContain("Self-approved", audit.Message);
    }

    [Fact]
    public async Task After_the_case_is_reopened_the_clearance_can_be_removed_directly_but_not_set()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedExceptionally, "Declined by the DA.", Declined));
        await Send(new ReopenCaseCommand(caseId, "New witness came forward."));

        // The reopened case says the incident is still cleared, so the page can point to removing it.
        var reopened = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        Assert.Equal(("B", ClearedOn), (reopened.IncidentClearance!.Code, reopened.IncidentClearance.Date));
        Assert.StartsWith("B = Prosecution Declined", reopened.IncidentClearance.Label);

        // The clearance is the incident's own data, and a role without incident.read reads no case at all (roadmap 1.3:
        // case.read counts only with incident.read), by its incident's number or by its own id, so it never sees it.
        ActAsWithPermissions(Sergeant, AgencyA,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.IncidentRead), RoleNames.Supervisor);
        Assert.Null(await Send(new GetCaseByIncidentQuery(incident.RecordNumber)));
        Assert.Null(await Send(new Modules.Records.Application.Cases.Queries.GetCaseById.GetCaseByIdQuery(caseId)));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);

        ActAs(Sergeant, AgencyA, RoleNames.Records);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetExceptionalClearanceCommand(incident.Id, "D", ClearedOn, true, "The victim refused to testify.")));
        Assert.Equal("nibrs.clearance.case-open", ex.Code);
        Assert.Equal((ex.Message, (string?)null), await ClearanceRefusalsAsync(incident.Id));

        await Send(new RemoveExceptionalClearanceCommand(incident.Id, "The case was reopened: a witness came forward."));
        Assert.Null((await IncidentAsync(incident.Id)).ExceptionalClearance);
        Assert.Null((await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.IncidentClearance);
    }

    [Fact]
    public async Task Approving_records_that_the_requester_confirmed_the_conditions()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedExceptionally, "The victim refused to testify.", Declined with { Code = "D" }));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ApproveCaseClosureCommand(caseId));

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.AggregateId == incident.Id && a.ActionType == "ExceptionalClearanceSet");
        Assert.Equal(Sergeant, audit.UserId);
        Assert.Contains("confirmed by whoever asked for the case's closure", audit.Message);
        Assert.Contains(DetectiveA.ToString(), audit.Payload);
    }

    [Fact]
    public async Task A_supervisor_whose_role_lacks_the_clearance_permission_cannot_approve_a_clearance()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedExceptionally, "The victim refused to testify.", Declined with { Code = "D" }));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        _actor.Withheld = [Permissions.IncidentClear];
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ApproveCaseClosureCommand(caseId)));

        Assert.Null((await IncidentAsync(incident.Id)).ExceptionalClearance);
        await using var db = CreateDb();
        Assert.NotNull((await db.Cases.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == caseId)).PendingClosureRequest);
    }

    [Fact]
    public async Task Closing_as_cleared_exceptionally_is_refused_with_nothing_changed_when_the_incident_is_voided()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        await using (var db = CreateDb())
        {
            var tracked = await db.Incidents.SingleAsync(i => i.Id == incident.Id);
            tracked.Void("Duplicate report", new Modules.Records.Domain.Common.Implementations.UserModificationContext(Sergeant), TimeSpan.FromMinutes(10));
            await db.SaveChangesAsync();
        }

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedExceptionally, "Declined.", Declined)));
        Assert.Equal("record.voided", ex.Code);

        // Nor is a request for it accepted, which no approver could approve.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedExceptionally, "Declined.", Declined)));
        Assert.Equal("record.voided", ex.Code);

        await using var check = CreateDb();
        var unchanged = await check.Cases.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == caseId);
        Assert.NotEqual(CaseStatus.Closed, unchanged.Status);
        Assert.Null(unchanged.PendingClosureRequest);
    }

    [Fact]
    public async Task The_requested_clearance_is_shown_to_the_approver()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedExceptionally, "The victim refused to testify.", Declined with { Code = "D" }));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var pending = (await Send(new Modules.Records.Application.Cases.Queries.GetCaseByIncident.GetCaseByIncidentQuery(incident.RecordNumber)))!.Approval!.Pending!;
        Assert.Equal(("D", ClearedOn), (pending.ExceptionalClearanceCode, pending.ExceptionalClearanceDate));
        Assert.StartsWith("D = Victim Refused", pending.ExceptionalClearanceLabel);
    }

    [Fact]
    public async Task Reopening_the_case_leaves_the_incident_cleared()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedExceptionally, "Declined by the DA.", Declined));

        await Send(new ReopenCaseCommand(caseId, "New witness came forward."));

        Assert.Equal("B", (await IncidentAsync(incident.Id)).ExceptionalClearance);
    }
}
