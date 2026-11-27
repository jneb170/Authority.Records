using MediatR;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Transfer;
using Microsoft.AspNetCore.Mvc;

namespace Modules.Records.UI.Api;

/// <summary>
/// The agency's settings as an administrator manages them (roadmap 1.26): every declared setting by area with its
/// default and the agency's value, changing or resetting one, and export and import of the whole configuration. The
/// same requests as the Configurations page, so the catalog's rules, the legal floors, the permission and the audit
/// apply unchanged. The agency is the caller's own; nothing in the request, the imported file's source included, can
/// choose another. <c>GET /agency/settings</c> is the read-only view a client needs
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

        configuration.MapGet("/export", ExportAsync)
            .WithSummary("The agency's configuration as a file, to import into another agency")
            .WithDescription("Every setting the agency stored, and the required ones (AgencyState, TimeZoneId) always, at their effective "
                + "value; a setting left at its default is absent, which an import takes as the default. A stored value the rules now refuse "
                + "is left out. With admin.picklists, every picklist with its items (official code tables marked official); with admin.roles, "
                + "the roles the agency changed from their defaults. sections lists what the file holds. Holds no ids, users, records, System "
                + "or jurisdiction settings, the settings that identify the agency, or secrets. Sent as an attachment.");

        configuration.MapPost("/import/preview", PreviewAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxDocumentBytes))
            .WithSummary("What importing a configuration file would change in the agency, without changing anything")
            .WithDescription("Each row is Add, Change, Unchanged, ResetToDefault (stored but absent from the file; for a role, back to its "
                + "defaults), Deactivate (a picklist item absent from the file: switched off, never deleted), Skipped (with the reason) or "
                + "Refused (with the reason; any refused row stops the import). The file's state and time zone are taken only with "
                + "changeStateAndTimeZone; otherwise the agency keeps its own and the values are checked against its state. Official code "
                + "tables are never imported. A role is refused if it would gain a permission the caller does not hold. Picklists need "
                + "admin.picklists and roles admin.roles, or they are skipped. sections narrows the comparison (default: all the file lists). "
                + "Pass baseFingerprint, and the same sections, to the import. A file over 1 MB is refused.");

        configuration.MapPost("/import", ImportAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxDocumentBytes))
            .WithSummary("Apply a configuration file to the agency, as its preview showed")
            .WithDescription("All or nothing. A 409 configuration-changed when the agency's configuration changed since the preview "
                + "(preview again); a 400 with the refused rows under errors, keyed by row. Roles are applied first, then settings, then "
                + "picklists, in one save. Every change is audited.");

        return configuration;
    }

    /// <summary>The largest configuration file accepted: every declared setting at its longest fits many times over.</summary>
    public const int MaxDocumentBytes = 1024 * 1024;

    private static async Task<AgencyConfigurationDocument> ExportAsync(HttpContext http, ISender sender, CancellationToken ct)
    {
        var document = await sender.Send(new ExportAgencyConfigurationQuery(), ct);
        http.Response.Headers.ContentDisposition =
            $"attachment; filename=\"agency-configuration-{document.ExportedAtUtc:yyyy-MM-dd}.json\"";
        return document;
    }

    private static Task<ConfigurationImportPreview> PreviewAsync(PreviewConfigurationImportRequest body, ISender sender, CancellationToken ct) =>
        sender.Send(body.ToQuery(), ct);

    private static Task<ConfigurationImportResult> ImportAsync(ImportConfigurationRequest body, ISender sender, CancellationToken ct) =>
        sender.Send(body.ToCommand(), ct);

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
