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

        maintenance.MapPost("/read-models/rebuild", (ISender sender, CancellationToken ct) => sender.Send(new RebuildReadModelsCommand(), ct))
            .Produces<RebuildReadModelsResult>()
            .WithSummary("Clear and repopulate every read model of the jurisdiction from the records")
            .WithDescription("The lists and searches read the read models, so this repairs a list that disagrees with its records. It runs "
                + "while the request waits, which can take minutes for a large jurisdiction; the answer counts what each model got and how "
                + "long it took. Needs admin.maintenance; audited.");

        return maintenance;
    }
}
