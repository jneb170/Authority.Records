using MediatR;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;

namespace Modules.Records.UI.Api;

/// <summary>
/// The signed-in user's agency as a client needs it: the settings that change how screens show and enter
/// records. The agency is the one the caller's session works in (classic B0: their home agency unless they chose
/// another of theirs); nothing in the request can choose another.
/// </summary>
public static class AgencyApiEndpoints
{
    public static RouteGroupBuilder MapAgencyApi(this RouteGroupBuilder api)
    {
        var agency = api.MapGroup("/agency").WithTags("Agency");

        agency.MapGet("/settings", (ISender sender, CancellationToken ct) => sender.Send(new GetClientSettingsQuery(), ct))
            .WithSummary("The agency's settings a client needs: time zone and time entry, lock timeouts, required incident fields, shortcuts")
            .WithDescription("Each value is the agency's own when set, otherwise its default. Read-only; an administrator changes settings on the Agency Settings page or through /configuration/settings.");

        agency.MapGet("/maintenance-notice", async (ISender sender, CancellationToken ct) =>
                await sender.Send(new GetMaintenanceNoticeQuery(), ct) is { } notice ? Results.Ok(notice) : Results.NoContent())
            .Produces<MaintenanceNoticeDto>()
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("The maintenance notice for a banner")
            .WithDescription("Needs config.read, which every role holds. The notice the agency's administrator scheduled (the MaintenanceNoticeMessage and "
                + "MaintenanceNoticeAtUtc settings): its message and atUtc, the UTC instant the maintenance begins. 204 when there is none or its time has "
                + "passed. The agency's own: the one for every agency is GET /installation/maintenance-notice.");

        return agency;
    }
}
