using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Evidence.DigitalEvidence;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.UI.Api;

/// <summary>
/// Property and evidence custody (roadmap 1.11, <c>Documents/specs/1.11-evidence-custody.md</c>, "HTTP API"). Thin over the
/// MediatR requests, which carry the permissions: reading the storage locations needs <c>evidence.read</c>, changing them and
/// seeding the evidence defaults <c>evidence.manage</c>. Another agency's location is not found (404). With the evidence module
/// switched off every route is refused (403, <c>module-switched-off</c>) and the data is kept.
/// </summary>
/// <remarks>
/// <para>The items (PR 3b): intake, the batch of custody acts (422 <c>evidence.batch.refused</c> naming each item refused, nothing
/// recorded), confirmations in the confirmer's own session, corrections, reclassification, notes, and the item, chain, list, tag
/// and "my evidence" reads. An item the caller may not see is not found (404), and in a batch refused as one that does not exist;
/// what the caller sees is <c>evidence.read</c>'s scope and, for an item from a restricted report, custody or the report (PR 3c,
/// D24). Two acts on one item at once: the second is a 409 <c>concurrency</c>. The item's enumerations are strings (<see cref="AddJsonConverters"/>):
/// they reach the API first here. Later parts of 1.11 add holds and dispositions.</para>
/// <para>The counts (PR 6, D19): open an inventory (<c>evidence.custody</c>) or an audit (<c>evidence.audit</c>) of a location and
/// those beneath it, record scans, complete or cancel it, and read it with its discrepancies. A count the caller may not read is not
/// found (404); one they may read and not run is a 403; a second open count of the same locations is a 409.</para>
/// <para>Digital evidence (PR 8, D22): the recordings other systems hold that an incident names, on the incident's own routes. It is
/// part of the report, not of the property room: <c>records.read</c> and <c>records.write</c>, whatever the evidence module's switch.</para>
/// </remarks>
public static class EvidenceApiEndpoints
{
    public static RouteGroupBuilder MapEvidenceApi(this RouteGroupBuilder api)
    {
        var locations = api.MapGroup("/evidence-locations").WithTags("Evidence");
        locations.MapGet("/", (bool? includeInactive, ISender sender, CancellationToken ct) =>
                sender.Send(new GetEvidenceLocationsQuery(includeInactive ?? false), ct))
            .WithSummary("The agency's evidence storage locations, parents before children")
            .WithDescription("Each level by its order, then code. depth is 0 at the top; labelBarcode is what the location's label "
                + "encodes (LOC: and the code). Inactive locations only with includeInactive=true.");
        locations.MapPost("/", async (CreateEvidenceLocationRequest body, ISender sender, CancellationToken ct) =>
            {
                var id = await sender.Send(new CreateEvidenceLocationCommand(
                    body.Code ?? "", body.Name ?? "", Required(body.Kind, "kind"), body.IsTemporary ?? false, body.Address,
                    body.SortOrder ?? 0, body.ParentId), ct);
                return TypedResults.Created((string?)null, new CreatedIdResponse(id));
            })
            .WithSummary("Add a storage location, under a parent or at the top")
            .WithDescription("code: 1 to 20 letters, digits and dashes, stored upper-cased and unique among the agency's locations, active or not. An "
                + "address only for a facility. At most six levels.");
        locations.MapPut("/{id:guid}", async (Guid id, UpdateEvidenceLocationRequest body, ISender sender, CancellationToken ct) =>
                new VersionResponse(await sender.Send(new UpdateEvidenceLocationCommand(
                    id, body.Code ?? "", body.Name ?? "", Required(body.Kind, "kind"), Required(body.IsTemporary, "isTemporary"), body.Address,
                    Required(body.SortOrder, "sortOrder"), body.ExpectedVersion), ct)))
            .WithSummary("Change a storage location's code, name, kind, temporary flag, address or order")
            .WithDescription("Replaces every field but the parent: kind, isTemporary and sortOrder are required, and a missing address "
                + "clears it. Send back the version the list returned.");
        locations.MapPost("/{id:guid}/move", async (Guid id, MoveEvidenceLocationRequest body, ISender sender, CancellationToken ct) =>
                new VersionResponse(await sender.Send(new MoveEvidenceLocationCommand(id, body.ParentId, body.ExpectedVersion), ct)))
            .WithSummary("Move a storage location, with the locations beneath it, under another or to the top")
            .WithDescription("A parentId of null moves it to the top. Refused while it or a location beneath it holds items, and "
                + "while it, one above or beneath it, or its new parent is being counted.");
        locations.MapPost("/{id:guid}/deactivate", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeactivateEvidenceLocationCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Deactivate a storage location (refused while it holds items or a location beneath it is active)");
        locations.MapPost("/{id:guid}/reactivate", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ReactivateEvidenceLocationCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Reactivate a storage location (refused while the location above it is inactive)");

        api.MapPost("/evidence-defaults", (ISender sender, CancellationToken ct) => sender.Send(new SeedEvidenceDefaultsCommand(), ct))
            .WithTags("Evidence")
            .WithSummary("Give the agency the starter storage locations and the evidence picklists' default items it has none of");

        MapItems(api.MapGroup("/evidence").WithTags("Evidence"));
        MapInventories(api.MapGroup("/evidence-inventories").WithTags("Evidence"));
        MapDigitalEvidence(api.MapGroup("/incidents/{id:guid}/digital-evidence").WithTags("Digital evidence"));
        return locations;
    }

    /// <summary>The evidence item's enumerations as strings over HTTP only, so the audit trail and the outbox keep numbers.</summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<EvidenceStatus>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceCustodyKind>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceCustodyReason>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceSeizureBasis>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceInventoryKind>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceInventoryStatus>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceInventoryResult>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceInventoryShow>());
    }

    private static void MapDigitalEvidence(RouteGroupBuilder references)
    {
        references.MapGet("/", (Guid id, bool? includeWithdrawn, ISender sender, CancellationToken ct) =>
                sender.Send(new GetDigitalEvidenceReferencesQuery(id, includeWithdrawn ?? false), ct))
            .WithSummary("The recordings in other systems that an incident names, by when they were captured")
            .WithDescription("Needs records.read and the incident itself (404 otherwise). link is built from the agency's template for the "
                + "system each time, so it is null when the system has none, or when the id could lead elsewhere (../x); open it as a link to another site (rel=noopener noreferrer). "
                + "externalId is null, with externalIdWithheld true and no link, when it names a victim whose pseudonym you are shown "
                + "instead. includeWithdrawn=true adds those withdrawn, with who withdrew them, when and why, and no link. Audited as a "
                + "view of the incident.");
        references.MapPost("/", async (Guid id, AddDigitalEvidenceRequest body, ISender sender, CancellationToken ct) =>
            {
                var referenceId = await sender.Send(new AddDigitalEvidenceReferenceCommand(
                    id, body.SystemCode ?? "", body.ExternalId ?? "", body.CategoryCode ?? "",
                    Required(body.CapturedAt, "capturedAt").UtcDateTime, body.Sha256), ct);
                return TypedResults.Created((string?)null, new CreatedIdResponse(referenceId));
            })
            .WithSummary("Name a recording another system holds on an incident; 201 with the reference's id")
            .WithDescription("Needs records.write and the incident itself. Allowed on a closed incident, and while its report waits for review "
                + "or once it is approved; 422 on a voided or archived one. systemCode and categoryCode are active values of the DigitalEvidenceSystem and "
                + $"DigitalEvidenceCategory picklists. externalId is the system's own id, at most {DigitalEvidenceReference.ExternalIdMaxLength} "
                + "characters, not an address: the link is built from the agency's template. capturedAt (required, with its offset) is not "
                + "in the future. sha256 is 64 hexadecimal digits. 422 digital-evidence.duplicate when the incident already names that id in "
                + $"that system, and digital-evidence.limit when it names {DigitalEvidenceReference.MaxPerIncident} already. A reference is never edited: "
                + "withdraw it and add another.");
        references.MapPost("/{referenceId:guid}/withdraw", async (Guid id, Guid referenceId, WithdrawDigitalEvidenceRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new WithdrawDigitalEvidenceReferenceCommand(id, referenceId, body.Reason ?? ""), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Withdraw a digital evidence reference recorded wrongly, with the reason (it is kept, marked withdrawn)")
            .WithDescription($"Needs records.write and the incident itself; 422 on a voided or archived one. reason is {DigitalEvidenceReference.ReasonMinLength} to "
                + $"{DigitalEvidenceReference.ReasonMaxLength} characters. 422 digital-evidence.withdrawn when it already was.");
    }

    private static void MapInventories(RouteGroupBuilder counts)
    {
        counts.MapGet("/", ([AsParameters] EvidenceInventoryListParameters parameters, ISender sender, CancellationToken ct) => sender.Send(parameters.ToQuery(), ct))
            .WithSummary("One page of the agency's evidence counts: inventories, and audits with evidence.audit")
            .WithDescription("Every filter is optional: status, kind, and locationId (counts of that location and of every one beneath it). sort is "
                + $"opened (the default, newest first) or number. pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400. "
                + "Audits are listed only with evidence.audit (kind=Audit without it is a 403), and inventories with that, with evidence.read of the "
                + "whole agency, with evidence.custody, or as the person who opened, conducts or witnesses them.");
        counts.MapPost("/", async (OpenEvidenceInventoryRequest body, ISender sender, CancellationToken ct) =>
            {
                var opened = await sender.Send(new OpenEvidenceInventoryCommand(
                    Required(body.Kind, "kind"), body.LocationId, body.ConductorUserId, body.WitnessUserId), ct);
                return TypedResults.Created($"/api/v1/evidence-inventories/{opened.Id}", opened);
            })
            .WithSummary("Open a count of a storage location and every location beneath it")
            .WithDescription("kind Inventory needs evidence.custody, Audit evidence.audit. It records every item the system places there now "
                + "(expectedCount). You conduct it unless conductorUserId names someone who may; witnessUserId names a second person, never "
                + "the conductor; they are not asked to confirm it. Neither the conductor nor the witness of an audit has recorded a custody event on an item of these "
                + "locations since their last completed audit, checked again on completion (422 evidence-inventory.not-independent). One "
                + "count at a time of a location, those above it and those beneath it: 409 evidence-inventory.open.");
        counts.MapGet("/{id:guid}", async (Guid id, EvidenceInventoryShow? show, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetEvidenceInventoryQuery(id, show ?? EvidenceInventoryShow.Discrepancies, page ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct)
                    is { } count ? Results.Ok(count) : ApiProblems.NotFound("evidence inventory"))
            .Produces<EvidenceInventoryDto>()
            .WithSummary("One evidence count: its totals and a page of its tags, the discrepancies unless asked otherwise")
            .WithDescription("show is Discrepancies (found elsewhere, unexpected, unknown and missing), StillToFind, MovedDuringCount, Found or All, by tag. "
                + "Each tag once, as its last scan or the completion left it. item is null for an unknown tag, and for an item you may not "
                + "see, which shows as its tag only; it says where the system had the item then and where it is now.");
        counts.MapPost("/{id:guid}/scans", (Guid id, RecordInventoryScansRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new RecordInventoryScansCommand(id, body.LocationId, body.Tags ?? []), ct))
            .WithSummary("Record up to 200 tags scanned in one of the counted locations")
            .WithDescription("locationId is where the tags were scanned: the counted location or one beneath it. Each tag is compared with where the "
                + "system places its item now: Found, FoundElsewhere (in another counted location), Unexpected (placed outside them, or "
                + "nowhere) or UnknownTag (none of the agency's). Sending a batch again adds nothing, "
                + "unless a tag was scanned elsewhere or its item moved in between. Only an audit's conductor scans it.");
        counts.MapPost("/{id:guid}/complete", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new CompleteEvidenceInventoryCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Complete a count: what was expected and not scanned is missing, or moved during the count")
            .WithDescription("It moves no item: resolve each discrepancy with ordinary custody acts. Only an audit's conductor completes it. Nothing "
                + "is added to it after.");
        counts.MapPost("/{id:guid}/cancel", async (Guid id, CancelEvidenceInventoryRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new CancelEvidenceInventoryCommand(id, body.Reason ?? ""), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Cancel an open count, with the reason")
            .WithDescription("Anyone who may run a count of its kind and, for an inventory, anyone with evidence.audit, since an inventory left open keeps an "
                + "audit of the location out. Its lines stay, and it does not count as a completed audit.");
    }

    private static void MapItems(RouteGroupBuilder items)
    {
        items.MapGet("/", ([AsParameters] EvidenceListParameters parameters, ISender sender, CancellationToken ct) => sender.Send(parameters.ToQuery(), ct))
            .WithSummary("One page of the agency's evidence items, filtered and sorted")
            .WithDescription("Every filter is optional: status, locationId (that location and every one beneath it), custodyReason, retentionClass, "
                + "heldByMe (items you hold), overdue (out past their due date on the agency's calendar), and a report (ownerType Incident, "
                + "Arrest or Citation, and ownerId). sort is intake (the default, newest first), tag or due; the tag breaks ties. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400. It lists what your "
                + "evidence.read scope covers (own, assigned, unit, division or agency), and an item taken in from a restricted report only "
                + "if you qualify for that report or hold evidence.custody, which shows the item without its report.");
        items.MapPost("/", async (TakeEvidenceInRequest body, ISender sender, CancellationToken ct) =>
            {
                var taken = await sender.Send(new TakeEvidenceInCommand(
                    string.IsNullOrWhiteSpace(body.OwnerType) ? InvolvementOwnerTypes.Incident : body.OwnerType.Trim(), body.OwnerId, body.EntryId,
                    Required(body.CustodyReason, "custodyReason"), body.CategoryCode ?? "", body.Values!, body.DropOffLocationId,
                    body.CustodianUserId, body.WitnessUserId, body.SeizureBasis, body.IsFromPawnshop, body.PrePrintedTag, body.OccurredAt?.UtcDateTime,
                    body.Reason, body.Notes), ct);
                return TypedResults.Created($"/api/v1/evidence/{taken.Id}", taken);
            })
            .WithSummary("Take an item on one of the agency's reports into evidence")
            .WithDescription("entryId is the report's property entry: not a Stolen or Lost one, on a report that is not voided. Submitted into a "
                + "temporary location (dropOffLocationId, a drop locker) or to a custodian (custodianUserId) who is not you, with the values "
                + "(a counted amount only for Currency, a gross weight only for Drugs) and, where the agency has the class witnessed, a witness "
                + "who confirms through /evidence/confirmations. The tag is generated, or under PrePrinted the number on the bag (prePrintedTag). "
                + "seizureBasis (a firearm or weapon) and isFromPawnshop (an item the agency recorded as stolen) are taken only where the "
                + "agency's state records them, and required there. occurredAt more than 15 minutes ago is a late entry and needs reason. "
                + "Answers 201 with the item's id and tag.");
        items.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetEvidenceItemQuery(id), ct) is { } item ? Results.Ok(item) : ApiProblems.NotFound("evidence item"))
            .Produces<EvidenceItemDto>()
            .WithSummary("One evidence item: what it is, its values, where it is and what waits on it")
            .WithDescription("ownerType, ownerId and reportItemNumber name the report it was taken in from only when you may see that report, "
                + "and the intake copy's description is shown only then, screened as the report's is. A copy taken from a vehicle "
                + "record withholds the vehicle's identifiers without vehicle.read (vehicleDetailsWithheld). version is what PUT /notes sends back.");
        items.MapGet("/{id:guid}/chain", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetEvidenceChainQuery(id), ct) is { } chain ? Results.Ok(chain) : ApiProblems.NotFound("evidence item"))
            .Produces<EvidenceChainDto>()
            .WithSummary("An evidence item's chain of custody, every event in sequence")
            .WithDescription("Each event as it was recorded: the locations' paths and the people's names as they were, late entries marked "
                + "(isLateEntry), and an event set aside by a later correction naming it (correctedByEventId).");
        items.MapGet("/by-tag/{tag}", async (string tag, ISender sender, CancellationToken ct) =>
                await sender.Send(new FindEvidenceByTagQuery(tag), ct) is [var item] ? Results.Ok(item) : ApiProblems.NotFound("evidence item"))
            .Produces<EvidenceItemListItemDto>()
            .WithSummary("The evidence item with this tag, typed or scanned")
            .WithDescription("A tag is 4 to 30 letters, digits and dashes, matched without regard to case.");
        items.MapGet("/mine", (ISender sender, CancellationToken ct) => sender.Send(new GetMyEvidenceQuery(), ct))
            .WithSummary("What waits on you: items you hold, hand-offs to receive, submissions to accept, acts to witness, your submissions not yet accepted")
            .WithDescription("toReceive are received through /evidence/confirmations; toAccept, submissions handed to you as custodian, are accepted or "
                + "rejected through /evidence/custody-events.");
        items.MapGet("/people", (ISender sender, CancellationToken ct) => sender.Send(new GetEvidencePeopleQuery(), ct))
            .WithSummary("The agency's users an act may name: a witness, the person an item goes to, or a custodian")
            .WithDescription("Active users of the agency who hold evidence.intake and evidence.read, by name, isCustodian for those who hold "
                + "evidence.custody too (a submission may be handed only to them). You are not listed: a custodian checks an item out to "
                + "themselves with their own userId. Whether a person may see a given item is still checked when the act is recorded.");
        items.MapPut("/{id:guid}/notes", async (Guid id, UpdateEvidenceNotesRequest body, ISender sender, CancellationToken ct) =>
                new VersionResponse(await sender.Send(new UpdateEvidenceNotesCommand(id, body.Notes, body.ExpectedVersion), ct)))
            .WithSummary("Change an evidence item's notes")
            .WithDescription("A custodian, or the submitter while the item waits to be accepted. Notes are never in a custody event or an audit "
                + "row. Send the version the item was read at; an older one is a 409.");
        items.MapPost("/custody-events", (RecordCustodyEventsRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new RecordCustodyEventsCommand(
                    Required(body.Kind, "kind"), body.ItemIds, body.Tags, body.LocationId, body.UserId, body.Party, body.PurposeCode, body.DueOn,
                    body.ExternalReference, body.SealIntact, body.Values, body.WitnessUserId, body.OccurredAt?.UtcDateTime, body.Reason), ct))
            .WithSummary("Record one custody act on up to 200 items, all or nothing")
            .WithDescription("Items by itemIds or tags. kind and what it takes: Accepted (locationId, sealIntact; values for one item to correct "
                + "them), Rejected (reason), Resubmitted (locationId of a drop locker or userId of a custodian; values; witnessUserId where the "
                + "class needs one), Moved (locationId), CheckedOut (userId, or party with partyCode, personName and personNumber; purposeCode, "
                + "dueOn, externalReference for a party), HandedOver (userId, or a party with dueOn), Withdrawn, ReturnedFromParty, CheckedIn "
                + "(locationId, sealIntact), CheckoutExtended (dueOn), Recounted and Resealed (one item, values, witnessUserId), ReportedMissing "
                + "(reason), MissingConfirmed, Found (locationId). A field the act does not take is a 400. Accepting, rejecting, moving, "
                + "checking out and in, extending, recounting, resealing, reporting missing and found need evidence.custody; resubmitting, "
                + "handing over, withdrawing and returning from a party evidence.intake; confirming an item missing "
                + "evidence.approve-disposition. Any item refused refuses the batch: 422 evidence.batch.refused with refusals, each the item's "
                + "tag (or the id sent, for an item not found), the rule's code and message. Two acts on one item at once: 409.");
        items.MapPost("/confirmations", (ConfirmEvidenceActRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new ConfirmEvidenceActCommand(body.ItemId, body.EventId, body.OccurredAt?.UtcDateTime, body.Reason), ct))
            .WithSummary("Confirm, in your own session, the act that names you: receive a hand-off, or witness a submission, recount or reseal")
            .WithDescription("eventId is the act waiting for you: the item's pendingHandOffEventId or pendingWitnessEventId. A submission "
                + "handed to you as its custodian is not received here: accept or reject it through /evidence/custody-events.");
        items.MapPost("/{id:guid}/custody-events/{eventId:guid}/correction", (Guid id, Guid eventId, CorrectCustodyEventRequest body,
                ISender sender, CancellationToken ct) =>
                sender.Send(new CorrectCustodyEventCommand(id, eventId, body.Reason ?? "", body.From, body.To, body.OccurredAt?.UtcDateTime), ct))
            .WithSummary("Set an earlier event of the item aside, with the reason, and where the item really came from and went to")
            .WithDescription("from and to each name one of locationId, userId or party. Refused for a disposal, an acceptance's values, what a "
                + "second person confirmed, a receipt or withdrawal, another person's hand-off, an event already corrected, and unless the "
                + "chain still holds with the correction in place.");
        items.MapPost("/{id:guid}/reclassification", (Guid id, RequestReclassificationRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new RequestReclassificationCommand(id, Required(body.CustodyReason, "custodyReason"), body.CategoryCode ?? "",
                    body.Reason ?? "", body.RetentionClass, body.SeizureBasis, body.IsFromPawnshop, body.Values, body.OccurredAt?.UtcDateTime), ct))
            .WithSummary("Ask to change why the item is held, its category, class, seizure basis or pawnshop flag")
            .WithDescription("Nothing changes until a holder of evidence.approve-disposition who did not ask confirms it. The class is retentionClass, "
                + "or without it the one the agency maps the new category to, raised either way by the item's facts (a firearm or drugs stay at "
                + "least that class). A change of class carries the item's "
                + "values as the new class records them (values: a counted amount on becoming Currency, no weight on leaving Drugs); only the "
                + "amount, weight and unit may differ from the item's.");
        items.MapPost("/{id:guid}/reclassification/confirm", (Guid id, ConfirmReclassificationRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new ConfirmReclassificationCommand(id, body.RequestEventId, Required(body.Confirm, "confirm"), body.Reason,
                    body.OccurredAt?.UtcDateTime), ct))
            .WithSummary("Answer the item's pending reclassification: confirm it, or decline it with the reason")
            .WithDescription("requestEventId is the item's pendingReclassificationEventId. Someone other than the person who asked answers.");
    }

    // A value the body must carry: left out, it would bind as its default (the first kind) and be taken as given.
    private static T Required<T>(T? value, string field) where T : struct =>
        value ?? throw new ValidationException([new ValidationFailure(field, $"Give {field}.")]);
}
