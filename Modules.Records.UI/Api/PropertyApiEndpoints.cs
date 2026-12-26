using System.Security.Claims;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.RefreshReportProperty;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.PropertyItemLocks;
using Modules.Records.Application.PropertyItems.Commands.RestorePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.SoftDeletePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.UpdatePropertyItemDetails;
using Modules.Records.Application.PropertyItems.Queries.FindPropertyMatches;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyCrossReferences;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemById;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemReports;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Application.PropertyItems.Queries.SearchPropertyBySerial;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// The property index (roadmap 1.10, <c>Documents/specs/1.10-property-index.md</c>) over HTTP: list and filter, read
/// with cross-references, search before create, search by part of a serial, create, edit under the record lock, delete
/// and restore, and the property on an incident (link in a role, the report's facts, role and date, refresh the
/// report's copy, unlink). Each endpoint sends the application's own request, so permissions, validation, the
/// duplicate check (<c>PropertyDuplicateMatch</c>), the demo quota, the report status rules and lock ownership are the
/// server's.
/// </summary>
/// <remarks>
/// <para>An identifiable item is shared by every agency in the jurisdiction, like names and locations; an item that
/// cannot be told apart from others (cash, loose drugs) is its entering agency's only. Either way an item out of reach
/// is a 404. What a report says about an item (role, value, owner, remarks) is the report's agency's only.</para>
/// <para>A serial or owner-applied number never travels in a URL: the list has no number filter, and the match search
/// and the serial search take a POST body.</para>
/// <para>There is no read by record number: the application has no such query yet.</para>
/// <para>The arrest's and citation's property routes come with those areas' APIs.</para>
/// </remarks>
public static class PropertyApiEndpoints
{
    public static RouteGroupBuilder MapPropertyApi(this RouteGroupBuilder api)
    {
        var property = api.MapGroup("/property").WithTags("Property");

        property.MapGet("/", ListAsync)
            .WithSummary("One page of the jurisdiction's property index, filtered and sorted")
            .WithDescription($"Every filter is optional. propertyDescriptionCode (NIBRS DE 15) and articleTypeCode (NCIC) are exact; make, model "
                + $"and descriptionContains are contains, ignoring case. ownerNameId lists the items your agency's reports name that owner on. "
                + $"identifiableOnly (default true) false adds your agency's own items that cannot be told apart, as an ownerNameId search always does. No serial or owner-applied "
                + $"number filter: search those with POST /property/matches or /property/serial-search. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");
        property.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<PropertyItemDto>()
            .WithSummary("One property item")
            .WithDescription("Who entered the item and when is given to the entering agency only. reportedStolenBy names the agencies that "
                + "tell their neighbours they reported the item stolen. vehicleId and vehicle (record number, year, make, model) name "
                + "the vehicle record the item is, only when you may read the vehicle index and can see that vehicle; null otherwise.");
        property.MapGet("/{id:guid}/cross-references", GetCrossReferencesAsync).Produces<IReadOnlyList<PropertyMatchCandidateDto>>()
            .WithSummary("The items in the index that may be the same item as this one, best first, with the evidence")
            .WithDescription("Worked out now from the index, so a correction to either item shows at once. The candidates carry no numbers.");
        property.MapGet("/{id:guid}/reports", GetReportsAsync).Produces<PropertyItemReportsDto>()
            .WithSummary("Your agency's reports the item is on, newest first, with its role on each")
            .WithDescription("Another agency's reports are never listed. Needs records.read as well as property.read (403 without "
                + "either). A report type you cannot read, because your roles do not or the agency switched its module off, is "
                + "withheld rather than returned empty: involvements is null when you can read no report type, and "
                + "withheldReportTypes names each report type (Incident, Arrest, Citation) whose entries are left out for that reason. "
                + "lastReport is the newest report in the list, by its own date (occurred, arrested, issued), a voided incident only when "
                + "there is no other (isVoided), and null when the list holds none.");
        property.MapPost("/matches", FindMatchesAsync).Produces<IReadOnlyList<PropertyMatchCandidateDto>>()
            .WithSummary("Search before create: existing items that may be the item described, best first, with the evidence")
            .WithDescription("A POST so that a serial or owner-applied number never travels in a URL. Needs a serial or owner-applied number "
                + "of at least 4 letters and digits. Nothing is created or changed.");
        property.MapPost("/serial-search", SearchBySerialAsync).Produces<PagedResult<PropertyItemListItemDto>>()
            .WithSummary("Items whose serial or owner-applied number contains a fragment (at least 4 letters and digits), newest first, paged")
            .WithDescription("A POST so that the number never travels in a URL. Identifiable items only.");

        property.MapPost("/", CreateAsync).Produces<CreatePropertyItemResult>(StatusCodes.Status201Created)
            .WithSummary("Add an item to the property index (201 with its id, record number and cross-references)")
            .WithDescription("A strong match with an existing item is a 409 (property.possible-duplicate) listing the candidates, under the "
                + "agency's PropertyDuplicateMatch setting; send again naming every candidate in reviewedMatchItemIds, and with "
                + "notDuplicateReason when reasonRequired. A role that may add property but not read the index gets the record number "
                + "only, and a 409 with no candidates: someone who may read the index reviews the matches. details.vehicleId names "
                + "the vehicle record a vehicle-coded item (03, 05, 24, 28, 37) is; it needs vehicle.read (403), a vehicle out of "
                + "reach is a 422, and the item then takes no VIN, owner-applied number, make or model (400 on those fields). A "
                + "vehicle-coded item that names no vehicle takes no serial (400 on details.serialNumberState).");
        property.MapPut("/{id:guid}", SaveAsync).Produces<UpdatePropertyItemDetailsResult>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save the item's details (requires the lock while someone else may hold it); 200 with the fields that changed and the cross-references")
            .WithDescription("Replaces every field in details; a field left out is cleared. A match never refuses a save: when the serial, "
                + "owner-applied number, make or description changed, the item's candidates come back as crossReferences. isIdentifiable "
                + "is required. expectedVersion, the item's version as read, is required too (400 validation naming ExpectedVersion), and "
                + "a save over a newer one is a 409 concurrency. A role that may edit property but not read the index gets a 204. "
                + "details.vehicleId as on the create; "
                + "a vehicle link you cannot read stays when you leave it out. A vehicle-coded item keeps a serial it already has, "
                + "but cannot take a new one without naming its vehicle (422 property.serial).");
        property.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete the item (it can be restored)")
            .WithDescription("Refused while the item is on any agency's report.");
        property.MapPost("/{id:guid}/restore", RestoreAsync).Produces<IReadOnlyList<PropertyMatchCandidateDto>>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Restore a deleted item; 200 with its cross-references")
            .WithDescription("While it was deleted the same item may have been entered again; the candidates say so. A role that may "
                + "delete property but not read the index gets a 204.");

        property.MapGet("/{id:guid}/lock", GetLockAsync).Produces<RecordLockResponse>()
            .WithSummary("The item's edit lock as it stands, without taking it")
            .WithDescription("Who holds a live lock, whether you may take it over now, and who took your own lock over while they still hold it: the lock refusal's answers, read without taking, renewing or changing anything.");
        property.MapPost("/{id:guid}/lock", AcquireLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acquire the item's edit lock");
        property.MapPost("/{id:guid}/lock/renew", RenewLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Renew the edit lock you hold");
        property.MapDelete("/{id:guid}/lock", ReleaseLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the edit lock you hold");
        property.MapPost("/{id:guid}/lock/take-over", TakeOverLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take over another user's live lock on the item, with the reason")
            .WithDescription("Allowed where the agency's lock takeover setting includes one of your roles and you may edit property.");

        var incidents = api.MapGroup("/incidents/{id:guid}/property").WithTags("Property");

        incidents.MapGet("/", ListOnIncidentAsync).Produces<IReadOnlyList<ReportPropertyDto>>()
            .WithSummary("The property on the incident, by item number then role: the report's copy of each item and what the report says about it");
        incidents.MapPost("/", LinkToIncidentAsync).Produces<LinkPropertyResponse>(StatusCodes.Status201Created).Produces<LinkPropertyResponse>()
            .WithSummary("Put a property item on the incident in a role, with the report's facts; 201 with the entry's id")
            .WithDescription("roleId is an item of the agency's PropertyInvolvementRole picklist. The same item in the same role again "
                + "is a 200 with the existing entry's id and linkedToExisting, the entry unchanged and the facts sent not applied. "
                + "An id in the body that is not there (the item, facts.locationId, facts.ownerNameId) is a 422. A stolen item later recovered is a second entry, in the Recovered role, with "
                + "the date recovered. Refused on a voided incident; on an archived one only a recovery can be added.");
        incidents.MapPut("/{involvementId:guid}", UpdateOnIncidentAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save what the incident says about the item: quantity, value, value source, place, owner, remarks, drug lines")
            .WithDescription("Replaces every fact in facts, drug lines included; a fact left out is cleared, and facts itself is required. "
                + "An id in facts that is not there is a 422. The role and date change through PUT .../role. expectedVersion is the "
                + "incidentVersion the entry was read with: a save over a newer version of the incident (one a victim's pseudonym was "
                + "withdrawn from since, say) is a 409 concurrency. Left out, it is not checked.");
        incidents.MapPut("/{involvementId:guid}/role", ChangeRoleOnIncidentAsync).Produces<InvolvementIdResponse>()
            .WithSummary("Change the item's role or date on the incident; 200 with the id of the entry that now holds it")
            .WithDescription("A role change moves the entry, with its facts and item number, to a new entry in the new role (a new id); a "
                + "date change alone keeps the id. Stolen property cannot be moved to recovered: record the recovery as its own entry.");
        incidents.MapPost("/{involvementId:guid}/refresh", RefreshOnIncidentAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace the incident's copy of the item with the item as it is now")
            .WithDescription("Refused once the incident is closed: it keeps what it was closed with.");
        incidents.MapDelete("/{involvementId:guid}", UnlinkFromIncidentAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take the item off the incident (kept as history)");

        return property;
    }

    private const string GetRouteName = "api.v1.property.get";

    private static Task<PagedResult<PropertyItemListItemDto>> ListAsync([AsParameters] PropertyListParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetPropertyItemsPageQuery(
            NullIfBlank(parameters.PropertyDescriptionCode),
            NullIfBlank(parameters.ArticleTypeCode),
            NullIfBlank(parameters.Make),
            NullIfBlank(parameters.Model),
            NullIfBlank(parameters.DescriptionContains),
            parameters.IdentifiableOnly ?? true,
            parameters.Sort ?? PropertyListSortFields.RecordNumber,
            parameters.Descending ?? true,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize,
            parameters.OwnerNameId), ct);

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetPropertyItemByIdQuery(id), ct) is { } item
            ? TypedResults.Ok(item)
            : NotFound();

    private static async Task<IResult> GetCrossReferencesAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetPropertyCrossReferencesQuery(id), ct) is { } candidates
            ? TypedResults.Ok(candidates)
            : NotFound();

    private static async Task<IResult> GetReportsAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetPropertyItemReportsQuery(id), ct) is { } reports ? TypedResults.Ok(reports) : NotFound();

    private static Task<IReadOnlyList<PropertyMatchCandidateDto>> FindMatchesAsync(FindPropertyMatchesQuery query, ISender sender, CancellationToken ct) =>
        sender.Send(query, ct);

    private static Task<PagedResult<PropertyItemListItemDto>> SearchBySerialAsync(PropertySerialSearchRequest request, ISender sender, CancellationToken ct) =>
        sender.Send(request.ToQuery(), ct);

    private static async Task<IResult> CreateAsync(CreatePropertyItemCommand command, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        CreatePropertyItemResult result;
        try
        {
            result = await sender.Send(command, ct);
        }
        catch (InvalidOperationException ex) when (VehicleInBody(ex) is { } refused)
        {
            return refused;
        }
        catch (PossibleDuplicatePropertyException duplicate)
        {
            // The candidates only for a caller who may read them: one who may not cannot review a match.
            var readable = duplicate.Matches.Count == 0
                || await ReadAsync(duplicate.Matches[0].PropertyItemId, sender, ct) is not null;
            return ApiProblems.PossibleDuplicate(duplicate, withheld: !readable);
        }

        // A role that may add property but not read the index gets the new record number only, as the other areas
        // answer: the cross-references are the index's.
        return await ReadAsync(result.Id, sender, ct) is not null
            ? TypedResults.Created(links.GetPathByName(http, GetRouteName, new { id = result.Id }), result)
            : TypedResults.Created((string?)null, new CreatedRecordResponse(result.RecordNumber));
    }

    private static async Task<IResult> SaveAsync(Guid id, UpdatePropertyItemRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            return await WithoutBodyUnlessReadableAsync(id, await ApiRecordWrites.SendAsync(request.ToCommand(id), Locked(id, sender), sender, users, user, ct), sender, ct);
        }
        catch (InvalidOperationException ex) when (VehicleInBody(ex) is { } refused)
        {
            return refused;
        }
    }

    /// <summary>
    /// "Vehicle record not found." on a create or save is about <c>details.vehicleId</c> (roadmap 1.9 D24), never the
    /// route's item, which the handler reads first: a 422, so a client does not take the item for gone. A vehicle out
    /// of reach (another jurisdiction's, deleted, another agency's with no identifier) is answered the same as none.
    /// </summary>
    private static IResult? VehicleInBody(InvalidOperationException exception) =>
        RequestExceptionClassifier.NotFoundRecordType(exception.Message) == "vehicle" ? ApiProblems.ForReferencedRecord(exception) : null;

    private static Task<IResult> DeleteAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new SoftDeletePropertyItemCommand(id), Locked(id, sender), sender, users, user, ct);

    private static async Task<IResult> RestoreAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        await WithoutBodyUnlessReadableAsync(id, await ApiRecordWrites.SendAsync(new RestorePropertyItemCommand(id), Locked(id, sender), sender, users, user, ct), sender, ct);

    /// <summary>
    /// The item read back after a write, or null when the caller's roles may write property but not read it
    /// (agencies edit their roles). The read is the item's own, as the other areas read back their records.
    /// </summary>
    private static Task<PropertyItemDto?> ReadAsync(Guid id, ISender sender, CancellationToken ct) =>
        ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetPropertyItemByIdQuery(id), ct));

    /// <summary>
    /// A save's or restore's 200 carries the index's cross-references: once the write has succeeded, the item is read
    /// back, and a caller who may not read it gets a 204. Any refusal is answered as it is.
    /// </summary>
    private static async Task<IResult> WithoutBodyUnlessReadableAsync(Guid id, IResult result, ISender sender, CancellationToken ct) =>
        result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status200OK } && await ReadAsync(id, sender, ct) is null
            ? TypedResults.NoContent()
            : result;

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new AcquirePropertyItemLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new RenewPropertyItemLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new ReleasePropertyItemLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> GetLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStatusAsync(Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> TakeOverLockAsync(Guid id, TakeOverRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new TakeOverPropertyItemLockCommand(id, request.Reason ?? string.Empty, request.ExpectedHolderUserId), Locked(id, sender), sender, users, user, ct);

    internal static LockedRecord Locked(Guid id, ISender sender) => new(LockableRecord.PropertyItem, id, async ct =>
        await sender.Send(new GetPropertyItemByIdQuery(id), ct) is { } item
            ? new LockState(item.IsLocked, item.LockedByUserId)
            : null, "jurisdiction");

    private static async Task<IResult> ListOnIncidentAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, id), ct) is { } property
            ? TypedResults.Ok(property)
            : ApiProblems.NotFound("incident");

    private static async Task<IResult> LinkToIncidentAsync(Guid id, LinkPropertyRequest request, ISender sender, CancellationToken ct)
    {
        // Read first, so that a missing incident is the route's 404 and the entries already there are known. The command
        // is always sent, so its permissions, report status rules and audit apply to a repeat as to a new link; it
        // answers the existing entry's id, without applying the facts, when the item is already there in that role.
        var property = await sender.Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, id), ct);
        if (property is null)
            return ApiProblems.NotFound("incident");

        return await ReferencingAsync(async () =>
        {
            var involvementId = await sender.Send(request.ToCommand(InvolvementOwnerTypes.Incident, id), ct);
            // No route reads one entry: the entry is on the incident's property list, which has no Location to give.
            return property.Any(p => p.InvolvementId == involvementId)
                ? TypedResults.Ok(new LinkPropertyResponse(involvementId, LinkedToExisting: true))
                : TypedResults.Created((string?)null, new LinkPropertyResponse(involvementId, LinkedToExisting: false));
        });
    }

    private static async Task<IResult> UpdateOnIncidentAsync(Guid id, Guid involvementId, UpdateReportPropertyRequest request, ISender sender, CancellationToken ct)
    {
        if (await NotOnIncidentAsync(id, involvementId, sender, ct) is { } missing)
            return missing;

        return await ReferencingAsync(async () =>
        {
            await sender.Send(request.ToCommand(involvementId), ct);
            return TypedResults.NoContent();
        });
    }

    /// <summary>
    /// Sends a command whose route's record is known to be there: a "not found" it throws is about an id the body
    /// names (a place, an owner, the item to link, or an item no longer in reach at refresh), a 422 rather than the
    /// route's 404.
    /// </summary>
    private static async Task<IResult> ReferencingAsync(Func<Task<IResult>> send)
    {
        try
        {
            return await send();
        }
        catch (Exception ex) when (ApiProblems.ForReferencedRecord(ex) is not null)
        {
            return ApiProblems.ForReferencedRecord(ex)!;
        }
    }

    private static async Task<IResult> ChangeRoleOnIncidentAsync(Guid id, Guid involvementId, ChangeInvolvementRoleRequest request, ISender sender, CancellationToken ct)
    {
        if (await NotOnIncidentAsync(id, involvementId, sender, ct) is { } missing)
            return missing;

        return TypedResults.Ok(new InvolvementIdResponse(await sender.Send(request.ToCommand(MasterIndexTypes.Property, involvementId), ct)));
    }

    private static async Task<IResult> RefreshOnIncidentAsync(Guid id, Guid involvementId, ISender sender, CancellationToken ct)
    {
        if (await NotOnIncidentAsync(id, involvementId, sender, ct) is { } missing)
            return missing;

        return await ReferencingAsync(async () =>
        {
            await sender.Send(new RefreshReportPropertyCommand(involvementId), ct);
            return TypedResults.NoContent();
        });
    }

    private static async Task<IResult> UnlinkFromIncidentAsync(Guid id, Guid involvementId, ISender sender, CancellationToken ct)
    {
        if (await NotOnIncidentAsync(id, involvementId, sender, ct) is { } missing)
            return missing;

        await sender.Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, involvementId), ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// The involvement commands are keyed by the entry alone. The route names the incident too, so an entry that is not
    /// on that incident (another report's, another agency's, or one already taken off) is a 404 rather than a change to
    /// a record the route does not name. The read is the report's own property query, which asks for nothing the
    /// commands do not (property.read and the incident's read permission).
    /// </summary>
    private static async Task<IResult?> NotOnIncidentAsync(Guid incidentId, Guid involvementId, ISender sender, CancellationToken ct)
    {
        var property = await sender.Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incidentId), ct);
        if (property is null)
            return ApiProblems.NotFound("incident");

        return property.Any(p => p.InvolvementId == involvementId)
            ? null
            : ApiProblems.Problem(StatusCodes.Status404NotFound, ApiProblems.NotFoundCode, "Not found",
                "No property entry with that id is on this incident.");
    }

    private const string What = "property item";

    private static IResult NotFound() => ApiProblems.NotFound(What, "jurisdiction");

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>
/// The property list's filters, sort and page as query string values. Every one is optional. There is no serial or
/// owner-applied number filter on purpose: a number never travels in a URL, where proxy logs and browser history keep
/// it. Search numbers with <c>POST /api/v1/property/matches</c> or <c>POST /api/v1/property/serial-search</c>.
/// </summary>
/// <param name="PropertyDescriptionCode">NIBRS DE 15 code, exact (13 firearms).</param>
/// <param name="ArticleTypeCode">NCIC article type code, exact.</param>
/// <param name="Make">Contained in the make, ignoring case.</param>
/// <param name="Model">Contained in the model, ignoring case.</param>
/// <param name="DescriptionContains">Contained in the description, ignoring case.</param>
/// <param name="IdentifiableOnly">True (the default): identifiable items only. False adds your agency's own items that cannot be told apart; a search by <paramref name="OwnerNameId"/> always adds them.</param>
/// <param name="OwnerNameId">Items your agency's reports name this owner on (a name id).</param>
/// <param name="Sort">One of <see cref="PropertyListSortFields"/>: num (the default), description, make, created.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record PropertyListParameters(
    string? PropertyDescriptionCode = null,
    string? ArticleTypeCode = null,
    string? Make = null,
    string? Model = null,
    string? DescriptionContains = null,
    bool? IdentifiableOnly = null,
    Guid? OwnerNameId = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null);
