using System.Security.Claims;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.ReleaseLocationLock;
using Modules.Records.Application.Locations.Commands.RenewLocationLock;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Locations.Queries.GetLocationByRecordNumber;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.UI.Api;

/// <summary>
/// The Master Location Index over HTTP: list and filter, read, create, and edit under the record lock. Each endpoint
/// sends the MediatR request the Locations pages send (see <c>LocationService</c>), so permissions, validation, the
/// demo quota and lock ownership are the server's. Locations are shared by every agency in the jurisdiction (issue
/// #118); a location in another jurisdiction is a 404.
/// </summary>
public static class LocationApiEndpoints
{
    public static RouteGroupBuilder MapLocationApi(this RouteGroupBuilder api)
    {
        var locations = api.MapGroup("/locations").WithTags("Locations");

        locations.MapGet("/", ListAsync)
            .WithSummary("One page of the jurisdiction's locations, filtered and sorted as on the Locations list")
            .WithDescription($"Every filter is optional and ignores case: addressContains matches the street, \"number street\" or the common place name, "
                + $"city and commonPlaceName are contains, zip is starts-with. pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");
        locations.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<LocationDto>()
            .WithSummary("One location");
        locations.MapPost("/", CreateAsync)
            .WithSummary("Create a location");
        locations.MapPut("/{id:guid}", SaveAsync)
            .WithSummary("Save the location's details (requires the lock while someone else may hold it)")
            .WithDescription("Replaces every field in the body; a field left out is cleared.");

        locations.MapPost("/{id:guid}/lock", AcquireLockAsync)
            .WithSummary("Acquire the location's edit lock");
        locations.MapPost("/{id:guid}/lock/renew", RenewLockAsync)
            .WithSummary("Renew the edit lock you hold");
        locations.MapDelete("/{id:guid}/lock", ReleaseLockAsync)
            .WithSummary("Release the edit lock you hold");

        return locations;
    }

    private const string GetRouteName = "api.v1.locations.get";

    private static Task<PagedResult<LocationDto>> ListAsync([AsParameters] LocationListParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetLocationsPageQuery(
            NullIfBlank(parameters.AddressContains),
            NullIfBlank(parameters.City),
            parameters.StateId,
            NullIfBlank(parameters.Zip),
            NullIfBlank(parameters.CommonPlaceName),
            parameters.Sort ?? LocationListSortFields.RecordNumber,
            parameters.Descending ?? true,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetLocationByIdQuery(id), ct) is { } location
            ? TypedResults.Ok(location)
            : ApiProblems.NotFound("location", "jurisdiction");

    private static async Task<IResult> CreateAsync(LocationRequest request, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var recordNumber = await sender.Send(request.ToCommand(), ct);

        // The create has happened: whatever the read-back says, answer 201 so a client does not create it twice.
        var location = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetLocationByRecordNumberQuery(recordNumber), ct));
        return location is null
            ? TypedResults.Created((string?)null, new CreatedRecordResponse(recordNumber))
            : TypedResults.Created(links.GetPathByName(http, GetRouteName, new { id = location.Id }), location);
    }

    private static async Task<IResult> SaveAsync(Guid id, LocationRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            await sender.Send(request.ToUpdateCommand(id), ct);
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await ApiRecordWrites.LockConflictAsync(ex, Locked(id, sender), users, user, ct);
        }

        // Saved. A role that may write but not read gets 204 rather than a 403 for a change that was made.
        return await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetLocationByIdQuery(id), ct)) is { } saved
            ? TypedResults.Ok(saved)
            : TypedResults.NoContent();
    }

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStepAsync(new AcquireLocationLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStepAsync(new RenewLocationLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStepAsync(new ReleaseLocationLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static LockedRecord Locked(Guid id, ISender sender) => new("location", async ct =>
        await sender.Send(new GetLocationByIdQuery(id), ct) is { } location
            ? new LockState(location.IsLocked, location.LockedByUserId)
            : null, "jurisdiction");

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>The Locations list's filters, sort and page as query string values. Every one is optional.</summary>
/// <param name="StateId">The state picklist item's id.</param>
/// <param name="Sort">One of <see cref="LocationListSortFields"/>: num (the default), address, city, zip, place.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record LocationListParameters(
    string? AddressContains = null,
    string? City = null,
    Guid? StateId = null,
    string? Zip = null,
    string? CommonPlaceName = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null);
