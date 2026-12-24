using MediatR;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// Restrictions applied by a person and the access list (roadmap 1.3, PR 4c). <c>{type}</c> is <c>incidents</c>,
/// <c>arrests</c>, <c>citations</c> or <c>field-contacts</c> (or the singular). Reading needs the record's read permission; changing needs
/// <c>record.restrict</c>. Every route acts only on a record its caller can see now: any other is 404, as an id that does
/// not exist. Juvenile cannot be applied or lifted by hand, and Sealed follows a court order (roadmap 1.20).
/// </summary>
public static class RestrictionApiEndpoints
{
    public static RouteGroupBuilder MapRestrictionApi(this RouteGroupBuilder api)
    {
        var records = api.MapGroup("/records/{type}/{id:guid}").WithTags("Restrictions");

        records.MapGet("/restrictions", async (string type, Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetRecordRestrictionsQuery(RecordType(type), id), ct) is { } found
                    ? TypedResults.Ok(found)
                    : ApiProblems.NotFound())
            .Produces<RecordRestrictionsDto>()
            .WithSummary("A record's restrictions, the ledger of those people applied and lifted, and its access list")
            .WithDescription("Every reader of the record is given its categories. A ledger entry (the reason, who and when) is given to those "
                + "whose role opens its category and to whoever applied or lifted it; the list to those whose role opens every category a "
                + "person put on the record. detailsWithheld says that a mark the record carries now has more to it than this reader is given.");

        records.MapGet("/restriction-marks", async (string type, Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetRecordRestrictionMarksQuery(RecordType(type), id), ct) is { } found
                    ? TypedResults.Ok(found)
                    : ApiProblems.NotFound())
            .Produces<RecordRestrictionMarksDto>()
            .WithSummary("Which restrictions a record carries, and whether you may mark it")
            .WithDescription("For the top of the record's own page. No reason, name or list: GET restrictions has those, and is recorded as a view of the record.");

        records.MapPost("/restrictions", async (string type, Guid id, RestrictRecordRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new RestrictRecordCommand(RecordType(type), id, body.Category ?? "", body.Reason ?? ""), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Mark a record Sensitive or Internal, with the reason")
            .WithDescription("Needs record.restrict. The caller goes on the record's access list, so it stays visible to them. "
                + "A category the record already carries is refused (422, record.restriction.applied).");

        records.MapPost("/restrictions/{category}/lift", async (string type, Guid id, string category, LiftRecordRestrictionRequest body,
                ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new LiftRecordRestrictionCommand(RecordType(type), id, category, body.Reason ?? ""), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Lift Sensitive or Internal from a record, with the reason")
            .WithDescription("Needs record.restrict. The ledger keeps the entry, with who lifted it and why. A category the record "
                + "does not carry is refused (422, record.restriction.not-applied).");

        records.MapPut("/access-list", async (string type, Guid id, SetRecordAccessListRequest body, ISender sender, CancellationToken ct) =>
            {
                // The whole list: a missing array is refused (400), never read as "nobody", which would empty that half.
                await sender.Send(new SetRecordAccessListCommand(RecordType(type), id,
                    body.UserIds ?? throw Missing("userIds"), body.UnitIds ?? throw Missing("unitIds"),
                    body.FromUserIds, body.FromUnitIds), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace a record's access list: the users and units who see it past its restrictions")
            .WithDescription("Needs record.restrict. Users of the caller's agency and its active units only; a unit covers those "
                + "assigned to it or to a unit beneath it, on the day they look. An entry with limitedTo in the read lets its user or "
                + "unit past those categories only: a unit's default restriction wrote it, or it came with a field contact from the "
                + "record that was made from. It stays as it is while the user or unit stays on the list; to let them past everything "
                + "the record carries, take them off in one request and name them again in another. Send fromUserIds and fromUnitIds, the "
                + "list as it was read: if somebody changed it since, nothing is saved (409, record.access-list.changed).");

        api.MapGet("/records/access-list-choices", (ISender sender, CancellationToken ct) => sender.Send(new GetAccessListChoicesQuery(), ct))
            .WithTags("Restrictions")
            .Produces<AccessListChoicesDto>()
            .WithSummary("The users and units a record's access list may name")
            .WithDescription("The agency's active users, by name, with their badge or ID number, demo visitor accounts left out, and its active "
                + "units in tree order. Needs record.restrict.");

        // A unit's default restriction (PR 4c): the records it owns carry it from their creation.
        api.MapPut("/units/{unitId:guid}/default-restriction", async (Guid unitId, SetUnitDefaultRestrictionRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new SetUnitDefaultRestrictionCommand(unitId, body.Category, body.Reason), ct);
                return TypedResults.NoContent();
            })
            .WithTags("Restrictions")
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Set or clear the restriction a unit's records carry from their creation")
            .WithDescription("category Sensitive or Internal restricts every incident, arrest, citation and field contact created afterwards with the "
                + "unit as its owning unit, with the unit on its access list for that category only; a null or empty category clears it. "
                + "A reason is required either way. Records already created keep what they carry. Needs record.restrict and, by role, "
                + "the permission of the category set and of the one it replaces or clears (403 otherwise).");

        return records;
    }

    private static FluentValidation.ValidationException Missing(string field) =>
        new([new FluentValidation.Results.ValidationFailure(field, $"Give {field}, an empty list for none.")]);

    // The route's record type, plural or singular; anything else is passed on for the validator to refuse.
    private static string RecordType(string type) => type.ToLowerInvariant() switch
    {
        "incidents" or "incident" => RestrictableRecordTypes.Incident,
        "arrests" or "arrest" => RestrictableRecordTypes.Arrest,
        "citations" or "citation" => RestrictableRecordTypes.Citation,
        "field-contacts" or "field-contact" => RestrictableRecordTypes.FieldContact,
        _ => type,
    };
}
