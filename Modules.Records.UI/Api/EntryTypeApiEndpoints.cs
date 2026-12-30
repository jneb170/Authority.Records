using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Incidents.EntryTypes;

namespace Modules.Records.UI.Api;

/// <summary>
/// An agency's "What happened?" list over HTTP (roadmap 4.13, entry by type): the administrator's list, add, change, switch on
/// or off and reorder (<c>admin.picklists</c>, as narrative templates are managed), the list an officer starting a report
/// chooses from (<c>incident.write</c>), and the change of a draft's type. Each endpoint sends one MediatR request and decides
/// nothing: the agency is the caller's own (the query filter), so another agency's type is a 404. A type's name and hint are
/// plain text somebody typed; a client shows them as text.
/// <para>
/// A type is an aid to entry and nothing else (E5): a report's answer carries <c>entryType</c> only while the report is a draft,
/// and nothing that prints, releases, exports, searches, counts or submits a report reads it.
/// </para>
/// </summary>
public static class EntryTypeApiEndpoints
{
    /// <summary>Said by each route that changes one type.</summary>
    private const string EditionRule = "edition is the one the change was made from: 400 without it, 409 concurrency when somebody saved the type in between. ";

    public static RouteGroupBuilder MapEntryTypeApi(this RouteGroupBuilder api)
    {
        var types = api.MapGroup("/entry-types").WithTags("Entry types");

        types.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetEntryTypesQuery(), ct))
            .Produces<EntryTypeListDto>()
            .WithSummary("Every type of the agency's \"What happened?\" list, switched-off ones too")
            .WithDescription("Needs admin.picklists. types are in the agency's order; an agency that has none yet is given the twelve defaults first. Each has a key (fixed, what a "
                + "configuration file matches it by), a name, a hint, a group (Crime or NoCrime), the pattern it is on (fixed), the kind chosen ahead or none, the optional parts that "
                + "start open, and its charges in order. followsStateCharges is true while a default names its state's usual charges, looked up in the agency's catalog each time; "
                + "a charge's status says whether an officer is offered it today (Offered, SwitchedOff, NotInEffect, OtherState, NotInCatalog), and outsidePattern is true where its "
                + "NIBRS codes are known and hold none of the pattern's. patterns lists what a type on each pattern may choose; orderEdition is sent back with a reorder; "
                + "maxActive is the most types that can be on at once.");

        types.MapPost("/", async (SaveEntryTypeRequest request, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, await sender.Send(request.ToCommand(null), ct)))
            .Produces<EntryTypeDto>(StatusCodes.Status201Created)
            .WithSummary("Add a type on one of the patterns")
            .WithDescription("Needs admin.picklists. name (at most 60 characters) and hint (at most 120) are plain text on one line. pattern is one of the patterns' names; kind "
                + "and openParts are the pattern's own, or a 422 says which are. chargeIds are charges of the agency's catalog, at most 20, each active, of the agency's state and in "
                + "effect today (400 under errors.ChargeIds otherwise); none sent, the type names none. The type is added last, switched on: with 40 on already it is a 422 "
                + "entry-type.too-many-active. A type asks nothing new of an officer: it sets only what its pattern lets it choose.");

        types.MapPut("/order", (ReorderEntryTypesRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new ReorderEntryTypesCommand(request.Ids ?? [], request.OrderEdition ?? string.Empty), ct))
            .Produces<EntryTypeListDto>()
            .WithSummary("Put the agency's types in a new order")
            .WithDescription("Needs admin.picklists. ids lists every type of the agency once, on or off, in the new order (400 under errors.Ids otherwise). orderEdition is the "
                + "one the list was read with: 409 concurrency when a type was added or the order changed in between. Answers the whole list, as GET does.");

        types.MapPut("/{id:guid}", (Guid id, SaveEntryTypeRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(request.ToCommand(id), ct))
            .Produces<EntryTypeDto>()
            .WithSummary("Change a type's name, hint, group, kind, open parts and charges")
            .WithDescription("Needs admin.picklists. The pattern is sent as it is and never changes (422 entry-type.pattern-fixed): add a type on the other pattern and switch this "
                + "one off. chargeIds left out on one of the twelve defaults makes it follow its state's usual charges again; on a type the agency added it names none. A charge the "
                + "type already named may have gone off since and stays until it is taken out; only a newly chosen one is checked. Reports already begun from the type are not "
                + "changed. " + EditionRule + "Another agency's type is a 404.");

        types.MapPut("/{id:guid}/active", (Guid id, SetEntryTypeActiveRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new SetEntryTypeActiveCommand(id, request.IsActive, request.Edition), ct))
            .Produces<EntryTypeDto>()
            .WithSummary("Switch a type off or on")
            .WithDescription("Needs admin.picklists. A type is never deleted; one switched off is no longer on the list a new report starts from, and a draft is not changed to "
                + "it. Switching one on with 40 on already is a 422 entry-type.too-many-active. " + EditionRule);

        types.MapGet("/for-entry", (ISender sender, CancellationToken ct) => sender.Send(new GetEntryTypesForEntryQuery(), ct))
            .Produces<EntryTypeChoicesDto>()
            .WithSummary("The types an officer starting a report chooses from")
            .WithDescription("Needs incident.write. The types that are on, in the agency's order, each with the charges an officer is offered today: active, of the agency's "
                + "state and in effect. A charge that is off, out of effect or gone from the catalog is left out. putsChargeOn is true where the type names exactly one charge, "
                + "the one listed, and puts it on the report; otherwise the officer chooses from the list, also where one of several is left on it. outsidePattern on a charge means that choosing it fills in no offense. patterns says which NIBRS offense code each "
                + "pattern and each of its kinds files. With every type off, the list is empty and a new report starts blank.");

        api.MapGroup("/incidents").WithTags("Incidents")
            .MapPut("/{id:guid}/entry-type", (Guid id, ChangeIncidentEntryTypeRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(request.ToCommand(id), ct))
            .Produces<IncidentEntryTypeChangeDto>()
            .WithSummary("Change the type of a draft")
            .WithDescription("Needs incident.write at the report's scope. Only a draft's type changes: past Draft it is a 422 incident.entry-type.not-draft, and while "
                + "somebody else holds the draft's lock a 409 record.lock.ownership. "
                + "expectedVersion is the report's version the change was made from (400 without it, 409 concurrency on an older one). entryTypeId is one of the agency's types "
                + "that is on (404 for another agency's, 422 incident.entry-type.off for one switched off). removeOffenseIds and removeChargeIds name what the old type put on "
                + "that should go: each goes only while it is on the report's list of filled-in answers and nobody has changed it since, and the rest stays and comes back in "
                + "keptOffenseIds and keptChargeIds. addOffenseCodes are the NIBRS offense codes the new type puts on, each one of its pattern's, or its kind's where one is "
                + "chosen ahead (422 incident.entry-type.offense otherwise); a code the report already has is not added a second time. addChargeIds is the one charge the new "
                + "type puts on, only where the type names exactly one and an officer is offered it today (422 incident.entry-type.charge otherwise). What is added is listed as "
                + "filled in from the type, never as the officer's own answer. version is the report's version after the change.");

        api.MapGroup("/incidents").WithTags("Incidents")
            .MapPost("/{id:guid}/filled-answers/follow", (Guid id, FollowFilledAnswersRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(request.ToCommand(id), ct))
            .Produces<FilledAnswersFollowedDto>()
            .WithSummary("Keep a draft's untouched filled-in answers in step with a later entry")
            .WithDescription("Needs incident.write at the report's scope. Only on a draft (422 incident.entry-type.not-draft past it; 409 record.lock.ownership while "
                + "somebody else holds its lock). answers names each answer a later entry would change: answer is the NIBRS data element's number, one that follows the "
                + "entries (7, 8, 9, 11, 13, 14, 24, 25, 33, 35 or 2A; any other is a 422 incident.filled-answer.not-fillable); entryId is the offense or victim it is on, "
                + "left out for 2A; value is what it should now hold, as the report stores it, left out to empty it (a victim's type, 25, is never empty: 422 nibrs.victim.type-required, and nothing follows). Each is compared and set: it changes only while it is "
                + "on the report's list of filled-in answers and still holds the listed value. The answer gives an outcome for each: Followed, Unchanged, NotListed (the "
                + "officer's own answer, never changed), Differs (listed, and changed since: left alone) or Kept (listed, and the new value would erase the "
                + "drug types not seized entered beside it: left alone). A followed answer is one nobody has checked, so the report's "
                + "record of the check is emptied. version is the report's version after the request, and versionBefore the one it changed the report from: a form begun "
                + "from versionBefore may send version with its save, and one begun from another may not.");

        return types;
    }

    /// <summary>The body of <c>POST /incidents/{id}/filled-answers/follow</c>.</summary>
    public sealed record FollowFilledAnswersRequest(IReadOnlyList<FilledAnswerToFollow?>? Answers)
    {
        public FollowFilledAnswersCommand ToCommand(Guid incidentId) => new(incidentId, Answers?.Select(a => a!).ToList() ?? []);
    }

    /// <summary>The body of <c>POST</c> and <c>PUT /entry-types</c>; a change names the edition it was made from.</summary>
    public sealed record SaveEntryTypeRequest(
        string? Name, string? Hint, string? Group, string? Pattern, string? Kind, IReadOnlyList<string>? OpenParts,
        bool SentencesStartNarrative = true, IReadOnlyList<Guid>? ChargeIds = null, long? Edition = null)
    {
        public SaveEntryTypeCommand ToCommand(Guid? id) =>
            new(id, Name ?? string.Empty, Hint, Group, Pattern ?? string.Empty, Kind, OpenParts, SentencesStartNarrative, ChargeIds, Edition);
    }

    /// <summary>The body of <c>PUT /entry-types/{id}/active</c>.</summary>
    public sealed record SetEntryTypeActiveRequest([property: JsonRequired] bool IsActive, long? Edition = null);

    /// <summary>The body of <c>PUT /entry-types/order</c>.</summary>
    public sealed record ReorderEntryTypesRequest(IReadOnlyList<Guid>? Ids, string? OrderEdition);

    /// <summary>The body of <c>PUT /incidents/{id}/entry-type</c>.</summary>
    public sealed record ChangeIncidentEntryTypeRequest(
        [property: JsonRequired] Guid EntryTypeId,
        Guid? ExpectedVersion,
        IReadOnlyList<Guid>? RemoveOffenseIds = null,
        IReadOnlyList<Guid>? RemoveChargeIds = null,
        IReadOnlyList<string>? AddOffenseCodes = null,
        IReadOnlyList<Guid>? AddChargeIds = null)
    {
        public ChangeIncidentEntryTypeCommand ToCommand(Guid incidentId) =>
            new(incidentId, EntryTypeId, ExpectedVersion, RemoveOffenseIds, RemoveChargeIds, AddOffenseCodes, AddChargeIds);
    }
}
