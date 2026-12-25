using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Officers;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.UI.Api;

/// <summary>
/// Field contacts (roadmap 1.17, <c>Documents/specs/1.17-field-interviews.md</c>, D24) over HTTP. Enter, read,
/// list, search, export, correct under the record lock, submit, review and return, link, delete and restore, the lock steps, what
/// a form offers, the retention queue and holds, and the contacts linked to an incident, arrest or citation or on a name, vehicle or location. Each endpoint sends the application's own request, so
/// permissions, whose contact it is to change, validation, the demo quota, the audit and lock ownership are the server's.
/// </summary>
/// <remarks>
/// <para>A contact is its agency's only: another agency's, a deleted one (except on restore), and one restricted from the
/// caller are a 404 on every route, and so is an expired one but on the retention queue's and the holds'. A contact the caller may see but not change now is a 403 that says whose it is to change.
/// With the module switched off its permissions are gone, so every route answers 403 (<c>module-switched-off</c>).</para>
/// <para>Nothing a contact says about a person travels in a URL, so a search is a <c>POST</c>. A change answers where the contact stands
/// (<see cref="FieldContactSavedDto"/>), not what it says. Only the contact's own view names everyone on it; a row names one
/// person (D9).</para>
/// </remarks>
public static class FieldContactApiEndpoints
{
    private const string GetRouteName = "GetFieldContact";

    public static RouteGroupBuilder MapFieldContactApi(this RouteGroupBuilder api)
    {
        var contacts = api.MapGroup("/field-contacts").WithTags("Field contacts");

        contacts.MapGet("/", ListAsync).Produces<PagedResult<FieldContactListItemDto>>()
            .WithSummary("The agency's field contacts you can see, a page at a time, newest first")
            .WithDescription("Needs fieldcontact.read. person is the first person on the contact and says nothing of others; its name is null for "
                + "someone not identified, and a pseudonym (nameWithheld) for a victim on a linked incident, or on one a linked arrest or citation is on, whose name you may not see. "
                + "awaitingReview takes the contacts waiting for a reviewer, deleted the deleted ones for those who may see them. A stop with "
                + "stop data is shown with the reason for the stop, whose code is stopReason; hasStopData=false takes the stops that hold none.");
        contacts.MapGet("/review-queue", ReviewQueueAsync).Produces<PagedResult<FieldContactListItemDto>>()
            .WithSummary("The field contacts waiting for you to review, the longest waiting first")
            .WithDescription("Needs fieldcontact.review. Your own contacts, and those you submitted, wait for another reviewer and are not here, "
                + "unless the agency lets authors approve their own reports.");
        contacts.MapGet("/retention-queue", RetentionQueueAsync).Produces<FieldContactRetentionQueueDto>()
            .WithSummary("The field contacts past their retention period, or on hold, a page at a time")
            .WithDescription("Needs fieldcontact.manage. A contact expires when its period (the agency's FieldContactRetentionMonths, or the shorter of that and "
                + "FieldContactJuvenileRetentionMonths for a juvenile's) is past and nothing keeps it: no hold in force, no incident, arrest or citation it is tied to "
                + "that is not deleted, no court order. It is then on no other list, search or page, for anyone; nothing is removed by itself. view=Expired (as when left out) lists "
                + "those, the oldest first, deleted ones included; restrictedCount says how many more are restricted from you. view=Held lists the contacts with a hold "
                + "nobody released, deleted ones included, those whose review date is past or comes first leading. hold is the one that lasts longest; isInForce false says that its review date is past, so it keeps nothing. "
                + "periodEndsOn is the last day of the contact's period.");
        contacts.MapGet("/retention-queue/{id:guid}", QueuedAsync).Produces<FieldContactDto>()
            .WithSummary("One field contact of the retention queue, expired or on hold")
            .WithDescription("Needs fieldcontact.manage. The contact as GET /field-contacts/{id} gives one, with no steps: from here only a hold can be placed on it or released. "
                + "It opens any contact on either view of the queue; a 404 for one that is on neither. An expired contact, and one on hold that is deleted, may open nowhere else.");

        // The disposal of expired contacts (D20): proposed, then confirmed by somebody else unless the agency lets one person do both.
        contacts.MapGet("/disposals", (FieldContactDisposalView? view, int? pageNumber, int? pageSize, ISender sender, CancellationToken ct) =>
                sender.Send(new GetFieldContactDisposalsQuery(
                    view ?? FieldContactDisposalView.Open, pageNumber ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct))
            .Produces<PagedResult<FieldContactDisposalDto>>()
            .WithSummary("The disposals of expired field contacts, those to decide on or those carried out, a page at a time")
            .WithDescription("Needs fieldcontact.manage. view=Open, as without view, lists those proposed and not decided on, the oldest first: contacts holds the ones on your own "
                + "retention queue, and notOnQueueCount says how many more there are that you cannot open or that something keeps now, for which it cannot be confirmed by you. "
                + "needsAnotherUser says that you proposed it and somebody else has to confirm it. view=Confirmed is the record of those carried out, the latest first, with the "
                + "contacts by number alone. reason is null, and reasonWithheld true, where you may not be told it.");
        contacts.MapPost("/disposals", (ProposeFieldContactDisposalRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new ProposeFieldContactDisposalCommand(request.FieldContactIds ?? [], request.ScheduleItem ?? string.Empty, request.Reason ?? string.Empty), ct))
            .Produces<FieldContactDisposalSavedDto>()
            .WithSummary("Propose the disposal of expired field contacts")
            .WithDescription($"Needs fieldcontact.manage. Up to {ListPaging.MaxPageSize} contacts of the retention queue's Expired view, the item's code in the agency's retention schedule, and "
                + "the reason, which is kept when the contacts are gone and should name nobody. Nothing is removed yet. A 409 field-contact.disposal-selection-changed when one of them "
                + "is not on your queue or may not be disposed of now; a 422 field-contact.disposal when one is already proposed.");
        contacts.MapPost("/disposals/{id:guid}/confirm", (Guid id, ConfirmFieldContactDisposalRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new ConfirmFieldContactDisposalCommand(id, request.ExpectedVersion ?? Guid.Empty), ct))
            .Produces<FieldContactDisposalSavedDto>()
            .WithSummary("Confirm a disposal, which removes what its field contacts say of anybody, for good")
            .WithDescription("Needs fieldcontact.manage, by somebody other than the person who proposed it unless the agency's FieldContactDisposalConfirmation lets one person do both "
                + "(field-contact.disposal-another-user). It cannot be undone. The people, vehicles, place, time of day and texts go, with the holds, links and access lists, and the "
                + "contacts are shown nowhere from then on; their numbers, days, kinds and coded answers stay for the count of stops. All or nothing: a 409 "
                + "field-contact.disposal-selection-changed when one of them may not be disposed of any more, field-contact.disposal-not-open when it is decided already, "
                + "field-contact.disposal-busy when somebody saved something about one, or records were removed or rebuilt, at the same moment (try again), and concurrency for a version that is not the latest.");
        contacts.MapPost("/disposals/{id:guid}/withdraw", (Guid id, ISender sender, CancellationToken ct) =>
                sender.Send(new WithdrawFieldContactDisposalCommand(id), ct))
            .Produces<FieldContactDisposalSavedDto>()
            .WithSummary("Withdraw a proposed disposal")
            .WithDescription("Needs fieldcontact.manage. Nothing was removed, and its contacts can be proposed again. One already decided is a 409 (field-contact.disposal-not-open).");
        contacts.MapPost("/search", (FieldContactSearchRequest request, ISender sender, CancellationToken ct) => sender.Send(request.ToQuery(), ct))
            .Produces<PagedResult<FieldContactListItemDto>>()
            .WithSummary("Find field contacts by a person, a plate, a vehicle or a place, a page at a time, newest first")
            .WithDescription("Needs fieldcontact.read, and a person, a plate, a vehicle or a place: the dates only narrow it (a 400 without one). "
                + "nameId, name and dateOfBirth need name.read, vehicleId vehicle.read, and locationId and addressContains location.read. Everything "
                + "sent has to fit, and what is said of a person or a vehicle has to fit one of them. What an officer wrote is never searched. "
                + "person is the one who matched, or for a plate, a vehicle or a place the first on the contact, and says nothing of others. "
                + "A victim you are shown only by a pseudonym is not found by their name, date of birth, plate or vehicle. purpose, why "
                + "you are searching, is kept with the search in the audit log, and required where the options say so "
                + "(searchPurposeRequired). The search and each contact found are recorded.");
        contacts.MapPost("/export", async (FieldContactListParameters? body, ISender sender, CancellationToken ct) =>
            {
                var export = await sender.Send(new ExportFieldContactListCommand(ToQuery(body ?? new FieldContactListParameters())), ct);
                return TypedResults.File(export.Content, CsvExport.ContentType, export.FileName);
            })
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), CsvExport.ContentType)
            .WithSummary("Export the field contact list as CSV (records.export and fieldcontact.read)")
            .WithDescription("Optional body: the filters of GET /field-contacts; pageNumber and pageSize are ignored, since every matching contact you may "
                + "see is exported, in the list's columns and with one person on each row. A victim with a pseudonym on a linked incident, or on one a linked arrest or citation is on, is written by "
                + "it, and their address withheld, whoever exports. The row of a contact restricted as a juvenile's, or whose person was under the "
                + "agency's adult criminal age then, is withheld and counted in a note. A filter matching more contacts than the agency's "
                + "ExportMaxRows is a 422 refused, and the refusal is "
                + "logged. The file ends with the agency's marking and the output number it is logged under.");
        contacts.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<FieldContactDto>()
            .WithSummary("One field contact, with everyone and everything on it")
            .WithDescription("Needs fieldcontact.read. nameHidden, vehicleHidden and locationHidden say that a record is there which you may not "
                + "see: send the person or vehicle back with its lineId and without nameId or vehicleId, or the contact without locationId, "
                + "and the record is kept. links holds only the records you can see. steps says what you may "
                + "do with the contact as it stands, and missing what a draft needs before it is submitted. stopData is a stop's, where the "
                + "agency's state has it recorded (Texas).");
        contacts.MapGet("/by-number/{recordNumber:long}", GetByRecordNumberAsync).Produces<FieldContactDto>()
            .WithSummary("One field contact by its record number");

        contacts.MapGet("/options", (ISender sender, CancellationToken ct) => sender.Send(new GetFieldContactOptionsQuery(), ct))
            .Produces<FieldContactOptionsDto>()
            .WithSummary("What a field contact form offers the agency: the kinds, its reasons and actions, and its labels for the roles")
            .WithDescription("needsLegalBasis and goesToReview say what the agency's settings ask of each kind; needsBasis marks a frisk or a "
                + "search, which needs its own basis before the contact is submitted; on a stop whose stop data gives the search a reason other "
                + "than probable cause, a search does not. goesToReviewWhenNotable says the same of the stops whose "
                + "stop data has a search, force or an arrest. stopData holds the questions the agency's state asks about a motor vehicle stop, each with its "
                + "fixed codes; null where it asks none, and a form then shows no stop data. searchPurposeRequired says that a search asks why it is made. Needs fieldcontact.read.");
        contacts.MapGet("/officer-choices", (ISender sender, CancellationToken ct) => sender.Send(new GetFieldContactOfficerChoicesQuery(), ct))
            .Produces<IReadOnlyList<OfficerChoiceDto>>()
            .WithSummary("The agency's users a field contact can name as its officers, by name, with their badge or ID number")
            .WithDescription("canReport is true for one who may be the reporting officer (they hold fieldcontact.write); anyone listed may be "
                + "named as present. You may always name yourself. Needs fieldcontact.write.");

        contacts.MapPost("/", CreateAsync).Produces<FieldContactSavedDto>(StatusCodes.Status201Created)
            .WithSummary("Enter a field contact as a draft (201 with its id, record number, version and address)")
            .WithDescription("Needs fieldcontact.write. You are its reporting officer; officers may name the others present. A person, a vehicle and "
                + "the place are records you can find (a 422 when one is not there), or for a person or vehicle a description. A draft may "
                + "lack its legal basis, and a stop its reason, which submitting it asks for.");
        contacts.MapPut("/{id:guid}", SaveAsync).Produces<FieldContactSavedDto>()
            .WithSummary("Change what a field contact says (requires the lock)")
            .WithDescription("Replaces every field in details; a field left out is cleared. A person or vehicle sent with its lineId stays the "
                + "line it was, and keeps the copy of its record taken then; one whose record you may not see keeps it when sent with its "
                + "lineId and without nameId or vehicleId. While nameWithheld hides a victim from you, nobody on the contact is linked to another "
                + "name record, a withheld text is sent back as shown, and a line or action that holds one is not left out (a 422 on it). "
                + "A draft is changed by its author, its reporting officer or a reviewer; a submitted contact by its author or reporting "
                + "officer until it is reviewed; a reviewed one by a reviewer, with a reason. A submitted contact stays complete "
                + "(field-contact.incomplete). Naming another reporting officer is a reviewer's, and not while the contact waits for its "
                + "review: return it first. expectedVersion is the version you read; a save over a newer one is a 409 (concurrency).");
        contacts.MapPut("/{id:guid}/stop-data", RecordStopDataAsync).Produces<FieldContactSavedDto>()
            .WithSummary("Record or change a motor vehicle stop's data (requires the lock)")
            .WithDescription("Replaces every answer; one left out is taken back, which a submitted stop refuses (field-contact.incomplete). By "
                + "whoever may change the contact, with a reason once it is reviewed. A code that is not one of the state's is refused "
                + "(field-contact.invalid), as is stop data in an agency whose state asks none; a result that contradicts a linked citation "
                + "or arrest is refused with field-contact.stop-result.");
        contacts.MapPost("/{id:guid}/submit", SubmitAsync).Produces<FieldContactSavedDto>()
            .WithSummary("Submit a draft (requires the lock)")
            .WithDescription("Needs the reason, the legal basis where the agency asks for it (always for a detention and a stop, which a linked "
                + "citation also gives a stop), a stop's vehicle and driver, and a basis for each frisk and search. Where the state has stop data "
                + "recorded a stop needs all of it, which gives its reason, and its searches need no basis of their own unless the reason for the "
                + "search is probable cause; what is missing is a 422 field-contact.incomplete, all of it at once. No approval follows: awaitsReview says whether it waits in the review queue.");
        contacts.MapPost("/{id:guid}/review", ReviewAsync).Produces<FieldContactSavedDto>()
            .WithSummary("Mark a submitted contact reviewed (requires the lock)")
            .WithDescription("Needs fieldcontact.review. Your own contact is another reviewer's, unless the agency lets authors approve their own "
                + "reports (field-contact.review.own).");
        contacts.MapPost("/{id:guid}/return", ReturnAsync).Produces<FieldContactSavedDto>()
            .WithSummary("Return a submitted contact to its officer as a draft, with the reason (requires the lock)")
            .WithDescription("Needs fieldcontact.review.");

        contacts.MapPost("/{id:guid}/links", LinkAsync).Produces<FieldContactSavedDto>()
            .WithSummary("Tie the contact to an incident, arrest or citation you can read (requires the lock)")
            .WithDescription("Its author or reporting officer links their own draft, and their own contact to a citation or arrest until it is "
                + "reviewed. Anyone else, and any other link once it is submitted, needs fieldcontact.review and a reason "
                + "(field-contact.reason-required). A record that is not there is a 422. One already linked changes nothing. A stop is refused "
                + "a citation or an arrest its result does not include (field-contact.stop-result), one that has another stop "
                + "(stop-contact-exists), and one that says it came from no stop (motor-vehicle-stop.answer).");
        contacts.MapDelete("/{id:guid}/links/{recordType}/{recordId:guid}", UnlinkAsync).Produces<FieldContactSavedDto>()
            .WithSummary("Take away a tie to an incident, arrest or citation (requires the lock)")
            .WithDescription("recordType is Incident, Arrest or Citation. By whoever may make the tie, with a reason where making it takes one. "
                + "Refused where a submitted stop has the citation for its legal basis, and from an incident where a victim has a pseudonym "
                + "and you may not see the name, or from an arrest or a citation on one that is why something on the contact is withheld from you (field-contact.pseudonym). A tie to a record you cannot read is a 404, as none is.");

        contacts.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete a field contact entered in error, with the reason (it can be restored)")
            .WithDescription("Needs fieldcontact.delete. Refused while another user is editing it.");
        contacts.MapPost("/{id:guid}/restore", RestoreAsync).Produces<FieldContactSavedDto>()
            .WithSummary("Restore a deleted field contact")
            .WithDescription("Needs fieldcontact.delete.");

        contacts.MapPost("/{id:guid}/holds", (Guid id, PlaceFieldContactHoldRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new PlaceFieldContactHoldCommand(id, request.Reason ?? string.Empty, request.ReviewOn ?? default), ct))
            .Produces<FieldContactHoldSavedDto>()
            .WithSummary("Keep a field contact past its retention period, until a review date")
            .WithDescription("Needs fieldcontact.manage, and the reason. reviewOn is the last day it holds, on the agency's calendar, today to twelve months ahead "
                + "(field-contact.hold); after it the hold keeps nothing. A contact may have several holds: to keep it longer, place another. An expired contact can be held too, and is back "
                + "where it was. Needs no edit lock. A contact's holds are in retention on its view, for holders of fieldcontact.manage.");
        contacts.MapDelete("/{id:guid}/holds/{holdId:guid}", (Guid id, Guid holdId, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] ReasonRequest? request,
                    ISender sender, CancellationToken ct) =>
                sender.Send(new ReleaseFieldContactHoldCommand(id, holdId, request?.Reason ?? string.Empty), ct))
            .Produces<FieldContactHoldSavedDto>()
            .WithSummary("Release a hold on a field contact, with the reason")
            .WithDescription("Needs fieldcontact.manage. isExpired in the answer says that nothing keeps the contact now that its period is past, so only the retention queue opens it. "
                + "One already released is refused (field-contact.hold).");

        contacts.MapGet("/{id:guid}/lock", (Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                ApiRecordWrites.LockStatusAsync(Locked(id, sender), sender, users, user, ct))
            .Produces<RecordLockResponse>()
            .WithSummary("The contact's edit lock as it stands, without taking it")
            .WithDescription("Who holds a live lock, whether you may take it over now, and who took your own lock over while they still hold it: the lock refusal's answers, read without taking, renewing or changing anything.");
        contacts.MapPost("/{id:guid}/lock", (Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                ApiRecordWrites.SendAsync(new AcquireFieldContactLockCommand(id), Locked(id, sender), sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acquire the contact's edit lock")
            .WithDescription("Only for who may change it now: its author or reporting officer until it is reviewed, or a reviewer.");
        contacts.MapPost("/{id:guid}/lock/renew", (Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                ApiRecordWrites.SendAsync(new RenewFieldContactLockCommand(id), Locked(id, sender), sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Renew the edit lock you hold");
        contacts.MapDelete("/{id:guid}/lock", (Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                ApiRecordWrites.SendAsync(new ReleaseFieldContactLockCommand(id), Locked(id, sender), sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the edit lock you hold");
        contacts.MapPost("/{id:guid}/lock/take-over", (Guid id, TakeOverRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                ApiRecordWrites.SendAsync(new TakeOverFieldContactLockCommand(id, request.Reason ?? string.Empty, request.ExpectedHolderUserId),
                    Locked(id, sender), sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take over another user's live lock on the contact, with the reason")
            .WithDescription("Allowed where the agency's lock takeover setting includes one of your roles and you could take the lock were it free. "
                + "expectedHolderUserId is the holder you were shown; someone else holding it by now is a 409.");

        // The contacts linked to a report (D22), beside the report's other parts.
        foreach (var (path, recordType, read) in new[]
                 {
                     ("incidents", InvolvementOwnerTypes.Incident, "incident.read"),
                     ("arrests", InvolvementOwnerTypes.Arrest, "arrest.read"),
                     ("citations", InvolvementOwnerTypes.Citation, "citation.read"),
                 })
            api.MapGet($"/{path}/{{id:guid}}/field-contacts", (Guid id, ISender sender, CancellationToken ct) =>
                    sender.Send(new GetFieldContactsOnRecordQuery(recordType, id), ct))
                .WithTags("Field contacts")
                .Produces<IReadOnlyList<FieldContactListItemDto>>()
                .WithSummary($"The field contacts linked to this {recordType.ToLowerInvariant()} that you can see, newest first")
                .WithDescription($"Needs fieldcontact.read and {read}. A contact you may not see is left out.");

        // The contacts on an entry of the master indices (D22), a page at a time: a person can have many.
        api.MapGet("/names/{id:guid}/field-contacts", async Task<IResult> (Guid id, int? pageNumber, int? pageSize, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetFieldContactsForNameQuery(id, pageNumber ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct) is { } section
                    ? TypedResults.Ok(section) : ApiProblems.NotFound("name", "jurisdiction"))
            .WithTags("Field contacts")
            .Produces<FieldContactsOnNameDto>()
            .WithSummary("The field contacts this person is on that you can see, newest first")
            .WithDescription("Needs fieldcontact.read and name.read. person is this person as each contact has them, and says nothing of others. withheld says "
                + "that they are on another that shows them to you only by a pseudonym: it is not listed or counted.");
        api.MapGet("/vehicles/{id:guid}/field-contacts", async Task<IResult> (Guid id, int? pageNumber, int? pageSize, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetFieldContactsForVehicleQuery(id, pageNumber ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct) is { } page
                    ? TypedResults.Ok(page) : ApiProblems.NotFound("vehicle", "jurisdiction"))
            .WithTags("Field contacts")
            .Produces<PagedResult<FieldContactListItemDto>>()
            .WithSummary("The field contacts this vehicle is on that you can see, newest first")
            .WithDescription("Needs fieldcontact.read and vehicle.read. person is the first person on each. A contact with a victim you are shown only by a "
                + "pseudonym is left out, as one you may not see is.");
        api.MapGet("/locations/{id:guid}/field-contacts", async Task<IResult> (Guid id, int? pageNumber, int? pageSize, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetFieldContactsForLocationQuery(id, pageNumber ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct) is { } page
                    ? TypedResults.Ok(page) : ApiProblems.NotFound("location", "jurisdiction"))
            .WithTags("Field contacts")
            .Produces<PagedResult<FieldContactListItemDto>>()
            .WithSummary("The field contacts made at this location that you can see, newest first")
            .WithDescription("Needs fieldcontact.read and location.read. person is the first person on each. A contact you may not see is left out.");

        // "Record stop data" on the two records a stop leads to (D14, A5).
        foreach (var (path, recordType, read) in new[]
                 {
                     ("citations", InvolvementOwnerTypes.Citation, "citation.read"),
                     ("arrests", InvolvementOwnerTypes.Arrest, "arrest.read"),
                 })
            api.MapPost($"/{path}/{{id:guid}}/stop-contact", (Guid id, StopContactRequest request, ISender sender, CancellationToken ct) =>
                    StopContactAsync(recordType, id, request, sender, ct))
                .WithTags("Field contacts")
                .Produces<StopContactSavedDto>()
                .WithSummary($"Record the motor vehicle stop this {recordType.ToLowerInvariant()} came from, or link one already recorded")
                .WithDescription($"Needs fieldcontact.write and {read}. Makes the stop with the record's person as its driver, its place and time, "
                    + (recordType == InvolvementOwnerTypes.Citation ? "and the citation's vehicle, " : "the arresting officer as its reporting officer, ")
                    + "links it, records the stop data and submits it when nothing is missing; otherwise it stays a draft and missing says why. "
                    + "The driver's race or ethnicity is never taken from the record: ask for it. The stop takes the record's restrictions. "
                    + "Refused in an agency whose state has no stop data recorded. With stopNumber it links that stop instead, by whoever may "
                    + "link it (POST /field-contacts/{id}/links). Either is refused when a stop is already recorded for the record "
                    + "(stop-contact-exists).");

        return contacts;
    }

    /// <summary>The contact's enumerations as strings over HTTP, in bodies, answers and the OpenAPI document (the API skill, "Enums").</summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<FieldContactKind>());
        options.Converters.Add(new JsonStringEnumConverter<FieldContactStatus>());
        options.Converters.Add(new JsonStringEnumConverter<FieldContactPersonRole>());
        options.Converters.Add(new JsonStringEnumConverter<FieldContactRetentionView>());
        options.Converters.Add(new JsonStringEnumConverter<FieldContactDisposalView>());
    }

    /// <summary>The contact as a lock refusal names it: its holder now, or not found for a caller who may not see it.</summary>
    internal static LockedRecord Locked(Guid id, ISender sender) => new(LockableRecord.FieldContact, id, async ct =>
        await sender.Send(new GetFieldContactLockQuery(id), ct) is { } state ? new LockState(state.IsLocked, state.LockedByUserId) : null);

    private static Task<PagedResult<FieldContactListItemDto>> ListAsync(
        [AsParameters] FieldContactListParameters p, ISender sender, CancellationToken ct) =>
        sender.Send(ToQuery(p), ct);

    private static GetFieldContactsPageQuery ToQuery(FieldContactListParameters p) => new(
        p.Kind, p.ReasonId, p.Status, p.AwaitingReview ?? false, p.ReportingOfficerUserId, p.From, p.To, p.Deleted ?? false,
        p.PageNumber ?? 1, p.PageSize ?? ListPaging.DefaultPageSize, p.StopReason, p.HasStopData);

    private static Task<PagedResult<FieldContactListItemDto>> ReviewQueueAsync(int? pageNumber, int? pageSize, ISender sender, CancellationToken ct) =>
        sender.Send(new GetFieldContactReviewQueueQuery(pageNumber ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct);

    private static Task<FieldContactRetentionQueueDto> RetentionQueueAsync(
        FieldContactRetentionView? view, int? pageNumber, int? pageSize, ISender sender, CancellationToken ct) =>
        sender.Send(new GetFieldContactRetentionQueueQuery(
            view ?? FieldContactRetentionView.Expired, pageNumber ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct);

    private static async Task<IResult> QueuedAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetFieldContactForRetentionQuery(id), ct) is { } contact ? TypedResults.Ok(contact) : NotFound();

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetFieldContactByIdQuery(id), ct) is { } contact ? TypedResults.Ok(contact) : NotFound();

    private static async Task<IResult> GetByRecordNumberAsync(long recordNumber, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetFieldContactByRecordNumberQuery(recordNumber), ct) is { } contact ? TypedResults.Ok(contact) : NotFound();

    private static IResult NotFound() => ApiProblems.NotFound("field contact", "agency");

    private static async Task<IResult> CreateAsync(
        CreateFieldContactRequest request, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        try
        {
            var saved = await sender.Send(request.ToCommand(), ct);
            return TypedResults.Created(links.GetPathByName(http, GetRouteName, new { id = saved.Id }), saved);
        }
        catch (InvalidOperationException ex) when (ApiProblems.ForReferencedRecord(ex) is { } referenced)
        {
            return referenced; // a person, vehicle or place the body names that the caller cannot find
        }
    }

    private static Task<IResult> SaveAsync(
        Guid id, UpdateFieldContactRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, request.ToCommand(id), sender, users, user, ct);

    private static Task<IResult> RecordStopDataAsync(
        Guid id, RecordStopDataRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, new RecordStopDataCommand(id, request.StopData!, request.Reason, request.ExpectedVersion), sender, users, user, ct);

    /// <summary>
    /// The stop of a citation or an arrest: made, or linked by its number. The route's own record not found is the 404; a place, a
    /// vehicle or a stop the body names that is not there is a 422.
    /// </summary>
    private static async Task<IResult> StopContactAsync(
        string recordType, Guid id, StopContactRequest request, ISender sender, CancellationToken ct)
    {
        try
        {
            if (request.StopNumber is not { } number)
                return TypedResults.Ok(await sender.Send(new RecordStopContactCommand(recordType, id, request.ToEntry()), ct));
            if (!request.DescribesNoStop)
                return ApiProblems.Invalid(nameof(request.StopNumber), "Give the number of a stop already recorded, or describe a new one, not both.");
            return TypedResults.Ok(await sender.Send(new LinkStopContactCommand(recordType, id, number, request.Reason), ct));
        }
        catch (InvalidOperationException ex) when (!recordType.Equals(RequestExceptionClassifier.NotFoundRecordType(ex.Message), StringComparison.OrdinalIgnoreCase)
                                                   && ApiProblems.ForReferencedRecord(ex) is { } referenced)
        {
            return referenced;
        }
    }

    private static Task<IResult> SubmitAsync(
        Guid id, FieldContactStepRequest? request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, new SubmitFieldContactCommand(id, request?.ExpectedVersion), sender, users, user, ct);

    private static Task<IResult> ReviewAsync(
        Guid id, FieldContactStepRequest? request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, new ReviewFieldContactCommand(id, request?.ExpectedVersion), sender, users, user, ct);

    private static Task<IResult> ReturnAsync(
        Guid id, ReturnFieldContactRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, new ReturnFieldContactCommand(id, request.Reason ?? string.Empty, request.ExpectedVersion), sender, users, user, ct);

    private static Task<IResult> LinkAsync(
        Guid id, LinkFieldContactRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, new LinkFieldContactCommand(id, request.RecordType ?? string.Empty, request.RecordId ?? Guid.Empty, request.Reason),
            sender, users, user, ct);

    private static Task<IResult> UnlinkAsync(
        Guid id, string recordType, Guid recordId, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] ReasonRequest? request,
        ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, new UnlinkFieldContactCommand(id, recordType, recordId, request?.Reason), sender, users, user, ct);

    private static Task<IResult> DeleteAsync(
        Guid id, [FromBody] ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new SoftDeleteFieldContactCommand(id, request.Reason ?? string.Empty), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RestoreAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(id, new RestoreFieldContactCommand(id), sender, users, user, ct);

    /// <summary>
    /// Sends a change of the contact: 200 with where it stands, the lock conflict (409) naming who holds it, a tie that is not
    /// on it a 404, as a child the route names under its parent is, and a record the body names that is not there a 422. Any
    /// other refusal is mapped by <see cref="ApiProblems"/>, the route's own contact not found among them (404).
    /// </summary>
    private static async Task<IResult> ChangeAsync(
        Guid id, IRequest<FieldContactSavedDto> command, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            return await ApiRecordWrites.SendAsync(command, Locked(id, sender), sender, users, user, ct);
        }
        catch (DomainException ex) when (ex.Code == FieldContactLinkHandlers.LinkNotFoundCode)
        {
            return ApiProblems.Problem(StatusCodes.Status404NotFound, ApiProblems.NotFoundCode, "Not found", ex.Message);
        }
        catch (InvalidOperationException ex) when (RequestExceptionClassifier.NotFoundRecordType(ex.Message) != "field contact"
                                                   && ApiProblems.ForReferencedRecord(ex) is { } referenced)
        {
            return referenced;
        }
    }
}

/// <summary>The field contact list's filters, all optional: the query of <c>GET /field-contacts</c> and the body of its export.</summary>
/// <param name="Kind">One or more kinds.</param>
/// <param name="ReasonId">An item of the agency's <c>FieldContactReason</c> list.</param>
/// <param name="AwaitingReview">Submitted contacts the agency's settings send to a reviewer, not reviewed yet.</param>
/// <param name="From">On or after this day, in the agency's time zone.</param>
/// <param name="To">On or before this day.</param>
/// <param name="Deleted">Deleted contacts in place of the others, for those who may see them.</param>
/// <param name="PageNumber">From 1.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
/// <param name="StopReason">A code of the state's reasons for a stop: the stops made for it.</param>
/// <param name="HasStopData">Contacts that hold stop data (true), or motor vehicle stops that hold none (false).</param>
public sealed record FieldContactListParameters(
    FieldContactKind[]? Kind = null,
    Guid? ReasonId = null,
    FieldContactStatus? Status = null,
    bool? AwaitingReview = null,
    Guid? ReportingOfficerUserId = null,
    DateOnly? From = null,
    DateOnly? To = null,
    bool? Deleted = null,
    int? PageNumber = null,
    int? PageSize = null,
    string? StopReason = null,
    bool? HasStopData = null);
