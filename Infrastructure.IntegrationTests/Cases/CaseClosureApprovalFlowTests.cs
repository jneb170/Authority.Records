using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Cases.Commands.ApproveCaseClosure;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.RequestCaseClosure;
using Modules.Records.Application.Cases.Commands.RequestCaseSuspension;
using Modules.Records.Application.Cases.Commands.ReturnCaseClosure;
using Modules.Records.Application.Cases.Commands.SuspendCase;
using Modules.Records.Application.Cases.Commands.WithdrawCaseClosureRequest;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>Step 3 of case management: the investigator asks to suspend or close, a supervisor approves or returns.</summary>
public sealed partial class CaseManagementFlowTests
{
    private static readonly Guid SecondSergeant = Guid.NewGuid();

    private async Task<(Incident Incident, Guid CaseId)> AssignedToDetectiveAAsync()
    {
        var incident = await CreateOpenIncidentAsync();
        var caseId = await CaseIdAsync(incident.Id);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(caseId, DetectiveA, null, null));
        return (incident, caseId);
    }

    [Fact]
    public async Task Detective_asks_to_suspend_and_the_sergeant_approves()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();

        // Without self-approval the detective can't suspend their own case in one step.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SuspendCaseCommand(caseId, CaseDispositions.LeadsExhausted, "Canvass negative.")));

        await Send(new RequestCaseSuspensionCommand(caseId, CaseDispositions.LeadsExhausted, "Canvass and pawn checks negative."));

        var mine = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Mine)));
        Assert.True(mine.AwaitingApproval);
        Assert.Equal(nameof(CaseStatus.Active), mine.Status);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var waiting = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Approvals)));
        Assert.Equal((CaseClosureRequests.Suspend, CaseDispositions.LeadsExhausted, DetectiveA),
            (waiting.PendingRequestKind, waiting.PendingRequestDisposition, waiting.PendingRequestedByUserId));
        Assert.Equal(1, (await Send(new GetCaseQueueCountsQuery())).AwaitingApproval);

        var detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        Assert.Equal("Canvass and pawn checks negative.", detail.Approval!.Pending!.Reason);
        Assert.False(detail.Approval.SelfApprovalAllowed);

        await Send(new ApproveCaseClosureCommand(caseId, "Agreed, send the victim letter."));

        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Approvals)));
        var suspended = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Suspended)));
        Assert.Equal((CaseDispositions.LeadsExhausted, DetectiveA), (suspended.Disposition, suspended.PrimaryInvestigatorUserId));
        Assert.False(suspended.AwaitingApproval);

        detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        Assert.Equal("Canvass and pawn checks negative.", detail.DispositionReason);
        Assert.Null(detail.Approval!.Pending);
        Assert.Contains(detail.History, h => h.Kind == "Approval" && h.Title == "Asked to suspend" && h.ByUserId == DetectiveA);
        Assert.Contains(detail.History, h => h.Kind == "Approval" && h.Title == "Suspension approved" && h.Reason == "Agreed, send the victim letter.");
        Assert.Equal(Sergeant, detail.History.First(h => h.Kind == "Status").ByUserId);

        // Codes reach the audit trail, not the reasons.
        await using var db = CreateDb();
        var audits = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.ActionType == "ClosureRequested" || a.ActionType == "ClosureRequestDecided")
            .ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.DoesNotContain(audits, a => a.Message.Contains("pawn"));
    }

    [Fact]
    public async Task Sergeant_returns_a_closure_request_and_the_detective_sees_why()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.Unfounded, "Victim recanted."));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new ReturnCaseClosureCommand(caseId, " ")));
        await Send(new ReturnCaseClosureCommand(caseId, "Get the recantation in a written statement first."));

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var mine = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Mine)));
        Assert.False(mine.AwaitingApproval);
        Assert.NotNull(mine.RequestReturnedAtUtc);
        Assert.Equal(1, (await Send(new GetCaseQueueCountsQuery())).MyReturnedRequests);

        var detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        Assert.Equal("Get the recantation in a written statement first.", detail.Approval!.Returned!.DecisionNote);
        Assert.Equal(nameof(CaseStatus.Active), detail.Summary.Status);

        // Asking again clears the returned note; withdrawing ends the request.
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.Unfounded, "Written recantation attached as supplement."));
        detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        Assert.Null(detail.Approval!.Returned);
        Assert.NotNull(detail.Approval.Pending);

        await Send(new WithdrawCaseClosureRequestCommand(caseId));
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Approvals)));
        detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        Assert.Contains(detail.History, h => h.Title == "Request for closure withdrawn");
    }

    [Fact]
    public async Task Only_the_investigator_asks_and_a_supervisor_on_the_case_cannot_approve_it()
    {
        var incident = await CreateOpenIncidentAsync();
        var caseId = await CaseIdAsync(incident.Id);
        _directory.Add(Sergeant, AgencyA);

        // The sergeant works the case themselves.
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(caseId, Sergeant, null, null));
        var ownCase = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.NonCriminal, "Civil dispute.")));
        Assert.Equal("case.approve.own-case", ownCase.Code);

        // Someone else can't ask on their behalf.
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RequestCaseClosureCommand(caseId, CaseDispositions.NonCriminal, "Civil dispute.")));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.NonCriminal, "Civil dispute."));
        var ownRequest = await Assert.ThrowsAsync<DomainException>(() => Send(new ApproveCaseClosureCommand(caseId)));
        Assert.Equal("case.approve.own-case", ownRequest.Code);

        // An investigator can't approve at all; a second sergeant can.
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ApproveCaseClosureCommand(caseId)));

        ActAs(SecondSergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ApproveCaseClosureCommand(caseId));
        Assert.Single(await Send(new GetCasesQuery(CaseQueue.Closed)));
    }

    [Fact]
    public async Task Small_agency_with_self_approval_lets_the_investigator_close_in_one_step()
    {
        var (_, caseId) = await AssignedToDetectiveAAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.CaseClosureApproval, CaseClosureApprovalModes.SelfApproval));
            await db.SaveChangesAsync();
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new CloseCaseCommand(caseId, CaseDispositions.NonCriminal, "Civil dispute over a fence line."));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var closed = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Closed)));
        Assert.Equal(CaseDispositions.NonCriminal, closed.Disposition);

        await using var check = CreateDb();
        var request = Assert.Single((await check.Cases.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == caseId)).ClosureRequests);
        Assert.Equal((CaseClosureRequests.Approved, DetectiveA), (request.Outcome, request.DecidedByUserId));
    }

    [Fact]
    public async Task Rebuild_reproduces_the_waiting_and_returned_requests()
    {
        var (_, waiting) = await AssignedToDetectiveAAsync();
        var (_, returned) = await AssignedToDetectiveAAsync();

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new RequestCaseSuspensionCommand(waiting, CaseDispositions.VictimUnreachable, "Three calls, letter sent."));
        await Send(new RequestCaseSuspensionCommand(returned, CaseDispositions.LeadsExhausted, "No leads."));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ReturnCaseClosureCommand(returned, "Check the pawn database."));

        var before = (await Send(new GetCasesQuery(CaseQueue.All))).OrderBy(r => r.Id).ToList();

        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());

        var after = (await Send(new GetCasesQuery(CaseQueue.All))).OrderBy(r => r.Id).ToList();
        static object Key(Modules.Records.Application.DTOs.CaseListItemDto r) =>
            (r.Id, r.PendingRequestKind, r.PendingRequestDisposition, r.PendingRequestedAtUtc, r.PendingRequestedByUserId, r.RequestReturnedAtUtc);
        Assert.Equal(before.Select(Key), after.Select(Key));
        Assert.True(after.Single(r => r.Id == waiting).AwaitingApproval);
        Assert.NotNull(after.Single(r => r.Id == returned).RequestReturnedAtUtc);
    }
}
