using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.UI.Api;

/// <summary>
/// Warrants (roadmap 1.16, <c>Documents/specs/1.16-warrants.md</c>, PR 4) over HTTP: list and search, read by id or record
/// number, enter, correct under the record lock, link, seal, delete and restore, the lock steps, the warrant's history
/// (confirmations, service attempts, locates, service, closing entries, the second-party check, validations and the state
/// file entries, each withdrawn by its own route), the warrants on a person's name record, the name list's markers and the
/// warrants an arrest served. Each endpoint sends the application's own request, so permissions, validation, the state's
/// rules, the demo quota, the audit and lock ownership are the server's.
/// </summary>
/// <remarks>
/// <para>A warrant is its agency's only: another agency's warrant, a deleted one and a sealed one the caller may not read
/// (D21) are a 404 on every route, writes included (a deleted one except on restore). A role without <c>warrant.read</c> is
/// refused (403) by the routes whose request needs it (the reads, the lists, the lock steps but the takeover, confirmations
/// and closing entries), and finds no warrant (404) on the others, which look it up as a reader does. With the module switched off its
/// permissions are gone, so every route answers 403 (<c>module-switched-off</c>).</para>
/// <para>No warrant, court or state file number travels in a URL: the list's number search is <c>POST /warrants/search</c>
/// (#342), and the marker query is a POST so the page's name ids stay out of access logs.</para>
/// <para>Instants (when a confirmation, attempt or service happened) are <see cref="DateTimeOffset"/>s, kept in UTC: a
/// client sends the offset or Z, since a time with neither is read in the server's zone, as every instant of the API is.
/// Dates (issued, received, effective, validated) are calendar dates. The choices that change what an entry means (a closing's
/// kind, a service's method, a confirmation's or validation's outcome, the warrant's level and extradition) are required in
/// the body: one left out is a 400 rather than the enumeration's first value.</para>
/// <para>The warrant's enumerations are strings (<see cref="AddJsonConverters"/>). The request bodies live here, not in
/// <c>ApiContracts.cs</c>, so this item does not edit the API track's shared contracts file.</para>
/// </remarks>
public static class WarrantApiEndpoints
{
    public static RouteGroupBuilder MapWarrantApi(this RouteGroupBuilder api)
    {
        var warrants = api.MapGroup("/warrants").WithTags("Warrants");

        warrants.MapGet("/", ListAsync).Produces<PagedResult<WarrantListItemDto>>()
            .WithSummary("One page of the agency's warrants, filtered and sorted")
            .WithDescription("Every filter is optional. status may be given more than once (any of them). validationDueWithinDays is the "
                + "validation worklist: active warrants this agency enters whose validation falls due within that many days of today in "
                + "the agency's calendar (0: overdue or due today). needsAttention lists what a person must act on (found no longer valid, "
                + "not confirmed, a late recall, located, a deceased subject, the state file clear pending). sort is received (the default), "
                + "issued or num; newest first unless descending=false. A number search (warrant, court case or record number) is "
                + "POST /warrants/search, so the number never travels in a URL. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");
        warrants.MapPost("/search", SearchAsync)
            .Produces<PagedResult<WarrantListItemDto>>()
            .WithSummary("The warrant list, with its filters in the body: what to send to search by a warrant, court case or record number")
            .WithDescription("The same filters, limits and answer as GET /warrants, and search, which the GET never takes: the record number, "
                + "the warrant number or the court's case number, ignoring case. A POST so that a court document's number never travels in a URL, "
                + "which proxy logs and browser history keep. Nothing is changed.");
        warrants.MapGet("/options", GetOptionsAsync).Produces<WarrantOptionsDto>()
            .WithSummary("What a warrant form offers the agency: its warrant types (for its state), cautions, bond types and attempt results, the extradition choices and the validation settings");
        warrants.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<WarrantDto>()
            .WithSummary("One warrant, with its history")
            .WithDescription("statusSentence says first what the reader must know, ending \"confirm before acting\"; attention lists the codes "
                + "behind it. The subject's name record is withheld (displayName null) without name.read, and linkedIncident, linkedCitation "
                + "and linkedCase are null when none is recorded or your roles may not read that kind of record. A sealed warrant is a 404 "
                + "without warrant.confidential.");
        warrants.MapGet("/by-number/{recordNumber:long}", GetByRecordNumberAsync).Produces<WarrantDto>()
            .WithSummary("One warrant, by its record number");

        // One 201 schema: a second .Produces for the same status would replace it in the document.
        warrants.MapPost("/", CreateAsync).Produces<CreateWarrantResult>(StatusCodes.Status201Created)
            .WithSummary("Enter a warrant (201 with its id, record number and advisories)")
            .WithDescription("Needs warrant.write and name.read. details.typeId is an item of the agency's WarrantType picklist offered for its "
                + "state; details.subjectNameId a person in the jurisdiction's name index; cautionIds items of WarrantCaution; charges chosen "
                + "from the charge list (chargeId) or written out (offenseText), one of them each. level and extradition are required. "
                + "Advisories (a possible duplicate, a deceased subject) are things to check, never a refusal. A role that may enter "
                + "warrants but not read them gets { recordNumber } only, with no id or advisories.");
        warrants.MapPut("/{id:guid}", SaveAsync).Produces<WarrantDto>()
            .WithSummary("Correct the warrant's facts (requires the lock while someone else may hold it); 200 with the warrant and its advisories")
            .WithDescription("Replaces every field in details; a field left out is cleared. Once the warrant is closed only its notes and the "
                + "paper's location change. A change to what an NCIC entry carries clears the second-party check. expectedVersion is the "
                + "version you read; a save over a newer one is a 409 (concurrency). The warrant is looked up as a reader does, so a role "
                + "without warrant.read finds none (404).");
        warrants.MapPut("/{id:guid}/links", LinkRecordsAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Set the incident, citation and case the warrant came from (requires the lock while someone else may hold it)")
            .WithDescription("Replaces the links: all three are required in the body (null for none), so a misspelt one is a 400 rather "
                + "than a link cleared. A link you cannot see (a kind of record your roles may not read, or a record restricted from "
                + "you or deleted, which the warrant shows as null) is kept as it is. Each record named anew must be one of the "
                + "agency's you may read; one that is not there is a 422.");
        warrants.MapPost("/{id:guid}/seal", SealAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Seal the warrant, with the reason (requires the lock while someone else may hold it)")
            .WithDescription("Needs warrant.confidential and warrant.write. A sealed warrant's facts are seen only by holders of "
                + "warrant.confidential; what others learn is the agency's SealedWarrantNotice setting.");
        warrants.MapPost("/{id:guid}/unseal", UnsealAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Unseal the warrant (requires the lock while someone else may hold it)")
            .WithDescription("Needs warrant.confidential and warrant.write. Service never unseals a warrant by itself.");
        warrants.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete a warrant entered in error, with the reason (it can be restored)")
            .WithDescription("Needs warrant.delete. Only while nothing has been recorded on it; after that, close it as cancelled "
                + "(POST .../status). Refused while another user is editing it.");
        warrants.MapPost("/{id:guid}/restore", RestoreAsync).Produces<WarrantDto>()
            .WithSummary("Restore a deleted warrant; 200 with the warrant")
            .WithDescription("Needs warrant.delete. Refused while the subject's name record is deleted.");

        warrants.MapGet("/{id:guid}/lock", GetLockAsync).Produces<RecordLockResponse>()
            .WithSummary("The warrant's edit lock as it stands, without taking it")
            .WithDescription("Who holds a live lock, whether you may take it over now, and who took your own lock over while they still hold it: the lock refusal's answers, read without taking, renewing or changing anything.");
        warrants.MapPost("/{id:guid}/lock", AcquireLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acquire the warrant's edit lock")
            .WithDescription("Needs warrant.write. Only the facts are edited under the lock: what happens to the warrant (its history) is "
                + "recorded without it, while someone edits.");
        warrants.MapPost("/{id:guid}/lock/renew", RenewLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Renew the edit lock you hold");
        warrants.MapDelete("/{id:guid}/lock", ReleaseLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the edit lock you hold");
        warrants.MapPost("/{id:guid}/lock/take-over", TakeOverLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take over another user's live lock on the warrant, with the reason")
            .WithDescription("Allowed where the agency's lock takeover setting includes one of your roles and you may correct warrants. "
                + "expectedHolderUserId is the holder you were shown; someone else holding it by now is a 409. On a sealed warrant the "
                + "reason is not kept: the trail and the former holder's notice say only that it was withheld.");

        // The history. None of it waits on the edit lock (D26); each entry is withdrawn, with a reason, by its own route.
        warrants.MapPost("/{id:guid}/confirmations", RecordConfirmationAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Record a confirmation of the warrant before acting on it; 201 with the entry's id")
            .WithDescription("Needs warrant.serve or warrant.recall. confirmedAt is an instant: send it with its offset or Z (a time with "
                + "neither is read in the server's zone). A 400 names the field as Input.<field>.");
        warrants.MapPost("/{id:guid}/confirmations/{entryId:guid}/withdraw", (Guid id, Guid entryId, ReasonRequest request, ISender sender,
                IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                WithdrawAsync(id, WarrantHistoryKind.Confirmation, entryId, request, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a confirmation recorded in error, with the reason (it stays on the warrant, marked)");
        warrants.MapPost("/{id:guid}/attempts", RecordAttemptAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Record an attempt to serve the warrant; 201 with the entry's id")
            .WithDescription("Needs warrant.serve. resultId is an item of the agency's WarrantAttemptResult picklist; byUserId a user of the "
                + "agency or byText a name written out, one of them; locationId a location in the index, or addressTried as written.");
        warrants.MapPost("/{id:guid}/attempts/{entryId:guid}/withdraw", (Guid id, Guid entryId, ReasonRequest request, ISender sender,
                IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                WithdrawAsync(id, WarrantHistoryKind.ServiceAttempt, entryId, request, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a service attempt recorded in error, with the reason");
        warrants.MapPost("/{id:guid}/locate", RecordLocateAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Record that another agency holds the person on this warrant; 201 with the entry's id")
            .WithDescription("Needs warrant.serve. The warrant stays active, \"held for pickup\", until it is served (ServedInCustody at "
                + "pickup) or closed. One locate stands at a time.");
        warrants.MapPost("/{id:guid}/locate/{entryId:guid}/withdraw", (Guid id, Guid entryId, ReasonRequest request, ISender sender,
                IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                WithdrawAsync(id, WarrantHistoryKind.Locate, entryId, request, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a locate recorded in error, with the reason");
        warrants.MapPost("/{id:guid}/service", RecordServiceAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Record that the warrant was served; 201 with the entry's id. The warrant is then Served")
            .WithDescription("Needs warrant.serve. method Arrested names arrestId: a finalized arrest of the agency, of the warrant's subject, "
                + "that you may read (one that is not there or not readable is a 422; another person's is refused). servedAt is an "
                + "instant: send it with its offset or Z; byUserId a user of the agency or byText a name, one of them; confirmationId the "
                + "confirmation relied on. Refused once the warrant is closed.");
        warrants.MapPost("/{id:guid}/service/{entryId:guid}/withdraw", (Guid id, Guid entryId, ReasonRequest request, ISender sender,
                IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                WithdrawAsync(id, WarrantHistoryKind.Service, entryId, request, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a service recorded in error, with the reason; the warrant is active again")
            .WithDescription("Needs warrant.write. Refused while the subject's name record is deleted.");
        warrants.MapPost("/{id:guid}/status", RecordStatusAsync).Produces<WarrantStatusResult>(StatusCodes.Status201Created)
            .WithSummary("Record how the warrant was closed (recalled, quashed, expired, returned unserved, superseded, cancelled); 201 with what is left to do")
            .WithDescription("A recall or quash needs warrant.recall or warrant.write; every other kind warrant.write. cancelReason only with "
                + "Cancelled, supersededByWarrantId only with Superseded (a later warrant of the agency you can see: one that is not is a "
                + "422). A recall effective on or before a service may be recorded on a served warrant as a late recall. The answer's "
                + "reminder asks for the clear or cancel in the state file while the warrant is recorded as entered there.");
        warrants.MapPost("/{id:guid}/status/{entryId:guid}/withdraw", (Guid id, Guid entryId, ReasonRequest request, ISender sender,
                IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                WithdrawAsync(id, WarrantHistoryKind.Status, entryId, request, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a closing entry recorded in error, with the reason; the warrant is active again")
            .WithDescription("Needs warrant.write. Refused while the subject's name record is deleted.");
        warrants.MapPost("/{id:guid}/checks", RecordCheckAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Record the second-party check of the entry against the warrant; 201 with the entry's id")
            .WithDescription("Needs warrant.validate. Refused to whoever last changed the warrant's facts, to whoever made or recorded the "
                + "state file entry that stands, and, while none stands, to whoever entered the warrant (warrant.check.self). A check is "
                + "never withdrawn: a later change of the facts or a new state file entry supersedes it.");
        warrants.MapPost("/{id:guid}/validations", RecordValidationAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Record a validation with the court, clerk or prosecutor; 201 with the entry's id")
            .WithDescription("Needs warrant.validate. NoLongerValid leaves the warrant active, reading \"do not act on it\", until a closing "
                + "entry is recorded.");
        warrants.MapPost("/{id:guid}/validations/{entryId:guid}/withdraw", (Guid id, Guid entryId, ReasonRequest request, ISender sender,
                IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                WithdrawAsync(id, WarrantHistoryKind.Validation, entryId, request, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a validation recorded in error, with the reason")
            .WithDescription("Needs warrant.write and warrant.validate.");
        warrants.MapPost("/{id:guid}/state-file", RecordStateFileEntryAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Record what a terminal operator did in the state file (entered, modified, located, cleared, cancelled, purged); 201 with the entry's id")
            .WithDescription("Needs warrant.write. Sends nothing: it records what was done. number is the record number the state file "
                + "returned (letters and digits).");
        warrants.MapPost("/{id:guid}/state-file/{entryId:guid}/withdraw", (Guid id, Guid entryId, ReasonRequest request, ISender sender,
                IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                WithdrawAsync(id, WarrantHistoryKind.StateFileEntry, entryId, request, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a state file entry recorded in error, with the reason");

        warrants.MapPost("/active-for-names", ActiveForNamesAsync).Produces<IReadOnlyList<ActiveWarrantMarkerDto>>()
            .WithSummary("Which of up to 100 names have an active warrant in the agency's file: the marker in a name list")
            .WithDescription("Needs warrant.read and name.read. Body: { nameIds }. Names with none are left out. Follows merges. Under the "
                + "agency's RestrictedNotice setting a sealed active warrant you may not read makes the name restricted, with no count of "
                + "it. A POST so the ids stay out of URLs; nothing is changed.");

        var onName = api.MapGroup("/names/{id:guid}/warrants").WithTags("Warrants");
        onName.MapGet("/", ListForNameAsync).Produces<IReadOnlyList<WarrantOnNameDto>>()
            .WithSummary("The agency's warrants on the person, for their name record: a restricted notice first, then active ones, cautions first on each")
            .WithDescription("Needs warrant.read and name.read. Follows the person's merges. A restricted item (restricted: true, the agency's "
                + "RestrictedNotice setting for the sealed warrants you may not read) carries no id, number, type, court, charge or date, and "
                + "there is at most one, however many stand behind it. isSealed is true on a sealed warrant you may read (warrant.confidential). "
                + "A name not in your jurisdiction is a 404.");

        var onArrest = api.MapGroup("/arrests/{id:guid}/warrants").WithTags("Warrants");
        onArrest.MapGet("/", ListServedByArrestAsync).Produces<IReadOnlyList<WarrantListItemDto>>()
            .WithSummary("The warrants this arrest served")
            .WithDescription("Needs warrant.read and arrest.read. A sealed warrant you may not read is left out.");

        return warrants;
    }

    /// <summary>
    /// The warrant's enumerations as strings over HTTP, in reads, bodies and the OpenAPI document. They first reach the API
    /// here, so they may be strings from the start (the API skill, "Enums"); the domain, the audit trail and the outbox keep
    /// their own serialization.
    /// </summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<WarrantStatus>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantLevel>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantBondKind>());
        options.Converters.Add(new JsonStringEnumConverter<ExtraditionLimit>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantStateFileOwner>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantServiceMethod>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantStatusKind>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantCancelReason>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantSource>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantConfirmedWith>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantConfirmationOutcome>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantValidationContact>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantValidationOutcome>());
        options.Converters.Add(new JsonStringEnumConverter<WarrantStateFileEntryKind>());
    }

    private const string GetRouteName = "api.v1.warrants.get";

    private static Task<PagedResult<WarrantListItemDto>> ListAsync(
        [AsParameters] WarrantListParameters parameters, ISender sender, CancellationToken ct) =>
        PageAsync(parameters, search: null, sender, ct);

    private static Task<PagedResult<WarrantListItemDto>> SearchAsync(WarrantSearchRequest? filters, ISender sender, CancellationToken ct) =>
        PageAsync((filters ?? new()).ToParameters(), filters?.Search, sender, ct);

    private static Task<PagedResult<WarrantListItemDto>> PageAsync(
        WarrantListParameters parameters, string? search, ISender sender, CancellationToken ct) =>
        sender.Send(new GetWarrantsPageQuery(
            parameters.Status is { Length: > 0 } statuses ? statuses : null,
            parameters.TypeId,
            parameters.StateFileOwner,
            parameters.PastStatedExpiry ?? false,
            parameters.ValidationDueWithinDays,
            parameters.CheckPending ?? false,
            parameters.StateClearPending ?? false,
            parameters.NeedsAttention ?? false,
            parameters.SubjectNameId,
            parameters.ReceivedFrom,
            parameters.ReceivedTo,
            parameters.IssuedFrom,
            parameters.IssuedTo,
            string.IsNullOrWhiteSpace(search) ? null : search,
            parameters.Sort ?? WarrantSortFields.Received,
            parameters.Descending ?? true,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static Task<WarrantOptionsDto> GetOptionsAsync(ISender sender, CancellationToken ct) =>
        sender.Send(new GetWarrantOptionsQuery(), ct);

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetWarrantByIdQuery(id), ct) is { } warrant ? TypedResults.Ok(warrant) : NotFound();

    private static async Task<IResult> GetByRecordNumberAsync(long recordNumber, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetWarrantByRecordNumberQuery(recordNumber), ct) is { } warrant ? TypedResults.Ok(warrant) : NotFound();

    private static async Task<IResult> CreateAsync(
        CreateWarrantRequest request, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        CreateWarrantResult result;
        try
        {
            result = await sender.Send(request.ToCommand(), ct);
        }
        catch (InvalidOperationException ex) when (ReferencedRecord(ex) is { } referenced)
        {
            return referenced; // the subject's name, named in the body, that is not in the jurisdiction
        }

        // A role that may enter warrants but not read them gets the record number only, as the other areas answer.
        return await ReadAsync(result.Id, sender, ct) is not null
            ? TypedResults.Created(links.GetPathByName(http, GetRouteName, new { id = result.Id }), result)
            : TypedResults.Created((string?)null, new CreatedRecordResponse(result.RecordNumber));
    }

    private static Task<IResult> SaveAsync(
        Guid id, UpdateWarrantRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, () => sender.Send(request.ToCommand(id), ct), sender, users, user, ct);

    private static Task<IResult> LinkRecordsAsync(
        Guid id, LinkWarrantRecordsRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WithoutAnswerAsync(id, () => sender.Send(new LinkWarrantRecordsCommand(id, request.IncidentId, request.CitationId, request.CaseId), ct),
            sender, users, user, ct);

    private static Task<IResult> SealAsync(
        Guid id, ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WithoutAnswerAsync(id, () => sender.Send(new SealWarrantCommand(id, request.Reason ?? string.Empty), ct), sender, users, user, ct);

    private static Task<IResult> UnsealAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WithoutAnswerAsync(id, () => sender.Send(new UnsealWarrantCommand(id), ct), sender, users, user, ct);

    private static Task<IResult> DeleteAsync(
        Guid id, [FromBody] ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WithoutAnswerAsync(id, () => sender.Send(new SoftDeleteWarrantCommand(id, request.Reason ?? string.Empty), ct), sender, users, user, ct);

    private static Task<IResult> RestoreAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, () => sender.Send(new RestoreWarrantCommand(id), ct), sender, users, user, ct);

    private static Task<IResult> GetLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStatusAsync(Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new AcquireWarrantLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new RenewWarrantLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new ReleaseWarrantLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> TakeOverLockAsync(
        Guid id, TakeOverRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new TakeOverWarrantLockCommand(id, request.Reason ?? string.Empty, request.ExpectedHolderUserId),
            Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RecordConfirmationAsync(
        Guid id, WarrantConfirmationRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(request.ToCommand(id), ct), sender, users, user, ct);

    private static Task<IResult> RecordAttemptAsync(
        Guid id, WarrantAttemptRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(request.ToCommand(id), ct), sender, users, user, ct);

    private static Task<IResult> RecordLocateAsync(
        Guid id, WarrantLocateRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(request.ToCommand(id), ct), sender, users, user, ct);

    private static Task<IResult> RecordServiceAsync(
        Guid id, WarrantServiceRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(request.ToCommand(id), ct), sender, users, user, ct);

    private static Task<IResult> RecordStatusAsync(
        Guid id, WarrantStatusRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockedAsync(id, async () => TypedResults.Created((string?)null, await sender.Send(request.ToCommand(id), ct)), sender, users, user, ct);

    private static Task<IResult> RecordCheckAsync(
        Guid id, WarrantCheckRequest? request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(new RecordWarrantSecondPartyCheckCommand(id, request?.Note), ct), sender, users, user, ct);

    private static Task<IResult> RecordValidationAsync(
        Guid id, WarrantValidationRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(request.ToCommand(id), ct), sender, users, user, ct);

    private static Task<IResult> RecordStateFileEntryAsync(
        Guid id, WarrantStateFileEntryRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        EntryAsync(id, () => sender.Send(request.ToCommand(id), ct), sender, users, user, ct);

    private static Task<IResult> WithdrawAsync(
        Guid id, WarrantHistoryKind kind, Guid entryId, ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user,
        CancellationToken ct) =>
        WithoutAnswerAsync(id, () => sender.Send(new WithdrawWarrantEntryCommand(id, kind, entryId, request.Reason ?? string.Empty), ct),
            sender, users, user, ct);

    private static Task<IReadOnlyList<ActiveWarrantMarkerDto>> ActiveForNamesAsync(
        ActiveWarrantsForNamesRequest request, ISender sender, CancellationToken ct) =>
        sender.Send(new GetActiveWarrantsForNamesQuery(request.NameIds!), ct);

    /// <summary>
    /// The agency's warrants on that name id (and the names merged into it), as the list's subjectNameId filter lists
    /// them, so a deleted name's closed warrants still show. When there are none, the query itself tells a name that is
    /// not there (another jurisdiction's, deleted, or none) apart, null and a 404, without reading the name: a read here
    /// would add a View of the person to the access trail for every empty section.
    /// </summary>
    private static async Task<IResult> ListForNameAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetWarrantsForNameQuery(id), ct) is { } warrants
            ? TypedResults.Ok(warrants)
            : ApiProblems.NotFound("name", "jurisdiction");

    private static async Task<IResult> ListServedByArrestAsync(Guid id, ISender sender, CancellationToken ct) =>
        TypedResults.Ok(await sender.Send(new GetWarrantsServedByArrestQuery(id), ct));

    /// <summary>
    /// The warrant read back after a write, or null when the caller's roles may write warrants but not read them (agencies
    /// edit their roles).
    /// </summary>
    private static Task<WarrantDto?> ReadAsync(Guid id, ISender sender, CancellationToken ct) =>
        ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetWarrantByIdQuery(id), ct));

    /// <summary>A save or a restore: 200 with the warrant read back (its advisories and new version), 204 when the caller may not read it.</summary>
    private static Task<IResult> ChangeAsync(
        Guid id, Func<Task> send, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockedAsync(id, async () =>
        {
            await send();
            return await ReadAsync(id, sender, ct) is { } warrant ? TypedResults.Ok(warrant) : TypedResults.NoContent();
        }, sender, users, user, ct);

    /// <summary>A history entry recorded: 201 with its id. No route reads one entry: it is in the warrant's history.</summary>
    private static Task<IResult> EntryAsync(
        Guid id, Func<Task<Guid>> send, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockedAsync(id, async () => TypedResults.Created((string?)null, new CreatedItemResponse(await send())), sender, users, user, ct);

    private static Task<IResult> WithoutAnswerAsync(
        Guid id, Func<Task> send, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockedAsync(id, async () =>
        {
            await send();
            return TypedResults.NoContent();
        }, sender, users, user, ct);

    /// <summary>
    /// Sends a write to the warrant: a lock refusal is the 409 naming the holder (<see cref="ApiRecordWrites.LockConflictAsync"/>),
    /// an entry id in the route that is not on the warrant as that kind (the domain's <see cref="Warrant.EntryNotFoundCode"/>) is
    /// a 404 <c>not-found</c>, as
    /// a child the route names under its parent is, and a record the body names that is not there a 422
    /// (<see cref="ReferencedRecord"/>). Any other refusal is mapped by <see cref="ApiProblems"/>.
    /// </summary>
    private static async Task<IResult> LockedAsync(
        Guid id, Func<Task<IResult>> send, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            return await send();
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await ApiRecordWrites.LockConflictAsync(ex, Locked(id, sender), sender, users, user, ct);
        }
        catch (DomainException ex) when (ex.Code == Warrant.EntryNotFoundCode)
        {
            return ApiProblems.Problem(StatusCodes.Status404NotFound, ApiProblems.NotFoundCode, "Not found", ex.Message);
        }
        catch (InvalidOperationException ex) when (ReferencedRecord(ex) is { } referenced)
        {
            return referenced;
        }
    }

    /// <summary>
    /// A record the body names that is not there (the subject's name, a linked incident, citation or case, the arrest that
    /// served the warrant, an attempt's location): a 422, so a client does not take the route's warrant for gone. The route's
    /// own warrant not found stays the 404 <see cref="ApiProblems"/> gives it.
    /// </summary>
    private static IResult? ReferencedRecord(InvalidOperationException exception) =>
        RequestExceptionClassifier.NotFoundRecordType(exception.Message) == "warrant"
            ? null
            : ApiProblems.ForReferencedRecord(exception);

    private static LockedRecord Locked(Guid id, ISender sender) => new(LockableRecord.Warrant, id, async ct =>
        await sender.Send(new GetWarrantByIdQuery(id), ct) is { } warrant
            ? new LockState(warrant.IsLocked, warrant.LockedByUserId)
            : null);

    private static IResult NotFound() => ApiProblems.NotFound("warrant");
}

/// <summary>
/// The warrant list's filters, sort and page as query string values. Every one is optional. No number is a filter here: a
/// warrant, court case or record number search is the body of <c>POST /warrants/search</c> (<see cref="WarrantSearchRequest"/>).
/// </summary>
/// <param name="Status">Any of these statuses; repeat the parameter for more than one.</param>
/// <param name="TypeId">An item of the agency's WarrantType picklist.</param>
/// <param name="StateFileOwner">Who enters the warrant in the state file.</param>
/// <param name="PastStatedExpiry">True: active warrants past the expiry date written on them.</param>
/// <param name="ValidationDueWithinDays">The validation worklist: active warrants this agency enters whose validation falls due
/// within this many days (0 to 365; 0 is overdue or due today).</param>
/// <param name="CheckPending">True: active warrants this agency enters with no standing second-party check.</param>
/// <param name="StateClearPending">True: closed here while still recorded as in the state file.</param>
/// <param name="NeedsAttention">True: anything a person must act on (see the route's description).</param>
/// <param name="SubjectNameId">Warrants on this person (a name id).</param>
/// <param name="ReceivedFrom">Received on or after this date.</param>
/// <param name="ReceivedTo">Received on or before this date.</param>
/// <param name="IssuedFrom">Issued on or after this date.</param>
/// <param name="IssuedTo">Issued on or before this date.</param>
/// <param name="Sort">One of <see cref="WarrantSortFields"/>: received (the default), issued, num.</param>
/// <param name="Descending">True (the default) puts the newest, or the highest record number, first.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record WarrantListParameters(
    WarrantStatus[]? Status = null,
    Guid? TypeId = null,
    WarrantStateFileOwner? StateFileOwner = null,
    bool? PastStatedExpiry = null,
    int? ValidationDueWithinDays = null,
    bool? CheckPending = null,
    bool? StateClearPending = null,
    bool? NeedsAttention = null,
    Guid? SubjectNameId = null,
    DateOnly? ReceivedFrom = null,
    DateOnly? ReceivedTo = null,
    DateOnly? IssuedFrom = null,
    DateOnly? IssuedTo = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null);

/// <summary>
/// The body of <c>POST /warrants/search</c>: every filter of <see cref="WarrantListParameters"/>, under the same names, and
/// <paramref name="Search"/>, which only a body carries. Every one is optional.
/// </summary>
/// <param name="Search">The record number, the warrant number or the court's case number, ignoring case.</param>
public sealed record WarrantSearchRequest(
    WarrantStatus[]? Status = null,
    Guid? TypeId = null,
    WarrantStateFileOwner? StateFileOwner = null,
    bool? PastStatedExpiry = null,
    int? ValidationDueWithinDays = null,
    bool? CheckPending = null,
    bool? StateClearPending = null,
    bool? NeedsAttention = null,
    Guid? SubjectNameId = null,
    DateOnly? ReceivedFrom = null,
    DateOnly? ReceivedTo = null,
    DateOnly? IssuedFrom = null,
    DateOnly? IssuedTo = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null,
    string? Search = null)
{
    public WarrantListParameters ToParameters() => new(
        Status, TypeId, StateFileOwner, PastStatedExpiry, ValidationDueWithinDays, CheckPending, StateClearPending, NeedsAttention,
        SubjectNameId, ReceivedFrom, ReceivedTo, IssuedFrom, IssuedTo, Sort, Descending, Page, PageSize);

    /// <summary>Never prints the search, a court document's number, so the request is safe in a log or exception message.</summary>
    public override string ToString() => $"{nameof(WarrantSearchRequest)} {{ Page = {Page} }}";
}

/// <summary>
/// A warrant's facts as entered or corrected: every field of <see cref="WarrantDetails"/> under the same names. The first ten
/// are what a warrant must state (the validator refuses one left empty); the level and extradition are required in the body
/// (D10, D13), so one left out is a 400 rather than "felony, full extradition". The rest are optional: left out, a field is
/// empty (cleared, on a correction), the bond is not stated and the agency enters the warrant in the state file itself.
/// </summary>
public sealed record WarrantDetailsRequest(
    Guid TypeId,
    string? WarrantNumber,
    string? IssuingCourtName,
    DateOnly IssuedOn,
    DateOnly ReceivedOn,
    Guid SubjectNameId,
    string? SubjectNameAsOnWarrant,
    [property: JsonRequired] WarrantLevel Level,
    IReadOnlyList<WarrantChargeInput>? Charges,
    [property: JsonRequired] ExtraditionLimit Extradition,
    string? CourtCaseNumber = null,
    string? IssuingCourtOri = null,
    string? IssuingState = null,
    string? JudgeName = null,
    DateOnly? ExpiresOn = null,
    DateOnly? SubjectDateOfBirthOnWarrant = null,
    WarrantBondKind BondKind = WarrantBondKind.NotStated,
    decimal? BondAmount = null,
    Guid? BondTypeId = null,
    string? BondNote = null,
    IReadOnlyList<Guid>? CautionIds = null,
    string? CautionNote = null,
    string? ExtraditionLimits = null,
    WarrantStateFileOwner StateFileOwner = WarrantStateFileOwner.ThisAgency,
    string? OwnerAgencyName = null,
    string? OwnerAgencyOri = null,
    string? NotEnteredReason = null,
    string? PaperLocation = null,
    string? Notes = null)
{
    /// <summary>Field for field; a list left out or sent as null is passed on as null, for the validator to refuse on its field.</summary>
    public WarrantDetails ToDetails() => new()
    {
        TypeId = TypeId,
        WarrantNumber = WarrantNumber ?? string.Empty,
        CourtCaseNumber = CourtCaseNumber,
        IssuingCourtName = IssuingCourtName ?? string.Empty,
        IssuingCourtOri = IssuingCourtOri,
        IssuingState = IssuingState,
        JudgeName = JudgeName,
        IssuedOn = IssuedOn,
        ReceivedOn = ReceivedOn,
        ExpiresOn = ExpiresOn,
        SubjectNameId = SubjectNameId,
        SubjectNameAsOnWarrant = SubjectNameAsOnWarrant ?? string.Empty,
        SubjectDateOfBirthOnWarrant = SubjectDateOfBirthOnWarrant,
        Level = Level,
        Charges = Charges!,
        BondKind = BondKind,
        BondAmount = BondAmount,
        BondTypeId = BondTypeId,
        BondNote = BondNote,
        CautionIds = CautionIds ?? [],
        CautionNote = CautionNote,
        Extradition = Extradition,
        ExtraditionLimits = ExtraditionLimits,
        StateFileOwner = StateFileOwner,
        OwnerAgencyName = OwnerAgencyName,
        OwnerAgencyOri = OwnerAgencyOri,
        NotEnteredReason = NotEnteredReason,
        PaperLocation = PaperLocation,
        Notes = Notes,
    };

    /// <summary>Never prints a name or number as written, so the request is safe in a log or exception message.</summary>
    public override string ToString() => $"{nameof(WarrantDetailsRequest)} {{ TypeId = {TypeId} }}";
}

/// <summary>Entering a warrant: its details, as <see cref="CreateWarrantCommand"/> takes them.</summary>
public sealed record CreateWarrantRequest(WarrantDetailsRequest? Details)
{
    public CreateWarrantCommand ToCommand() => new(Details?.ToDetails()!);
}

/// <summary>Correcting a warrant: every field of its details (a field left out is cleared), and the version the edit began with.</summary>
public sealed record UpdateWarrantRequest(WarrantDetailsRequest? Details, Guid? ExpectedVersion = null)
{
    public UpdateWarrantCommand ToCommand(Guid id) => new(id, Details?.ToDetails()!, ExpectedVersion);
}

/// <summary>
/// The incident, citation and case the warrant came from: all three are required (null for none), so a misspelt key is a
/// 400 rather than a link cleared. A link the caller cannot see is kept whatever is sent for it.
/// </summary>
public sealed record LinkWarrantRecordsRequest(
    [property: JsonRequired] Guid? IncidentId,
    [property: JsonRequired] Guid? CitationId,
    [property: JsonRequired] Guid? CaseId);

/// <summary>A confirmation before service (D31). <paramref name="ConfirmedAt"/> is an instant with its offset.</summary>
public sealed record WarrantConfirmationRequest(
    [property: JsonRequired] DateTimeOffset ConfirmedAt,
    [property: JsonRequired] WarrantConfirmedWith With,
    [property: JsonRequired] WarrantConfirmationOutcome Outcome,
    string? WithWhom = null,
    string? Note = null)
{
    public RecordWarrantConfirmationCommand ToCommand(Guid id) =>
        new(id, new WarrantConfirmationInput(ConfirmedAt.UtcDateTime, With, Outcome, WithWhom, Note));
}

/// <summary>A service attempt (D16). <paramref name="AttemptedAt"/> is an instant with its offset.</summary>
public sealed record WarrantAttemptRequest(
    [property: JsonRequired] DateTimeOffset AttemptedAt,
    Guid ResultId,
    Guid? ByUserId = null,
    string? ByText = null,
    string? AddressTried = null,
    Guid? LocationId = null,
    string? Note = null)
{
    public RecordWarrantServiceAttemptCommand ToCommand(Guid id) =>
        new(id, new WarrantAttemptInput(AttemptedAt.UtcDateTime, ResultId, ByUserId, ByText, AddressTried, LocationId, Note));
}

/// <summary>Another agency holds the person on this warrant (D33).</summary>
public sealed record WarrantLocateRequest(string? HoldingAgency, DateOnly HeldSince, string? HoldingReference = null, string? Pickup = null)
{
    public RecordWarrantLocateCommand ToCommand(Guid id) =>
        new(id, new WarrantLocateInput(HoldingAgency ?? string.Empty, HeldSince, HoldingReference, Pickup));
}

/// <summary>The warrant served (D15). <paramref name="ServedAt"/> is an instant with its offset.</summary>
public sealed record WarrantServiceRequest(
    [property: JsonRequired] WarrantServiceMethod Method,
    [property: JsonRequired] DateTimeOffset ServedAt,
    Guid? ArrestId = null,
    Guid? ByUserId = null,
    string? ByText = null,
    string? Place = null,
    Guid? ConfirmationId = null,
    string? Note = null)
{
    public RecordWarrantServiceCommand ToCommand(Guid id) =>
        new(id, new WarrantServiceInput(Method, ServedAt.UtcDateTime, ArrestId, ByUserId, ByText, Place, ConfirmationId, Note));
}

/// <summary>A closing entry other than service (D5).</summary>
public sealed record WarrantStatusRequest(
    [property: JsonRequired] WarrantStatusKind Kind,
    DateOnly EffectiveOn,
    DateOnly LearnedOn,
    [property: JsonRequired] WarrantSource LearnedFrom,
    WarrantCancelReason? CancelReason = null,
    Guid? SupersededByWarrantId = null,
    string? Note = null)
{
    public RecordWarrantStatusCommand ToCommand(Guid id) =>
        new(id, new WarrantStatusInput(Kind, EffectiveOn, LearnedOn, LearnedFrom, CancelReason, SupersededByWarrantId, Note));
}

/// <summary>The second-party check (D17): an optional note.</summary>
public sealed record WarrantCheckRequest(string? Note = null);

/// <summary>A validation (D18).</summary>
public sealed record WarrantValidationRequest(
    DateOnly ValidatedOn,
    [property: JsonRequired] WarrantValidationContact ContactKind,
    [property: JsonRequired] WarrantValidationOutcome Outcome,
    string? Contact = null,
    string? Note = null)
{
    public RecordWarrantValidationCommand ToCommand(Guid id) =>
        new(id, new WarrantValidationInput(ValidatedOn, ContactKind, Outcome, Contact, Note));
}

/// <summary>What a terminal operator did in the state file (D19).</summary>
public sealed record WarrantStateFileEntryRequest(
    [property: JsonRequired] WarrantStateFileEntryKind Kind,
    DateOnly On,
    Guid? ByUserId = null,
    string? ByText = null,
    string? Number = null,
    string? Note = null)
{
    public RecordWarrantStateFileEntryCommand ToCommand(Guid id) =>
        new(id, new WarrantStateFileEntryInput(Kind, On, ByUserId, ByText, Number, Note));
}

/// <summary>The names of a list page whose markers are wanted, at most 100.</summary>
public sealed record ActiveWarrantsForNamesRequest(IReadOnlyList<Guid>? NameIds);
