using MediatR;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;

namespace Modules.Records.UI.Api;

/// <summary>
/// Maintenance an administrator starts (roadmap 1.25 PR 14, slice G): rebuilding the jurisdiction's read models, as the
/// Rebuild Read Models page does, under <c>admin.maintenance</c> and audited.
/// </summary>
public static class MaintenanceApiEndpoints
{
    public static RouteGroupBuilder MapMaintenanceApi(this RouteGroupBuilder api)
    {
        var maintenance = api.MapGroup("/admin").WithTags("Maintenance");

        // Not cancelled with the request, as the page's call is not: the rebuild clears each table before refilling it, so
        // a client that gave up half way would leave the jurisdiction's lists empty until the next rebuild.
        maintenance.MapPost("/read-models/rebuild", (ISender sender) => sender.Send(new RebuildReadModelsCommand(), CancellationToken.None))
            .Produces<RebuildReadModelsResult>()
            .WithSummary("Clear and repopulate every read model of the jurisdiction from the records")
            .WithDescription("The lists and searches read the read models, so this repairs a list that disagrees with its records. It runs "
                + "while the request waits, which can take minutes for a large jurisdiction; the answer counts what each model got and how "
                + "long it took. It runs to the end even if the client stops waiting. Needs admin.maintenance; audited.");

        return maintenance;
    }
}
