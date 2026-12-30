using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Incidents.Commands.StartReport;
using Modules.Records.Application.Incidents.Officers;
using System.Security.Claims;
using MediatR;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges.Queries.GetChargesByIncident;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.ArchiveIncident;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.RenewIncidentLock;
using Modules.Records.Application.Incidents.Commands.ReopenIncident;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Application.Incidents.Queries.GetIncidentActions;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Incidents.Queries.GetIncidentReadiness;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Incidents.Queries.SearchIncidents;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// Incidents over HTTP: list and search, read, create, edit under the record lock, the lifecycle (open, close,
/// archive, void, reopen), delete and restore, the readiness and possible-duplicate checks, and narratives. Each endpoint
/// sends the MediatR request the incident pages send (see <c>IncidentService</c> and <c>NarrativeService</c>), so
/// permissions, validation, the demo quota, lock ownership and lifecycle rules are the server's, not the
/// endpoint's. The tenant query filters decide what exists: another agency's incident is a 404.
/// </summary>
/// <remarks>
/// Editing follows the page: acquire the lock, save (renewing the lock while the edit takes longer than the agency's
/// lock timeout, 10 minutes by default), then release it. A save without the lock, or while another user holds it,
/// is a 409 that names the holder (and says whether the agency lets the caller take the lock over); a save refused
/// because the caller's own lock was taken over says who took it and why.
/// <para>A deleted incident opens, read-only, with <c>isDeleted</c> set, as on the incident page, only for a user who
/// may restore it (<c>incident.delete</c>); for anyone else it is a 404, like an id that does not exist, and so is
/// everything on it (roadmap 1.3, D30). Every change to the incident but restore is refused, and its narratives are
/// not edited (they may still be deleted or restored, by those who may see it).</para>
/// </remarks>
public static class IncidentApiEndpoints
{
    public static RouteGroupBuilder MapIncidentApi(this RouteGroupBuilder api)
    {
        var incidents = api.MapGroup("/incidents").WithTags("Incidents");

        incidents.MapGet("/", ListAsync)
            .WithSummary("One page of the agency's incidents, filtered and sorted as on the Incidents list");
        incidents.MapGet("/search", SearchAsync)
            .WithSummary("One page of the incidents whose record number, incident number, description, CFS or local number contain q, newest first")
            .WithDescription($"An empty q lists the agency's newest incidents; q is at most {SearchIncidentsQueryValidator.MaxTermLength} characters. pageSize defaults to {ListPaging.DefaultPageSize}; "
                + $"over {ListPaging.MaxPageSize} is a 400. Archived and voided reports are included unless excludeVoidedAndArchived is true, "
                + "as a picker that links an arrest or a citation sends; hiddenArchivedCount is always 0.");
        incidents.MapPost("/search", (IncidentSearchParameters? search, ISender sender, CancellationToken ct) => SearchAsync(search ?? new(), sender, ct))
            .WithSummary("The incident search, with the term in the body: what to send for anything a person typed")
            .WithDescription("The same search, limits and answer as GET /incidents/search. A POST so that what a person types (which may be the start of an SSN) "
                + "never travels in a URL, which proxy logs and browser history keep. Nothing is changed.");
        incidents.MapGet("/deleted", ListDeletedAsync)
            .WithSummary("One page of the agency's deleted incidents, filtered and sorted as the list, for finding one to restore");
        incidents.MapPost("/possible-duplicates", FindPossibleDuplicatesAsync)
            .WithSummary("Incidents that may be a report of the same call: the same CFS number, or the same location close in time")
            .WithDescription($"The check the incident pages run while a report is written (roadmap 2.7). Nothing is saved. "
                + $"At most {FindPossibleDuplicateIncidentsQuery.MaxResults} incidents, the closest first.");
        incidents.MapGet("/officer-choices", (ISender sender, CancellationToken ct) => sender.Send(new GetOfficerChoicesQuery(), ct))
            .Produces<IReadOnlyList<OfficerChoiceDto>>()
            .WithSummary("The agency's users a report can name as its officers, by name, with their badge or ID number")
            .WithDescription("For the officers of record (post-MVP item 1): active users of the agency, demo visitor accounts left out. "
                + "canReport is true for one who may be the reporting officer (they hold incident.write); anyone listed may assist. "
                + "You may always name yourself. Needs incident.write.");
        incidents.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<IncidentDto>()
            .WithSummary("One incident. A deleted incident opens, read-only with isDeleted set, only for those who may restore it");
        incidents.MapGet("/by-number/{recordNumber:long}", GetByRecordNumberAsync).Produces<IncidentDto>()
            .WithSummary("One incident, by its record number (the number in the incident pages' addresses)");
        incidents.MapPost("/", CreateAsync).Produces<IncidentDto>(StatusCodes.Status201Created)
            .WithSummary("Create a draft incident")
            .WithDescription("201 with the record; or with only { recordNumber } when your roles may create but not read it.");
        incidents.MapPost("/start", StartAsync).Produces<StartReportResponse>(StatusCodes.Status201Created).Produces<StartReportResponse>()
            .WithMetadata(new RequestSizeLimitAttribute(StartReportBodyBytes))
            .WithSummary("Save a whole new draft report at once: the report, its place, people, charges, property, vehicles, state answers and narrative, all or nothing")
            .WithDescription("Each part passes the permission, field rules and duplicate check of its own request, and a refusal names the part "
                + "it came from (part: report, place, people[1], charges, property[0], vehicles[0], offenses[0], offenders[0], victims[0], familyViolence, "
                + "filledAnswers[0], narrative; a field as People[1].New.LastOrBusinessName) and saves nothing. "
                + "Every duplicate question comes at once, as a 409 report.possible-duplicates; send the request again with the answers. "
                + "The same request sent again (the same startKey) is a 200 with the saved report; sent again with something added it is a 409 "
                + "report.already-started with incidentId and recordNumber. A demo account that has too few records left for the whole "
                + $"request is a 429 before anything is saved. At most {StartReportCommand.MaxPeople} people and organizations, "
                + $"{StartReportCommand.MaxCharges} charges, {StartReportCommand.MaxItems} property items, {StartReportCommand.MaxVehicles} vehicles and a body of "
                + $"{StartReportBodyBytes / (1024 * 1024)} MB. Needs incident.write, and for each part what its own request needs.");
        incidents.MapPut("/{id:guid}", SaveAsync).Produces<IncidentDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save the incident's fields and charge links (requires the lock)")
            .WithDescription("incidentNum must be the number the incident has: a different one is refused (422 incident.number.read-only); POST /incidents/{id}/correct-number changes it.");
        incidents.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete the incident (it can be restored)");
        incidents.MapPost("/{id:guid}/restore", RestoreAsync).Produces<IncidentDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Restore a deleted incident");

        incidents.MapGet("/{id:guid}/actions", GetActionsAsync).Produces<IncidentActionsDto>()
            .WithSummary("What you may do with the incident now: each lifecycle and review action, allowed or with the refusal its command would give")
            .WithDescription("Each action is { allowed, code, reason }, asked of the action's own command without saving. The code is the one "
                + "the command would refuse with (record.locked, incident.review.required, forbidden...), action.no-change where it would change "
                + "nothing, or record.deleted for a deleted incident's actions other than restore. A deleted incident's actions are 404 for a caller "
                + "who may not see deleted incidents (incident.delete), as the incident is. Read it with the incident and after each change.");
        incidents.MapGet("/{id:guid}/readiness", GetReadinessAsync)
            .WithSummary("What the incident still needs before it can be opened or closed, under the agency's required-fields setting");
        incidents.MapGet("/{id:guid}/family-violence", GetFamilyViolenceAsync).Produces<FamilyViolenceDto>()
            .WithSummary("The incident's family violence section: the notice to each victim, their injuries, the emergency order, and what is still owed")
            .WithDescription("It names nobody: a victim is the involvementId that GET /incidents/{id}/persons gives, with the name for whoever may see it. "
                + "signaled says that the report shows signs of family violence, so the section is put to the officer; it can be answered "
                + "without one. choices holds the answers each question takes. asksByStateLaw says whether the foster home and the military are "
                + "asked, asksLethality whether the agency records lethality assessments. points are what is still owed (missing, due, past) and what "
                + "follows from what is recorded (note): nothing is refused for one. law cites the agency's own state's law, and only where it is "
                + "on file. Times are the clock in the incident's own zone (timeZoneId) with its instant.");
        incidents.MapGet("/family-violence/for-entry", (ISender sender, CancellationToken ct) => sender.Send(new GetFamilyViolenceForEntryQuery(), ct))
            .Produces<FamilyViolenceForEntryDto>()
            .WithSummary("What the family violence section asks on a report that is not saved yet")
            .WithDescription("Needs incident.write. For the page that enters a new report and sends the section as familyViolence of POST /incidents/start. "
                + "choices, asksByStateLaw, asksLethality and law are as in GET /incidents/{id}/family-violence, by today's date and the agency's own state. "
                + "signRelationships are the relationships of a victim to an offender that put the section to the officer. Nothing here is an answer.");
        incidents.MapPut("/{id:guid}/family-violence", SaveFamilyViolenceAsync).Produces<FamilyViolenceDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save the incident's family violence section (requires the lock)")
            .WithDescription("Part of what the report says, so it takes the lock, and an approved report an amendment, as the NIBRS section does. Every field is "
                + "sent, and one left out is cleared; no answer clears the section. The answer is what Texas's family violence indicator is derived "
                + "from. A victim is the entry of a person on the incident, in any role but Suspect or Arrestee; another is a 400 on victims[0].involvementId. "
                + "A field that is refused is a 400 on that field, a victim's as victims[0].noticeGivenAt. A time that happens twice or never "
                + "when the clocks change is a 400 on its field, answered with its choice. Another save in between is a 409. Needs incident.write.");
        incidents.MapPost("/{id:guid}/open", OpenAsync).Produces<IncidentDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Open a draft incident");
        incidents.MapPost("/{id:guid}/close", CloseAsync).Produces<IncidentDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Close the incident")
            .WithDescription("Refused (422) while the incident's arrests or citations are not ready, as on the page; there is no override.");
        incidents.MapPost("/{id:guid}/archive", ArchiveAsync).Produces<IncidentDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Archive a closed incident");
        incidents.MapPost("/{id:guid}/void", VoidAsync).Produces<IncidentDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Void the incident, with the reason");
        incidents.MapPost("/{id:guid}/reopen", ReopenAsync).Produces<IncidentDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Reopen a closed incident, with the reason");
        incidents.MapPost("/{id:guid}/correct-number", CorrectNumberAsync).Produces<IncidentDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Correct the incident number, with the reason (needs incident.correct-number)")
            .WithDescription("The number is read only on every save after the incident is created; this is the one way to change it. "
                + "The number is trimmed and put in capitals, and must be one NIBRS can report (A to Z, 0 to 9 and hyphens, at most 12 "
                + "characters) that no other incident of the agency has (incident.number.taken). Refused on a deleted, voided or archived "
                + "incident, while it waits for review, and while another user holds its lock. The number it replaces and the reason are "
                + "kept on the incident (previousIncidentNum, numberCorrectionReason) and in the audit log.");

        // Supervisor review (roadmap 1.1). Each change answers with the review as it now stands, so a client has the
        // new pendingReviewId and what the caller may do next.
        incidents.MapGet("/{id:guid}/review", GetReviewAsync).Produces<IncidentReviewDto>()
            .WithSummary("The incident report's review: its state, history and what you may do now")
            .WithDescription("Return comments and approval notes are given only to the report's authors, those who submitted it and holders of incident.approve.");
        incidents.MapPost("/{id:guid}/review/submit", SubmitForReviewAsync).Produces<IncidentReviewDto>()
            .WithSummary("Submit the report for supervisor review")
            .WithDescription("Refused (422) while required fields are missing or a report narrative is being edited. approveNow approves in the same action, "
                + "only where the agency allows self-approval and only for someone who wrote the report.");
        incidents.MapPost("/{id:guid}/review/withdraw", WithdrawReviewAsync).Produces<IncidentReviewDto>()
            .WithSummary("Withdraw the pending submission (its creator or submitter only)");
        incidents.MapPost("/{id:guid}/review/approve", ApproveReviewAsync).Produces<IncidentReviewDto>()
            .WithSummary("Approve the pending submission reviewId; a draft is opened by it")
            .WithDescription("Needs incident.approve. Refused (422) for the report's authors unless the agency allows self-approval, for a reviewId that is no longer the pending one (incident.review.stale), "
                + "and with NIBRS errors where the agency blocks them.");
        incidents.MapPost("/{id:guid}/review/return", ReturnReviewAsync).Produces<IncidentReviewDto>()
            .WithSummary("Return the pending submission reviewId to its authors, with the comments they must address");
        // Amendments after approval (1.1 PR 3): an approved report's lock is taken with a reason, which opens the amendment.
        incidents.MapPost("/{id:guid}/amendments", StartAmendmentAsync).Produces<IncidentReviewDto>(StatusCodes.Status201Created)
            .WithSummary("Take the approved report for editing: acquire its lock and open an amendment with the reason")
            .WithDescription("201 with the review read back, which lists the amendment; the caller then holds the lock as after POST /lock. "
                + "Refused (422 incident.amendment.not-approved) on a report that is not approved, 409 while someone else holds the lock. "
                + "Use it wherever the review's actions.modifyNeedsAmendment is set. Not yet enforced: a plain POST /lock on an approved report still works.");
        // Reopen on request (1.1 PR 8): someone who wrote a closed report and may not reopen reports asks; a holder of
        // incident.reopen approves (which reopens it with the request's reason) or declines. POST /reopen stays.
        incidents.MapPost("/{id:guid}/reopen-request", RequestReopenAsync).Produces<IncidentReviewDto>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Ask for the closed report to be reopened, with the reason")
            .WithDescription("201 with the review read back, which lists the request (reopenRequests, pendingReopenRequestId). For one of the report's "
                + "writers (its creator or someone who changed it) who may not reopen reports: a holder of incident.reopen is refused "
                + "(422 incident.reopen-request.can-reopen) and reopens it with POST /reopen. One request waits at a time "
                + "(incident.reopen-request.pending); only a closed report is asked for (incident.reopen.not-closed).");
        incidents.MapPost("/{id:guid}/reopen-request/withdraw", WithdrawReopenRequestAsync).Produces<IncidentReviewDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw the pending request requestId to reopen the report (its requester only)");
        incidents.MapPost("/{id:guid}/reopen-request/approve", ApproveReopenRequestAsync).Produces<IncidentReviewDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Approve the pending request requestId: the report is reopened with its reason")
            .WithDescription("Needs incident.reopen. Never by the requester (incident.reopen-request.own). The reopen's rules apply: a 409 while someone "
                + "else is editing the report. Where incident reports need approval, the reopened report is approved again before it closes.");
        incidents.MapPost("/{id:guid}/reopen-request/decline", DeclineReopenRequestAsync).Produces<IncidentReviewDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Decline the pending request requestId, with the reason the requester is shown; the report stays closed")
            .WithDescription("Needs incident.reopen. Never by the requester. The reason is shown only to the requester and to holders of incident.reopen.");
        incidents.MapGet("/reopen-requests/awaiting", ReopenRequestsAwaitingAsync).Produces<PagedResult<ReopenRequestQueueItemDto>>()
            .WithSummary("Requests to reopen a closed report that you may decide, oldest first")
            .WithDescription("Needs incident.reopen. Leaves out your own requests.");
        incidents.MapGet("/reviews/awaiting", AwaitingReviewAsync).Produces<PagedResult<ReviewQueueItemDto>>()
            .WithSummary("Reports waiting for review that you may decide, oldest first")
            .WithDescription("Needs incident.approve. Leaves out reports you wrote, changed or submitted or are the reporting officer of, unless the agency allows self-approval and you wrote them or are their reporting officer.");
        incidents.MapGet("/reviews/returned", ReturnedToMeAsync).Produces<PagedResult<ReviewQueueItemDto>>()
            .WithSummary("Reports returned to you (as creator, reporting officer or last submitter), newest return first, with the comments");

        // Supplement review (1.1 PR 6): a supplement written on the incident or the case page is submitted, approved or returned as its
        // report is, keyed by its narrative. Each change answers with the supplement's review as it now stands.
        incidents.MapGet("/{id:guid}/supplements/{narrativeId:guid}/review", GetSupplementReviewAsync).Produces<SupplementReviewDto>()
            .WithSummary("A supplement's review: its state, history and what you may do now")
            .WithDescription("Return comments and approval notes are given only to the supplement's authors, those who submitted it and holders of incident.approve.");
        incidents.MapPost("/{id:guid}/supplements/{narrativeId:guid}/review/submit", SubmitSupplementAsync).Produces<SupplementReviewDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Submit the supplement for supervisor review")
            .WithDescription("By one of its writers or a holder of case.supervise. Its text can't change until it is approved, returned or withdrawn (supplement.review.pending).");
        incidents.MapPost("/{id:guid}/supplements/{narrativeId:guid}/review/withdraw", WithdrawSupplementAsync).Produces<SupplementReviewDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw the supplement's pending submission (its author or submitter only)");
        incidents.MapPost("/{id:guid}/supplements/{narrativeId:guid}/review/approve", ApproveSupplementAsync).Produces<SupplementReviewDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Approve the supplement's pending submission reviewId; it is fixed from then on")
            .WithDescription("Needs incident.approve. Refused (422) for its authors unless the agency allows self-approval, and for a reviewId that is no longer the pending one (supplement.review.stale).");
        incidents.MapPost("/{id:guid}/supplements/{narrativeId:guid}/review/return", ReturnSupplementAsync).Produces<SupplementReviewDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Return the supplement's pending submission reviewId to its authors, with the comments they must address");
        incidents.MapGet("/reviews/supplements/awaiting", SupplementsAwaitingReviewAsync).Produces<PagedResult<SupplementQueueItemDto>>()
            .WithSummary("Supplements waiting for review that you may decide, oldest first")
            .WithDescription("Needs incident.approve. Leaves out supplements you wrote, changed or submitted, unless the agency allows self-approval and you wrote them.");
        incidents.MapGet("/reviews/supplements/to-finish", SupplementsToFinishAsync).Produces<PagedResult<SupplementToFinishDto>>()
            .WithSummary("Your supplements still to submit: written by you and not submitted, or returned to you, oldest first, with the comments")
            .WithDescription("Needs records.write. Lists supplements on reports you can see and your records.write reaches, never on a deleted, voided or archived report. "
                + "A returned supplement is listed for its writer and for whoever submitted the round that was returned, while they may still submit it.");

        // Records' check after approval (post-MVP item 14): a row beside the report, its own file.
        RecordsCheckApiEndpoints.MapRecordsCheck(incidents);

        incidents.MapGet("/{id:guid}/lock", GetLockAsync).Produces<RecordLockResponse>()
            .WithSummary("The incident's edit lock as it stands, without taking it")
            .WithDescription("Who holds a live lock, whether you may take it over now, and who took your own lock over while they still hold it: the lock refusal's answers, read without taking, renewing or changing anything.");
        incidents.MapPost("/{id:guid}/lock", AcquireLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acquire the incident's edit lock");
        incidents.MapPost("/{id:guid}/lock/renew", RenewLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Renew the edit lock you hold");
        incidents.MapDelete("/{id:guid}/lock", ReleaseLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the edit lock you hold");
        incidents.MapPost("/{id:guid}/lock/take-over", TakeOverLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take over another user's live lock on the incident, with the reason")
            .WithDescription("Allowed where the agency's lock takeover setting includes one of your roles and you may edit incidents. "
                + "The former holder's next save is refused and told who took the lock and why.");

        incidents.MapGet("/{id:guid}/narratives", ListNarrativesAsync).Produces<IReadOnlyList<NarrativeDto>>()
            .WithSummary("The incident's narratives, in display order");
        incidents.MapPost("/{id:guid}/narratives", AddNarrativeAsync).Produces<NarrativeDto>(StatusCodes.Status201Created)
            .WithSummary("Add a narrative (or a supplement) to the incident")
            .WithDescription("201 with the narrative; or with only { recordNumber } when your roles may add narratives but not read them. "
                + "A supplement (asSupplement) adds to an open or closed report; who may write one is the agency's SupplementWriting setting, "
                + "and the report's review (actions.canWriteSupplement) and GET /incidents/{id}/actions (writeSupplement) say whether you may now.");

        incidents.MapGet("/{id:guid}/charges", ListChargesAsync).Produces<IReadOnlyList<RecordChargeDto>>()
            .WithSummary("The charges linked to the incident");

        return incidents;
    }

    internal const string GetRouteName = "api.v1.incidents.get";

    private static Task<IncidentsPage> ListAsync([AsParameters] IncidentListParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetIncidentsPageQuery(
            new IncidentListFilter(parameters.IncidentNum, parameters.Status, parameters.CreatedFrom, parameters.CreatedTo),
            parameters.Sort ?? IncidentListSortFields.Created,
            parameters.Descending ?? true,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static Task<IncidentsPage> SearchAsync([AsParameters] IncidentSearchParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new SearchIncidentsQuery(
            parameters.Q,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize,
            parameters.ExcludeVoidedAndArchived ?? false), ct);

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetIncidentByIdQuery(id), ct) is { } incident
            ? TypedResults.Ok(incident)
            : ApiProblems.NotFound("incident");

    private static async Task<IResult> GetByRecordNumberAsync(long recordNumber, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetIncidentByRecordNumberQuery(recordNumber), ct) is { } incident
            ? TypedResults.Ok(incident)
            : ApiProblems.NotFound("incident");

    private static Task<IncidentsPage> ListDeletedAsync([AsParameters] IncidentListParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetDeletedIncidentsPageQuery(
            new IncidentListFilter(parameters.IncidentNum, parameters.Status, parameters.CreatedFrom, parameters.CreatedTo),
            parameters.Sort ?? IncidentListSortFields.Created,
            parameters.Descending ?? true,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static Task<IReadOnlyList<PossibleDuplicateIncidentDto>> FindPossibleDuplicatesAsync(
        PossibleDuplicateIncidentsRequest request, ISender sender, CancellationToken ct) =>
        sender.Send(request.ToQuery(), ct);

    private static async Task<IResult> GetActionsAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetIncidentActionsQuery(id), ct) is { } actions
            ? TypedResults.Ok(actions)
            : ApiProblems.NotFound("incident");

    private static Task<IncidentReadinessDto> GetReadinessAsync(Guid id, ISender sender, CancellationToken ct) =>
        sender.Send(new GetIncidentReadinessQuery(id), ct);

    private static async Task<IResult> CreateAsync(CreateIncidentRequest request, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var recordNumber = await sender.Send(new CreateIncidentCommand(request.ToDetails(), request.ReportedOn?.UtcDateTime, EntryTypeId: request.EntryTypeId), ct);

        // The create has happened: whatever the read-back says, answer 201 so a client does not create it twice.
        var incident = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetIncidentByRecordNumberQuery(recordNumber), ct));
        return incident is null
            ? TypedResults.Created((string?)null, new CreatedRecordResponse(recordNumber))
            : TypedResults.Created(links.GetPathByName(http, GetRouteName, new { id = incident.Id }), incident);
    }

    /// <summary>
    /// The largest body of <c>POST /incidents/start</c>: a narrative of its full length (a million characters, three bytes each at most in
    /// UTF-8), and a megabyte for the rest of the page.
    /// </summary>
    internal const int StartReportBodyBytes = 4 * 1024 * 1024;

    private static async Task<IResult> StartAsync(StartReportRequest request, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var started = await sender.Send(request.ToCommand(), ct);

        // The save has happened (or had, on a resend): whatever the read-back says, the answer names the report.
        var incident = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetIncidentByRecordNumberQuery(started.RecordNumber), ct));
        var body = new StartReportResponse(started.IncidentId, started.RecordNumber, started.AlreadyStarted, started.Linked, incident);
        return started.AlreadyStarted
            ? TypedResults.Ok(body)
            : TypedResults.Created(incident is null ? null : links.GetPathByName(http, GetRouteName, new { id = incident.Id }), body);
    }

    private static Task<IResult> SaveAsync(Guid id, UpdateIncidentRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new SaveIncidentPageCommand(
            id,
            request.ToDetails(),
            request.LocationId,
            request.OccurredOn?.UtcDateTime,
            request.ChargeIdsToAdd,
            request.ChargeIdsToRemove,
            request.OccurredOnTimeZoneId,
            request.ExpectedVersion,
            request.ToOfficerChoices(),
            request.ToWhen()), id, sender, users, user, ct);

    private static Task<IResult> OpenAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new OpenIncidentCommand(id), id, sender, users, user, ct);

    // Force stays false: no page closes past the arrest and citation checks, so neither does the API.
    private static Task<IResult> CloseAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new CloseIncidentCommand(id, Force: false), id, sender, users, user, ct);

    private static Task<IResult> ArchiveAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new ArchiveIncidentCommand(id), id, sender, users, user, ct);

    private static Task<IResult> VoidAsync(Guid id, ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new VoidIncidentCommand(id, request.Reason ?? string.Empty), id, sender, users, user, ct);

    private static Task<IResult> ReopenAsync(Guid id, ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new ReopenIncidentCommand(id, request.Reason ?? string.Empty), id, sender, users, user, ct);

    private static Task<IResult> CorrectNumberAsync(Guid id, CorrectIncidentNumberRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new CorrectIncidentNumberCommand(id, request.IncidentNumber ?? string.Empty, request.Reason ?? string.Empty), id, sender, users, user, ct);

    private static Task<IResult> RestoreAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new RestoreIncidentCommand(id), id, sender, users, user, ct);

    private static Task<IResult> DeleteAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new SoftDeleteIncidentCommand(id), Locked(id, sender), sender, users, user, ct);

    /// <summary>A change, then the incident read back (204 for a role that may change incidents but not read them).</summary>
    private static Task<IResult> ChangeAsync(IRequest command, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.ChangeAsync(command, Locked(id, sender), c => sender.Send(new GetIncidentByIdQuery(id), c), sender, users, user, ct);

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new AcquireIncidentLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new RenewIncidentLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new ReleaseIncidentLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> GetLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStatusAsync(Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> TakeOverLockAsync(Guid id, TakeOverRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new TakeOverIncidentLockCommand(id, request.Reason ?? string.Empty, request.ExpectedHolderUserId), Locked(id, sender), sender, users, user, ct);

    private static Task<IncidentReviewDto> GetReviewAsync(Guid id, ISender sender, CancellationToken ct) =>
        sender.Send(new GetIncidentReviewQuery(id), ct);

    private static Task<IResult> SubmitForReviewAsync(Guid id, SubmitForReviewRequest? request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ReviewChangeAsync(c => sender.Send(new SubmitIncidentForReviewCommand(id, request?.ApproveNow ?? false), c), id, sender, users, user, ct);

    private static Task<IResult> WithdrawReviewAsync(Guid id, ReviewDecisionRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ReviewChangeAsync(c => sender.Send(new WithdrawIncidentReviewCommand(id, request.ReviewId ?? Guid.Empty), c), id, sender, users, user, ct);

    private static Task<IResult> ApproveReviewAsync(Guid id, ReviewDecisionRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ReviewChangeAsync(c => sender.Send(new ApproveIncidentReportCommand(id, request.ReviewId ?? Guid.Empty, request.Note), c), id, sender, users, user, ct);

    private static Task<IResult> ReturnReviewAsync(Guid id, ReturnReviewRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ReviewChangeAsync(c => sender.Send(new ReturnIncidentReportCommand(id, request.ReviewId ?? Guid.Empty, request.Comments ?? string.Empty), c), id, sender, users, user, ct);

    private static async Task<IResult> StartAmendmentAsync(Guid id, StartAmendmentRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        var started = await ReviewChangeAsync(
            c => sender.Send(new StartIncidentAmendmentCommand(id, request.Reason ?? string.Empty), c), id, sender, users, user, ct);
        // The amendment is a new item of the report's review: 201 at the review, with it read back.
        return started is Microsoft.AspNetCore.Http.HttpResults.Ok<IncidentReviewDto> ok
            ? TypedResults.Created($"/api/v1/incidents/{id}/review", ok.Value)
            : started;
    }

    private static async Task<IResult> RequestReopenAsync(Guid id, ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        var asked = await ReviewChangeAsync(
            c => sender.Send(new RequestIncidentReopenCommand(id, request.Reason ?? string.Empty), c), id, sender, users, user, ct);
        // The request is a new item of the report's review: 201 at the review, with it read back.
        return asked is Microsoft.AspNetCore.Http.HttpResults.Ok<IncidentReviewDto> ok
            ? TypedResults.Created($"/api/v1/incidents/{id}/review", ok.Value)
            : asked;
    }

    private static Task<IResult> WithdrawReopenRequestAsync(Guid id, ReopenRequestDecisionRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ReviewChangeAsync(c => sender.Send(new WithdrawIncidentReopenRequestCommand(id, request.RequestId ?? Guid.Empty), c), id, sender, users, user, ct);

    private static Task<IResult> ApproveReopenRequestAsync(Guid id, ReopenRequestDecisionRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ReviewChangeAsync(c => sender.Send(new ApproveIncidentReopenRequestCommand(id, request.RequestId ?? Guid.Empty), c), id, sender, users, user, ct);

    private static Task<IResult> DeclineReopenRequestAsync(Guid id, ReopenRequestDecisionRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ReviewChangeAsync(c => sender.Send(new DeclineIncidentReopenRequestCommand(id, request.RequestId ?? Guid.Empty, request.Reason ?? string.Empty), c), id, sender, users, user, ct);

    private static Task<PagedResult<ReopenRequestQueueItemDto>> ReopenRequestsAwaitingAsync([AsParameters] ReviewQueueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetReopenRequestsAwaitingDecisionQuery(parameters.Page ?? 1, parameters.PageSize ?? 25), ct);

    private static Task<PagedResult<ReviewQueueItemDto>> AwaitingReviewAsync([AsParameters] ReviewQueueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetReportsAwaitingReviewQuery(parameters.Page ?? 1, parameters.PageSize ?? 25), ct);

    private static Task<PagedResult<ReviewQueueItemDto>> ReturnedToMeAsync([AsParameters] ReviewQueueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetReportsReturnedToMeQuery(parameters.Page ?? 1, parameters.PageSize ?? 25), ct);

    private static Task<SupplementReviewDto> GetSupplementReviewAsync(Guid id, Guid narrativeId, ISender sender, CancellationToken ct) =>
        sender.Send(new GetSupplementReviewQuery(id, narrativeId), ct);

    private static Task<IResult> SubmitSupplementAsync(Guid id, Guid narrativeId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        SupplementChangeAsync(c => sender.Send(new SubmitSupplementForReviewCommand(id, narrativeId), c), id, narrativeId, sender, users, user, ct);

    private static Task<IResult> WithdrawSupplementAsync(Guid id, Guid narrativeId, ReviewDecisionRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        SupplementChangeAsync(c => sender.Send(new WithdrawSupplementReviewCommand(id, narrativeId, request.ReviewId ?? Guid.Empty), c), id, narrativeId, sender, users, user, ct);

    private static Task<IResult> ApproveSupplementAsync(Guid id, Guid narrativeId, ReviewDecisionRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        SupplementChangeAsync(c => sender.Send(new ApproveSupplementCommand(id, narrativeId, request.ReviewId ?? Guid.Empty, request.Note), c), id, narrativeId, sender, users, user, ct);

    private static Task<IResult> ReturnSupplementAsync(Guid id, Guid narrativeId, ReturnReviewRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        SupplementChangeAsync(c => sender.Send(new ReturnSupplementCommand(id, narrativeId, request.ReviewId ?? Guid.Empty, request.Comments ?? string.Empty), c), id, narrativeId, sender, users, user, ct);

    private static Task<PagedResult<SupplementQueueItemDto>> SupplementsAwaitingReviewAsync([AsParameters] ReviewQueueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetSupplementsAwaitingReviewQuery(parameters.Page ?? 1, parameters.PageSize ?? 25), ct);

    private static Task<PagedResult<SupplementToFinishDto>> SupplementsToFinishAsync([AsParameters] ReviewQueueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetSupplementsToFinishQuery(parameters.Page ?? 1, parameters.PageSize ?? 25), ct);

    /// <summary>
    /// A supplement review step, then its review read back (204 for a role that may take the step but not read the report).
    /// A lock refusal (another user editing the supplement when it is submitted) is the lock conflict, as for any change.
    /// </summary>
    private static async Task<IResult> SupplementChangeAsync(
        Func<CancellationToken, Task> send, Guid id, Guid narrativeId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            await send(ct);
        }
        catch (Modules.Records.Domain.Common.Exceptions.DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await ApiRecordWrites.LockConflictAsync(ex, NarrativeApiEndpoints.Locked(narrativeId, sender), sender, users, user, ct);
        }

        return await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetSupplementReviewQuery(id, narrativeId), ct)) is { } review
            ? TypedResults.Ok(review)
            : TypedResults.NoContent();
    }

    /// <summary>
    /// A review step, then the review read back (204 for a role that may take the step but not read the report). A lock
    /// refusal (another user editing when the report is submitted) is the lock conflict, as for any change.
    /// </summary>
    private static async Task<IResult> ReviewChangeAsync(
        Func<CancellationToken, Task> send, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            await send(ct);
        }
        catch (Modules.Records.Domain.Common.Exceptions.DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await ApiRecordWrites.LockConflictAsync(ex, Locked(id, sender), sender, users, user, ct);
        }

        return await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetIncidentReviewQuery(id), ct)) is { } review
            ? TypedResults.Ok(review)
            : TypedResults.NoContent();
    }

    private static async Task<IResult> GetFamilyViolenceAsync(Guid id, ISender sender, CancellationToken ct) =>
        // The incident first, as for its readiness.
        await sender.Send(new GetIncidentByIdQuery(id), ct) is null || await sender.Send(new GetFamilyViolenceQuery(id), ct) is not { } section
            ? ApiProblems.NotFound("incident")
            : TypedResults.Ok(section);

    private static Task<IResult> SaveFamilyViolenceAsync(
        Guid id, FamilyViolenceRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.ChangeAsync(request.ToCommand(id), Locked(id, sender), c => sender.Send(new GetFamilyViolenceQuery(id), c), sender, users, user, ct);

    /// <summary>The incident's lock as its read reports it, for a lock refusal (also the NIBRS segments', <c>NibrsApiEndpoints</c>).</summary>
    internal static LockedRecord Locked(Guid id, ISender sender) => new(LockableRecord.Incident, id, async ct =>
        await sender.Send(new GetIncidentByIdQuery(id), ct) is { } incident
            ? new LockState(incident.IsLocked, incident.LockedByUserId)
            : null);

    private static async Task<IResult> ListNarrativesAsync(Guid id, ISender sender, CancellationToken ct)
    {
        // The narrative query answers an empty list for an incident the caller cannot see; the API says 404.
        if (await sender.Send(new GetIncidentByIdQuery(id), ct) is null)
            return ApiProblems.NotFound("incident");

        return TypedResults.Ok(await sender.Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, id), ct));
    }

    private static async Task<IResult> AddNarrativeAsync(Guid id, CreateNarrativeRequest request, ISender sender, CancellationToken ct)
    {
        var recordNumber = await sender.Send(new CreateNarrativeCommand(
            NarrativeOwnerTypes.Incident, id, request.Title ?? string.Empty, request.Content ?? string.Empty, request.AsSupplement, request.KindId), ct);

        // The Location is the narrative's own route when it can be read back, else the incident's narrative list.
        var narratives = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, id), ct));
        return narratives?.FirstOrDefault(n => n.RecordNumber == recordNumber) is { } narrative
            ? TypedResults.Created($"{ApiRoutes.V1}/narratives/{narrative.Id}", narrative)
            : TypedResults.Created($"{ApiRoutes.V1}/incidents/{id}/narratives", new CreatedRecordResponse(recordNumber));
    }

    private static async Task<IResult> ListChargesAsync(Guid id, ISender sender, CancellationToken ct)
    {
        if (await sender.Send(new GetIncidentByIdQuery(id), ct) is null)
            return ApiProblems.NotFound("incident");

        return TypedResults.Ok(await sender.Send(new GetChargesByIncidentQuery(id), ct));
    }
}

/// <summary>The Incidents list's filters, sort and page as query string values. Every one is optional.</summary>
/// <param name="Sort">One of <see cref="IncidentListSortFields"/>: id, incident, description, status, arrests, created (the default).</param>
public sealed record IncidentListParameters(
    string? IncidentNum = null,
    string? Status = null,
    DateTime? CreatedFrom = null,
    DateTime? CreatedTo = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null);

/// <summary>
/// The incident search's term and page: query string values for <c>GET /incidents/search</c>, or the JSON body of
/// <c>POST /incidents/search</c>, which a client uses for anything a person typed. Every one is optional.
/// </summary>
/// <param name="Q">Contained in the record number, incident number, description, CFS or local number. Empty lists the newest incidents.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
/// <param name="ExcludeVoidedAndArchived">Leave out voided and archived incidents, which no arrest or citation is linked to: for a picker that links one.</param>
public sealed record IncidentSearchParameters(
    string? Q = null,
    int? Page = null,
    int? PageSize = null,
    bool? ExcludeVoidedAndArchived = null);

/// <summary>Paging for the review queues (roadmap 1.1). pageSize defaults to 25.</summary>
public sealed record ReviewQueueParameters(int? Page = null, int? PageSize = null);
