using System.Security.Claims;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges.Queries.GetChargesByCitation;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.IssueCitation;
using Modules.Records.Application.Citations.Commands.ReleaseCitationLock;
using Modules.Records.Application.Citations.Commands.RenewCitationLock;
using Modules.Records.Application.Citations.Commands.RestoreCitation;
using Modules.Records.Application.Citations.Commands.SoftDeleteCitation;
using Modules.Records.Application.Citations.Commands.TakeOverCitationLock;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;
using Modules.Records.Application.Citations.Queries.GetCitationChargeStatute;
using Modules.Records.Application.Citations.Queries.GetCitationCorrections;
using Modules.Records.Application.Citations.Queries.GetCitationIssueProblems;
using Modules.Records.Application.Citations.Queries.GetCitationIssueWarnings;
using Modules.Records.Application.Citations.Queries.GetCitationPrintNotices;
using Modules.Records.Application.Citations.Queries.GetViolationFlags;
using Modules.Records.Application.Citations.Queries.GetCitationsByIncident;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.Citations.Queries.GetIncidentsByCitation;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// Citations over HTTP (roadmap 1.25 slice C): list, read, create, save under the record lock, issuing and what
/// blocks it, delete and restore, the citation's charges, incidents and narratives, the charge statute and the notices
/// its print carries, and the citations on an incident. Each endpoint sends the MediatR request the classic citation
/// pages sent (they went in classic retirement B6), so permissions, validation, the demo quota, lock ownership
/// and the issue rule are the server's. The tenant query filters decide what exists: another agency's citation is a 404.
/// </summary>
/// <remarks>
/// <para>A citation is a legal document: once issued it is the charging instrument the defendant holds. Issuing is
/// refused (422 <c>citation.issue.incomplete</c>, with the <c>problems</c>) until it carries every element the law and
/// the agency's <c>CitationIssueRequiredFields</c> setting require. An issued citation can still be corrected, as on the
/// page; <c>issue-check</c> then lists what the law requires and it lacks, which prints it as not valid.</para>
/// <para>Editing follows the page: acquire the lock, save (renewing it while the edit takes longer than the agency's lock
/// timeout), release it. A draft no one holds may be saved without the lock; an issued citation only under the
/// caller's own lock. Issue and Delete are the page's while it edits the citation: Issue, which cannot be undone,
/// needs the caller's own lock, and Delete is refused while another user holds one.</para>
/// <para>Times are the time on the clock with the IANA zone it was entered in (#134 step 4), as the commands take them;
/// see <see cref="WallClockDateTimeJsonConverter"/>. A citation's incidents are linked and unlinked through the save,
/// as on the page, under the citation's lock: the stand-alone link commands, which check neither the lock nor the
/// record, are not exposed.</para>
/// <para>A deleted citation leaves the citation read model, so every route but restore answers 404 for it.</para>
/// <para>The defendant snapshot's SSN is masked in every answer (<c>***-**-1234</c>); a save that sends the mask back
/// with the same defendant keeps the stored number.</para>
/// <para>Printing and exporting a citation are the output routes' (<c>OutputApiEndpoints</c>), not these.</para>
/// </remarks>
public static class CitationApiEndpoints
{
    public static RouteGroupBuilder MapCitationApi(this RouteGroupBuilder api)
    {
        var citations = api.MapGroup("/citations").WithTags("Citations");

        citations.MapGet("/", ListAsync).Produces<PagedResult<CitationDto>>()
            .WithSummary("One page of the agency's citations, filtered and sorted as on the Citations list")
            .WithDescription("Filters that carry no typed text only. To search the description, POST /citations/search: typed search "
                + "text never travels in a URL, which proxies, browser history and the audit trail keep.");
        citations.MapPost("/search", SearchAsync).Produces<PagedResult<CitationDto>>()
            .WithSummary("One page of the agency's citations, searched by description or citation number and filtered and sorted as on the Citations list")
            .WithDescription("The list's filters, with the typed description search, in the body (with the antiforgery token) rather "
                + "than the URL.");
        citations.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<CitationDto>()
            .WithSummary("One citation");
        citations.MapGet("/by-number/{recordNumber:long}", GetByRecordNumberAsync).Produces<CitationDto>()
            .WithSummary("One citation, by its record number (the number in the citation pages' addresses)");
        citations.MapPost("/", CreateAsync).Produces<CitationDto>(StatusCodes.Status201Created)
            .WithSummary("Create a citation, not yet issued")
            .WithDescription("issueDate is the time on the clock in entryTimeZoneId (else the agency's zone), with no offset. "
                + "Its officer (officerProfile) starts as you: your account's name and your badge or ID number in the agency, "
                + "when your account has a name; PUT /citations/{id} changes it. "
                + "201 with the record; or with only { recordNumber } when your roles may create but not read it.");
        citations.MapPut("/{id:guid}", SaveAsync).Produces<CitationDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save the citation's fields, its defendant snapshot, officer, vehicle and offense, and its incident and charge links (requires the lock)")
            .WithDescription("Replaces every field and block it carries; one left out is cleared, with two exceptions: violationFlags "
                + "left out are kept, and atTimeOfName left out is copied from the defendant's name record when defendantNameId changes "
                + "(or the citation has none yet) and otherwise kept; a snapshot is never removed, but defendantNameId null on a citation "
                + "that had a defendant unlinks it from that name record. Where the agency's Court picklist "
                + "setting requires a court, an issued citation's save needs one; a pending one is saved without it, and issue refuses it. Texas details are ignored outside Texas. Saving an issued citation is a correction: "
                + "every such save needs correctionReason while the agency's CitationCorrectionReason setting says so (400 on "
                + "correctionReason otherwise, checked before the lock), and each one that changes something is kept in its history "
                + "(GET corrections).");
        citations.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete the citation (it can be restored)");
        citations.MapPost("/{id:guid}/restore", RestoreAsync).Produces<CitationDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Restore a deleted citation");

        citations.MapPost("/{id:guid}/issue", IssueAsync).Produces<CitationDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Issue the citation: from now on it is the charging document the defendant holds")
            .WithDescription("Needs your own lock on the citation (409 record.lock.required otherwise). Refused (422 "
                + "citation.issue.incomplete, with problems) until it carries every element the law and the agency's settings require; "
                + "GET issue-check lists them first. An issued citation cannot be set back, and is corrected only under your own lock.");
        citations.MapGet("/{id:guid}/issue-check", IssueCheckAsync).Produces<CitationIssueCheckResponse>()
            .WithSummary("What keeps the citation from being issued (problems), and what an issued one should be told (warnings)");
        citations.MapGet("/{id:guid}/charge-statute", ChargeStatuteAsync)
            .Produces<CitationChargeStatuteDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("The statute and section the citation's charges give, which its print uses when its own section is blank")
            .WithDescription("204 when no linked charge gives one.");
        citations.MapGet("/violation-flags", (ISender sender, CancellationToken ct) => sender.Send(new GetViolationFlagsQuery(), ct))
            .Produces<IReadOnlyList<ViolationFlagDto>>()
            .WithSummary("The violation boxes a citation may tick, in the entry form's order, with their sections")
            .WithDescription("The same for every agency. A citation's violationFlags carries these keys by name.");
        citations.MapGet("/print-notices", PrintNoticesAsync).Produces<CitationPrintNoticesDto>()
            .WithSummary("The legal notices the agency's printed citations carry, from its state")
            .WithDescription("The two notices are null outside Texas: another state's citation never carries a Texas notice. "
                + "raceOrEthnicityCategory says whether the RACE box prints the state's combined race-or-ethnicity category, and the "
                + "three compliment and complaint contacts are the agency's, each null when not set or outside a state whose law asks "
                + "for them.");

        citations.MapGet("/{id:guid}/lock", GetLockAsync).Produces<RecordLockResponse>()
            .WithSummary("The citation's edit lock as it stands, without taking it")
            .WithDescription("Who holds a live lock, whether you may take it over now, and who took your own lock over while they still hold it: the lock refusal's answers, read without taking, renewing or changing anything.");
        citations.MapPost("/{id:guid}/lock", AcquireLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acquire the citation's edit lock");
        citations.MapPost("/{id:guid}/lock/renew", RenewLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Renew the edit lock you hold");
        citations.MapDelete("/{id:guid}/lock", ReleaseLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the edit lock you hold");
        citations.MapPost("/{id:guid}/lock/take-over", TakeOverLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take over another user's live lock on the citation, with the reason")
            .WithDescription("Allowed where the agency's lock takeover setting includes one of your roles and you may edit citations. "
                + "The former holder's next save is refused and told who took the lock and why.");

        citations.MapGet("/{id:guid}/charges", ListChargesAsync).Produces<IReadOnlyList<RecordChargeDto>>()
            .WithSummary("The charges on the citation");
        citations.MapGet("/{id:guid}/corrections", ListCorrectionsAsync).Produces<IReadOnlyList<CitationCorrectionDto>>()
            .WithSummary("The changes saved to the citation after it was issued, newest first: who, when and why")
            .WithDescription("Empty for a citation never corrected or not yet issued. userName is null when the user's name "
                + "cannot be shown; reason is null when the agency let the correction go without one.");
        citations.MapGet("/{id:guid}/incidents", ListIncidentsAsync).Produces<IReadOnlyList<IncidentCitationLinkDto>>()
            .WithSummary("The incidents the citation is linked to")
            .WithDescription("Refused (403) when your roles cannot read incidents, or the agency switched incidents off: "
                + "the list is withheld rather than returned empty.");
        citations.MapGet("/{id:guid}/narratives", ListNarrativesAsync).Produces<IReadOnlyList<NarrativeDto>>()
            .WithSummary("The citation's narratives, in display order");
        citations.MapPost("/{id:guid}/narratives", AddNarrativeAsync).Produces<NarrativeDto>(StatusCodes.Status201Created)
            .WithSummary("Add a narrative to the citation")
            .WithDescription("Refused (422) once the citation is deleted. "
                + "201 with the narrative; or with only { recordNumber } when your roles may add narratives but not read them.");

        api.MapGet("/incidents/{id:guid}/citations", ListByIncidentAsync).WithTags("Citations").Produces<IReadOnlyList<CitationDto>>()
            .WithSummary("The citations linked to an incident");

        return citations;
    }

    private const string GetRouteName = "api.v1.citations.get";

    private static Task<PagedResult<CitationDto>> ListAsync([AsParameters] CitationListParameters parameters, ISender sender, CancellationToken ct) =>
        PageAsync(null, parameters.IssuedFrom, parameters.IssuedTo, parameters.IsIssued, parameters.NeedsCorrection,
            parameters.Sort, parameters.Descending, parameters.Page, parameters.PageSize, sender, ct, stopDataMissing: parameters.StopDataMissing);

    private static Task<PagedResult<CitationDto>> SearchAsync(CitationSearchRequest request, ISender sender, CancellationToken ct) =>
        PageAsync(NullIfBlank(request.DescriptionContains), request.IssuedFrom, request.IssuedTo, request.IsIssued, request.NeedsCorrection,
            request.Sort, request.Descending, request.Page, request.PageSize, sender, ct, NullIfBlank(request.CitationNumber), request.StopDataMissing);

    /// <summary>The Citations list's page query, with the defaults the page applies.</summary>
    private static async Task<PagedResult<CitationDto>> PageAsync(
        string? descriptionContains, DateOnly? issuedFrom, DateOnly? issuedTo, bool? isIssued, bool? needsCorrection,
        string? sort, bool? descending, int? page, int? pageSize, ISender sender, CancellationToken ct, string? citationNumber = null,
        bool? stopDataMissing = null)
    {
        var result = await sender.Send(new GetCitationsPageQuery(
            descriptionContains,
            issuedFrom?.ToDateTime(TimeOnly.MinValue),
            issuedTo?.ToDateTime(TimeOnly.MinValue),
            isIssued,
            sort ?? CitationListSortFields.RecordNumber,
            descending ?? true,
            page ?? 1,
            pageSize ?? ListPaging.DefaultPageSize,
            needsCorrection ?? false,
            citationNumber,
            stopDataMissing ?? false), ct);
        return result with { Items = result.Items.Select(ApiSnapshots.Mask).ToList() };
    }

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCitationByIdQuery(id), ct) is { } citation
            ? TypedResults.Ok(ApiSnapshots.Mask(citation))
            : ApiProblems.NotFound("citation");

    private static async Task<IResult> GetByRecordNumberAsync(long recordNumber, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCitationByRecordNumberQuery(recordNumber), ct) is { } citation
            ? TypedResults.Ok(ApiSnapshots.Mask(citation))
            : ApiProblems.NotFound("citation");

    private static async Task<IResult> CreateAsync(CreateCitationRequest request, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var recordNumber = await sender.Send(request.ToCommand(), ct);

        // The create has happened: whatever the read-back says, answer 201 so a client does not create it twice.
        var citation = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetCitationByRecordNumberQuery(recordNumber), ct));
        return citation is null
            ? TypedResults.Created((string?)null, new CreatedRecordResponse(recordNumber))
            : TypedResults.Created(links.GetPathByName(http, GetRouteName, new { id = citation.Id }), ApiSnapshots.Mask(citation));
    }

    private static async Task<IResult> SaveAsync(Guid id, UpdateCitationRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        var ssn = request.AtTimeOfName?.SocialSecurityNumber;
        if (ApiSnapshots.IsMasked(ssn))
        {
            // The masked value a read returned, sent back with the same defendant: keep the stored number. Any other
            // mask (another number's, sent with a different defendant, whose stored number is the old person's, or by
            // a role that may save but not read) goes on as it is, and the validator refuses it as not an SSN.
            CitationDto? stored;
            try
            {
                stored = await sender.Send(new GetCitationByIdQuery(id), ct);
                if (stored is null)
                    return ApiProblems.NotFound("citation"); // as the save itself would answer
            }
            catch (UnauthorizedAccessException)
            {
                stored = null;
            }

            if (stored is not null && stored.DefendantNameId == request.DefendantNameId
                && ApiSnapshots.Unmask(ssn, stored.AtTimeOfName?.SocialSecurityNumber) is { } kept)
                ssn = kept;
        }

        return await ChangeAsync(request.ToCommand(id, ssn), id, sender, users, user, ct);
    }

    private static Task<IResult> IssueAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new IssueCitationCommand(id), id, sender, users, user, ct);

    private static Task<IResult> RestoreAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new RestoreCitationCommand(id), id, sender, users, user, ct);

    private static Task<IResult> DeleteAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new SoftDeleteCitationCommand(id), Locked(id, sender), sender, users, user, ct);

    /// <summary>A change, then the citation read back (204 for a role that may change citations but not read them).</summary>
    private static Task<IResult> ChangeAsync(IRequest command, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.ChangeAsync(command, Locked(id, sender), c => sender.Send(new GetCitationByIdQuery(id), c), sender, users, user, ct, ApiSnapshots.Mask);

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new AcquireCitationLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new RenewCitationLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new ReleaseCitationLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> GetLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStatusAsync(Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> TakeOverLockAsync(Guid id, TakeOverRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new TakeOverCitationLockCommand(id, request.Reason ?? string.Empty, request.ExpectedHolderUserId), Locked(id, sender), sender, users, user, ct);

    internal static LockedRecord Locked(Guid id, ISender sender) => new(LockableRecord.Citation, id, async ct =>
        await sender.Send(new GetCitationByIdQuery(id), ct) is { } citation
            ? new LockState(citation.IsLocked, citation.LockedByUserId)
            : null);

    // The reads under a citation answer empty (or null) for one the caller cannot see; the API reads it first and says 404.
    private static async Task<IResult> IssueCheckAsync(Guid id, ISender sender, CancellationToken ct)
    {
        if (await sender.Send(new GetCitationByIdQuery(id), ct) is null)
            return ApiProblems.NotFound("citation");

        var problems = await sender.Send(new GetCitationIssueProblemsQuery(id), ct);
        var warnings = await sender.Send(new GetCitationIssueWarningsQuery(id), ct);
        return problems is null || warnings is null
            ? ApiProblems.NotFound("citation")
            : TypedResults.Ok(new CitationIssueCheckResponse(problems, warnings));
    }

    private static async Task<IResult> ChargeStatuteAsync(Guid id, ISender sender, CancellationToken ct)
    {
        if (await sender.Send(new GetCitationByIdQuery(id), ct) is null)
            return ApiProblems.NotFound("citation");

        return await sender.Send(new GetCitationChargeStatuteQuery(id), ct) is { } statute
            ? TypedResults.Ok(statute)
            : TypedResults.NoContent();
    }

    private static Task<CitationPrintNoticesDto> PrintNoticesAsync(ISender sender, CancellationToken ct) =>
        sender.Send(new GetCitationPrintNoticesQuery(), ct);

    private static async Task<IResult> ListChargesAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCitationByIdQuery(id), ct) is null
            ? ApiProblems.NotFound("citation")
            : TypedResults.Ok(await sender.Send(new GetChargesByCitationQuery(id), ct));

    private static async Task<IResult> ListCorrectionsAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCitationCorrectionsQuery(id), ct) is { } corrections
            ? TypedResults.Ok(corrections)
            : ApiProblems.NotFound("citation");

    private static async Task<IResult> ListIncidentsAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCitationByIdQuery(id), ct) is null
            ? ApiProblems.NotFound("citation")
            : TypedResults.Ok(await sender.Send(new GetIncidentsByCitationQuery(id), ct));

    private static async Task<IResult> ListNarrativesAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCitationByIdQuery(id), ct) is null
            ? ApiProblems.NotFound("citation")
            : TypedResults.Ok(await sender.Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Citation, id), ct));

    private static async Task<IResult> AddNarrativeAsync(Guid id, CreateRecordNarrativeRequest request, ISender sender, CancellationToken ct)
    {
        var recordNumber = await sender.Send(new CreateNarrativeCommand(
            NarrativeOwnerTypes.Citation, id, request.Title ?? string.Empty, request.Content ?? string.Empty, KindId: request.KindId), ct);

        var narratives = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Citation, id), ct));
        return narratives?.FirstOrDefault(n => n.RecordNumber == recordNumber) is { } narrative
            ? TypedResults.Created($"{ApiRoutes.V1}/narratives/{narrative.Id}", narrative)
            : TypedResults.Created($"{ApiRoutes.V1}/citations/{id}/narratives", new CreatedRecordResponse(recordNumber));
    }

    private static async Task<IResult> ListByIncidentAsync(Guid id, ISender sender, CancellationToken ct)
    {
        if (await sender.Send(new GetIncidentByIdQuery(id), ct) is null)
            return ApiProblems.NotFound("incident");

        var citations = await sender.Send(new GetCitationsByIncidentQuery(id), ct);
        return TypedResults.Ok(citations.Select(ApiSnapshots.Mask).ToList());
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>
/// The Citations list's filters that carry no typed text, its sort and its page, as query string values. Every one is
/// optional. The description search is <see cref="CitationSearchRequest"/>'s, in a POST body.
/// </summary>
/// <param name="IssuedFrom">Dated on or after this date (<c>2026-11-01</c>).</param>
/// <param name="IssuedTo">Dated on or before this date (the whole day).</param>
/// <param name="IsIssued">Only issued (true) or only not yet issued (false) citations; left out, both.</param>
/// <param name="NeedsCorrection">Only issued citations that lack an element the law requires (they print as not valid).</param>
/// <param name="Sort">One of <see cref="CitationListSortFields"/>: num (the default), citationnum, description, issuedate, issued.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
/// <param name="StopDataMissing">Only those from a motor vehicle stop with no stop data recorded; none in an agency that records none here.</param>
public sealed record CitationListParameters(
    DateOnly? IssuedFrom = null,
    DateOnly? IssuedTo = null,
    bool? IsIssued = null,
    bool? NeedsCorrection = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null,
    bool? StopDataMissing = null);

/// <summary>
/// The Citations list's search, filters, sort and page, as the body of <c>POST /citations/search</c>: typed search text
/// never travels in a URL. Every field is optional; the filters mean what <see cref="CitationListParameters"/>' do.
/// </summary>
/// <param name="DescriptionContains">Contained in the description, ignoring case.</param>
/// <param name="CitationNumber">Contained in the citation number, ignoring case. The citation whose number it is comes
/// first, then numbers that start with it, ahead of the sort.</param>
/// <param name="IssuedFrom">Dated on or after this date (<c>2026-11-01</c>).</param>
/// <param name="IssuedTo">Dated on or before this date (the whole day).</param>
/// <param name="IsIssued">Only issued (true) or only not yet issued (false) citations; left out, both.</param>
/// <param name="NeedsCorrection">Only issued citations that lack an element the law requires (they print as not valid).</param>
/// <param name="Sort">One of <see cref="CitationListSortFields"/>: num (the default), citationnum, description, issuedate, issued.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
/// <param name="StopDataMissing">Only those from a motor vehicle stop with no stop data recorded; none in an agency that records none here.</param>
public sealed record CitationSearchRequest(
    string? DescriptionContains = null,
    DateOnly? IssuedFrom = null,
    DateOnly? IssuedTo = null,
    bool? IsIssued = null,
    bool? NeedsCorrection = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null,
    string? CitationNumber = null,
    bool? StopDataMissing = null);
