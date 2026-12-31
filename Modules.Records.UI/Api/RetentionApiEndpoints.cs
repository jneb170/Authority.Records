using MediatR;
using Modules.Records.Application.Retention;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// Records retention (roadmap 1.20R): where a record stands on the agency's schedule. <c>{type}</c> is <c>incidents</c>, <c>arrests</c> or
/// <c>citations</c> (or the singular). A record its caller can't see is 404, as an id that does not exist.
/// </summary>
public static class RetentionApiEndpoints
{
    public static RouteGroupBuilder MapRetentionApi(this RouteGroupBuilder api)
    {
        var retention = api.MapGroup("/retention").WithTags("Records retention");

        retention.MapGet("/records/{type}/{id:guid}", async (string type, Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetRecordRetentionStatusQuery(RecordType(type), id), ct) is { } found
                    ? TypedResults.Ok(found)
                    : ApiProblems.NotFound())
            .Produces<RecordRetentionStatusDto>()
            .WithSummary("Where a record stands on the agency's retention schedule")
            .WithDescription("Needs retention.read and sight of the record. A record is kept with everything it is linked to, so the answer is "
                + "that of the whole family. standing is Kept, NotYet or PeriodEnded. Kept says nothing else, whatever keeps the record, so that "
                + "it never tells of a record the caller can't see. Otherwise periodEndsOn is the first day after the period, countsFrom the day "
                + "it counts from and countsFromRecord and countsFromEvent what happened then, all on the agency's calendar. PeriodEnded does "
                + "not mean that the record may be destroyed: holds are asked separately.");

        return retention;
    }

    // The route's record type, plural or singular; anything else is passed on for the validator to refuse.
    private static string RecordType(string type) => type.ToLowerInvariant() switch
    {
        "incidents" or "incident" => InvolvementOwnerTypes.Incident,
        "arrests" or "arrest" => InvolvementOwnerTypes.Arrest,
        "citations" or "citation" => InvolvementOwnerTypes.Citation,
        _ => type,
    };
}
