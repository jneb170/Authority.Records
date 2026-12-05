using MediatR;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// Restrictions applied by a person and the access list (roadmap 1.3, PR 4c). <c>{type}</c> is <c>incidents</c>,
/// <c>arrests</c> or <c>citations</c> (or the singular). Reading needs the record's read permission; changing needs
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
            .WithSummary("A record's restrictions, the ledger of those people applied and lifted, and its access list");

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
                await sender.Send(new SetRecordAccessListCommand(RecordType(type), id, body.UserIds ?? [], body.UnitIds ?? []), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace a record's access list: the users and units who see it whatever its restrictions")
            .WithDescription("Needs record.restrict. Users of the caller's agency and its active units only; a unit covers those "
                + "assigned to it or to a unit beneath it, on the day they look.");

        return records;
    }

    // The route's record type, plural or singular; anything else is passed on for the validator to refuse.
    private static string RecordType(string type) => type.ToLowerInvariant() switch
    {
        "incidents" or "incident" => RestrictableRecordTypes.Incident,
        "arrests" or "arrest" => RestrictableRecordTypes.Arrest,
        "citations" or "citation" => RestrictableRecordTypes.Citation,
        _ => type,
    };
}
