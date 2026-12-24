using MediatR;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules;

namespace Modules.Records.UI.Api;

/// <summary>
/// The agency's modules (roadmap 1.3, "Modules switched off"): which functional areas it uses. A module switched off
/// takes its permissions from everyone in the agency, so its routes answer 403 and its records leave every list and
/// related-record view; nothing is deleted, and switching it on again brings everything back. Both routes need
/// <c>admin.roles</c>, which belongs to a core module that cannot be switched off.
/// </summary>
public static class ModuleApiEndpoints
{
    public static RouteGroupBuilder MapModuleApi(this RouteGroupBuilder api)
    {
        var modules = api.MapGroup("/modules").WithTags("Modules");

        modules.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetAgencyModulesQuery(), ct))
            .WithSummary("Every module, with whether the agency uses it")
            .WithDescription("isSwitchedOn is the agency's own choice; isEnabled also counts the modules it depends on "
                + "(cases needs incidents) and is what decides access. Send version back as expectedVersion when you change one.");

        modules.MapPut("/{key}", SetAsync)
            .WithSummary("Switch a module on or off for the agency")
            .WithDescription("Core modules (names, locations, records, reference data, administration, audit) cannot be "
                + "switched off. Answers the module's new version. A change based on an old version is refused (422, refused): reload and try again. "
                + ApiProblems.ConfirmationNote);

        return modules;
    }

    private static async Task<SetAgencyModuleResponse> SetAsync(
        string key, SetAgencyModuleRequest request, ISender sender, CancellationToken ct)
    {
        var version = await sender.Send(new SetAgencyModuleCommand(key, request.Enabled, request.ExpectedVersion, request.ConfirmRestrictedAccess), ct);
        return new SetAgencyModuleResponse(key, version);
    }
}
