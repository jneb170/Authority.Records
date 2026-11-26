using MediatR;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;

namespace Modules.Records.UI.Api;

/// <summary>
/// The agency's settings as an administrator manages them (roadmap 1.26): every declared setting by area with its
/// default and the agency's value, and changing or resetting one. The same requests as the Configurations page, so
/// the catalog's rules, the legal floors, the permission and the audit apply unchanged. The agency is the caller's
/// own; nothing in the request can choose another. <c>GET /agency/settings</c> is the read-only view a client needs
/// to behave as configured; this is the administrator's.
/// </summary>
public static class ConfigurationApiEndpoints
{
    public static RouteGroupBuilder MapConfigurationApi(this RouteGroupBuilder api)
    {
        var configuration = api.MapGroup("/configuration").WithTags("Configuration");

        configuration.MapGet("/settings", (ISender sender, CancellationToken ct) => sender.Send(new GetAgencySettingsQuery(), ct))
            .WithSummary("Every setting the agency can change, by area, with its default, the agency's value and whether it changed it")
            .WithDescription("status is Default (no value stored), Changed, SetToDefault (stored, equal to the default) or Refused "
                + "(a stored value the rules now refuse; effectiveValue is what is used instead). canChange says whether the caller may change it. "
                + "unrecognisedKeys lists stored keys that are not settings, for information: the API does not delete them (DELETE /settings/{key} "
                + "refuses a key that is not a setting); an administrator removes them on the Agency Settings page.");

        configuration.MapPut("/settings/{key}", SetAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Change one setting")
            .WithDescription("The value is checked against the setting's kind, range and legal floor for the agency's state; a refusal is a 400 "
                + "with the reason under errors.Value, and an unknown key is a 400 under errors.Key. The change is audited with the old and new value.");

        configuration.MapDelete("/settings/{key}", ResetAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Reset one setting to its recommended default")
            .WithDescription("Removes the agency's value, so the recommended default applies from then on. A required setting "
                + "(required in the settings view) cannot be reset: a 400. Resetting a setting already at its default does nothing. Audited.");

        return configuration;
    }

    private static async Task<IResult> SetAsync(string key, SetSettingRequest body, ISender sender, CancellationToken ct)
    {
        await sender.Send(body.ToCommand(key), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ResetAsync(string key, ISender sender, CancellationToken ct)
    {
        await sender.Send(new ResetAgencySettingCommand(key), ct);
        return Results.NoContent();
    }
}
