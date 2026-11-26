using System.Security.Claims;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges.Queries.GetChargesByIncident;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.RenewIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Incidents.Queries.SearchIncidents;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.UI.Api;

/// <summary>
/// Incidents over HTTP: list and search, read, create, edit under the record lock, and narratives. Each endpoint
/// sends the MediatR request the incident pages send (see <c>IncidentService</c> and <c>NarrativeService</c>), so
/// permissions, validation, the demo quota, lock ownership and lifecycle rules are the server's, not the
/// endpoint's. The tenant query filters decide what exists: another agency's incident is a 404.
/// </summary>
/// <remarks>
/// Editing follows the page: acquire the lock, save (renewing the lock while the edit takes longer than the agency's
/// lock timeout, 10 minutes by default), then release it. A save without the lock, or while another user holds it,
/// is a 409 that names the holder.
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
                + $"over {ListPaging.MaxPageSize} is a 400. Archived reports are included, so hiddenArchivedCount is always 0.");
        incidents.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName)
            .WithSummary("One incident");
        incidents.MapPost("/", CreateAsync)
            .WithSummary("Create a draft incident");
        incidents.MapPut("/{id:guid}", SaveAsync)
            .WithSummary("Save the incident's fields and charge links (requires the lock)");

        incidents.MapPost("/{id:guid}/lock", AcquireLockAsync)
            .WithSummary("Acquire the incident's edit lock");
        incidents.MapPost("/{id:guid}/lock/renew", RenewLockAsync)
            .WithSummary("Renew the edit lock you hold");
        incidents.MapDelete("/{id:guid}/lock", ReleaseLockAsync)
            .WithSummary("Release the edit lock you hold");

        incidents.MapGet("/{id:guid}/narratives", ListNarrativesAsync)
            .WithSummary("The incident's narratives, in display order");
        incidents.MapPost("/{id:guid}/narratives", AddNarrativeAsync)
            .WithSummary("Add a narrative (or a supplement) to the incident");

        incidents.MapGet("/{id:guid}/charges", ListChargesAsync)
            .WithSummary("The charges linked to the incident");

        return incidents;
    }

    private const string GetRouteName = "api.v1.incidents.get";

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
            parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetIncidentByIdQuery(id), ct) is { } incident
            ? TypedResults.Ok(incident)
            : ApiProblems.NotFound("incident");

    private static async Task<IResult> CreateAsync(CreateIncidentRequest request, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var recordNumber = await sender.Send(new CreateIncidentCommand(request.ToDetails()), ct);

        // The create has happened: whatever the read-back says, answer 201 so a client does not create it twice.
        var incident = await ReadBackAsync(() => sender.Send(new GetIncidentByRecordNumberQuery(recordNumber), ct));
        return incident is null
            ? TypedResults.Created((string?)null, new CreatedRecordResponse(recordNumber))
            : TypedResults.Created(links.GetPathByName(http, GetRouteName, new { id = incident.Id }), incident);
    }

    private static async Task<IResult> SaveAsync(Guid id, UpdateIncidentRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            await sender.Send(new SaveIncidentPageCommand(
                id,
                request.ToDetails(),
                request.LocationId,
                request.OccurredOn?.UtcDateTime,
                request.ChargeIdsToAdd,
                request.ChargeIdsToRemove,
                request.OccurredOnTimeZoneId), ct);
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await LockConflictAsync(id, ex, sender, users, user, ct);
        }

        // Saved. A role that may write but not read gets 204 rather than a 403 for a change that was made.
        return await ReadBackAsync(() => sender.Send(new GetIncidentByIdQuery(id), ct)) is { } saved
            ? TypedResults.Ok(saved)
            : TypedResults.NoContent();
    }

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockStepAsync(id, new AcquireIncidentLockCommand(id), sender, users, user, ct);

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockStepAsync(id, new RenewIncidentLockCommand(id), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockStepAsync(id, new ReleaseIncidentLockCommand(id), sender, users, user, ct);

    private static async Task<IResult> LockStepAsync(Guid id, IRequest command, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            await sender.Send(command, ct);
            return TypedResults.NoContent();
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await LockConflictAsync(id, ex, sender, users, user, ct);
        }
    }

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
            NarrativeOwnerTypes.Incident, id, request.Title ?? string.Empty, request.Content ?? string.Empty, request.AsSupplement), ct);

        // The Location is the incident's narrative list; narratives have no route of their own yet.
        var narratives = await ReadBackAsync(() => sender.Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, id), ct));
        object body = narratives?.FirstOrDefault(n => n.RecordNumber == recordNumber) is { } narrative
            ? narrative
            : new CreatedRecordResponse(recordNumber);
        return TypedResults.Created($"{ApiRoutes.V1}/incidents/{id}/narratives", body);
    }

    private static async Task<IResult> ListChargesAsync(Guid id, ISender sender, CancellationToken ct)
    {
        if (await sender.Send(new GetIncidentByIdQuery(id), ct) is null)
            return ApiProblems.NotFound("incident");

        return TypedResults.Ok(await sender.Send(new GetChargesByIncidentQuery(id), ct));
    }

    /// <summary>
    /// Reads a record back after a write. Null when the caller's roles may write it but not read it (agencies edit
    /// their roles): the write stands, so the answer must still report success rather than a 403.
    /// </summary>
    private static async Task<T?> ReadBackAsync<T>(Func<Task<T>> read) where T : class?
    {
        try
        {
            return await read();
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// A 409 for a lock refusal, naming the holder when someone else holds a live lock (the read reports the lock as
    /// it stands now, so an expired lock names nobody). A record the caller cannot see is still a 404.
    /// </summary>
    private static async Task<IResult> LockConflictAsync(
        Guid id, DomainException refusal, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        IncidentDto? incident;
        try
        {
            incident = await sender.Send(new GetIncidentByIdQuery(id), ct);
        }
        catch (UnauthorizedAccessException)
        {
            // May edit but not read: still the lock refusal, without the holder.
            return ApiProblems.Problem(StatusCodes.Status409Conflict, refusal.Code, "Record lock", refusal.Message);
        }

        if (incident is null)
            return ApiProblems.NotFound("incident");

        var me = Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : Guid.Empty;
        if (incident is not { IsLocked: true, LockedByUserId: { } holder } || holder == me)
            return ApiProblems.Problem(StatusCodes.Status409Conflict, refusal.Code, "Record lock", refusal.Message);

        var name = await users.GetDisplayNameAsync(holder, ct);
        return ApiProblems.Problem(StatusCodes.Status409Conflict, refusal.Code, "Record lock",
            $"{name ?? "Another user"} is editing this incident. Try again when they release it.",
            new Dictionary<string, object?> { ["lockedBy"] = new LockHolderResponse(holder, name) });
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

/// <summary>The incident search's term and page as query string values. Every one is optional.</summary>
/// <param name="Q">Contained in the record number, incident number, description, CFS or local number. Empty lists the newest incidents.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record IncidentSearchParameters(
    string? Q = null,
    int? Page = null,
    int? PageSize = null);
