using MediatR;
using Modules.Records.Application.Relationships.Queries.GetRecordRelationships;

namespace Modules.Records.UI.Api;

/// <summary>
/// A record's related records over HTTP (1.25 slice F, the relationship graph): the same route on incidents, arrests,
/// citations, names and locations, each sending <c>GetRecordRelationshipsQuery</c> with the record type fixed by the route.
/// The React app's Relationships screen reads it (<c>web/src/features/relationships/</c>, classic retirement B3).
/// </summary>
/// <remarks>
/// <para>The query guards itself with <c>records.read</c> and reads the record, and each group, through the caller's
/// visibility: a record they may not see (another agency's, a restricted one, a deleted one unless an incident they may
/// restore, a type their roles do not read or the agency has switched off) is null, a 404 that does not tell it from a number not there, and a group
/// they may see nothing of is left out, never sent empty.</para>
/// <para>Victim pseudonyms (roadmap 1.27) are screened where the record pages screen them: an incident's description
/// (as the source or as an item), and on an incident's graph an arrested victim and the citations' descriptions. An
/// arrest's, citation's, name's or location's own fields are shown as on its own page.</para>
/// <para>Each record's <c>navigationUrl</c> is its React <c>by-number</c> address (<c>RecordRelationshipAddresses</c>,
/// classic retirement B3); the React screen routes by <c>recordType</c> and <c>recordNumber</c>.</para>
/// </remarks>
internal static class RelationshipApiEndpoints
{
    public static RouteGroupBuilder MapRelationshipApi(this RouteGroupBuilder api)
    {
        Graph(api, "/incidents/by-number/{recordNumber:long}/relationships", "Incidents", RecordRelationshipRecordTypes.Incident, "incident", "agency");
        Graph(api, "/arrests/by-number/{recordNumber:long}/relationships", "Arrests", RecordRelationshipRecordTypes.Arrest, "arrest", "agency");
        Graph(api, "/citations/by-number/{recordNumber:long}/relationships", "Citations", RecordRelationshipRecordTypes.Citation, "citation", "agency");
        Graph(api, "/names/by-number/{recordNumber:long}/relationships", "Names", RecordRelationshipRecordTypes.Name, "name", "jurisdiction");
        Graph(api, "/locations/by-number/{recordNumber:long}/relationships", "Locations", RecordRelationshipRecordTypes.Location, "location", "jurisdiction");
        return api;
    }

    private static void Graph(RouteGroupBuilder api, string route, string tag, string recordType, string what, string scope) =>
        api.MapGet(route,
                async (long recordNumber, ISender sender, CancellationToken ct) =>
                    await sender.Send(new GetRecordRelationshipsQuery(recordType, recordNumber), ct) is { } graph
                        ? TypedResults.Ok(graph)
                        : ApiProblems.NotFound(what, scope))
            .WithTags(tag)
            .Produces<RecordRelationshipsDto>()
            .WithSummary($"The records related to the {what}, by its record number, in groups")
            .WithDescription("A record you may not see, of a type you may not read or one switched off for the agency, is a 404 as a "
                + "number not there. Each group holds only what you may see, and a group with nothing you may see is left out. A victim "
                + "with a pseudonym is shown by it in an incident's description and, on an incident's graph, in place of an arrested "
                + "victim and in its citations' descriptions; other records' fields are as their own pages show them. navigationUrl "
                + "is the record's address in the web app (/app/{area}/by-number/{recordNumber}); a client may route by recordType and recordNumber.");
}
