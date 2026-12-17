using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.ApproveCaseClosure;
using Modules.Records.Application.Cases.Commands.AssessCaseSolvability;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.AssignCaseTask;
using Modules.Records.Application.Cases.Commands.CancelCaseTask;
using Modules.Records.Application.Cases.Commands.ChangeCaseStatus;
using Modules.Records.Application.Cases.Commands.ChangeCaseTask;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.CompleteCaseTask;
using Modules.Records.Application.Cases.Commands.DiscardCaseFiling;
using Modules.Records.Application.Cases.Commands.DiscloseToProsecutor;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.FileCase;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Commands.RecordFilingDecision;
using Modules.Records.Application.Cases.Commands.ReopenCase;
using Modules.Records.Application.Cases.Commands.RequestCaseClosure;
using Modules.Records.Application.Cases.Commands.RequestCaseSuspension;
using Modules.Records.Application.Cases.Commands.ReturnCaseClosure;
using Modules.Records.Application.Cases.Commands.ScreenInCase;
using Modules.Records.Application.Cases.Commands.ScreenOutCase;
using Modules.Records.Application.Cases.Commands.SetFilingCaseNumber;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Commands.StrikeCaseActivity;
using Modules.Records.Application.Cases.Commands.SuspendCase;
using Modules.Records.Application.Cases.Commands.UnassignCase;
using Modules.Records.Application.Cases.Commands.UpdateCaseFiling;
using Modules.Records.Application.Cases.Commands.WithdrawCaseClosureRequest;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Cases.Queries.GetCaseAssignees;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.Cases.Queries.GetCaseload;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Cases.Queries.GetCasesPage;
using Modules.Records.Application.Cases.Queries.GetMyCaseTasks;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// Cases over HTTP (roadmap 1.25 slice D): the follow-up investigation on an incident. The queues and their counts, the
/// caseload and task lists, a case by its own id or by its incident's record number, opening one, and every step the
/// case page takes: assignment, status, suspension and closure (in one step or through a supervisor's approval),
/// screening, solvability, the activity log, tasks, and filings with the prosecutor, including the filing packet. Each
/// endpoint sends the MediatR request the classic case page sent (it and <c>CaseService</c> are gone), so permissions, the
/// investigator-or-supervisor rules, the agency's approval and screening settings, the demo quota and the rate limits
/// are the server's. The tenant query filters decide what exists: another agency's case, task, activity entry or
/// filing is a 404.
/// </summary>
/// <remarks>
/// <para>A case is addressed by its own id. A route keyed by a task, an activity entry or a filing carries that item's id,
/// as its command is keyed, so neither the body nor a parent id chooses the record. A case follows its incident: it is
/// in the incident's agency, and opening one needs the incident to be visible to the caller.</para>
/// <para>Cases have no edit lock. A change to a case answers the case read back (200), or 204 for a role that may make
/// the change but not read cases; a route that creates an item under a case (an activity entry, a task, a filing)
/// answers 201 with its id. Changes keyed by a task, an activity entry or a filing answer 204, or what their command
/// returns (a disclosure's number, the packet).</para>
/// <para>Suspending and closing in one step is for a supervisor, or for the primary investigator where the agency lets
/// investigators approve their own: anyone else asks for approval (<c>request-suspension</c>, <c>request-closure</c>),
/// which a supervisor approves or returns. The page offers whichever applies; here each is its own route, and the
/// server refuses the one that does not (403).</para>
/// <para>Times are instants with their offset (<c>2026-11-20T14:30:00-06:00</c>), stored in UTC; due dates and the
/// clearance date are agency dates (<c>2026-11-30</c>).</para>
/// <para>For a reader who cannot read arrests, what the case knows of them (an arrest on the incident, time in custody,
/// the filing form's arrests) is withheld as null, never "none"; the filing form's defendants likewise without
/// <c>name.read</c>.</para>
/// <para>Printing a case report and exporting the queues are the output routes' (<c>OutputApiEndpoints</c>).</para>
/// </remarks>
public static class CaseApiEndpoints
{
    public static RouteGroupBuilder MapCaseApi(this RouteGroupBuilder api)
    {
        var cases = api.MapGroup("/cases").WithTags("Cases");

        cases.MapGet("/", ListAsync).Produces<PagedResult<CaseListItemDto>>()
            .WithSummary("One page of a case queue, in the queue's order, as on the Cases page")
            .WithDescription(QueueNumbers + " Filters that carry no typed text only. To search by incident number or summary, POST /cases/search: "
                + "typed search text never travels in a URL, which proxies, browser history and the audit trail keep.");
        cases.MapPost("/search", SearchAsync).Produces<PagedResult<CaseListItemDto>>()
            .WithSummary("One page of a case queue, searched by incident number or summary")
            .WithDescription(QueueNumbers + " The list's filters, with the typed search, in the body (with the antiforgery token) rather than the URL.");
        cases.MapGet("/counts", CountsAsync).Produces<CaseQueueCountsDto>()
            .WithSummary("How many cases each queue holds, as the Cases page's tabs show")
            .WithDescription("toFileInCustodyOverdue is null when your roles cannot read arrests.");
        cases.MapGet("/caseload", CaseloadAsync).Produces<IReadOnlyList<CaseloadRowDto>>()
            .WithSummary("Each investigator's open cases, for a supervisor (case.supervise)");
        cases.MapGet("/assignees", AssigneesAsync).Produces<IReadOnlyList<CaseAssigneeDto>>()
            .WithSummary("The users who can hold cases and tasks in the agency");
        cases.MapGet("/my-tasks", MyTasksAsync).Produces<IReadOnlyList<CaseTaskListItemDto>>()
            .WithSummary("Your open tasks, on any case (up to 500)");

        cases.MapGet("/{caseId:guid}", GetAsync).Produces<CaseDetailDto>()
            .WithSummary("One case: its summary, history, activity log, tasks, screening, solvability and approval state")
            .WithDescription("incidentHasLinkedArrest is null when your roles cannot read arrests.");

        cases.MapPost("/{caseId:guid}/assign", AssignAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Assign the case to an investigator, optionally in a unit (case.supervise)");
        cases.MapPost("/{caseId:guid}/unassign", UnassignAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Return the case to the unassigned queue, with the reason (case.supervise)");
        cases.MapPost("/{caseId:guid}/status", ChangeStatusAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Move a worked case between Active and its pending statuses")
            .WithDescription("status is Active, PendingLab, PendingWarrant or PendingProsecution, by name. Suspend, close and reopen "
                + "have their own routes.");
        cases.MapPost("/{caseId:guid}/suspend", SuspendAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Suspend the case in one step")
            .WithDescription("For a supervisor, or the primary investigator where the agency lets investigators approve their own; "
                + "anyone else is refused (403) and asks with request-suspension.");
        cases.MapPost("/{caseId:guid}/request-suspension", RequestSuspensionAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Ask a supervisor to approve suspending the case");
        cases.MapPost("/{caseId:guid}/close", CloseAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Close the case in one step, with its disposition")
            .WithDescription("For a supervisor, or the primary investigator where the agency lets investigators approve their own; "
                + "anyone else is refused (403) and asks with request-closure. The ClearedExceptionally disposition needs "
                + "exceptionalClearance, and closing a case clears its incident (incident.clear).");
        cases.MapPost("/{caseId:guid}/request-closure", RequestClosureAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Ask a supervisor to approve closing the case, with its disposition");
        cases.MapPost("/{caseId:guid}/approve-closure", ApproveClosureAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Approve the suspension or closure request waiting on the case (case.supervise)")
            .WithDescription("Names the request approved (requestId, as read in approval.pending.id). A 409 concurrency when another request is waiting now.");
        cases.MapPost("/{caseId:guid}/return-closure", ReturnClosureAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Return the waiting request to the investigator, with a note (case.supervise)")
            .WithDescription("Names the request returned (requestId, as read in approval.pending.id). A 409 concurrency when another request is waiting now.");
        cases.MapPost("/{caseId:guid}/withdraw-closure-request", WithdrawClosureRequestAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw your waiting suspension or closure request");
        cases.MapPost("/{caseId:guid}/reopen", ReopenAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Reopen a suspended or closed case, with the reason (case.supervise)");
        cases.MapPost("/{caseId:guid}/screen-in", ScreenInAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Screen the case in for follow-up, to a unit and optionally an investigator (case.supervise)");
        cases.MapPost("/{caseId:guid}/screen-out", ScreenOutAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Screen the case out: not assigned for follow-up (case.supervise)");
        cases.MapPost("/{caseId:guid}/solvability", AssessSolvabilityAsync).Produces<CaseDetailDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record which solvability factors are present");

        cases.MapPost("/{caseId:guid}/activity", LogActivityAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Log an entry in the case's activity log")
            .WithDescription("For the primary investigator or a supervisor. 201 with the entry's id; GET the case to read it.");
        cases.MapPost("/{caseId:guid}/tasks", AssignTaskAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Assign a task on the case")
            .WithDescription("201 with the task's id; GET the case to read it.");
        cases.MapGet("/{caseId:guid}/filings", ListFilingsAsync).Produces<CaseFilingsDto>()
            .WithSummary("The case's filings with the prosecutor, what each has not received yet, and the choices the filing forms offer")
            .WithDescription("defendants is null when your roles cannot read names, and arrests when they cannot read arrests.");
        cases.MapPost("/{caseId:guid}/filings", StartFilingAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Start a filing with the prosecutor, as a draft")
            .WithDescription("201 with the filing's id; GET the case's filings to read it.");

        var tasks = api.MapGroup("/case-tasks").WithTags("Cases");
        tasks.MapPut("/{taskId:guid}", ChangeTaskAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Give an open task to another assignee or a new due date");
        tasks.MapPost("/{taskId:guid}/complete", CompleteTaskAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Complete a task, logging the work in the case's activity log")
            .WithDescription("201 with the activity entry's id.");
        tasks.MapPost("/{taskId:guid}/cancel", CancelTaskAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Cancel an open task, with the reason");

        api.MapPost("/case-activities/{activityId:guid}/strike", StrikeActivityAsync).WithTags("Cases").Produces(StatusCodes.Status204NoContent)
            .WithSummary("Strike an activity-log entry, with the reason: it stays in the log, marked struck");

        var filings = api.MapGroup("/filings").WithTags("Cases");
        filings.MapPut("/{filingId:guid}", UpdateFilingAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace a draft filing's defendant, arrest, office, custody status, charges and checklist");
        filings.MapDelete("/{filingId:guid}", DiscardFilingAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Discard a draft filing");
        filings.MapPost("/{filingId:guid}/file", FileAsync).Produces<FilingDisclosureResponse>()
            .WithSummary("Send the filing to the prosecutor: its first disclosure");
        filings.MapPost("/{filingId:guid}/disclose", DiscloseAsync).Produces<FilingDisclosureResponse>()
            .WithSummary("Send the prosecutor what the filing has not disclosed yet: a further disclosure");
        filings.MapPost("/{filingId:guid}/decision", RecordDecisionAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record the prosecutor's decision on the filing");
        filings.MapPost("/{filingId:guid}/case-number", SetCaseNumberAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record or clear the prosecutor's own number for the filing");
        filings.MapPost("/{filingId:guid}/packet", ExportPacketAsync).Produces<FilingPacket>()
            .WithSummary("Export the filing packet: what a disclosure sent the prosecutor, or a draft's preview")
            .WithDescription("Each export is logged on the filing. With disclosureNumber, the packet as that disclosure sent it; "
                + "without, on a draft, a preview of what filing would send.");

        api.MapGet("/incidents/by-number/{recordNumber:long}/case", GetByIncidentAsync).WithTags("Cases").Produces<CaseDetailDto>()
            .WithSummary("The case on an incident, by the incident's record number (the number in the case page's address)")
            .WithDescription("404 when the incident has no case, or you cannot see it.");
        api.MapPost("/incidents/{id:guid}/case", OpenAsync).WithTags("Cases").Produces<CaseDetailDto>(StatusCodes.Status201Created)
            .WithSummary("Open the case on an incident (case.supervise), which then waits in the unassigned queue")
            .WithDescription("For an incident opened before case management, or in an agency that opens cases by hand. Answers the "
                + "existing case when the incident already has one. 201 with the case; or with only { id } when your roles may open "
                + "cases but not read them.");

        return cases;
    }

    /// <summary>The queues by number, as <c>CaseQueue</c> numbers them and the cases export already takes them.</summary>
    private const string QueueNumbers = "queue is the Cases page's queue by number (default 2): 0 Mine, 1 Unassigned, 2 Open, 3 Stalled, "
        + "4 Overdue, 5 Suspended, 6 Closed, 7 All, 8 Screening, 9 Approvals, 10 Filing.";

    private static Task<PagedResult<CaseListItemDto>> ListAsync([AsParameters] CaseListParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetCasesPageQuery(
            parameters.Queue ?? CaseQueue.Open, parameters.InvestigatorUserId, null,
            parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static Task<PagedResult<CaseListItemDto>> SearchAsync(CaseSearchRequest request, ISender sender, CancellationToken ct) =>
        sender.Send(new GetCasesPageQuery(
            request.Queue ?? CaseQueue.Open, request.InvestigatorUserId, string.IsNullOrWhiteSpace(request.Search) ? null : request.Search,
            request.Page ?? 1, request.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static Task<CaseQueueCountsDto> CountsAsync(ISender sender, CancellationToken ct) => sender.Send(new GetCaseQueueCountsQuery(), ct);

    private static Task<IReadOnlyList<CaseloadRowDto>> CaseloadAsync(ISender sender, CancellationToken ct) => sender.Send(new GetCaseloadQuery(), ct);

    private static Task<IReadOnlyList<CaseAssigneeDto>> AssigneesAsync(ISender sender, CancellationToken ct) => sender.Send(new GetCaseAssigneesQuery(), ct);

    private static Task<IReadOnlyList<CaseTaskListItemDto>> MyTasksAsync(ISender sender, CancellationToken ct) => sender.Send(new GetMyCaseTasksQuery(), ct);

    private static async Task<IResult> GetAsync(Guid caseId, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCaseByIdQuery(caseId), ct) is { } found ? TypedResults.Ok(found) : ApiProblems.NotFound("case");

    private static async Task<IResult> GetByIncidentAsync(long recordNumber, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCaseByIncidentQuery(recordNumber), ct) is { } found ? TypedResults.Ok(found) : ApiProblems.NotFound("case");

    private static async Task<IResult> OpenAsync(Guid id, ISender sender, CancellationToken ct)
    {
        var caseId = await sender.Send(new OpenCaseCommand(id), ct);

        // The case is open: whatever the read-back says, answer 201 so a client does not ask twice.
        var opened = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetCaseByIdQuery(caseId), ct));
        var location = $"{ApiRoutes.V1}/cases/{caseId}";
        return opened is null ? TypedResults.Created(location, new CreatedItemResponse(caseId)) : TypedResults.Created(location, opened);
    }

    private static Task<IResult> AssignAsync(Guid caseId, AssignCaseRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new AssignCaseCommand(caseId, request.InvestigatorUserId ?? Guid.Empty, request.UnitId, request.Reason), caseId, sender, ct);

    private static Task<IResult> UnassignAsync(Guid caseId, ReasonRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new UnassignCaseCommand(caseId, request.Reason ?? string.Empty), caseId, sender, ct);

    // A status left out is Unassigned, which the validator refuses as not a working status (400 on Status).
    private static Task<IResult> ChangeStatusAsync(Guid caseId, ChangeCaseStatusRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new ChangeCaseStatusCommand(caseId, request.Status ?? default, request.Reason), caseId, sender, ct);

    private static Task<IResult> SuspendAsync(Guid caseId, SuspendCaseRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new SuspendCaseCommand(caseId, request.SuspensionReason ?? string.Empty, request.Reason ?? string.Empty), caseId, sender, ct);

    private static Task<IResult> RequestSuspensionAsync(Guid caseId, SuspendCaseRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new RequestCaseSuspensionCommand(caseId, request.SuspensionReason ?? string.Empty, request.Reason ?? string.Empty), caseId, sender, ct);

    private static Task<IResult> CloseAsync(Guid caseId, CloseCaseRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new CloseCaseCommand(caseId, request.Disposition ?? string.Empty, request.Reason ?? string.Empty, request.ExceptionalClearance),
            caseId, sender, ct);

    private static Task<IResult> RequestClosureAsync(Guid caseId, CloseCaseRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new RequestCaseClosureCommand(caseId, request.Disposition ?? string.Empty, request.Reason ?? string.Empty, request.ExceptionalClearance),
            caseId, sender, ct);

    // The request decided is named, never assumed (the conductor's ruling): an id left out reads as empty and is a 400.
    private static Task<IResult> ApproveClosureAsync(Guid caseId, ClosureDecisionRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new ApproveCaseClosureCommand(caseId, request.Note, request.RequestId), caseId, sender, ct);

    private static Task<IResult> ReturnClosureAsync(Guid caseId, ClosureDecisionRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new ReturnCaseClosureCommand(caseId, request.Note ?? string.Empty, request.RequestId), caseId, sender, ct);

    private static Task<IResult> WithdrawClosureRequestAsync(Guid caseId, ISender sender, CancellationToken ct) =>
        ChangeAsync(new WithdrawCaseClosureRequestCommand(caseId), caseId, sender, ct);

    private static Task<IResult> ReopenAsync(Guid caseId, ReasonRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new ReopenCaseCommand(caseId, request.Reason ?? string.Empty), caseId, sender, ct);

    private static Task<IResult> ScreenInAsync(Guid caseId, ScreenInCaseRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new ScreenInCaseCommand(caseId, request.UnitId, request.InvestigatorUserId, request.Reason), caseId, sender, ct);

    private static Task<IResult> ScreenOutAsync(Guid caseId, ScreenOutCaseRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new ScreenOutCaseCommand(caseId, request.DeclineReason ?? string.Empty, request.Explanation ?? string.Empty,
            string.IsNullOrWhiteSpace(request.VictimNotifiedBy) ? null : request.VictimNotifiedBy), caseId, sender, ct);

    private static Task<IResult> AssessSolvabilityAsync(Guid caseId, AssessCaseSolvabilityRequest request, ISender sender, CancellationToken ct) =>
        ChangeAsync(new AssessCaseSolvabilityCommand(caseId, request.PresentFactors ?? []), caseId, sender, ct);

    /// <summary>A change to the case, then the case read back (204 for a role that may change cases but not read them).</summary>
    private static async Task<IResult> ChangeAsync(IBaseRequest command, Guid caseId, ISender sender, CancellationToken ct)
    {
        await sender.Send(command, ct);
        return await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetCaseByIdQuery(caseId), ct)) is { } changed
            ? TypedResults.Ok(changed)
            : TypedResults.NoContent();
    }

    private static async Task<IResult> LogActivityAsync(Guid caseId, LogCaseActivityRequest request, ISender sender, CancellationToken ct) =>
        Created(await sender.Send(new LogCaseActivityCommand(
            caseId, request.TypeCode ?? string.Empty, request.PerformedAt?.UtcDateTime ?? default, request.Summary ?? string.Empty, request.NarrativeId), ct),
            $"{ApiRoutes.V1}/cases/{caseId}");

    private static async Task<IResult> AssignTaskAsync(Guid caseId, AssignCaseTaskRequest request, ISender sender, CancellationToken ct) =>
        Created(await sender.Send(new AssignCaseTaskCommand(
            caseId, request.TypeCode ?? string.Empty, request.Instructions ?? string.Empty, request.AssigneeUserId ?? Guid.Empty,
            request.DueOn ?? default), ct),
            $"{ApiRoutes.V1}/cases/{caseId}");

    private static async Task<IResult> ListFilingsAsync(Guid caseId, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCaseFilingsQuery(caseId), ct) is { } found ? TypedResults.Ok(found) : ApiProblems.NotFound("case");

    private static async Task<IResult> StartFilingAsync(Guid caseId, StartCaseFilingRequest request, ISender sender, CancellationToken ct) =>
        Created(await sender.Send(new StartCaseFilingCommand(
            caseId, request.DefendantNameId ?? Guid.Empty, request.ArrestId, request.ProsecutorOfficeId ?? Guid.Empty,
            request.CustodyStatus ?? string.Empty, request.Charges ?? [], request.RefilesFilingId), ct),
            $"{ApiRoutes.V1}/cases/{caseId}/filings");

    private static Task<IResult> ChangeTaskAsync(Guid taskId, ChangeCaseTaskRequest request, ISender sender, CancellationToken ct) =>
        SendAsync(new ChangeCaseTaskCommand(taskId, request.AssigneeUserId ?? Guid.Empty, request.DueOn ?? default), sender, ct);

    private static async Task<IResult> CompleteTaskAsync(Guid taskId, CompleteCaseTaskRequest request, ISender sender, CancellationToken ct) =>
        Created(await sender.Send(new CompleteCaseTaskCommand(
            taskId, request.PerformedAt?.UtcDateTime ?? default, request.Summary ?? string.Empty, request.NarrativeId), ct), null);

    private static Task<IResult> CancelTaskAsync(Guid taskId, ReasonRequest request, ISender sender, CancellationToken ct) =>
        SendAsync(new CancelCaseTaskCommand(taskId, request.Reason ?? string.Empty), sender, ct);

    private static Task<IResult> StrikeActivityAsync(Guid activityId, ReasonRequest request, ISender sender, CancellationToken ct) =>
        SendAsync(new StrikeCaseActivityCommand(activityId, request.Reason ?? string.Empty), sender, ct);

    private static Task<IResult> UpdateFilingAsync(Guid filingId, UpdateCaseFilingRequest request, ISender sender, CancellationToken ct) =>
        SendAsync(new UpdateCaseFilingCommand(
            filingId, request.DefendantNameId ?? Guid.Empty, request.ArrestId, request.ProsecutorOfficeId ?? Guid.Empty,
            request.CustodyStatus ?? string.Empty, request.Charges ?? [], request.Checklist), sender, ct);

    private static Task<IResult> DiscardFilingAsync(Guid filingId, ISender sender, CancellationToken ct) =>
        SendAsync(new DiscardCaseFilingCommand(filingId), sender, ct);

    private static async Task<FilingDisclosureResponse> FileAsync(Guid filingId, FileCaseRequest request, ISender sender, CancellationToken ct) =>
        new(await sender.Send(new FileCaseCommand(filingId, request.Method ?? string.Empty, request.Certified, request.ProsecutorCaseNumber), ct));

    private static async Task<FilingDisclosureResponse> DiscloseAsync(Guid filingId, DiscloseToProsecutorRequest request, ISender sender, CancellationToken ct) =>
        new(await sender.Send(new DiscloseToProsecutorCommand(filingId, request.Certified), ct));

    private static Task<IResult> RecordDecisionAsync(Guid filingId, RecordFilingDecisionRequest request, ISender sender, CancellationToken ct) =>
        SendAsync(new RecordFilingDecisionCommand(
            filingId, request.Decision ?? string.Empty, request.DeclineReason, request.Note, request.ProsecutorCaseNumber,
            request.AcceptedCharges, request.TaskTypeCode, request.TaskDueOn), sender, ct);

    private static Task<IResult> SetCaseNumberAsync(Guid filingId, FilingCaseNumberRequest request, ISender sender, CancellationToken ct) =>
        SendAsync(new SetFilingCaseNumberCommand(filingId, request.ProsecutorCaseNumber), sender, ct);

    private static Task<FilingPacket> ExportPacketAsync(Guid filingId, FilingPacketRequest request, ISender sender, CancellationToken ct) =>
        sender.Send(new ExportFilingPacketCommand(filingId, request.DisclosureNumber), ct);

    private static async Task<IResult> SendAsync(IRequest command, ISender sender, CancellationToken ct)
    {
        await sender.Send(command, ct);
        return TypedResults.NoContent();
    }

    private static IResult Created(Guid id, string? location) => TypedResults.Created(location, new CreatedItemResponse(id));
}
