using System.Security.Claims;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.RefreshReportVehicle;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateVehicleInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportVehicles;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// The vehicle index (roadmap 1.9, <c>Documents/specs/1.9-vehicle-index.md</c>, PR 5) over HTTP: list, read by id or
/// record number, cross-references, the agency's reports and status history, search before create, plate and VIN
/// searches, create, edit under the record lock, plates, people, statuses, delete and restore, and the vehicles on an
/// incident (link in a role with the report's facts, save the facts, role and date, refresh the report's copy, unlink).
/// Each endpoint sends the application's own request, so permissions, validation, the VIN warnings, the duplicate
/// settings, the demo quota, the report status rules and lock ownership are the server's.
/// </summary>
/// <remarks>
/// <para>An identified vehicle, its plates and its people are shared by every agency in the jurisdiction; a vehicle with
/// no VIN, owner-applied number or plate is its entering agency's only (D1). Status entries and the reports a vehicle is
/// on are each agency's own. Whatever the caller cannot see is a 404, never a 403.</para>
/// <para>A VIN, plate or owner-applied number never travels in a URL: the list has no number filter, and the match
/// search, the plate search and the VIN search take a POST body.</para>
/// <para>The incident routes for vehicles live here, so the incidents file is untouched. An arrest's vehicles come with
/// the arrests API. A citation's vehicle link (1.9 PR 7) lives here too, so the citations file is untouched.</para>
/// </remarks>
public static class VehicleApiEndpoints
{
    public static RouteGroupBuilder MapVehicleApi(this RouteGroupBuilder api)
    {
        var vehicles = api.MapGroup("/vehicles").WithTags("Vehicles");

        vehicles.MapGet("/", ListAsync).Produces<PagedResult<VehicleListItemDto>>()
            .WithSummary("One page of the jurisdiction's vehicle index, filtered and sorted")
            .WithDescription("Every filter is optional. makeCode, styleCode, colorCode (either colour) and vehicleTypeCode are exact codes; "
                + "model is contained in the model, ignoring case. personNameId lists the vehicles that person is or was linked to "
                + "(needs name.read). identifiedOnly (default true) false adds your agency's own vehicles that carry no VIN, "
                + "owner-applied number or plate. No VIN or plate filter: search those with POST /vehicles/search/vin, "
                + "/vehicles/search/plate or /vehicles/matches. sort is RecordNumber (the default), Make, ModelYear or Updated. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");
        vehicles.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<VehicleDto>()
            .WithSummary("One vehicle, with its plates, the people linked to it and other agencies' status notices")
            .WithDescription("Removed plates and person links go only to the agency that recorded them. personLinks is null, "
                + "withheld rather than empty, without name.read. Who entered the vehicle, and what from, is given to the entering "
                + "agency only. version goes back as expectedVersion with a save.");
        vehicles.MapGet("/by-number/{recordNumber:long}", GetByNumberAsync).Produces<VehicleDto>()
            .WithSummary("One vehicle by its record number");
        vehicles.MapGet("/{id:guid}/cross-references", GetCrossReferencesAsync).Produces<IReadOnlyList<VehicleMatchCandidateDto>>()
            .WithSummary("The vehicles in the index that may be the same vehicle as this one, best first, with the evidence")
            .WithDescription("Worked out now from the index. The candidates carry no VIN, plate or owner-applied number.");
        vehicles.MapGet("/{id:guid}/reports", GetReportsAsync).Produces<VehicleReportsDto>()
            .WithSummary("Your agency's reports the vehicle is on, with its role on each, and the property entries naming it")
            .WithDescription("Another agency's reports are never listed. A report type you cannot read, because your roles do not or "
                + "the agency switched its module off, is withheld rather than returned empty: involvements is null when you can "
                + "read neither incidents nor arrests, propertyInvolvements is null without property.read or any readable report "
                + "type, and withheldReportTypes names each report type (Incident, Arrest, Citation) whose entries are left out for "
                + "that reason. citationLinks lists your agency's issued citations linked to the vehicle, and is null without "
                + "citation.read. lastReport is the newest report in these lists, by its own date (occurred, arrested, issued), a voided "
                + "incident only when there is no other (isVoided), and null when they hold none.");
        vehicles.MapGet("/{id:guid}/status", GetStatusAsync).Produces<VehicleStatusHistoryDto>()
            .WithSummary("Your agency's status history of the vehicle, newest first, and what other agencies let be known of theirs")
            .WithDescription("Another agency's entries are never listed; its notices name the status and the agency only, as its "
                + "VehicleStatusNotice setting allows.");
        vehicles.MapPost("/matches", FindMatchesAsync).Produces<IReadOnlyList<VehicleMatchCandidateDto>>()
            .WithSummary("Search before create: existing vehicles that may be the vehicle described, best first, with the evidence")
            .WithDescription("A POST so that a VIN, plate or owner-applied number never travels in a URL. Needs a VIN of at least "
                + $"{VehicleNumbers.VinMinLength} letters and digits, or a plate or owner-applied number of at least "
                + $"{VehicleNumbers.MinimumPlateMatchLength}. excludeVehicleId leaves out the vehicle "
                + "being edited. Nothing is created or changed.");
        vehicles.MapPost("/search/plate", SearchByPlateAsync).Produces<PagedResult<VehicleListItemDto>>()
            .WithSummary("Vehicles with a current or past plate matching a pattern, newest first, paged")
            .WithDescription("A POST so that the plate never travels in a URL. ? is one unknown character and * any run; at least 4 "
                + "letters and digits must be known. stateCode is optional, and a plate recorded with its state unknown still "
                + $"matches a state. Capped at {ListPaging.MaxPageSize} vehicles, with no total beyond the cap.");
        vehicles.MapPost("/search/vin", SearchByVinAsync).Produces<PagedResult<VehicleListItemDto>>()
            .WithSummary("Vehicles by their whole VIN, or the last 6 to 8 characters of it, newest first, paged")
            .WithDescription($"A POST so that the VIN never travels in a URL. Capped at {ListPaging.MaxPageSize} vehicles, with no total beyond the cap.");

        vehicles.MapPost("/", CreateAsync).Produces<CreateVehicleResult>(StatusCodes.Status201Created)
            .WithSummary("Add a vehicle to the index, with its first plate if one is given (201 with its id, record number and cross-references)")
            .WithDescription("details.vinState (Known or Unknown) is required (400 bad-request). A VIN that fails the standard checks is a 422 (vehicle.vin-warning) with the warning codes; send it "
                + "again with vinOverrideReason to keep it as entered. A strong match, or a VIN another vehicle already has, is a "
                + "409 (vehicle.possible-duplicate) listing the candidates under the agency's VehicleDuplicateMatch and "
                + "VehicleDuplicateVinMatch settings; send again naming every candidate in reviewedMatchVehicleIds, and with "
                + "notDuplicateReason when reasonRequired. When blocked, no reason will do: use the vehicle offered. No reason may "
                + "repeat a VIN, plate or owner-applied number. createdFromOwnerType and createdFromOwnerId name your agency's "
                + "report you were working on, if any (a report out of reach is a 422). A role that may add vehicles but not "
                + "read the index gets the record number only, and a 409 with no candidates.");
        vehicles.MapPut("/{id:guid}", SaveAsync).Produces<UpdateVehicleDetailsResult>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save the vehicle's details (requires the lock while someone else may hold it); 200 with the fields that changed and the cross-references")
            .WithDescription("Replaces every field in details; a field left out is cleared, but details.vinState is required (400 bad-request). expectedVersion is the vehicle's version "
                + "as read, and required (400 validation naming ExpectedVersion); a save over a newer one is a 409 (concurrency), checked before the VIN. A new VIN that fails the checks "
                + "needs vinOverrideReason (422 vehicle.vin-warning). A save that sets or changes the VIN, or that makes the vehicle "
                + "agree with another that has its VIN, meets the duplicate check as a create does (409 vehicle.possible-duplicate). "
                + "Any other match never refuses a save and comes back as crossReferences. A save that would take away the last "
                + "identifier of a vehicle other agencies' records use is refused (422 vehicle.identity). A role that may edit "
                + "vehicles but not read them gets a 204.");
        vehicles.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete the vehicle (it can be restored)")
            .WithDescription("Needs vehicle.delete. Refused while any agency's report, status entry or property item names the "
                + "vehicle (422 vehicle.in-use), and while someone else is editing it (409).");
        vehicles.MapPost("/{id:guid}/restore", RestoreAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Restore a deleted vehicle")
            .WithDescription("The body is optional. Another vehicle given this VIN while it was deleted meets the VIN rule as a create "
                + "would (409 vehicle.possible-duplicate): send reviewedMatchVehicleIds and, when reasonRequired, notDuplicateReason.");

        vehicles.MapPost("/{id:guid}/plates", RecordPlateAsync).Produces<RecordVehiclePlateResult>(StatusCodes.Status201Created)
            .WithSummary("Record a plate seen on the vehicle; 201 with the plate's id and the other vehicles with that plate")
            .WithDescription("Under the vehicle's lock rules. A plate current on another vehicle is accepted; crossReferences lists "
                + "the vehicles it matches. stateCode is an active state in your agency's list, or stateUnknown. sourceOwnerType "
                + "and sourceOwnerId name your agency's report it was seen on, if any (out of reach: 422). A role that may edit "
                + "vehicles but not read them gets plateId only, with no crossReferences.");
        vehicles.MapPut("/{id:guid}/plates/{plateId:guid}/end", EndPlateAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record the day a plate came off the vehicle");
        vehicles.MapDelete("/{id:guid}/plates/{plateId:guid}", RemovePlateAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take a plate entered in error off the vehicle (kept, shown as removed, only to the agency that recorded it)");

        vehicles.MapPost("/{id:guid}/persons", LinkPersonAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Link a person in the name index to the vehicle (registered owner, lessee, lienholder, known user ...); 201 with the link's id")
            .WithDescription("Needs name.read as well as vehicle.write. role and basis are fixed values (the agency's picklists "
                + "label them). A name out of reach, or a source report out of reach, is a 422; a name merged into another is a "
                + "422 naming the survivor.");
        vehicles.MapPut("/{id:guid}/persons/{linkId:guid}/end", EndPersonLinkAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record the day a person stopped holding their role on the vehicle");
        vehicles.MapDelete("/{id:guid}/persons/{linkId:guid}", RemovePersonLinkAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take a person link entered in error off the vehicle (kept, shown as removed, only to the agency that recorded it)");

        vehicles.MapPost("/{id:guid}/status", RecordStatusAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Record a status on your agency's history of the vehicle (stolen, towed, impounded ...); 201 with the entry's id")
            .WithDescription("statusId is an active item of your agency's VehicleStatus picklist. A status your agency lists in "
                + "VehicleStatusSupervised (Released by default) needs vehicle.supervise (403). sourceOwnerType and sourceOwnerId "
                + "name your agency's report, if any (out of reach: 422). Needs no lock: the entry is your agency's own record.");
        vehicles.MapDelete("/{id:guid}/status/{entryId:guid}", RemoveStatusAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove a status entry made in error, with the reason in the body")
            .WithDescription("Needs vehicle.supervise, whatever the agency's settings say. The entry stays in the history, shown as removed.");

        vehicles.MapGet("/{id:guid}/lock", GetLockAsync).Produces<RecordLockResponse>()
            .WithSummary("The vehicle's edit lock as it stands, without taking it")
            .WithDescription("Who holds a live lock, whether you may take it over now, and who took your own lock over while they still hold it: the lock refusal's answers, read without taking, renewing or changing anything.");
        vehicles.MapPost("/{id:guid}/lock", AcquireLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acquire the vehicle's edit lock");
        vehicles.MapPost("/{id:guid}/lock/renew", RenewLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Renew the edit lock you hold");
        vehicles.MapDelete("/{id:guid}/lock", ReleaseLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the edit lock you hold");
        vehicles.MapPost("/{id:guid}/lock/take-over", TakeOverLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take over another user's live lock on the vehicle, with the reason")
            .WithDescription("Allowed where the agency's lock takeover setting includes one of your roles, you may edit vehicles, and "
                + "the holder works for your agency (the vehicle is shared).");

        var incidents = api.MapGroup("/incidents/{id:guid}/vehicles").WithTags("Vehicles");

        incidents.MapGet("/", ListOnIncidentAsync).Produces<ReportVehiclesDto>()
            .WithSummary("The vehicles on the incident, by vehicle number then role: the report's copy of each vehicle and plate, and what the report says about it")
            .WithDescription("propertyVehicles lists the property entries on the incident whose item is a vehicle record (a stolen or "
                + "recovered vehicle), read-only here; null, withheld rather than empty, without property.read.");
        incidents.MapPost("/", LinkToIncidentAsync).Produces<LinkVehicleResponse>(StatusCodes.Status201Created).Produces<LinkVehicleResponse>()
            .WithSummary("Put a vehicle on the incident in a role, with the report's facts; 201 with the entry's id")
            .WithDescription("roleId is an item of the agency's VehicleInvolvementRole picklist; Stolen and Recovered are refused (a "
                + "stolen vehicle is property naming the vehicle). Needs records.write and vehicle.read. With no facts.plateId the "
                + "vehicle's current plate is taken as the plate seen when it has exactly one, unless facts.noPlateSeen. The same "
                + "vehicle in the same role again is a 200 with the existing entry's id and linkedToExisting, the facts not applied. "
                + "An id in the body that is not there (the vehicle, the plate, the driver or owner) is a 422.");
        incidents.MapPut("/{involvementId:guid}", UpdateOnIncidentAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save what the incident says about the vehicle: the plate seen, driver, owner, damage, commercial and hazardous-material flags, remarks")
            .WithDescription("Replaces every fact in facts; a fact left out is cleared, and facts itself is required. A change of the "
                + "plate seen replaces the report's copy of the plate, so a closed incident refuses it. The role and date change "
                + "through PUT .../role. expectedVersion is the incidentVersion the entry was read with: a save over a newer version "
                + "of the incident (one a victim's pseudonym was withdrawn from since, say) is a 409 concurrency. Left out, it is "
                + "not checked.");
        incidents.MapPut("/{involvementId:guid}/role", ChangeRoleOnIncidentAsync).Produces<InvolvementIdResponse>()
            .WithSummary("Change the vehicle's role or date on the incident; 200 with the id of the entry that now holds it")
            .WithDescription("A role change moves the entry to a new entry in the new role (a new id); a date change alone keeps the id.");
        incidents.MapPost("/{involvementId:guid}/refresh", RefreshOnIncidentAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace the incident's copy of the vehicle with the vehicle as it is now")
            .WithDescription("Reaches every role the vehicle has on the incident. Refused once the incident is closed: it keeps what it was closed with.");
        incidents.MapDelete("/{involvementId:guid}", UnlinkFromIncidentAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take the vehicle off the incident (kept as history)");

        // Roadmap 1.9 PR 7 (D16): which vehicle record an issued citation's vehicle is. The citation is read first through its
        // own query, so another agency's citation, or one the caller cannot read, is the route's 404; without vehicle.read the
        // link is withheld, 403. Nothing here changes the citation, its DTO or its print.
        var citationLink = api.MapGroup("/citations/{id:guid}/vehicle-link").WithTags("Vehicles");
        citationLink.MapGet("/", GetCitationLinkAsync).Produces<CitationVehicleLinkDto>()
            .WithSummary("Which vehicle record the citation's vehicle is linked to, and how")
            .WithDescription("state is None until the citation vehicle indexer reaches the citation (a draft never is), then Pending, "
                + "Linked, Ambiguous, NotIndexable, Failed or Off; failureCode says why a citation was left ambiguous or failed. Needs "
                + "citation.read and vehicle.read. Never the plate, make or year the link read.");
        citationLink.MapPut("/", LinkCitationAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Link or relink the issued citation's vehicle to a vehicle record")
            .WithDescription("Needs citation.write and vehicle.read; the citation's lock must not be another user's (409). From then on "
                + "the indexer leaves the citation alone. A vehicle that is not there is a 422.");
        citationLink.MapDelete("/", UnlinkCitationAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Hand the citation's vehicle back to the citation vehicle indexer")
            .WithDescription("The link becomes Pending and the indexer looks at the citation again on its next pass; a vehicle it made "
                + "stays. Audited. A citation with no link is left as it is.");
        api.MapGet("/citations/vehicle-links", ListCitationsToLinkAsync).WithTags("Vehicles")
            .Produces<PagedResult<CitationVehicleToLinkDto>>()
            .WithSummary("The agency's citations whose vehicle is for a person to link: Ambiguous and Failed, oldest first")
            .WithDescription("state narrows it to Ambiguous or Failed. Needs citation.write and vehicle.read, and lists only the "
                + "citations your citation.write scope covers.");

        return vehicles;
    }

    private const string GetRouteName = "api.v1.vehicles.get";

    private static Task<PagedResult<VehicleListItemDto>> ListAsync([AsParameters] VehicleListParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetVehiclesPageQuery(
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize,
            NullIfBlank(parameters.MakeCode),
            NullIfBlank(parameters.Model),
            NullIfBlank(parameters.StyleCode),
            NullIfBlank(parameters.ColorCode),
            NullIfBlank(parameters.VehicleTypeCode),
            parameters.ModelYearFrom,
            parameters.ModelYearTo,
            parameters.IdentifiedOnly ?? true,
            NullIfBlank(parameters.Sort),
            parameters.Descending ?? true,
            parameters.PersonNameId), ct);

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetVehicleByIdQuery(id), ct) is { } vehicle ? TypedResults.Ok(vehicle) : NotFound();

    private static async Task<IResult> GetByNumberAsync(long recordNumber, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetVehicleByRecordNumberQuery(recordNumber), ct) is { } vehicle ? TypedResults.Ok(vehicle) : NotFound();

    private static async Task<IResult> GetCrossReferencesAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetVehicleCrossReferencesQuery(id), ct) is { } candidates ? TypedResults.Ok(candidates) : NotFound();

    private static async Task<IResult> GetReportsAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetVehicleReportsQuery(id), ct) is { } reports ? TypedResults.Ok(reports) : NotFound();

    private static async Task<IResult> GetStatusAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetVehicleStatusHistoryQuery(id), ct) is { } history ? TypedResults.Ok(history) : NotFound();

    private static Task<IReadOnlyList<VehicleMatchCandidateDto>> FindMatchesAsync(FindVehicleMatchesQuery query, ISender sender, CancellationToken ct) =>
        sender.Send(query, ct);

    private static Task<PagedResult<VehicleListItemDto>> SearchByPlateAsync(VehiclePlateSearchRequest request, ISender sender, CancellationToken ct) =>
        sender.Send(request.ToQuery(), ct);

    private static Task<PagedResult<VehicleListItemDto>> SearchByVinAsync(VehicleVinSearchRequest request, ISender sender, CancellationToken ct) =>
        sender.Send(request.ToQuery(), ct);

    private static async Task<IResult> CreateAsync(CreateVehicleRequest request, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        CreateVehicleResult result;
        try
        {
            result = await sender.Send(request.ToCommand(), ct);
        }
        // No record is in the route, so any "not found" is about the body (the source report).
        catch (Exception ex) when (ApiProblems.ForReferencedRecord(ex) is { } referenced)
        {
            return referenced;
        }
        catch (PossibleDuplicateVehicleException duplicate)
        {
            return await DuplicateAsync(duplicate, sender, ct);
        }

        // A role that may add vehicles but not read the index gets the record number only: the cross-references are the index's.
        return await ReadAsync(result.Id, sender, ct) is not null
            ? TypedResults.Created(links.GetPathByName(http, GetRouteName, new { id = result.Id }), result)
            : TypedResults.Created((string?)null, new CreatedRecordResponse(result.RecordNumber));
    }

    private static async Task<IResult> SaveAsync(Guid id, UpdateVehicleRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            var result = await ApiRecordWrites.SendAsync(request.ToCommand(id), Locked(id, sender), sender, users, user, ct);
            return result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status200OK } && await ReadAsync(id, sender, ct) is null
                ? TypedResults.NoContent()
                : result;
        }
        catch (PossibleDuplicateVehicleException duplicate)
        {
            return await DuplicateAsync(duplicate, sender, ct);
        }
    }

    private static Task<IResult> DeleteAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new SoftDeleteVehicleCommand(id), Locked(id, sender), sender, users, user, ct);

    private static async Task<IResult> RestoreAsync(Guid id, RestoreVehicleRequest? request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            return await ApiRecordWrites.SendAsync(
                new RestoreVehicleCommand(id, request?.ReviewedMatchVehicleIds, request?.NotDuplicateReason), Locked(id, sender), sender, users, user, ct);
        }
        catch (PossibleDuplicateVehicleException duplicate)
        {
            return await DuplicateAsync(duplicate, sender, ct);
        }
    }

    /// <summary>
    /// The duplicate check's 409, with the candidates only for a caller who may read them: one who may not cannot review a
    /// match, and the candidates (record numbers, make, model, year) are the index's.
    /// </summary>
    private static async Task<IResult> DuplicateAsync(PossibleDuplicateVehicleException duplicate, ISender sender, CancellationToken ct)
    {
        var readable = duplicate.Matches.Count == 0 || await ReadAsync(duplicate.Matches[0].VehicleId, sender, ct) is not null;
        return ApiProblems.PossibleDuplicate(duplicate, withheld: !readable);
    }

    private static Task<IResult> RecordPlateAsync(Guid id, VehiclePlateRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        OnVehicleAsync(async () =>
        {
            var result = await ApiRecordWrites.SendAsync(new RecordVehiclePlateCommand(id, request.ToInput()), Locked(id, sender), sender, users, user, ct);
            if (result is not Microsoft.AspNetCore.Http.HttpResults.Ok<RecordVehiclePlateResult> { Value: { } recorded })
                return result;
            // The cross-references are the index's: a role that may edit vehicles but not read them gets the plate's id only.
            return await ReadAsync(id, sender, ct) is not null
                ? TypedResults.Created((string?)null, recorded)
                : TypedResults.Created((string?)null, new RecordedPlateResponse(recorded.PlateId));
        }, RouteRecords.Vehicle);

    private static Task<IResult> EndPlateAsync(Guid id, Guid plateId, EndDateRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        OnVehicleAsync(() => ApiRecordWrites.SendAsync(
            new EndVehiclePlateCommand(id, plateId, ToDateTime(request.ToDate)), Locked(id, sender), sender, users, user, ct), RouteRecords.Plate);

    private static Task<IResult> RemovePlateAsync(Guid id, Guid plateId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        OnVehicleAsync(() => ApiRecordWrites.SendAsync(
            new RemoveVehiclePlateCommand(id, plateId), Locked(id, sender), sender, users, user, ct), RouteRecords.Plate);

    private static Task<IResult> LinkPersonAsync(Guid id, LinkVehiclePersonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        OnVehicleAsync(async () =>
        {
            var result = await ApiRecordWrites.SendAsync(request.ToCommand(id), Locked(id, sender), sender, users, user, ct);
            return result is Microsoft.AspNetCore.Http.HttpResults.Ok<Guid> { Value: var linkId }
                ? TypedResults.Created((string?)null, new CreatedItemResponse(linkId))
                : result;
        }, RouteRecords.Vehicle);

    private static Task<IResult> EndPersonLinkAsync(Guid id, Guid linkId, EndDateRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        OnVehicleAsync(() => ApiRecordWrites.SendAsync(
            new EndVehiclePersonLinkCommand(id, linkId, ToDateTime(request.ToDate)), Locked(id, sender), sender, users, user, ct), RouteRecords.PersonLink);

    private static Task<IResult> RemovePersonLinkAsync(Guid id, Guid linkId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        OnVehicleAsync(() => ApiRecordWrites.SendAsync(
            new RemoveVehiclePersonLinkCommand(id, linkId), Locked(id, sender), sender, users, user, ct), RouteRecords.PersonLink);

    private static Task<IResult> RecordStatusAsync(Guid id, RecordVehicleStatusRequest request, ISender sender, CancellationToken ct) =>
        OnVehicleAsync(async () =>
            TypedResults.Created((string?)null, new CreatedItemResponse(await sender.Send(request.ToCommand(id), ct))), RouteRecords.Vehicle);

    private static Task<IResult> RemoveStatusAsync(Guid id, Guid entryId, [Microsoft.AspNetCore.Mvc.FromBody] ReasonRequest request, ISender sender, CancellationToken ct) =>
        OnVehicleAsync(async () =>
        {
            await sender.Send(new RemoveVehicleStatusCommand(id, entryId, request.Reason ?? string.Empty), ct);
            return TypedResults.NoContent();
        }, RouteRecords.StatusEntry);

    /// <summary>
    /// The records a vehicle route names: the vehicle, and the plate, person link or status entry under it. A handler's
    /// "not found" about one of them is the route's 404 (as <see cref="ApiProblems"/> answers it); about any other record
    /// (a name, a source report) it is about the body, a 422.
    /// </summary>
    private static class RouteRecords
    {
        public static readonly string[] Vehicle = ["vehicle"];
        public static readonly string[] Plate = ["vehicle", "plate"];
        public static readonly string[] PersonLink = ["vehicle", "person link"];
        public static readonly string[] StatusEntry = ["vehicle", "status entry"];
    }

    private static async Task<IResult> OnVehicleAsync(Func<Task<IResult>> send, string[] routeRecords)
    {
        try
        {
            return await send();
        }
        catch (InvalidOperationException ex) when (ApiProblems.ForReferencedRecord(ex) is { } referenced
                                                   && !routeRecords.Contains(RequestExceptionClassifier.NotFoundRecordType(ex.Message)))
        {
            return referenced;
        }
    }

    /// <summary>The vehicle read back after a write, or null when the caller's roles may write vehicles but not read them.</summary>
    private static Task<VehicleDto?> ReadAsync(Guid id, ISender sender, CancellationToken ct) =>
        ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetVehicleByIdQuery(id), ct));

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new AcquireVehicleLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new RenewVehicleLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new ReleaseVehicleLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> GetLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStatusAsync(Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> TakeOverLockAsync(Guid id, TakeOverRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new TakeOverVehicleLockCommand(id, request.Reason ?? string.Empty, request.ExpectedHolderUserId), Locked(id, sender), sender, users, user, ct);

    internal static LockedRecord Locked(Guid id, ISender sender) => new(LockableRecord.Vehicle, id, async ct =>
        await sender.Send(new GetVehicleByIdQuery(id), ct) is { } vehicle
            ? new LockState(vehicle.IsLocked, vehicle.LockedByUserId)
            : null, "jurisdiction");

    private static async Task<IResult> ListOnIncidentAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, id), ct) is { } vehicles
            ? TypedResults.Ok(vehicles)
            : ApiProblems.NotFound("incident");

    private static async Task<IResult> GetCitationLinkAsync(Guid id, ISender sender, CancellationToken ct)
    {
        if (await sender.Send(new GetCitationByIdQuery(id), ct) is null)
            return ApiProblems.NotFound("citation");
        return await sender.Send(new GetCitationVehicleLinkQuery(id), ct) is { } link
            ? TypedResults.Ok(link)
            : ApiProblems.NotFound("citation");
    }

    private static async Task<IResult> LinkCitationAsync(Guid id, LinkCitationVehicleRequest request, ISender sender, CancellationToken ct)
    {
        if (await sender.Send(new GetCitationByIdQuery(id), ct) is null)
            return ApiProblems.NotFound("citation");
        return await ReferencingAsync(async () =>
        {
            await sender.Send(new LinkCitationVehicleCommand(id, request.VehicleId ?? Guid.Empty), ct);
            return TypedResults.NoContent();
        });
    }

    private static async Task<IResult> UnlinkCitationAsync(Guid id, ISender sender, CancellationToken ct)
    {
        if (await sender.Send(new GetCitationByIdQuery(id), ct) is null)
            return ApiProblems.NotFound("citation");
        await sender.Send(new UnlinkCitationVehicleCommand(id), ct);
        return TypedResults.NoContent();
    }

    private static Task<PagedResult<CitationVehicleToLinkDto>> ListCitationsToLinkAsync(
        string? state, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
        sender.Send(new GetCitationVehiclesToLinkQuery(NullIfBlank(state), page ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct);

    private static async Task<IResult> LinkToIncidentAsync(Guid id, LinkVehicleRequest request, ISender sender, CancellationToken ct)
    {
        // Read first, so that a missing incident is the route's 404 and the entries already there are known. The command is
        // always sent, so its permissions, report status rules and audit apply to a repeat as to a new link; it answers the
        // existing entry's id, without applying the facts, when the vehicle is already there in that role.
        var onIncident = await sender.Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, id), ct);
        if (onIncident is null)
            return ApiProblems.NotFound("incident");

        return await ReferencingAsync(async () =>
        {
            var involvementId = await sender.Send(request.ToCommand(InvolvementOwnerTypes.Incident, id), ct);
            return onIncident.Vehicles.Any(v => v.InvolvementId == involvementId)
                ? TypedResults.Ok(new LinkVehicleResponse(involvementId, LinkedToExisting: true))
                : TypedResults.Created((string?)null, new LinkVehicleResponse(involvementId, LinkedToExisting: false));
        });
    }

    private static async Task<IResult> UpdateOnIncidentAsync(Guid id, Guid involvementId, UpdateReportVehicleRequest request, ISender sender, CancellationToken ct)
    {
        if (await NotOnIncidentAsync(id, involvementId, sender, ct) is { } missing)
            return missing;

        return await ReferencingAsync(async () =>
        {
            await sender.Send(request.ToCommand(involvementId), ct);
            return TypedResults.NoContent();
        });
    }

    private static async Task<IResult> ChangeRoleOnIncidentAsync(Guid id, Guid involvementId, ChangeInvolvementRoleRequest request, ISender sender, CancellationToken ct)
    {
        if (await NotOnIncidentAsync(id, involvementId, sender, ct) is { } missing)
            return missing;

        return TypedResults.Ok(new InvolvementIdResponse(await sender.Send(request.ToCommand(MasterIndexTypes.Vehicle, involvementId), ct)));
    }

    private static async Task<IResult> RefreshOnIncidentAsync(Guid id, Guid involvementId, ISender sender, CancellationToken ct)
    {
        if (await NotOnIncidentAsync(id, involvementId, sender, ct) is { } missing)
            return missing;

        return await ReferencingAsync(async () =>
        {
            await sender.Send(new RefreshReportVehicleCommand(involvementId), ct);
            return TypedResults.NoContent();
        });
    }

    private static async Task<IResult> UnlinkFromIncidentAsync(Guid id, Guid involvementId, ISender sender, CancellationToken ct)
    {
        if (await NotOnIncidentAsync(id, involvementId, sender, ct) is { } missing)
            return missing;

        await sender.Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, involvementId), ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Sends a command whose route's records are known to be there: a "not found" it throws is about an id the body names
    /// (the vehicle to link, the plate seen, a driver or owner, or a vehicle no longer in reach at refresh), a 422.
    /// </summary>
    private static async Task<IResult> ReferencingAsync(Func<Task<IResult>> send)
    {
        try
        {
            return await send();
        }
        catch (Exception ex) when (ApiProblems.ForReferencedRecord(ex) is { } referenced)
        {
            return referenced;
        }
    }

    /// <summary>
    /// The involvement commands are keyed by the entry alone. The route names the incident too, so an entry that is not on
    /// that incident (another report's, another agency's, or one already taken off) is a 404 rather than a change to a
    /// record the route does not name. The read is the report's own vehicles query, which asks for nothing the commands do
    /// not (vehicle.read and the incident's read permission).
    /// </summary>
    private static async Task<IResult?> NotOnIncidentAsync(Guid incidentId, Guid involvementId, ISender sender, CancellationToken ct)
    {
        var onIncident = await sender.Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incidentId), ct);
        if (onIncident is null)
            return ApiProblems.NotFound("incident");

        return onIncident.Vehicles.Any(v => v.InvolvementId == involvementId)
            ? null
            : ApiProblems.Problem(StatusCodes.Status404NotFound, ApiProblems.NotFoundCode, "Not found",
                "No vehicle entry with that id is on this incident.");
    }

    /// <summary>A calendar date as the commands take it; left out, the command's validator refuses it.</summary>
    private static DateTime ToDateTime(DateTime? date) => date ?? default;

    private static IResult NotFound() => ApiProblems.NotFound("vehicle", "jurisdiction");

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>
/// The vehicle list's filters, sort and page as query string values. Every one is optional. There is no VIN, plate or
/// owner-applied number filter on purpose: a number never travels in a URL, where proxy logs and browser history keep
/// it. Search numbers with <c>POST /api/v1/vehicles/search/vin</c>, <c>/search/plate</c> or <c>/matches</c>.
/// </summary>
/// <param name="MakeCode">NCIC make code, exact.</param>
/// <param name="Model">Contained in the model, ignoring case.</param>
/// <param name="StyleCode">NCIC style code, exact.</param>
/// <param name="ColorCode">NCIC colour code, either colour, exact.</param>
/// <param name="VehicleTypeCode">One of the fixed vehicle types.</param>
/// <param name="ModelYearFrom">Model year from, inclusive.</param>
/// <param name="ModelYearTo">Model year to, inclusive.</param>
/// <param name="IdentifiedOnly">True (the default): identified vehicles only. False adds your agency's own vehicles with no identifier.</param>
/// <param name="PersonNameId">The vehicles this person is or was linked to (a name id). Needs name.read.</param>
/// <param name="Sort">RecordNumber (the default), Make, ModelYear or Updated.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record VehicleListParameters(
    string? MakeCode = null,
    string? Model = null,
    string? StyleCode = null,
    string? ColorCode = null,
    string? VehicleTypeCode = null,
    int? ModelYearFrom = null,
    int? ModelYearTo = null,
    bool? IdentifiedOnly = null,
    Guid? PersonNameId = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null);

/// <summary>A plate as a create or a plate record gives it. The dates are calendar dates (<c>2026-11-20</c>).</summary>
/// <param name="StateCode">An active state in the agency's list; or leave it out and set <paramref name="StateUnknown"/>.</param>
/// <param name="SourceOwnerType">Incident, Arrest or Citation: your agency's report the plate was seen on, with <paramref name="SourceOwnerId"/>.</param>
public sealed record VehiclePlateRequest(
    string? Number,
    string? StateCode = null,
    bool StateUnknown = false,
    int? ExpiryYear = null,
    bool IsNonExpiring = false,
    string? PlateTypeCode = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? FromDate = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? ToDate = null,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null)
{
    public VehiclePlateInput ToInput() => new(
        Number, StateCode, StateUnknown, ExpiryYear, IsNonExpiring, PlateTypeCode, FromDate, ToDate, SourceOwnerType, SourceOwnerId);

    // The plate number stays out of logs.
    public override string ToString() => nameof(VehiclePlateRequest);
}

/// <summary>
/// A new vehicle (roadmap 1.9): its details, its first plate if one is known, the reason to keep a VIN that fails the
/// checks, the report you were working on, and the candidates you reviewed with the reason they are different vehicles.
/// </summary>
public sealed record CreateVehicleRequest(
    VehicleDetailsRequest? Details,
    VehiclePlateRequest? Plate = null,
    string? VinOverrideReason = null,
    string? CreatedFromOwnerType = null,
    Guid? CreatedFromOwnerId = null,
    IReadOnlyList<Guid>? ReviewedMatchVehicleIds = null,
    string? NotDuplicateReason = null)
{
    // Details left out: the command's validator answers it, keyed Details.
    public CreateVehicleCommand ToCommand() => new(
        Details?.ToInput()!, Plate?.ToInput(), VinOverrideReason, CreatedFromOwnerType, CreatedFromOwnerId, ReviewedMatchVehicleIds, NotDuplicateReason);

    // The VIN, plate and owner-applied number stay out of logs.
    public override string ToString() => nameof(CreateVehicleRequest);
}

/// <summary>
/// A save of a vehicle's details. Like every save it replaces every field of <see cref="Details"/>: a field left out is
/// cleared. <see cref="ExpectedVersion"/> is the vehicle's <c>version</c> as read when the edit began; a save over a newer
/// one is a 409 <c>concurrency</c>. Plates, people and statuses have their own routes.
/// </summary>
public sealed record UpdateVehicleRequest(
    VehicleDetailsRequest? Details,
    string? VinOverrideReason = null,
    Guid? ExpectedVersion = null,
    IReadOnlyList<Guid>? ReviewedMatchVehicleIds = null,
    string? NotDuplicateReason = null)
{
    public UpdateVehicleDetailsCommand ToCommand(Guid vehicleId) =>
        new(vehicleId, Details?.ToInput()!, VinOverrideReason, ExpectedVersion, ReviewedMatchVehicleIds, NotDuplicateReason);

    public override string ToString() => nameof(UpdateVehicleRequest);
}

/// <summary>
/// What a vehicle is, as a create or save sends it: <see cref="VehicleDetailsInput"/> with <see cref="VinState"/>
/// required. The VIN state decides whether the vehicle is identified, and so shared with the jurisdiction's agencies
/// (D1): left out, it would bind as Unknown and clear the VIN, so a body without it is a 400 <c>bad-request</c> and
/// nothing is saved. Every other field left out is cleared, as on every save.
/// </summary>
/// <param name="VinState">Known or Unknown.</param>
/// <param name="Features">Free text: anything that tells the vehicle apart (dents, stickers, aftermarket parts).</param>
public sealed record VehicleDetailsRequest(
    [property: JsonRequired] string VinState,
    string? Vin = null,
    int? ModelYear = null,
    string? MakeCode = null,
    string? ModelCode = null,
    string? Model = null,
    string? StyleCode = null,
    string? PrimaryColorCode = null,
    string? SecondaryColorCode = null,
    string? VehicleTypeCode = null,
    string? OwnerAppliedNumber = null,
    string? Features = null)
{
    public VehicleDetailsInput ToInput() => new()
    {
        VinState = VinState,
        Vin = Vin,
        ModelYear = ModelYear,
        MakeCode = MakeCode,
        ModelCode = ModelCode,
        Model = Model,
        StyleCode = StyleCode,
        PrimaryColorCode = PrimaryColorCode,
        SecondaryColorCode = SecondaryColorCode,
        VehicleTypeCode = VehicleTypeCode,
        OwnerAppliedNumber = OwnerAppliedNumber,
        Features = Features,
    };

    // The VIN and owner-applied number stay out of logs.
    public override string ToString() => nameof(VehicleDetailsRequest);
}

/// <summary>
/// A plate recorded by a role that may edit vehicles but not read them: the plate's id, without the cross-references,
/// which are the index's.
/// </summary>
public sealed record RecordedPlateResponse(Guid PlateId);

/// <summary>A restore past the VIN rule: the candidates reviewed, and the reason where the agency asks for one.</summary>
public sealed record RestoreVehicleRequest(IReadOnlyList<Guid>? ReviewedMatchVehicleIds = null, string? NotDuplicateReason = null);

/// <summary>A search by plate pattern: <c>?</c> one unknown character, <c>*</c> any run, at least 4 known.</summary>
public sealed record VehiclePlateSearchRequest(string? Pattern, string? StateCode = null, int? Page = null, int? PageSize = null)
{
    public SearchVehiclesByPlateQuery ToQuery() =>
        new(Pattern ?? string.Empty, StateCode, Page ?? 1, PageSize ?? ListPaging.DefaultPageSize);

    public override string ToString() => $"{nameof(VehiclePlateSearchRequest)} {{ Page = {Page} }}";
}

/// <summary>A search by the whole VIN, or its last 6 to 8 characters.</summary>
public sealed record VehicleVinSearchRequest(string? Vin, int? Page = null, int? PageSize = null)
{
    public SearchVehiclesByVinQuery ToQuery() => new(Vin ?? string.Empty, Page ?? 1, PageSize ?? ListPaging.DefaultPageSize);

    public override string ToString() => $"{nameof(VehicleVinSearchRequest)} {{ Page = {Page} }}";
}

/// <summary>The day a plate came off, or a person stopped holding their role: a calendar date (<c>2026-11-20</c>).</summary>
public sealed record EndDateRequest([property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? ToDate);

/// <summary>
/// A person linked to a vehicle. <see cref="Role"/> and <see cref="Basis"/> are fixed values; the dates are calendar
/// dates. <see cref="SourceOwnerType"/> and <see cref="SourceOwnerId"/> name your agency's report the link came from, if any.
/// </summary>
public sealed record LinkVehiclePersonRequest(
    Guid? NameId,
    string? Role,
    string? Basis,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? FromDate = null,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? ToDate = null,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null)
{
    public LinkVehiclePersonCommand ToCommand(Guid vehicleId) => new(
        vehicleId, NameId ?? Guid.Empty, Role ?? string.Empty, Basis ?? string.Empty, FromDate, ToDate, SourceOwnerType, SourceOwnerId);
}

/// <summary>
/// A status on your agency's history of the vehicle. <see cref="EffectiveDate"/> is a calendar date. The remarks are
/// your agency's only.
/// </summary>
public sealed record RecordVehicleStatusRequest(
    Guid? StatusId,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? EffectiveDate,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null,
    string? Remarks = null)
{
    public RecordVehicleStatusCommand ToCommand(Guid vehicleId) => new(
        vehicleId, StatusId ?? Guid.Empty, EffectiveDate ?? default, SourceOwnerType, SourceOwnerId, Remarks);

    // The remarks stay out of logs.
    public override string ToString() => $"{nameof(RecordVehicleStatusRequest)} {{ StatusId = {StatusId} }}";
}

/// <summary>The vehicle record an issued citation's vehicle is (roadmap 1.9, D16). The citation is the route's.</summary>
public sealed record LinkCitationVehicleRequest(Guid? VehicleId);

/// <summary>
/// A vehicle put on a report in a role (the agency's <c>VehicleInvolvementRole</c> picklist), with what the report says
/// about it. <see cref="InvolvedOn"/> is a calendar date. The report is the route's.
/// </summary>
public sealed record LinkVehicleRequest(
    Guid? VehicleId,
    Guid? RoleId,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? InvolvedOn = null,
    ReportVehicleFactsInput? Facts = null)
{
    public LinkVehicleInvolvementCommand ToCommand(string ownerType, Guid ownerId) => new(
        ownerType, ownerId, VehicleId ?? Guid.Empty, RoleId ?? Guid.Empty, InvolvedOn, Facts);

    // The damage and remarks stay out of logs.
    public override string ToString() => $"{nameof(LinkVehicleRequest)} {{ VehicleId = {VehicleId}, RoleId = {RoleId} }}";
}

/// <summary>
/// A save of what a report says about a vehicle. Like every save it replaces all of <see cref="Facts"/>: a fact left out
/// is cleared. <see cref="Facts"/> itself is required (a 400 keyed <c>Facts</c>).
/// </summary>
/// <param name="ExpectedVersion">
/// The <c>incidentVersion</c> the entry was read with (optional). A save over a newer version of the incident is a 409
/// <c>concurrency</c>, as after a victim's pseudonym is withdrawn: reload the entry and make the change again.
/// </param>
public sealed record UpdateReportVehicleRequest(ReportVehicleFactsInput? Facts, Guid? ExpectedVersion = null)
{
    public UpdateVehicleInvolvementCommand ToCommand(Guid involvementId) => new(involvementId, Facts!, ExpectedVersion);

    public override string ToString() => nameof(UpdateReportVehicleRequest);
}

/// <summary>
/// The entry a link ended on. <see cref="LinkedToExisting"/> is true (and the answer a 200, not a 201) when the vehicle
/// was already on the report in that role: the existing entry is answered unchanged, and the facts sent were not applied.
/// </summary>
public sealed record LinkVehicleResponse(Guid InvolvementId, bool LinkedToExisting);
