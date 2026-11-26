using MediatR;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;

namespace Modules.Records.UI.Api;

/// <summary>
/// The signed-in user's agency as a client needs it: the settings that change how screens show and enter
/// records. The agency is the caller's own (their primary agency through the API); nothing in the request can
/// choose another.
/// </summary>
public static class AgencyApiEndpoints
{
    public static RouteGroupBuilder MapAgencyApi(this RouteGroupBuilder api)
    {
        var agency = api.MapGroup("/agency").WithTags("Agency");

        agency.MapGet("/settings", (ISender sender, CancellationToken ct) => sender.Send(new GetClientSettingsQuery(), ct))
            .WithSummary("The agency's settings a client needs: time zone and time entry, lock timeouts, required incident fields, shortcuts")
            .WithDescription("Each value is the agency's own when set, otherwise its default. Read-only; an administrator changes settings on the Agency Settings page or through /configuration/settings.");

        return agency;
    }
}
