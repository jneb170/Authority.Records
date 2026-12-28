using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.AspNetCore.Http.HttpResults;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Evidence.DigitalEvidence;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Modules.Records.UI.Printing;
using QuestPDF.Fluent;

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
/// they reach the API first here.</para>
/// <para>The counts (PR 6, D19): open an inventory (<c>evidence.custody</c>) or an audit (<c>evidence.audit</c>) of a location and
/// those beneath it, record scans, complete or cancel it, and read it with its discrepancies. A count the caller may not read is not
/// found (404); one they may read and not run is a 403; a second open count of the same locations is a 409.</para>
/// <para>The prints (PR 7a, D20): barcode labels for items and for storage locations, and the receipt of a hand-off, each a PDF
/// attachment and an output of the log. They need <c>records.print</c> besides the evidence permission. The papers (PR 7b): an item's
/// chain of custody for court, a disposition request's record, a completed count's discrepancy report, and the item list as CSV, which
/// needs <c>records.export</c>. Each is a <c>POST</c>, as every print and export is (<see cref="OutputApiEndpoints"/>).</para>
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
                + "clears it. Send back the version the list returned. The code can be changed only while nothing names it: once its label "
                + "is printed, or a custody event or a count records it, the code is fixed (422 evidence-location.code-used).");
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

        locations.MapPost("/labels", async (PrintEvidenceLocationLabelsRequest body, ISender sender, CancellationToken ct) =>
                Labels(await sender.Send(new PrintEvidenceLocationLabelsCommand(body.LocationIds ?? []), ct)))
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("Print barcode labels for storage locations (evidence.manage and records.print)")
            .WithDescription($"One label for each of locationIds, 1 to {RecordOutputs.MaxSubjects}, in that order and each location once: its code, its name and a "
                + "barcode that says LOC: and the code, on the agency's label stock (EvidenceLabelSize, EvidenceBarcodeSymbology). Answers the PDF. "
                + "An inactive location is refused (422 evidence-location.inactive). A location whose label is printed keeps its code for good.");

        api.MapPost("/evidence-defaults", (ISender sender, CancellationToken ct) => sender.Send(new SeedEvidenceDefaultsCommand(), ct))
            .WithTags("Evidence")
            .WithSummary("Give the agency the starter storage locations and the evidence picklists' default items it has none of");

        var items = api.MapGroup("/evidence").WithTags("Evidence");
        MapItems(items);
        MapPrints(items);
        MapInventories(api.MapGroup("/evidence-inventories").WithTags("Evidence"));
        MapHolds(api, items);
        MapDispositions(api.MapGroup("/evidence-dispositions").WithTags("Evidence"));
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
        options.Converters.Add(new JsonStringEnumConverter<EvidenceHoldReason>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceHoldReleaseKind>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceDispositionKind>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceDispositionStatus>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceDispositionItemState>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceSignOffKind>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceReleaseGround>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceOwnerNotice>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceAttestation>());
        options.Converters.Add(new JsonStringEnumConverter<EvidenceIdentification>());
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

    private static void MapHolds(IEndpointRouteBuilder api, RouteGroupBuilder items)
    {
        const string whatIsShown = "reason says why, and onUnseenReport that it comes from a report you may not see (ownerType and ownerId are null). "
            + "holdId, court, orderNumber, note, who placed it and when are given only with evidence.hold and the report itself. A LegalHold with "
            + "nothing else is one you may not have the particulars of. An item you are told of by its tag alone (tagOnly of GET /evidence/{id}) has that one and nothing else.";
        const string placing = "Needs evidence.hold. reason (required) is CourtOrder (a court's order to keep it: court and orderNumber are required, and go with "
            + "no other reason), LegalHold (pending civil or discovery matters), Prosecutor (their request to keep it) or Other (note is required). The rest of the "
            + "list are holds the records give, and are refused (400). ";

        items.MapGet("/eligible", (int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                sender.Send(new GetEligibleEvidenceQuery(page ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct))
            .WithSummary("The evidence eligible for review: in storage, on no hold, and kept as long as the rules and the law ask")
            .WithDescription("Needs evidence.read; it lists what GET /evidence lists you, the oldest intake first. retention says why: rules are the agency's "
                + "(EvidenceRetentionRules: Intake:n counts from the intake, ReportClosed:n from the day the last of the item's reports, their cases and their "
                + "prosecutions ended, OnSignOff never comes by time), law what the state asks for the item's class besides, and eligibleOn the first day, on the "
                + "agency's calendar, null where a report you may not see decides it. Worked out on each read, so a report reopened or a hold placed takes an item off. An item kept by a disposition is not listed before its reviewOn, whatever "
                + "its eligibleOn, nor is one whose destruction waits for its witness. Nothing is disposed of by being listed.");

        items.MapGet("/{id:guid}/holds", async (Guid id, bool? includeLifted, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetEvidenceHoldsQuery(id, includeLifted ?? false), ct) is { } holds ? Results.Ok(holds) : ApiProblems.NotFound("evidence item"))
            .Produces<EvidenceItemHoldsDto>()
            .WithSummary("What keeps one evidence item: the holds placed on it or on its reports, those the records give, and how long it is kept")
            .WithDescription("Needs evidence.read and the item (404 otherwise). The records hold an item while an incident it is on is open (ReportOpen), a report it is "
                + "on was voided and not released (ReportVoided), a case on it is not closed (CaseOpen), or a prosecution it leads to is not recorded as concluded "
                + "(ProsecutionPending). " + whatIsShown + " includeLifted=true adds the holds since lifted, with lift, for a holder of evidence.hold. retention "
                + "is as GET /evidence/eligible gives it, null once the item's custody has ended: its eligibleOn is null while something that keeps the item has not "
                + "ended, when time alone never ends it or when a report you may not see decides it (a case and a prosecution count as their report), and a hold keeps the item whatever it says.");
        items.MapPost("/{id:guid}/holds", async (Guid id, PlaceEvidenceHoldRequest body, ISender sender, CancellationToken ct) =>
            {
                var holdId = await sender.Send(new PlaceEvidenceHoldCommand(
                    Required(body.Reason, "reason"), id, Court: body.Court, OrderNumber: body.OrderNumber, Note: body.Note), ct);
                return TypedResults.Created((string?)null, new CreatedIdResponse(holdId));
            })
            .WithSummary("Hold one evidence item; 201 with the hold's id")
            .WithDescription(placing + "422 evidence.hold.disposed when its custody has ended. Placing it moves no version of the item.");

        var holds = api.MapGroup("/evidence-holds").WithTags("Evidence");
        holds.MapGet("/", async (string ownerType, Guid ownerId, bool? includeLifted, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetReportEvidenceHoldsQuery(ownerType, ownerId, includeLifted ?? false), ct) is { } report
                    ? Results.Ok(report) : ApiProblems.NotFound("report"))
            .Produces<EvidenceReportHoldsDto>()
            .WithSummary("What a report holds: the holds placed on it, and whether its voiding or its prosecution holds its evidence")
            .WithDescription("Needs evidence.read and the report itself (404 otherwise). ownerType is Incident, Arrest or Citation. voidedReportHeld and prosecutionPending say "
                + "what POST /evidence-hold-releases would release; releases, those already recorded, are given only with evidence.hold. " + whatIsShown);
        holds.MapPost("/", async (PlaceReportEvidenceHoldRequest body, ISender sender, CancellationToken ct) =>
            {
                var holdId = await sender.Send(new PlaceEvidenceHoldCommand(
                    Required(body.Reason, "reason"), null, body.OwnerType ?? "", body.OwnerId, body.Court, body.OrderNumber, body.Note), ct);
                return TypedResults.Created((string?)null, new CreatedIdResponse(holdId));
            })
            .WithSummary("Hold every evidence item on a report, those added later included; 201 with the hold's id")
            .WithDescription(placing + "ownerType is Incident, Arrest or Citation; the report must be one you may see (404 otherwise).");
        holds.MapPost("/{id:guid}/lift", async (Guid id, LiftEvidenceHoldRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new LiftEvidenceHoldCommand(id, body.Reason ?? "", body.Court, body.OrderNumber), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Lift a hold someone placed, with the reason (the hold and its lift are kept)")
            .WithDescription("Needs evidence.hold and the item or report it is on (404 otherwise). One placed for a court's order also needs the releasing order's court and "
                + "orderNumber (422). 422 evidence.hold.lifted when it already was. A hold the records give is not lifted: see /evidence-hold-releases.");

        api.MapPost("/evidence-hold-releases", async (ReleaseEvidenceHoldRequest body, ISender sender, CancellationToken ct) =>
            {
                var releaseId = await sender.Send(new ReleaseDerivedHoldCommand(
                    Required(body.Kind, "kind"), body.OwnerType ?? "", body.OwnerId, body.Reason, body.Court, body.Reference, body.ProsecutionConcludedOn), ct);
                return TypedResults.Created((string?)null, new CreatedIdResponse(releaseId));
            })
            .WithTags("Evidence")
            .WithSummary("Release the evidence a voided report or a concluded prosecution holds; 201 with the release's id")
            .WithDescription("Needs evidence.hold and the report itself (404 otherwise). kind VoidedReport takes reason alone. kind ProsecutionConcluded takes court (or the "
                + "prosecutor's office that declined), reference (the cause number or theirs) and prosecutionConcludedOn, on the arrest or citation it is about, or on an "
                + "incident whose case was sent to the prosecutor. 422 evidence.hold.nothing-to-release when the report gives no such hold. A conclusion recorded "
                + "wrongly is recorded again, and the one recorded last on a record stands; a filing sent to the prosecutor later holds the evidence again. "
                + "LinkEnded is no kind to send: the server records it when a link that holds evidence is ended.");
    }

    private static void MapDispositions(RouteGroupBuilder dispositions)
    {
        const string terms = "terms.reason (required) says why. partyCode, a value of the agency's EvidenceExternalParty picklist, names who receives the items of a "
            + "TransferPermanently, KeptByParty (a court or a crime laboratory only) or DeliverForDisposition, and partyReference is theirs for an item they kept; destructionMethodCode (EvidenceDestructionMethod) goes with Destroy; "
            + "reviewOn goes with Retain, one year from now unless given. recipientNameId goes with ReturnToOwner: the person or organization of the name index whom the items go back to (a 400 for one you could not find there), and when left out of a new request "
            + "the one owner the reports record for all of its items. courtOrderId names an order of the register that is the basis (422 evidence.disposition.order unless you "
            + "may read it and it covers every item), and orderDirectsDisposition says that it directs itself what becomes of the items: a destruction or return, which neither the agency's days nor the law's then delay, or another kind, which then meets a law that asks for a court's order. "
            + "orderCourt and orderNumber name an order without the register, one that covers every item of the request (ask for the others apart): it lifts no hold and shortens no time the item is kept. "
            + "orderCondition is what such an order makes a return conditional on (that the item stays available for the prosecution, say); the receipt prints it. "
            + "state is what the law of the agency's state asks for, and a 400 where it asks for nothing (evidenceTakesStateTerms of GET /agency/settings). Terms that do not go together are a 400, and what an item needs and lacks is refused for it, evidence.state: "
            + "ground, on which kept biological evidence may go, with defendantNoticeProvedOn, attorneyNoticeMailedOn and courtNoticeMailedOn for SentenceServed, and for LimitationExpired where somebody was convicted, and retentionNoticeOn for SpecimenSentenceServed and SpecimenAcquitted (NotKept, where no law has it kept, takes none, and the prosecutor's document says so); none of them for a ReturnToOwner; "
            + "ownerNotice and ownerNoticeOn, how and when the owner of unclaimed property was told (AtRelease: at an arrest for a fine-only offense, with the day of the release; OwnerUnknownLowValue: not at all, with fairMarketValue, and not for a Destroy); fairMarketValue and saleNoticeOn for a Sale; "
            + "returnNoticeOn, the agency's notice of how a firearm taken in an emergency detention is returned, for its Sale; returnRequestedOn, the day of the written request for such a firearm, "
            + "and ownershipContested, whether anyone contests who owns the item, for a ReturnToOwner. ";
        const string rules = "All or nothing: 422 with refusals, one for each item refused, naming its tag and the rule (evidence.on-hold, evidence.not-eligible, evidence.state (where the item is, or what the state's law asks), "
            + "evidence.sign-off-required, evidence.separation-of-duties, evidence.unlawful-return, evidence.disposition.order, evidence.disposition.review-day";
        const string never = "), never a report or an order. ";
        const string refused = rules + ", evidence.disposition.already-requested" + never;
        const string awaits = "422 evidence.disposition.awaits-witness while a destruction of it waits for its witness, who confirms it, or it is set aside by a correction, first. ";
        const string version = "termsVersion is the version you read: 409 evidence.disposition.terms-changed when another has come since.";

        dispositions.MapGet("/", ([AsParameters] EvidenceDispositionListParameters parameters, ISender sender, CancellationToken ct) => sender.Send(parameters.ToQuery(), ct))
            .WithSummary("One page of the requests to dispose of evidence")
            .WithDescription("Needs evidence.read; it lists the requests with an item you may see, and those with an item whose case officer you are. Every filter is optional: status, kind, "
                + "itemId (those the item is or was on) and awaitingMySignOff (those still open with an item that needs your sign-off as the case officer, an approved one too where the rules have come to ask for it; not those you may only sign for in place of an officer who left). sort is requested (the default, newest first) or number. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400. itemCount counts the items still on it that you may see, not one its page gives by its tag alone.");
        dispositions.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetEvidenceDispositionQuery(id), ct) is { } disposition ? Results.Ok(disposition) : ApiProblems.NotFound("evidence disposition"))
            .Produces<EvidenceDispositionDto>()
            .WithSummary("One request to dispose of evidence: its terms, its items, what each still needs, its sign-offs and decisions, and what was carried out")
            .WithDescription("Needs evidence.read and an item of it you may see, or whose case officer you are (404 otherwise). For each item, signOffsNeeded are the sign-offs still missing on "
                + "the terms in force, blockers the codes of the rules that would refuse its approval now (of a destruction that waits for its witness, their confirmation: not-approved is then an approval set aside, and the destruction has to be corrected before anyone approves the item again), isCaseOfficer that you are its case officer, callerMaySignAsCaseOfficer that it needs that sign-off and you may give it (as a supervisor in place of an officer who left, too), callerMayRecordProsecutor that it needs the prosecutor's sign-off and you may record it (you neither asked for the item's disposal nor approved it, nor recorded or watched the destruction that waits), callerMayDecide that you may approve or deny it, and callerMayCarryOut that it is approved and you may carry it out now. "
                + "Of a ReturnToOwner, terms.recipientNotShown says that it goes back to someone you may not see, recipientMergedSince that the name record was merged into another since the terms were set, and the blocker evidence.disposition.recipient that it is no longer in the name index. "
                + "Where the state's law asks for more: mayGoOn is the first day it may be carried out, counted from the notices given, and no bar to approving it before; prosecutorMustAttest what the prosecutor's document must say, or their sign-off is still needed; "
                + "attestationsNeeded what whoever carries it out confirms. "
                + "outcome says who carried the item out, when and by which event of its chain; awaitsWitness that it is a destruction whose witness has not confirmed it, so that the item is not disposed of yet. "
                + "stands on a sign-off or a decision says that it still counts: changed terms set it aside, and so does what happened to the item since: a hold that began (though it has ended; not for a Retain), a new class, custody reason or seizure basis, or that it was found after it was missing. An approval stops counting too once whoever gave it has had another part in the item, say by moving it. It is then given again. "
                + "partNotShown says that part of the request is out of your sight, so that you can neither change what it asks for nor decide it (with evidence.custody you may still take an item you see off it, or cancel it). wordsWithheld says that the reasons, notes, references, "
                + "prosecutor's particulars and what the state's law asks for are left out: they are for holders of evidence.custody or evidence.approve-disposition and for the case officer of an item on it, "
                + "who may see everyone the request gives, or gave before it was changed, its items back to. An item with tagOnly is under a legal hold: its tag and where it is kept are "
                + "given and nothing else. Where one is or was on the request, wordsWithheld and partNotShown are true and nobody it gives its items to is named, partyCode included; a custodian "
                + "of records does the rest, its cancelling too (422 evidence.legal-hold).");
        dispositions.MapPost("/", async (RequestEvidenceDispositionRequest body, ISender sender, CancellationToken ct) =>
            {
                var opened = await sender.Send(new RequestEvidenceDispositionCommand(
                    Required(body.Kind, "kind"), Terms(body.Terms), body.ItemIds, body.Tags), ct);
                return TypedResults.Created($"/api/v1/evidence-dispositions/{opened.Id}", opened);
            })
            .WithSummary("Ask to dispose of evidence, or to keep it: 201 with the request's id, its number and the items on it")
            .WithDescription($"Needs evidence.custody. 1 to {EvidenceDispositionRequest.MaxItems} items by itemIds, tags or both; an item is on one open request at a time. " + terms + refused
                + "It moves no item: the request waits for "
                + "its sign-offs and an approval.");
        dispositions.MapPut("/{id:guid}", (Guid id, ChangeEvidenceDispositionRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new ChangeDispositionRequestCommand(id, body.TermsVersion, Terms(body.Terms), body.AddItemIds, body.AddTags), ct))
            .WithSummary("Change what a request asks for, and add items to it")
            .WithDescription("Needs evidence.custody and sight of all of the request (422 evidence.disposition.unseen). It replaces every term; the kind is fixed. Terms that differ make a new version, which sets every sign-off "
                + "and approval aside. Items are added only while nobody has signed off or decided. Once part of the request was carried out nothing is changed or added (422 evidence.disposition.terms-fixed). " + awaits + terms + refused + version);
        dispositions.MapPost("/{id:guid}/items/remove", (Guid id, RemoveEvidenceDispositionItemsRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new RemoveDispositionItemsCommand(id, body.ItemIds ?? []), ct))
            .WithSummary("Take items off a request, at any step")
            .WithDescription("Needs evidence.custody and sight of the items named, not of all of the request. The last item is not taken off a request nothing of which was carried out: cancel it instead. What was signed and decided about an item stays on file. " + awaits);
        dispositions.MapPost("/{id:guid}/sign-offs", (Guid id, SignOffEvidenceDispositionRequest body, ISender sender, CancellationToken ct) =>
                Required(body.Kind, "kind") == EvidenceSignOffKind.CaseOfficer
                    ? sender.Send(new SignOffAsCaseOfficerCommand(id, body.TermsVersion, body.ItemIds ?? []), ct)
                    : sender.Send(new RecordProsecutorSignOffCommand(id, body.TermsVersion, body.ItemIds ?? [],
                        new EvidenceProsecutorSignOff(body.ProsecutorName, body.ProsecutorOffice, body.SignedOn, body.DocumentReference, body.AttestsGround ?? false)), ct))
            .WithSummary("Sign items off as their case officer, or record the prosecutor's sign-off")
            .WithDescription("kind CaseOfficer needs evidence.read, and you to be the primary investigator of the item's case, else the officer who answers for its report; where they have all left the agency, a "
                + "holder of case.supervise over the report signs (422 evidence.sign-off.not-case-officer). kind Prosecutor needs evidence.custody, and takes prosecutorName, prosecutorOffice, signedOn and "
                + "documentReference, all required, and attestsGround where the document says what the item's prosecutorMustAttest asks (a 400 in a state whose law asks nothing); one that did not say it is followed by one that does. Whoever asked for an item's disposition does not record it (422 evidence.separation-of-duties). Neither kind is given by whoever approved the item (the same code). One set aside is given again, "
                + "by a prosecutor's document no older than the day that set it aside (422 with refusals, evidence.disposition.old-document); one that still counts is 422 evidence.disposition.signed-off. " + version);
        dispositions.MapPost("/{id:guid}/decisions", (Guid id, DecideEvidenceDispositionRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new DecideEvidenceDispositionCommand(id, body.TermsVersion, Required(body.Approve, "approve"), body.ItemIds ?? [], body.Note), ct))
            .WithSummary("Approve or deny items of a request")
            .WithDescription("Needs evidence.approve-disposition and sight of all of the request (422 evidence.disposition.unseen). Nobody decides an item they asked for, signed off, let go of a hold on, or are named in a custody event of "
                + "(422 evidence.separation-of-duties), whatever their role. An approval checks holds, retention and the law's floors again and needs every sign-off, and whom a return goes back to still to be in the name index (422 evidence.disposition.recipient); a denial needs a note and takes the item off the "
                + "request. " + awaits + refused + version);
        dispositions.MapPost("/{id:guid}/carry-out", (Guid id, CarryOutEvidenceDispositionRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new CarryOutEvidenceDispositionCommand(id, body.TermsVersion, body.ItemIds ?? [], body.WitnessUserId, body.Receipt?.ToReceipt(),
                    body.OccurredAt?.UtcDateTime, body.Reason, body.Attestations, body.Identification), ct))
            .WithSummary("Carry out approved items of a request: their custody ends, or a Retain keeps them until its day")
            .WithDescription($"Needs evidence.custody and sight of all of the request (422 evidence.disposition.unseen). 1 to {CarryOutEvidenceDispositionCommand.MaxItems} items. Whoever approved an item, or recorded the prosecutor's sign-off on it, neither carries it out "
                + "nor witnesses it (422 evidence.separation-of-duties); whoever asked for it may. Everything is checked again as it is now, against the terms approved: a hold placed since, or a report or case reopened, refuses it, and so does an approval that no longer "
                + "counts (evidence.disposition.not-approved). A Destroy takes witnessUserId, a user of GET /evidence/people, unless the agency's EvidenceDestructionWitness is NotRequired; the item is disposed of once they confirm it through "
                + "/evidence/confirmations. A DeliverForDisposition, TransferPermanently or KeptByParty takes receipt: personName, needed unless the item is already with the party, their staff or badge personNumber, and the party's reference (not for KeptByParty, whose "
                + "terms give it). A ReturnToOwner takes identification, the kind that whoever took the items showed, and never its number; receipt.personName is then who took them, where that was not the recipient (required for an organization); a recipient no longer in the name index is 422 evidence.disposition.recipient. attestations are those of the items' attestationsNeeded, each confirmed (422 with refusals, evidence.disposition.attestation, without; a 400 for one no item needs), and an item is not carried out before its mayGoOn (evidence.state). A field the kind does not take is a 400. occurredAt more than 15 minutes ago is a late entry and needs reason, and is never before the approval (422 evidence.disposition.before-approval). "
                + "The request is Completed once nothing is left on it. " + rules + ", evidence.person.cannot-act of a witness who may not see the item" + never + version);
        dispositions.MapPost("/{id:guid}/cancel", (Guid id, CancelEvidenceDispositionRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new CancelEvidenceDispositionCommand(id, body.Reason ?? ""), ct))
            .WithSummary("Cancel a request, with the reason")
            .WithDescription("Needs evidence.custody or evidence.approve-disposition, and the request itself, not sight of all of it. Its items are free to be asked for again. One in part carried out is then Completed: what was carried out stays so. " + awaits);
        dispositions.MapPost("/{id:guid}/print", (Guid id, PrintEvidencePaperRequest? body, ISender sender, CancellationToken ct) =>
                ReportAsync(sender, new PrintEvidenceDispositionCommand(id, body?.Recipient), ct))
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("Print a disposition request's record (records.print, and what reading the request needs)")
            .WithDescription("What was asked for and on what terms, its items with what became of each, what was carried out, by whom and before which witness, "
                + "and every sign-off and decision with whether it still counts. It prints however the request stands, and says how it stood. Everything is as "
                + "GET /evidence-dispositions/{id} shows it to you: an item you may not see is left out, or shown by its tag alone where you may only sign for it, and "
                + "the paper says that something may be left out. An order of the court order register is never named on it, whoever prints it. A victim with a "
                + "pseudonym is named by it, and a juvenile recipient is marked as one. " + CopyFor);

        static EvidenceDispositionTerms Terms(EvidenceDispositionTermsRequest? body) => (body ?? new EvidenceDispositionTermsRequest(null)).ToTerms();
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
        counts.MapGet("/witnesses", (ISender sender, CancellationToken ct) => sender.Send(new GetEvidenceInventoryWitnessesQuery(), ct))
            .WithSummary("The agency's users who may be named as a count's witness")
            .WithDescription("The agency's other active users, by name, whatever their roles: a witness records nothing in the system. Needs evidence.custody or "
                + "evidence.audit, as opening a count does. You are not listed. The witness of an act on an item is one of GET /evidence/people instead.");
        counts.MapGet("/{id:guid}", async (Guid id, EvidenceInventoryShow? show, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetEvidenceInventoryQuery(id, show ?? EvidenceInventoryShow.Discrepancies, page ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct)
                    is { } count ? Results.Ok(count) : ApiProblems.NotFound("evidence inventory"))
            .Produces<EvidenceInventoryDto>()
            .WithSummary("One evidence count: its totals and a page of its tags, the discrepancies unless asked otherwise")
            .WithDescription("show is Discrepancies (found elsewhere, unexpected, unknown and missing), StillToFind, MovedDuringCount, Found or All, by tag. "
                + "Each tag once, as its last scan or the completion left it. item is null for an unknown tag, and for an item you may not "
                + "see, which shows as its tag only; it says where the system had the item then and where it is now. Of an item you are told of by its tag "
                + "alone (item.tagOnly) it says only where it is kept now.");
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
        counts.MapPost("/{id:guid}/print", (Guid id, PrintEvidencePaperRequest? body, ISender sender, CancellationToken ct) =>
                ReportAsync(sender, new PrintEvidenceInventoryCommand(id, body?.Recipient), ct))
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("Print a completed count's discrepancy report (records.print, and evidence.audit for an audit)")
            .WithDescription("The count's totals, then what was missing, found elsewhere, unexpected or unknown, what moved while it was open, and the tags found as "
                + "expected. For a completed count only: an open or cancelled one is a 422 evidence-inventory.not-completed. Each item says where the system had it "
                + $"when it was scanned or missed; one you may not see is printed by its tag alone. {CopyFor}");
    }

    private const string Pdf = "application/pdf";
    private const string Csv = "text/csv; charset=utf-8";

    /// <summary>The end of each paper's description.</summary>
    private static readonly string CopyFor = $"The optional recipient, who the copy is for, is at most {RecordOutputs.RecipientMaxLength} characters. "
        + "Answers the PDF, logged under the output number it carries.";

    private static async Task<FileContentHttpResult> ReportAsync(ISender sender, IRequest<RecordReport> print, CancellationToken ct)
    {
        var report = await sender.Send(print, ct);
        return TypedResults.File(new RecordReportPdfDocument(report).GeneratePdf(), Pdf, report.FileName);
    }

    private static FileContentHttpResult Labels(EvidenceLabelPrint print) =>
        TypedResults.File(new EvidenceLabelPdfDocument(print).GeneratePdf(), Pdf, print.FileName);

    /// <summary>The items' prints and their export (PRs 7a and 7b, D20), each one output of the log however many items it covers.</summary>
    private static void MapPrints(RouteGroupBuilder items)
    {
        items.MapPost("/labels", async (PrintEvidenceLabelsRequest body, ISender sender, CancellationToken ct) =>
                Labels(await sender.Send(new PrintEvidenceLabelsCommand(body.ItemIds, body.Tags), ct)))
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("Print barcode labels for evidence items (records.print, and evidence.custody or evidence.intake)")
            .WithDescription($"One label for each item of itemIds and then of tags, 1 to {RecordOutputs.MaxSubjects} together, each item once: the agency, the tag "
                + "and its barcode, the category and the intake date, and the report and item number only when you may see that report. It never "
                + "names a person, an owner, a value or an offense. On the agency's label stock (EvidenceLabelSize, EvidenceBarcodeSymbology). "
                + "Of an item you are told of by its tag alone (tagOnly), the agency, the tag and its barcode only. "
                + "Answers the PDF; an item you may not see is a 404 and nothing is printed.");
        items.MapPost("/receipts", (PrintEvidenceReceiptRequest body, ISender sender, CancellationToken ct) =>
                ReportAsync(sender, new PrintEvidenceReceiptCommand(body.HandOffs ?? []), ct))
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("Print the receipt of a recorded hand-off, for both to sign (records.print)")
            .WithDescription("handOffs names each item and its CheckedOut or HandedOver event, or the ReleasedToOwner event of a return, 1 to "
                + $"{RecordOutputs.MaxSubjects} items handed over in one act (else 422 evidence.receipt.several). For holders of evidence.custody, and for the person "
                + "who has the items or recorded handing them over. Printed as a later correction left the hand-off; one withdrawn "
                + "(evidence.receipt.withdrawn), set aside (evidence.receipt.set-aside) or to nobody else (evidence.receipt.not-a-hand-off) is a 422. "
                + "The receipt of a return names whom the items went back to, who took them and what identification they showed: a victim with a pseudonym by "
                + "the pseudonym, and a juvenile marked as one. It is not printed for someone who may not see another recipient, or one the request named before "
                + "(422 evidence.disposition.unseen). The items' reports are named only when you may see them. Answers the PDF.");
        items.MapPost("/{id:guid}/print", (Guid id, PrintEvidenceChainRequest? body, ISender sender, CancellationToken ct) =>
                ReportAsync(sender, new PrintEvidenceChainCommand(id, body?.Recipient), ct))
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("Print an evidence item's chain of custody for court (records.print and evidence.read)")
            .WithDescription("Its intake description, the values fixed at acceptance and what changed them, every entry of the chain with corrections and "
                + "late entries marked, its holds, disposition requests with their sign-offs and decisions, and the completed audits and inventories that "
                + "covered it. It first says whether the chain agrees with the tamper-evident audit trail, checked as it is printed: verified, not "
                + "verified with each entry that failed, or could not be checked. It is printed whatever the answer. Everything is as its own page "
                + $"shows it to you; what you may not see is named as left out, and a victim with a pseudonym is named by it. {CopyFor}");
        items.MapPost("/export", async (EvidenceListParameters? body, ISender sender, CancellationToken ct) =>
            {
                var export = await sender.Send(new ExportEvidenceListCommand((body ?? new EvidenceListParameters()).ToQuery()), ct);
                return TypedResults.File(export.Content, Csv, export.FileName);
            })
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Csv)
            .WithSummary("Export the evidence list as CSV (records.export and evidence.read)")
            .WithDescription("Optional body: the filters and sort of GET /evidence; page and pageSize are ignored, since every matching item you may see is exported. Its "
                + "columns are the list's: tag, status, category, why it is held, where it is, when it was taken in and when it is due back. It names no report and no person "
                + "outside the agency. A filter matching more items than the agency's ExportMaxRows is a 422 refused, and the refusal is logged. The file ends with the "
                + "agency's marking and the output number it is logged under.");
    }

    private static void MapItems(RouteGroupBuilder items)
    {
        const string tagOnly = "tagOnly says that the item is under a legal hold and that you, a holder of evidence.custody, are told its tag and where it is kept "
            + "(locationId and locationPath, null while it is on no shelf) and no more: every other field is null. ";
        items.MapGet("/", ([AsParameters] EvidenceListParameters parameters, ISender sender, CancellationToken ct) => sender.Send(parameters.ToQuery(), ct))
            .WithSummary("One page of the agency's evidence items, filtered and sorted")
            .WithDescription("Every filter is optional: status, locationId (that location and every one beneath it), custodyReason, retentionClass, "
                + "heldByMe (items you hold), overdue (out past their due date on the agency's calendar), onHold (items any hold keeps from leaving), eligible (in storage, on no hold, kept long enough: as GET "
                + "/evidence/eligible), and a report (ownerType Incident, "
                + "Arrest or Citation, and ownerId). sort is intake (the default, newest first), tag or due; the tag breaks ties. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400. It lists what your "
                + "evidence.read scope covers (own, assigned, unit, division or agency), and an item taken in from a restricted report only "
                + "if you qualify for that report or hold evidence.custody, which shows the item without its report. " + tagOnly + "With no filter, or by "
                + "locationId, heldByMe or onHold, such an item is listed too, after the others unless sort is tag; by any other filter it is not.");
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
                + "seizureBasis (a firearm or weapon) and isFromPawnshop (an item the agency recorded as stolen or recovered) are taken only "
                + "where the agency's state records them, and required there. occurredAt more than 15 minutes ago is a late entry and needs reason. "
                + "Answers 201 with the item's id and tag.");
        items.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetEvidenceItemQuery(id), ct) is { } item ? Results.Ok(item) : ApiProblems.NotFound("evidence item"))
            .Produces<EvidenceItemDto>()
            .WithSummary("One evidence item: what it is, its values, where it is and what waits on it")
            .WithDescription("ownerType, ownerId and reportItemNumber name the report it was taken in from only when you may see that report, "
                + "and the intake copy's description is shown only then, screened as the report's is. A copy taken from a vehicle "
                + "record withholds the vehicle's identifiers without vehicle.read (vehicleDetailsWithheld). version is what PUT /notes sends back. "
                + tagOnly + "Its chain is a 404, and an act on it other than Moved and CheckedIn is 422 evidence.legal-hold.");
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
            .WithDescription("A tag is 4 to 30 letters, digits and dashes, matched without regard to case. " + tagOnly);
        items.MapGet("/mine", (ISender sender, CancellationToken ct) => sender.Send(new GetMyEvidenceQuery(), ct))
            .WithSummary("What waits on you: items you hold, hand-offs to receive, submissions to accept, acts to witness, your submissions not yet accepted")
            .WithDescription("toReceive are received through /evidence/confirmations; toAccept, submissions handed to you as custodian, are accepted or "
                + "rejected through /evidence/custody-events. " + tagOnly + "Such an item is in holding only.");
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
                + "(reason), MissingConfirmed, Found (locationId; also an item written off, unless it was taken in again since or its report no longer lists it). A disposition is carried out on its request (/evidence-dispositions). A field the act does not take is a 400. Accepting, rejecting, moving, "
                + "checking out and in, extending, recounting, resealing, reporting missing and found need evidence.custody; resubmitting, "
                + "handing over, withdrawing and returning from a party evidence.intake; confirming an item missing "
                + "evidence.approve-disposition. Any item refused refuses the batch: 422 evidence.batch.refused with refusals, each the item's "
                + "tag (or the id sent, for an item not found), the rule's code and message. Two acts on one item at once: 409. An item you are told of by its "
                + "tag alone (tagOnly) takes Moved and CheckedIn, without occurredAt (evidence.legal-hold.time); anything else, and whatever else stands in the way, is "
                + "evidence.legal-hold, and sequence and version are null for it.");
        items.MapPost("/confirmations", (ConfirmEvidenceActRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new ConfirmEvidenceActCommand(body.ItemId, body.EventId, body.OccurredAt?.UtcDateTime, body.Reason), ct))
            .WithSummary("Confirm, in your own session, the act that names you: receive a hand-off, or witness a submission, recount, reseal or destruction")
            .WithDescription("eventId is the act waiting for you: the item's pendingHandOffEventId or pendingWitnessEventId. A submission "
                + "handed to you as its custodian is not received here: accept or reject it through /evidence/custody-events. A destruction is checked again as you confirm it "
                + "(422 with the rule's code, as POST /evidence-dispositions/{id}/carry-out gives them), and ends the item's custody.");
        items.MapPost("/{id:guid}/custody-events/{eventId:guid}/correction", (Guid id, Guid eventId, CorrectCustodyEventRequest body,
                ISender sender, CancellationToken ct) =>
                sender.Send(new CorrectCustodyEventCommand(id, eventId, body.Reason ?? "", body.From, body.To, body.OccurredAt?.UtcDateTime), ct))
            .WithSummary("Set an earlier event of the item aside, with the reason, and where the item really came from and went to")
            .WithDescription("from and to each name one of locationId, userId or party. Refused for a disposal that took effect, an acceptance's values, what a "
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
