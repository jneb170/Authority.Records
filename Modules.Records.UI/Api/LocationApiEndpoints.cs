using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.ReleaseLocationLock;
using Modules.Records.Application.Locations.Commands.RenewLocationLock;
using Modules.Records.Application.Locations.Commands.RestoreLocation;
using Modules.Records.Application.Locations.Commands.SoftDeleteLocation;
using Modules.Records.Application.Locations.Commands.TakeOverLocationLock;
using Modules.Records.Application.Locations.Commands.VerifyLocation;
using Modules.Records.Application.Locations.Queries.FindLocationMatches;
using Modules.Records.Application.Locations.Queries.GetLocationAreas;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Locations.Queries.GetLocationMapSettings;
using Modules.Records.Application.Locations.Queries.GetLocationByRecordNumber;
using Modules.Records.Application.Locations.Queries.GetLocationReviewQueue;
using Modules.Records.Application.Locations.PremiseNotes;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Names.Organizations.People;

namespace Modules.Records.UI.Api;

/// <summary>
/// The Master Location Index over HTTP: list and filter, read, create, edit under the record lock, delete and restore. Each endpoint
/// sends the MediatR request the classic location pages sent (the location screens are React only since classic
/// retirement A4), so permissions, validation, the demo quota and lock ownership are the server's. Locations are shared by every agency in the jurisdiction (issue
/// #118); a location in another jurisdiction is a 404.
/// </summary>
public static class LocationApiEndpoints
{
    public static RouteGroupBuilder MapLocationApi(this RouteGroupBuilder api)
    {
        var locations = api.MapGroup("/locations").WithTags("Locations");

        locations.MapGet("/", ListAsync)
            .WithSummary("One page of the jurisdiction's locations, filtered and sorted as on the Locations list")
            .WithDescription($"Every filter is optional and ignores case: addressContains matches the street (either street of an intersection, or both, "
                + $"\"15th St & K Ave\"), \"number street\" or any of the place's names, "
                + $"city and commonPlaceName are contains, zip is starts-with. pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");
        locations.MapPost("/search", (LocationSearchRequest? filters, ISender sender, CancellationToken ct) => sender.Send((filters ?? new()).ToQuery(), ct))
            .WithSummary("The Locations list, with its filters in the body: what to send when a filter holds what a person typed")
            .WithDescription("The filters, limits and answer of GET /locations, and more filters, which only this takes. kind is a kind of location. "
                + "streetNumberFrom and streetNumberTo are a range of street numbers, both included, on the street in addressContains, which then "
                + "matches the street alone; a street number counts by the digits it begins with, so \"1234-1240\" is 1234, \"91-1030\" is 91 and "
                + "\"N54W16164\" is in no range. crossStreetContains finds the intersections with that street. placeName matches any of a place's names. "
                + $"nearLatitude, nearLongitude and radiusMeters ({GetLocationsPageQueryValidator.MinRadiusMeters} to "
                + $"{GetLocationsPageQueryValidator.MaxRadiusMeters}), given together, find the locations with a point that near, nearest first unless sort says "
                + "otherwise. areaLayerId and areaCode, given together, find the locations that are in that area of the agency's own layer today (a "
                + "beat, a district); one saved a moment ago may take some seconds to appear. A POST so that an address never travels in a URL, which proxy logs and browser history keep. Nothing is changed.");
        locations.MapPost("/matches", (FindLocationMatchesQuery query, ISender sender, CancellationToken ct) => sender.Send(query, ct))
            .WithSummary("Search before create: the locations that may be the one described, best first, with what matched")
            .WithDescription("The parts of a location as far as they are typed, at least a street, a place name or coordinates. At most 20. A strong match has the "
                + "same kind and the same address and unit, the same two streets in either order, or, for a named place, one of its names in the same "
                + "city. The others only support: another unit of the building, another kind of place at the address, a point within 15 meters. "
                + "excludeLocationId leaves out the location being edited. A deleted location, marked so, is listed only for users who may see deleted "
                + "ones. A POST so that an address never travels in a URL. Nothing is created or changed.");
        locations.MapPost("/review-queue", (LocationReviewQueueRequest? request, ISender sender, CancellationToken ct) => sender.Send((request ?? new()).ToQuery(), ct))
            .WithSummary("The locations to look at, for users who may change them, each with every reason why")
            .WithDescription("Roadmap 1.12. The places with a hazard note that is out of date first, then the newest location. reasons keeps the locations with one of: "
                + "NoteLapsed (your agency's hazard note there was not reviewed in time and is out of view), NoteDue (it is past its review day), "
                + $"Unverified (nobody verified it, your agency's address ranges do not have it, and a report entered in the last {LocationReviewReasons.RecentDays} days used it), "
                + "CoordinatesUnreadable, PossibleIntersection (nobody verified it, and it is a street address with no number that reads as two streets), NoCoordinates (a report used it, "
                + "and its beat or other area is not known without a point) or OutsideAreas (a report used it, nobody verified it, and its point is in none of your agency's areas). "
                + "Left out, all of them. Only reports you may open count, and no answer names one. "
                + $"page is 1-based; pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400. Nothing is changed.");
        locations.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<LocationDto>()
            .WithSummary("One location");
        locations.MapGet("/{id:guid}/organizations", GetOrganizationsAsync).Produces<PagedResult<LocationOrganizationDto>>()
            .WithSummary("Organizations here: the open organizations whose premises is the location today, with their key holders and emergency contacts")
            .WithDescription("Roadmap 1.13. An organization's premises is its primary or secondary location, or an address of the Premises type in "
                + "force today. Each lists its current KeyHolder and EmergencyContact contacts, with the row's after-hours phone (phone) and the "
                + "contact's own (namePhone), and dueForReviewSince under your agency's OrganizationContactReviewMonths. Names pass the name "
                + "index's filter, so a role without name.read gets an empty page. "
                + $"page is 1-based; pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");
        locations.MapGet("/{id:guid}/areas", GetAreasAsync).Produces<IReadOnlyList<LocationAreaDto>>()
            .WithSummary("Which beat, district and other area of your agency's layers the location is in today")
            .WithDescription("Roadmap 1.12. One entry for each of the agency's area layers with a version in force today, by the layer's name; none when it has "
                + "no such layer. method says how it is known: AddressRange (the layer's table of streets has the address, and addressMatched is true), "
                + "Polygon (the location's point is in the area), NoCoordinates (not known: the location has no point) or "
                + "OutsideAreas (its point is in none). With the last two there is no area, and the table does not have the address, or has it in two areas "
                + "and the location does not say which. Another agency that shares the location has areas of its own, which are not told here.");
        MapPremiseNotes(locations);
        locations.MapGet("/map-settings", (ISender sender, CancellationToken ct) => sender.Send(new GetLocationMapSettingsQuery(), ct))
            .WithSummary("What a location map needs: the jurisdiction's Google Maps browser key (null: no map), and where the map starts")
            .WithDescription("For users who may read locations, as the location pages give it. The start point is the agency's MapStartCoordinates, else the center of the United States.");
        locations.MapGet("/by-number/{recordNumber:long}", GetByRecordNumberAsync).Produces<LocationDto>()
            .WithSummary("One location, by its record number (the number in the Locations pages' addresses)");
        locations.MapPost("/", CreateAsync).Produces<LocationDto>(StatusCodes.Status201Created)
            .WithSummary("Create a location")
            .WithDescription("201 with the record; or with only { recordNumber } when your roles may create but not read it. With checkMatches, a strong match "
                + "in the index is a 409 (location.possible-duplicate) listing the matches, where the agency's LocationDuplicateOnCreate is Confirm: "
                + "send again with each one's id in confirmedDifferentFrom, or use the location that is there.");
        locations.MapPut("/{id:guid}", SaveAsync).Produces<LocationDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save the location's details (requires the lock while someone else may hold it)")
            .WithDescription("Replaces every field in the body; a field left out is cleared. With checkMatches, a save that changes the kind or the "
                + "address, or gives a named place a new name, meets the duplicate check as a create does (409 location.possible-duplicate).");
        locations.MapPost("/{id:guid}/verify", VerifyAsync).Produces<LocationDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Verify the location: you have checked that it is right as recorded (requires the lock while someone else may hold it)")
            .WithDescription("Roadmap 1.12. verificationStatus becomes Verified and verifiedAtUtc is now, for every agency that shares the location, until a change to "
                + "where it is makes it Unverified again. Nothing else changes. expectedVersion is the version you checked: a location changed since is a 409 "
                + "(concurrency). A verified location can be verified again.");
        locations.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete the location (it can be restored)");
        locations.MapPost("/{id:guid}/restore", RestoreAsync).Produces<LocationDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Restore a deleted location");

        locations.MapGet("/{id:guid}/lock", GetLockAsync).Produces<RecordLockResponse>()
            .WithSummary("The location's edit lock as it stands, without taking it")
            .WithDescription("Who holds a live lock, whether you may take it over now, and who took your own lock over while they still hold it: the lock refusal's answers, read without taking, renewing or changing anything.");
        locations.MapPost("/{id:guid}/lock", AcquireLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acquire the location's edit lock");
        locations.MapPost("/{id:guid}/lock/renew", RenewLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Renew the edit lock you hold");
        locations.MapDelete("/{id:guid}/lock", ReleaseLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the edit lock you hold");
        locations.MapPost("/{id:guid}/lock/take-over", TakeOverLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take over another user's live lock on the location, with the reason")
            .WithDescription("Allowed where the agency's lock takeover setting includes one of your roles and you may edit locations.");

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

    private static async Task<IResult> GetOrganizationsAsync(Guid id, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetLocationOrganizationsQuery(id, page ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct) is { } organizations
            ? TypedResults.Ok(organizations.Page)
            : ApiProblems.NotFound("location", "jurisdiction");

    private static async Task<IResult> GetAreasAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetLocationAreasQuery(id), ct) is { } areas
            ? TypedResults.Ok(areas)
            : ApiProblems.NotFound("location", "jurisdiction");

    /// <summary>The hazard notes on a place (roadmap 1.12, D17): each agency's own records, so none of these needs the location's lock.</summary>
    private static void MapPremiseNotes(RouteGroupBuilder locations)
    {
        locations.MapGet("/{id:guid}/premise-notes", GetPremiseNotesAsync).Produces<PremiseNotesDto>()
            .WithSummary("The hazard notes on the location: your agency's, the most dangerous kind first, and those other agencies share")
            .WithDescription("Roadmap 1.12. state is Current, DueForReview (its review day is past, and it is still shown), Lapsed (nobody reviewed it for "
                + "the agency's PremiseNoteLapseDays after that: out of view) or Removed. includePast=true lists the last two of your agency's as well, and needs "
                + "location.write. The report a note was learned from is told only where you can open it, and no victim's name is hidden from you on it or on an "
                + "incident it is linked to (a citation's, where you can open that incident); otherwise sourceType alone says that it was a report. shared holds what the jurisdiction's other agencies let be known (their PremiseNotesSharedInJurisdiction): "
                + "never who wrote a note or where it was learned. A protected person's name in a note is replaced, as in the location's comments.");
        locations.MapPost("/{id:guid}/premise-notes", WritePremiseNoteAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Write a hazard note on the location for your agency (a dog, a gate code); 201 with the note's id")
            .WithDescription("Needs location.write. A note is about the place: name no person and no report in its remarks. categoryCode is the value of an active "
                + "item of your agency's PremiseHazard picklist; sourceType is Report, Officer, Owner or Other; Report, and no other, needs the report's "
                + "type (Incident, Arrest or Citation) and id. Its review is due your agency's PremiseNoteReviewMonths from today.");
        locations.MapPut("/{id:guid}/premise-notes/{noteId:guid}", ChangePremiseNoteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Review your agency's hazard note, or change it")
            .WithDescription("Needs location.write. Sent back as it was shown, the note is reviewed; a change reviews it too. Either way the next review is due "
                + "PremiseNoteReviewMonths from today, and a note that had gone out of view is shown again. expectedVersion is the version the note was shown "
                + "with; a note changed since is a 409 (concurrency). Where it was learned cannot be changed: remove the note and write it again.");
        locations.MapDelete("/{id:guid}/premise-notes/{noteId:guid}", RemovePremiseNoteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove your agency's hazard note that no longer holds, with the reason in the body")
            .WithDescription("Needs location.write. The note is kept, and listed with includePast. expectedVersion is the version the note was shown with; a note "
                + "changed since is a 409 (concurrency).");
    }

    private static async Task<IResult> GetPremiseNotesAsync(Guid id, bool? includePast, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetPremiseNotesQuery(id, includePast ?? false), ct) is { } notes
            ? TypedResults.Ok(notes)
            : ApiProblems.NotFound("location", "jurisdiction");

    private static async Task<IResult> WritePremiseNoteAsync(Guid id, WritePremiseNoteRequest request, ISender sender, CancellationToken ct)
    {
        try
        {
            var noteId = await sender.Send(new WritePremiseNoteCommand(
                id, request.CategoryCode ?? string.Empty, request.Remarks, request.SourceType ?? string.Empty, request.SourceOwnerType, request.SourceOwnerId), ct);
            return TypedResults.Created((string?)null, new CreatedItemResponse(noteId));
        }
        catch (InvalidOperationException ex) when (ApiProblems.ForReferencedRecord(ex) is { } referenced
                                                   && RequestExceptionClassifier.NotFoundRecordType(ex.Message) != "location")
        {
            // The report it was learned from, which the body names: the location in the route is there.
            return referenced;
        }
    }

    private static async Task<IResult> ChangePremiseNoteAsync(
        Guid id, Guid noteId, ChangePremiseNoteRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new ChangePremiseNoteCommand(id, noteId, request.CategoryCode ?? string.Empty, request.Remarks, request.ExpectedVersion), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RemovePremiseNoteAsync(
        Guid id, Guid noteId, [FromBody] RemovePremiseNoteRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new RemovePremiseNoteCommand(id, noteId, request.Reason ?? string.Empty, request.ExpectedVersion), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> GetByRecordNumberAsync(long recordNumber, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetLocationByRecordNumberQuery(recordNumber), ct) is { } location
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

    /// <summary>
    /// A body that says the location's kind saves it whole; one that does not saves what a street address form has always sent
    /// (roadmap 1.12, D9).
    /// </summary>
    private static async Task<IResult> SaveAsync(Guid id, UpdateLocationRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        if (request.Kind is not null)
            return await ChangeAsync(request.ToSaveCommand(id), id, sender, users, user, ct);
        return request.HasFieldsOfAWholeSave()
            ? ApiProblems.Invalid(nameof(request.Kind), "Send the location's kind with these fields, or the save would leave them out.")
            : await ChangeAsync(request.ToCommand(id), id, sender, users, user, ct);
    }

    private static Task<IResult> VerifyAsync(Guid id, VerifyLocationRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new VerifyLocationCommand(id, request.ExpectedVersion), id, sender, users, user, ct);

    private static Task<IResult> RestoreAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new RestoreLocationCommand(id), id, sender, users, user, ct);

    private static Task<IResult> DeleteAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new SoftDeleteLocationCommand(id), Locked(id, sender), sender, users, user, ct);

    /// <summary>A change, then the location read back (204 for a role that may change locations but not read them).</summary>
    private static Task<IResult> ChangeAsync(IRequest command, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.ChangeAsync(command, Locked(id, sender), c => sender.Send(new GetLocationByIdQuery(id), c), sender, users, user, ct);

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new AcquireLocationLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new RenewLocationLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new ReleaseLocationLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> GetLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStatusAsync(Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> TakeOverLockAsync(Guid id, TakeOverRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new TakeOverLocationLockCommand(id, request.Reason ?? string.Empty, request.ExpectedHolderUserId), Locked(id, sender), sender, users, user, ct);

    internal static LockedRecord Locked(Guid id, ISender sender) => new(LockableRecord.Location, id, async ct =>
        await sender.Send(new GetLocationByIdQuery(id), ct) is { } location
            ? new LockState(location.IsLocked, location.LockedByUserId)
            : null, "jurisdiction");

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>
/// The Locations list's filters, sort and page as query string values for <c>GET /locations</c>. A client whose filter holds what a
/// person typed sends <see cref="LocationSearchRequest"/> instead. Every one is optional.
/// </summary>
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

/// <summary>The version of the location that was checked, as any read of it gives it.</summary>
public sealed record VerifyLocationRequest(Guid? ExpectedVersion);

/// <summary>A page of the location review queue.</summary>
/// <param name="Reasons">Some of <see cref="LocationReviewReasons"/>; left out, all of them.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record LocationReviewQueueRequest(IReadOnlyList<string>? Reasons = null, int? Page = null, int? PageSize = null)
{
    internal GetLocationReviewQueueQuery ToQuery() => new(Reasons, Page ?? 1, PageSize ?? ListPaging.DefaultPageSize);
}

/// <summary>
/// A hazard note on a place for your agency (roadmap 1.12, D17). The remarks are about the premises: they name no person and no report.
/// </summary>
public sealed record WritePremiseNoteRequest(
    string? CategoryCode,
    string? SourceType,
    string? Remarks = null,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null)
{
    // The remarks, which can hold a gate code, stay out of logs.
    public override string ToString() => $"{nameof(WritePremiseNoteRequest)} {{ CategoryCode = {CategoryCode}, SourceType = {SourceType} }}";
}

/// <summary>What a hazard note says now. <see cref="ExpectedVersion"/> is the version it was shown with.</summary>
public sealed record ChangePremiseNoteRequest(string? CategoryCode, string? Remarks, Guid? ExpectedVersion)
{
    // The remarks stay out of logs.
    public override string ToString() => $"{nameof(ChangePremiseNoteRequest)} {{ CategoryCode = {CategoryCode}, ExpectedVersion = {ExpectedVersion} }}";
}

/// <summary>Why a hazard note no longer holds. <see cref="ExpectedVersion"/> is the version it was shown with.</summary>
public sealed record RemovePremiseNoteRequest(string? Reason, Guid? ExpectedVersion)
{
    // The reason is typed text, as the remarks are.
    public override string ToString() => $"{nameof(RemovePremiseNoteRequest)} {{ ExpectedVersion = {ExpectedVersion} }}";
}
