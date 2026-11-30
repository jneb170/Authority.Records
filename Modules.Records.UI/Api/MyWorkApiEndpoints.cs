using MediatR;
using Modules.Records.Application.Common.Queries.GetMyRecentWork;

namespace Modules.Records.UI.Api;

/// <summary>
/// The signed-in user's own work, for the React home page (roadmap 2.2). Whose work it is comes from the session only:
/// the route takes no user, agency or limit.
/// </summary>
public static class MyWorkApiEndpoints
{
    public static RouteGroupBuilder MapMyWorkApi(this RouteGroupBuilder api)
    {
        var me = api.MapGroup("/me").WithTags("My work");

        me.MapGet("/recent-work", (ISender sender, CancellationToken ct) => sender.Send(new GetMyRecentWorkQuery(), ct))
            .Produces<MyRecentWorkDto>()
            .WithSummary("Your drafts, the reports returned to you, and the records you last created or changed")
            .WithDescription($"Needs records.read. drafts: reports returned to you (newest return first), then the incidents, arrests and citations "
                + $"you started that are still drafts (an unissued citation is one), at most {GetMyRecentWorkQuery.RowsPerSection}; draftCount says how "
                + $"many there are in all. recent: the other records you created or changed (incidents, arrests, citations, names), one a colleague "
                + $"changed after you included, at most {GetMyRecentWorkQuery.RowsPerSection}. Only your own work: never a colleague's records, and no "
                + "row names a colleague or says what they did. "
                + "A record type you cannot read, and a restricted record you may not see, is left out as on the lists. "
                + "activityAtUtc is when you last did what activity says.");

        return me;
    }
}
