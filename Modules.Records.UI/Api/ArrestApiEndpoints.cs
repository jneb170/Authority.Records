using Modules.Records.Application.Incidents.Officers;
using System.Security.Claims;
using MediatR;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.ArchiveArrest;
using Modules.Records.Application.Arrests.Commands.CloseArrest;
using Modules.Records.Application.Arrests.Commands.FinalizeArrest;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Arrests.Commands.RenewArrestLock;
using Modules.Records.Application.Arrests.Commands.RestoreArrest;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;
using Modules.Records.Application.Arrests.Queries.GetArrestActions;
using Modules.Records.Application.Arrests.Queries.GetArrestReadiness;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;
using Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Arrests.Queries.GetDeletedArrestsPage;
using Modules.Records.Application.Arrests.Queries.GetIncidentsByArrest;
using Modules.Records.Application.Arrests.Review;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Charges.Queries.GetChargesByArrest;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// Arrests over HTTP (roadmap 1.25 slice B): list, read, create, save under the record lock, the lifecycle (open,
/// finalize, close, archive), delete, the deleted arrests and restore, the arrest's charges, incidents and narratives, and the arrests on an
/// incident. Each endpoint sends the MediatR request the classic arrest page sent (removed in classic
/// retirement B11b), so permissions, validation, the demo quota, lock ownership and lifecycle rules are the
/// server's. The tenant query filters decide what exists: another agency's arrest is a 404.
/// </summary>
/// <remarks>
/// <para>Editing follows the page: acquire the lock, save (renewing it while the edit takes longer than the agency's
/// lock timeout), release it. The transitions and the delete are the page's while it edits the arrest, so they are
/// refused while another user holds a live lock on it.</para>
/// <para>Times are the time on the clock with the IANA zone it was entered in (#134 step 4), as the commands take them;
/// see <see cref="WallClockDateTimeJsonConverter"/>. An arrest's incidents are linked and unlinked through the save, as
/// on the page, which does so under the arrest's lock: the stand-alone link commands, which check neither the lock nor
/// the arrest's status, are not exposed.</para>
/// <para>A deleted arrest leaves the arrest read model, so every route but restore answers 404 for it, and <c>actions</c> but for a
/// caller who may restore it. It is listed only by <c>GET /arrests/deleted</c> (and its POST form), for holders of
/// <c>arrest.delete</c> whose scope reaches it (D30), so that it can be found to restore.</para>
/// <para>The arrestee snapshot's SSN is masked in every answer (<c>***-**-1234</c>); a save that sends the mask back
/// keeps the stored number.</para>
/// </remarks>
public static class ArrestApiEndpoints
{
    public static RouteGroupBuilder MapArrestApi(this RouteGroupBuilder api)
    {
        var arrests = api.MapGroup("/arrests").WithTags("Arrests");

        arrests.MapGet("/", ListAsync).Produces<PagedResult<ArrestDto>>()
            .WithSummary("One page of the agency's arrests, filtered and sorted as on the Arrests list");
        arrests.MapPost("/search", (ArrestListParameters? filters, ISender sender, CancellationToken ct) => ListAsync(filters ?? new(), sender, ct))
            .Produces<PagedResult<ArrestDto>>()
            .WithSummary("The Arrests list, with its filters in the body: what to send when a filter holds what a person typed")
            .WithDescription("The same filters, limits and answer as GET /arrests. A POST so that a suspect's name never travels in a URL, "
                + "which proxy logs and browser history keep. Nothing is changed.");
        arrests.MapGet("/deleted", ListDeletedAsync).Produces<PagedResult<ArrestDto>>()
            .WithSummary("One page of the agency's deleted arrests, filtered and sorted as the list, for finding one to restore")
            .WithDescription("Needs arrest.delete, and lists only the deleted arrests its scope reaches; a deleted arrest is seen by no one else. "
                + "The filters, limits and rows are GET /arrests's, without the photo (primaryMugshotUrl is null). updatedAtUtc and modifiedBy "
                + "are the arrest's last change: its delete, unless a name merge or unmerge has since moved its arrestee's link. "
                + "A deleted arrest does not open (GET /arrests/{id} is a 404): POST /arrests/{id}/restore brings it back.");
        arrests.MapPost("/deleted/search", (ArrestListParameters? filters, ISender sender, CancellationToken ct) => ListDeletedAsync(filters ?? new(), sender, ct))
            .Produces<PagedResult<ArrestDto>>()
            .WithSummary("The deleted arrests, with the filters in the body: what to send when a filter holds what a person typed")
            .WithDescription("The same filters, limits and answer as GET /arrests/deleted. A POST so that a suspect's name never travels in a URL, "
                + "which proxy logs and browser history keep. Nothing is changed.");
        arrests.MapGet("/officer-choices", (ISender sender, CancellationToken ct) => sender.Send(new GetArrestOfficerChoicesQuery(), ct))
            .Produces<IReadOnlyList<OfficerChoiceDto>>()
            .WithSummary("The agency's users an arrest can name as its officers, by name, with their badge or ID number")
            .WithDescription("For the officers of record (post-MVP item 1, PR 2): active users of the agency, demo visitor accounts left out. "
                + "canReport is true for one who may be the arresting officer (they hold arrest.write); anyone listed may transport or assist. "
                + "You may always name yourself. Needs arrest.write.");
        arrests.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<ArrestDto>()
            .WithSummary("One arrest");
        arrests.MapGet("/by-number/{recordNumber:long}", GetByRecordNumberAsync).Produces<ArrestDto>()
            .WithSummary("One arrest, by its record number (the number in the arrest pages' addresses)");
        arrests.MapPost("/", CreateAsync).Produces<ArrestDto>(StatusCodes.Status201Created)
            .WithSummary("Create a draft arrest")
            .WithDescription("arrestedAt is the time on the clock in entryTimeZoneId (else the agency's zone), with no offset. "
                + "You are named its arresting officer (officers of record; PUT /arrests/{id} names another). "
                + "201 with the record; or with only { recordNumber } when your roles may create but not read it.");
        arrests.MapPut("/{id:guid}", SaveAsync).Produces<ArrestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save the arrest's fields, its arrestee snapshot, and its incident and charge links (requires the lock)")
            .WithDescription("Replaces every field it carries. Where the agency's ArrestType picklist setting requires an arrest type, a final "
                + "arrest's save needs one; an arrest not yet final is saved without it, and finalize and close refuse it.");
        arrests.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete the arrest (it can be restored)");
        arrests.MapPost("/{id:guid}/restore", RestoreAsync).Produces<ArrestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Restore a deleted arrest");

        arrests.MapGet("/{id:guid}/actions", GetActionsAsync).Produces<ArrestActionsDto>()
            .WithSummary("What you may do with the arrest now: each lifecycle action, allowed or with the refusal its command would give")
            .WithDescription("Each action is { allowed, code, reason }, as for incidents (GET /incidents/{id}/actions).");
        arrests.MapGet("/{id:guid}/readiness", GetReadinessAsync).Produces<ArrestReadinessDto>()
            .WithSummary("What the arrest still lacks that the rules in force require (roadmap 2.6)")
            .WithDescription("`missing` holds item codes in display order: Arrestee, ArrestDate, ArrestType, Finalized. Each is a requirement the close policy, finalize or the save already enforces; nothing new is required.");
        arrests.MapPost("/{id:guid}/open", OpenAsync).Produces<ArrestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Open a draft arrest");
        arrests.MapPost("/{id:guid}/finalize", FinalizeAsync).Produces<ArrestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Mark an open arrest final")
            .WithDescription("An open arrest is refused (422 arrest.finalize.type-required) without an arrest type where the agency's "
                + "ArrestType picklist setting requires one; a closed one, which cannot be locked to add it, is not.");
        arrests.MapPost("/{id:guid}/close", CloseAsync).Produces<ArrestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Close an open arrest")
            .WithDescription("Refused (422) when the agency's lifecycle rules are not met, as on the page; there is no override. "
                + "Refused (422 arrest.close.type-required) without an arrest type where the agency's ArrestType picklist setting requires one.");
        arrests.MapPost("/{id:guid}/archive", ArchiveAsync).Produces<ArrestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Archive a closed arrest");

        // Supervisor review of arrest reports (roadmap 1.1 PR 7, off by default). Each change answers with the review as it
        // now stands, so a client has the new pendingReviewId and what the caller may do next.
        arrests.MapGet("/{id:guid}/review", GetReviewAsync).Produces<ArrestReviewDto>()
            .WithSummary("The arrest report's review: its state, history and what you may do now")
            .WithDescription("approvalRequired says whether the agency reviews arrest reports (ReportApprovalRequired includes Arrest; off by default). "
                + "Return comments and approval notes are given only to the report's authors, those who submitted it and holders of arrest.approve.");
        arrests.MapPost("/{id:guid}/review/submit", SubmitForReviewAsync).Produces<ArrestReviewDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Submit the arrest report for supervisor review")
            .WithDescription("Refused (422 arrest.review.not-required) on a draft where the agency doesn't review arrest reports: open it instead. "
                + "approveNow approves in the same action, only where the agency allows self-approval and only for someone who wrote the arrest. "
                + "Nothing about the arrest changes until it is approved, returned or withdrawn (arrest.review.pending).");
        arrests.MapPost("/{id:guid}/review/withdraw", WithdrawReviewAsync).Produces<ArrestReviewDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw the pending submission (its creator or submitter only)");
        arrests.MapPost("/{id:guid}/review/approve", ApproveReviewAsync).Produces<ArrestReviewDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Approve the pending submission reviewId; a draft arrest is opened by it")
            .WithDescription("Needs arrest.approve. Refused (422) for the arrest's authors unless the agency allows self-approval, and for a reviewId "
                + "that is no longer the pending one (arrest.review.stale). It does not finalize the arrest.");
        arrests.MapPost("/{id:guid}/review/return", ReturnReviewAsync).Produces<ArrestReviewDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Return the pending submission reviewId to its authors, with the comments they must address");
        // Amendments of an approved arrest report (the owner's ruling on #501, as incidents' 1.1 PR 3): its lock is taken
        // with a reason, which opens the amendment; a plain POST /lock on it is refused (422 arrest.amendment.required).
        arrests.MapPost("/{id:guid}/amendments", StartAmendmentAsync).Produces<ArrestReviewDto>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take the approved arrest report for editing: acquire its lock and open an amendment with the reason")
            .WithDescription("201 with the review read back, which lists the amendment; the caller then holds the lock as after POST /lock. "
                + "Refused (422 arrest.amendment.not-approved) on an arrest whose report is not approved, 409 while someone else holds the lock. "
                + "Use it wherever the review's actions.modifyNeedsAmendment is set: a plain POST /lock on an approved arrest report is refused (422 arrest.amendment.required).");
        arrests.MapGet("/reviews/awaiting", AwaitingReviewAsync).Produces<PagedResult<ArrestReviewQueueItemDto>>()
            .WithSummary("Arrest reports waiting for review that you may decide, oldest first")
            .WithDescription("Needs arrest.approve. Leaves out arrests you wrote, changed or submitted or are the arresting officer of, unless the agency allows self-approval and you wrote them or are their arresting officer.");
        arrests.MapGet("/reviews/returned", ReturnedToMeAsync).Produces<PagedResult<ArrestReviewQueueItemDto>>()
            .WithSummary("Arrest reports returned to you (as creator, arresting officer or submitter of the returned round), newest return first, with the comments");

        arrests.MapGet("/{id:guid}/lock", GetLockAsync).Produces<RecordLockResponse>()
            .WithSummary("The arrest's edit lock as it stands, without taking it")
            .WithDescription("Who holds a live lock, whether you may take it over now, and who took your own lock over while they still hold it: the lock refusal's answers, read without taking, renewing or changing anything.");
        arrests.MapPost("/{id:guid}/lock", AcquireLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acquire the arrest's edit lock");
        arrests.MapPost("/{id:guid}/lock/renew", RenewLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Renew the edit lock you hold");
        arrests.MapDelete("/{id:guid}/lock", ReleaseLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the edit lock you hold");
        arrests.MapPost("/{id:guid}/lock/take-over", TakeOverLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take over another user's live lock on the arrest, with the reason")
            .WithDescription("Allowed where the agency's lock takeover setting includes one of your roles and you may edit arrests. "
                + "The former holder's next save is refused and told who took the lock and why.");

        arrests.MapGet("/{id:guid}/charges", ListChargesAsync).Produces<IReadOnlyList<RecordChargeDto>>()
            .WithSummary("The charges on the arrest, in its own order")
            .WithDescription("arrestLine is what the arrest says of the charge: its line (lineId names it in a save), place, counts, offense date and "
                + "family violence answer. The same charge may stand on more than one line.");
        arrests.MapGet("/{id:guid}/tracking", GetTrackingAsync).Produces<ArrestTrackingDto>()
            .WithSummary("The arrest's booking number, state tracking number (TRN), state ID number (SID) and each charge's number (TRS)")
            .WithDescription("labels holds the agency's state's names for them. chargeNumbers is null without charge.read. sameNumber lists other "
                + "arrests you may see with the same state tracking number: one arrest has one, so it is worth a look. saidByOthers is what connected systems, "
                + "such as the jail's, say of the arrest, each with its source: it is never copied into the arrest's own numbers.");
        arrests.MapGet("/{id:guid}/sending", GetSendingAsync).Produces<ArrestSendingDto>()
            .WithSummary("Where the agency's live rules send the arrest, and what stands in the way")
            .WithDescription("One entry for each connected system, such as a jail's, that a live rule sends arrests such as this one to: it Goes (and goes again when "
                + "it changes), Waits for what needs lists, or is HeldBack for reasons. Empty when no rule is for it: nothing is connected, or the person was not "
                + "taken to a jail. It states the rules, never what became of this arrest: whether it was sent, waits or failed is not told here. "
                + "courtOrdersLeftOut is true, on every arrest, for a reader to whom an order can hold one back without this saying so. stopped: nothing goes to that "
                + "system now, whatever the record.");
        arrests.MapPut("/{id:guid}/tracking", SaveTrackingAsync).Produces<ArrestTrackingDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record the arrest's booking and state numbers (needs no lock, and changes no approval)")
            .WithDescription("The numbers come from the jail or the Livescan station, often after the report is approved or closed, so they are not "
                + "part of the report: any arrest but an archived one takes them. Needs arrest.write. Refusals are 422s: arrest.tracking.number, "
                + "arrest.tracking.state-id, arrest.tracking.booking-number, arrest.tracking.suffix, arrest.tracking.suffix-count, "
                + "arrest.tracking.suffix-twice and arrest.tracking.archived.");
        arrests.MapArrestAffidavitApi();
        arrests.MapGet("/{id:guid}/custody", GetCustodyAsync).Produces<ArrestCustodyDto>()
            .WithSummary("Where the arrested person went, the jail, the magistrate and the release, and the clocks that run from the arrest")
            .WithDescription("answers holds the answers to choose from, each with the fields asked under it; alwaysAsked those asked under every one. "
                + "Times are the clock in the arrest's own zone (timeZoneId) with its instant. clocks holds the magistrate's clock and, for an "
                + "arrest without a warrant where the agency sets a release limit, the release clock, worked out now: a client counts on from "
                + "dueAt.atUtc. law cites the agency's own state's law, and only where it is on file. There are none for a person cited, let go or "
                + "turned over, for a juvenile, or for an arrest of more than seven days ago that nobody has answered for. The arrest of a person "
                + "taken into custody as a juvenile has other answers and fields, and juvenile: what only a juvenile's record has, the choices for "
                + "it, and the juvenile's own clocks (the processing office, the parent told, the referral). juvenile is null for any other arrest, but "
                + "where parts of a juvenile's are still recorded on it: then applies is false, and they can be read and cleared. "
                + "juvenile.namesWithheld says that relatives' names are recorded and kept from you. juvenile.victimWithheldIn names the texts "
                + "shown with a pseudonym in place of a victim's details, since you may not see those: they are sent back as shown.");
        arrests.MapPut("/{id:guid}/custody", SaveCustodyAsync).Produces<ArrestCustodyDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record what became of the arrested person (needs no lock, and changes no approval)")
            .WithDescription("Known hours after the report and from the jail, so it is not part of the report: any arrest but an archived one takes it. "
                + "Every field is sent, and one left out is cleared; no answer clears the whole record. Needs arrest.write. Refusals are 422s named "
                + "for the field: arrest.custody.answer, .facility, .place, .booked-at, .medical-release-at, .magistrate-at, .magistrate-name, "
                + ".probable-cause-at, .released-at, .release-method, .country, .consular-rights-at, .consulate-told-at, and arrest.custody.archived; "
                + "for a juvenile also .released-to-name, .released-to-relation, .return-promised, .juvenile-facility, .processing-office, "
                + ".processing-in-at, .processing-out-at, .parent-name, .parent-relation, .parent-told-at, .parent-note, .court-office-told-at, "
                + ".statement-warned-at, .statement-warned-by, .case-handling and .case-handled-at. juvenile is sent whole as the rest is, but left "
                + "out it stays as recorded, less what the new answer no longer asks. A text juvenile.victimWithheldIn names is sent back as shown and "
                + "stays as recorded: any other is a 400 on its field. "
                + "A time that happens twice or never when the clocks change is a 400 on its field, answered with its choice, as arrestedAt is.");
        arrests.MapGet("/{id:guid}/incidents", ListIncidentsAsync).Produces<IReadOnlyList<IncidentArrestLinkDto>>()
            .WithSummary("The incidents the arrest is linked to")
            .WithDescription("Refused (403) when your roles cannot read incidents, or the agency switched incidents off: "
                + "the list is withheld rather than returned empty.");
        arrests.MapGet("/{id:guid}/narratives", ListNarrativesAsync).Produces<IReadOnlyList<NarrativeDto>>()
            .WithSummary("The arrest's narratives, in display order");
        arrests.MapPost("/{id:guid}/narratives", AddNarrativeAsync).Produces<NarrativeDto>(StatusCodes.Status201Created)
            .WithSummary("Add a narrative to the arrest")
            .WithDescription("Refused (422) once the arrest is closed, archived or deleted. "
                + "201 with the narrative; or with only { recordNumber } when your roles may add narratives but not read them.");

        api.MapGet("/incidents/{id:guid}/arrests", ListByIncidentAsync).WithTags("Arrests").Produces<IReadOnlyList<ArrestDto>>()
            .WithSummary("The arrests linked to an incident");

        return arrests;
    }

    private const string GetRouteName = "api.v1.arrests.get";

    private static async Task<PagedResult<ArrestDto>> ListAsync([AsParameters] ArrestListParameters parameters, ISender sender, CancellationToken ct)
    {
        var page = await sender.Send(new GetArrestsPageQuery(
            NullIfBlank(parameters.SuspectContains),
            parameters.ArrestedFrom?.ToDateTime(TimeOnly.MinValue),
            parameters.ArrestedTo?.ToDateTime(TimeOnly.MinValue),
            NullIfBlank(parameters.Status),
            parameters.Sort ?? ArrestListSortFields.RecordNumber,
            parameters.Descending ?? true,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize,
            parameters.StopDataMissing ?? false,
            parameters.TrackingMissing ?? false,
            parameters.MagistrateDue ?? false,
            parameters.PastCustodyLimit ?? false,
            parameters.JuvenileDue ?? false), ct);
        return page with { Items = page.Items.Select(ApiSnapshots.Mask).ToList() };
    }

    private static async Task<PagedResult<ArrestDto>> ListDeletedAsync([AsParameters] ArrestListParameters parameters, ISender sender, CancellationToken ct)
    {
        var page = await sender.Send(new GetDeletedArrestsPageQuery(
            NullIfBlank(parameters.SuspectContains),
            parameters.ArrestedFrom?.ToDateTime(TimeOnly.MinValue),
            parameters.ArrestedTo?.ToDateTime(TimeOnly.MinValue),
            NullIfBlank(parameters.Status),
            parameters.Sort ?? ArrestListSortFields.RecordNumber,
            parameters.Descending ?? true,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize), ct);
        return page with { Items = page.Items.Select(ApiSnapshots.Mask).ToList() };
    }

    private static async Task<IResult> GetActionsAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetArrestActionsQuery(id), ct) is { } actions
            ? TypedResults.Ok(actions)
            : ApiProblems.NotFound("arrest");

    private static async Task<IResult> GetReadinessAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetArrestReadinessQuery(id), ct) is { } readiness
            ? TypedResults.Ok(readiness)
            : ApiProblems.NotFound("arrest");

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetArrestByIdQuery(id), ct) is { } arrest
            ? TypedResults.Ok(ApiSnapshots.Mask(arrest))
            : ApiProblems.NotFound("arrest");

    private static async Task<IResult> GetByRecordNumberAsync(long recordNumber, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetArrestByRecordNumberQuery(recordNumber), ct) is { } arrest
            ? TypedResults.Ok(ApiSnapshots.Mask(arrest))
            : ApiProblems.NotFound("arrest");

    private static async Task<IResult> CreateAsync(CreateArrestRequest request, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var recordNumber = await sender.Send(request.ToCommand(), ct);

        // The create has happened: whatever the read-back says, answer 201 so a client does not create it twice.
        var arrest = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetArrestByRecordNumberQuery(recordNumber), ct));
        return arrest is null
            ? TypedResults.Created((string?)null, new CreatedRecordResponse(recordNumber))
            : TypedResults.Created(links.GetPathByName(http, GetRouteName, new { id = arrest.Id }), ApiSnapshots.Mask(arrest));
    }

    private static async Task<IResult> SaveAsync(Guid id, UpdateArrestRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        var ssn = request.AtTimeOfName?.SocialSecurityNumber;
        if (ApiSnapshots.IsMasked(ssn))
        {
            // The masked value a read returned, sent back with the same arrestee: keep the stored number. Any other
            // mask (another number's, sent with a different arrestee, whose stored number is the old person's, or by
            // a role that may save but not read) goes on as it is, and the validator refuses it as not an SSN.
            ArrestDto? stored;
            try
            {
                stored = await sender.Send(new GetArrestByIdQuery(id), ct);
                if (stored is null)
                    return ApiProblems.NotFound("arrest"); // as the save itself would answer
            }
            catch (UnauthorizedAccessException)
            {
                stored = null;
            }

            if (stored?.NameId == request.NameId && ApiSnapshots.Unmask(ssn, stored.AtTimeOfName?.SocialSecurityNumber) is { } kept)
                ssn = kept;
        }

        return await ChangeAsync(request.ToCommand(id, ssn), id, sender, users, user, ct);
    }

    private static Task<IResult> OpenAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new OpenArrestCommand(id), id, sender, users, user, ct);

    private static Task<IResult> FinalizeAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new FinalizeArrestCommand(id), id, sender, users, user, ct);

    // Force stays false: no page closes past the lifecycle checks, so neither does the API.
    private static Task<IResult> CloseAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new CloseArrestCommand(id, Force: false), id, sender, users, user, ct);

    private static Task<IResult> ArchiveAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new ArchiveArrestCommand(id), id, sender, users, user, ct);

    private static Task<IResult> RestoreAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new RestoreArrestCommand(id), id, sender, users, user, ct);

    private static Task<IResult> DeleteAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new SoftDeleteArrestCommand(id), Locked(id, sender), sender, users, user, ct);

    /// <summary>A change, then the arrest read back (204 for a role that may change arrests but not read them).</summary>
    private static Task<IResult> ChangeAsync(IRequest command, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.ChangeAsync(command, Locked(id, sender), c => sender.Send(new GetArrestByIdQuery(id), c), sender, users, user, ct, ApiSnapshots.Mask);

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new AcquireArrestLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<ArrestReviewDto> GetReviewAsync(Guid id, ISender sender, CancellationToken ct) =>
        sender.Send(new GetArrestReviewQuery(id), ct);

    private static Task<IResult> SubmitForReviewAsync(Guid id, SubmitForReviewRequest? request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ReviewChangeAsync(c => sender.Send(new SubmitArrestForReviewCommand(id, request?.ApproveNow ?? false), c), id, sender, users, user, ct);

    private static Task<IResult> WithdrawReviewAsync(Guid id, ReviewDecisionRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ReviewChangeAsync(c => sender.Send(new WithdrawArrestReviewCommand(id, request.ReviewId ?? Guid.Empty), c), id, sender, users, user, ct);

    private static Task<IResult> ApproveReviewAsync(Guid id, ReviewDecisionRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ReviewChangeAsync(c => sender.Send(new ApproveArrestReportCommand(id, request.ReviewId ?? Guid.Empty, request.Note), c), id, sender, users, user, ct);

    private static Task<IResult> ReturnReviewAsync(Guid id, ReturnReviewRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ReviewChangeAsync(c => sender.Send(new ReturnArrestReportCommand(id, request.ReviewId ?? Guid.Empty, request.Comments ?? string.Empty), c), id, sender, users, user, ct);

    private static async Task<IResult> StartAmendmentAsync(Guid id, StartAmendmentRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        var started = await ReviewChangeAsync(
            c => sender.Send(new StartArrestAmendmentCommand(id, request.Reason ?? string.Empty), c), id, sender, users, user, ct);
        // The amendment is a new item of the arrest report's review: 201 at the review, with it read back.
        return started is Microsoft.AspNetCore.Http.HttpResults.Ok<ArrestReviewDto> ok
            ? TypedResults.Created($"/api/v1/arrests/{id}/review", ok.Value)
            : started;
    }

    private static Task<PagedResult<ArrestReviewQueueItemDto>> AwaitingReviewAsync([AsParameters] ReviewQueueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetArrestsAwaitingReviewQuery(parameters.Page ?? 1, parameters.PageSize ?? 25), ct);

    private static Task<PagedResult<ArrestReviewQueueItemDto>> ReturnedToMeAsync([AsParameters] ReviewQueueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetArrestsReturnedToMeQuery(parameters.Page ?? 1, parameters.PageSize ?? 25), ct);

    /// <summary>
    /// A review step, then the review read back (204 for a role that may take the step but not read the arrest). A lock
    /// refusal (another user editing the arrest when it is submitted) is the lock conflict, as for any change.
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

        return await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetArrestReviewQuery(id), ct)) is { } review
            ? TypedResults.Ok(review)
            : TypedResults.NoContent();
    }

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new RenewArrestLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new ReleaseArrestLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> GetLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStatusAsync(Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> TakeOverLockAsync(Guid id, TakeOverRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new TakeOverArrestLockCommand(id, request.Reason ?? string.Empty, request.ExpectedHolderUserId), Locked(id, sender), sender, users, user, ct);

    internal static LockedRecord Locked(Guid id, ISender sender) => new(LockableRecord.Arrest, id, async ct =>
        await sender.Send(new GetArrestByIdQuery(id), ct) is { } arrest
            ? new LockState(arrest.IsLocked, arrest.LockedByUserId)
            : null);

    // The lists under an arrest answer an empty list for one the caller cannot see; the API reads it first and says 404.
    private static async Task<IResult> ListChargesAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetArrestByIdQuery(id), ct) is null
            ? ApiProblems.NotFound("arrest")
            : TypedResults.Ok(await sender.Send(new GetChargesByArrestQuery(id), ct));

    private static async Task<IResult> GetTrackingAsync(Guid id, ISender sender, CancellationToken ct) =>
        // The arrest first, as for its charges: opening a sealed or juvenile one is audited as such, and so is being refused it.
        await sender.Send(new GetArrestByIdQuery(id), ct) is null || await sender.Send(new GetArrestTrackingQuery(id), ct) is not { } numbers
            ? ApiProblems.NotFound("arrest")
            : TypedResults.Ok(numbers);

    private static async Task<IResult> GetSendingAsync(Guid id, ISender sender, CancellationToken ct) =>
        // The arrest first, as for its numbers.
        await sender.Send(new GetArrestByIdQuery(id), ct) is null || await sender.Send(new GetArrestSendingQuery(id), ct) is not { } sending
            ? ApiProblems.NotFound("arrest")
            : TypedResults.Ok(sending);

    private static Task<IResult> SaveTrackingAsync(Guid id, ArrestTrackingRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.ChangeAsync(request.ToCommand(id), Locked(id, sender), c => sender.Send(new GetArrestTrackingQuery(id), c), sender, users, user, ct);

    private static async Task<IResult> GetCustodyAsync(Guid id, ISender sender, CancellationToken ct) =>
        // The arrest first, as for its numbers.
        await sender.Send(new GetArrestByIdQuery(id), ct) is null || await sender.Send(new GetArrestCustodyQuery(id), ct) is not { } custody
            ? ApiProblems.NotFound("arrest")
            : TypedResults.Ok(custody);

    private static Task<IResult> SaveCustodyAsync(Guid id, ArrestCustodyRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.ChangeAsync(request.ToCommand(id), Locked(id, sender), c => sender.Send(new GetArrestCustodyQuery(id), c), sender, users, user, ct);

    private static async Task<IResult> ListIncidentsAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetArrestByIdQuery(id), ct) is null
            ? ApiProblems.NotFound("arrest")
            : TypedResults.Ok(await sender.Send(new GetIncidentsByArrestQuery(id), ct));

    private static async Task<IResult> ListNarrativesAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetArrestByIdQuery(id), ct) is null
            ? ApiProblems.NotFound("arrest")
            : TypedResults.Ok(await sender.Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Arrest, id), ct));

    private static async Task<IResult> AddNarrativeAsync(Guid id, CreateRecordNarrativeRequest request, ISender sender, CancellationToken ct)
    {
        var recordNumber = await sender.Send(new CreateNarrativeCommand(
            NarrativeOwnerTypes.Arrest, id, request.Title ?? string.Empty, request.Content ?? string.Empty, KindId: request.KindId), ct);

        var narratives = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Arrest, id), ct));
        return narratives?.FirstOrDefault(n => n.RecordNumber == recordNumber) is { } narrative
            ? TypedResults.Created($"{ApiRoutes.V1}/narratives/{narrative.Id}", narrative)
            : TypedResults.Created($"{ApiRoutes.V1}/arrests/{id}/narratives", new CreatedRecordResponse(recordNumber));
    }

    private static async Task<IResult> ListByIncidentAsync(Guid id, ISender sender, CancellationToken ct)
    {
        if (await sender.Send(new GetIncidentByIdQuery(id), ct) is null)
            return ApiProblems.NotFound("incident");

        var arrests = await sender.Send(new GetArrestsByIncidentQuery(id), ct);
        return TypedResults.Ok(arrests.Select(ApiSnapshots.Mask).ToList());
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>
/// The Arrests list's filters, sort and page: query string values for <c>GET /arrests</c> and <c>GET /arrests/deleted</c>,
/// or the JSON body of <c>POST /arrests/search</c> and <c>POST /arrests/deleted/search</c>, which a client uses when a
/// filter holds what a person typed. Every one is optional.
/// </summary>
/// <param name="SuspectContains">Contained in the arrestee's last or business name, first name, or "Last, First", ignoring case.</param>
/// <param name="ArrestedFrom">Arrested on or after this date (<c>2026-11-01</c>).</param>
/// <param name="ArrestedTo">Arrested on or before this date (the whole day).</param>
/// <param name="Status">Contained in the status, ignoring case.</param>
/// <param name="Sort">One of <see cref="ArrestListSortFields"/>: num (the default), arrestnum, suspect, arrestedat, status.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
/// <param name="StopDataMissing">Only those from a motor vehicle stop with no stop data recorded; none in an agency that records none here.
/// Not asked of deleted arrests.</param>
/// <param name="TrackingMissing">Only those that lack the state tracking number their charges need; none in an agency that sets no days to
/// report an arrest. Not asked of deleted arrests.</param>
/// <param name="MagistrateDue">Only those of a person still held (or, for seven days, of whom nobody has said where they went) whom no
/// magistrate has seen, within the agency's warning hours of its limit or past it; none in an agency that sets no limit. Not asked of
/// deleted arrests.</param>
/// <param name="PastCustodyLimit">Only those of such a person past the magistrate limit, or past a release limit with no finding of probable
/// cause, and those of a juvenile past the limit for the processing office; none in an agency that sets no limit. Not asked of deleted
/// arrests.</param>
/// <param name="JuvenileDue">Only those of a juvenile that need someone: near the end of their time in the processing office or past it, no
/// parent told in the agency's time, or near the day by which the case is referred or past it. Not asked of deleted arrests.</param>
public sealed record ArrestListParameters(
    string? SuspectContains = null,
    DateOnly? ArrestedFrom = null,
    DateOnly? ArrestedTo = null,
    string? Status = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null,
    bool? StopDataMissing = null,
    bool? TrackingMissing = null,
    bool? MagistrateDue = null,
    bool? PastCustodyLimit = null,
    bool? JuvenileDue = null);
