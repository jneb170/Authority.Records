using MediatR;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.Printing.Commands;
using Modules.Records.Domain.Entities;
using Microsoft.AspNetCore.Mvc;

namespace Modules.Records.UI.Api;

/// <summary>
/// The agency's settings as an administrator manages them (roadmap 1.26): every declared setting by area with its
/// default and the agency's value, changing or resetting one, and export and import of the whole configuration. The
/// same requests as the Configurations page, so the catalog's rules, the legal floors, the permission and the audit
/// apply unchanged. The agency is the caller's own; nothing in the request, the imported file's source included, can
/// choose another. <c>GET /agency/settings</c> is the read-only view a client needs
/// to behave as configured; this is the administrator's. The print logo (1.7) is managed here too, as on the
/// Configurations page; the configuration file does not carry it.
/// </summary>
public static class ConfigurationApiEndpoints
{
    public static RouteGroupBuilder MapConfigurationApi(this RouteGroupBuilder api)
    {
        var configuration = api.MapGroup("/configuration").WithTags("Configuration");

        configuration.MapGet("/settings", (ISender sender, CancellationToken ct) => sender.Send(new GetAgencySettingsQuery(), ct))
            .WithSummary("Every setting the agency can change, by area, with its default, the agency's value and whether it changed it")
            .WithDescription("status is Default (no value stored), Changed, SetToDefault (stored, equal to the default) or Refused "
                + "(a stored value the rules now refuse; effectiveValue is what is used instead). source says where effectiveValue came from: "
                + "Agency (the agency's stored value), Region (its region's), State (the default or floor of the agency's state) or Default (the product's); "
                + "atStateMinimum is true when effectiveValue is the state's floor, whoever set it. changedBy is the name of the account that last changed the stored value, "
                + "null when it has no name of its own, is not one of the agency's users, or the caller holds neither admin.config nor audit.read. "
                + "inheritedValue and inheritedSource are what the agency has with no value of its own, which a reset goes back to. regionLock is None, Fixed (the region's value is "
                + "used whatever the agency stores) or Limit (the agency may be stricter than the region, never looser); storedValueLockedOut is true when the "
                + "agency's own value is kept but not used because of it. "
                + "canChange says whether the caller may change it. "
                + "unrecognisedKeys lists stored keys that are not settings, for information: the API does not delete them (DELETE /settings/{key} "
                + "refuses a key that is not a setting); an administrator removes them on the Agency Settings page.");

        configuration.MapPut("/settings/{key}", SetAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Change one setting")
            .WithDescription("The value is checked against the setting's kind, range and legal floor for the agency's state; a refusal is a 400 "
                + "with the reason under errors.Value, and an unknown key is a 400 under errors.Key. A value the region's lock does not allow is refused "
                + "the same way. locked says whether the agency's roles and people are kept from choosing their own; left out, the lock stays as it is; "
                + "for any setting but the shortcuts and the starting screen, which are the ones a role or a person may hold, locked: true is a 400. A setting that names roles (LockTakeoverRoles, "
                + "PublicOutputPreparerRoles) takes any active role of the agency, by key or by its name, and stores the key. The change is audited with the old and new value. "
                + ScopeConfirmationNote);

        configuration.MapDelete("/settings/{key}", ResetAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take the agency's own value of one setting away")
            .WithDescription("Removes the agency's value, so its region's applies from then on, or the recommended default where the region has none. A required setting "
                + "(required in the settings view) cannot be reset: a 400. Resetting a setting already at its default does nothing. Audited. "
                + ScopeConfirmationNote);

        configuration.MapGet("/export", ExportAsync)
            .WithSummary("The agency's configuration as a file, to import into another agency")
            .WithDescription("Every setting the agency stored, and the required ones (AgencyState, TimeZoneId) always, at their effective "
                + "value; a setting it set nothing of its own for is absent, which an import takes as none of its own. A stored value the rules now refuse "
                + "is left out. locked, on a setting that can have one, says whether the agency locked it against its roles' and people's own. With admin.picklists, every picklist with its items (official code tables marked official); with admin.roles, "
                + "the default roles the agency changed and every role it made for itself (name, description, basedOn, and retired where it is); with admin.charges, chargeSearch: the agency's shorthand lines for charges (words, finds, enabled) and the charges it moved up in order, each named by the state's code or by its statute and name, never a count of use; "
                + "with admin.picklists, entryTypes: every type of the agency's \"What happened?\" list, on or off, in its order, with the charges the agency chose for it, each named the same way (left out while a type follows its state's usual charges). letters: the agency's own opening and closing of each letter to a records requester, only when it wrote any, never the attorney's review mark. sections lists what the file holds. inherited lists the values the agency "
                + "has in use from its region and whether the region locked them, for a preview to compare; it is never imported. Holds no ids, users, records, System "
                + "settings, the settings that identify the agency, or secrets. Sent as an attachment.");

        configuration.MapPost("/import/preview", PreviewAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxDocumentBytes))
            .WithSummary("What importing a configuration file would change in the agency, without changing anything")
            .WithDescription("Each row is Add, Change, Unchanged, ResetToDefault (stored but absent from the file, "
                + "unless it is a setting a region may hold, the value is in use and is what the file's agency had from its region or by default, "
                + "and this agency would otherwise have another; for a default role, back to its "
                + "defaults), Deactivate (a picklist item absent from the file: switched off, never deleted), Skipped (with the reason) or "
                + "Refused (with the reason; any refused row stops the import). The file's state and time zone are taken only with "
                + "changeStateAndTimeZone; otherwise the agency keeps its own and the values are checked against its state. Official code "
                + "tables are never imported. A value the region's lock would keep out of use is Skipped, one stricter than its limit is not; "
                + "regionValue is what the agency's region gives it. A value the file's agency had from its own region is Skipped where this "
                + "agency will have another. A setting's locked is taken too, and one that does not say leaves the lock as it is; a reason says when a lock "
                + "is placed, lifted or removed, and when a setting that names roles loses some the file's agency made for itself. A role the file's agency made for itself is this agency's own role of the same name, or a new one "
                + "(Add); one of this agency's own that the file leaves out has no row, and none is ever retired, reinstated or deleted. Settings of the file that name such a role name this agency's, "
                + "and currentNames and incomingNames give those settings' roles by name. A reason also says what restricted access a role or the organization scope would open: importing the preview confirms it. A reason also points out a value that is another state's default. A role is refused if it would gain a permission the caller does not hold. Picklists need "
                + "admin.picklists, roles admin.roles, chargeSearch admin.charges and entryTypes admin.picklists, or they are skipped. entryTypes are matched by key: a type the file leaves out is left as it is, "
                + "a charge the agency does not have, or that fits more than one of its charges, is left off the type with the reason, and a type on another pattern than the agency's type of the same key is Refused. chargeSearch is taken whole: a shorthand line of this agency's that the file leaves out is removed (ResetToDefault; a supplied shorthand is then as supplied again), the charges moved up take the file's order, and a line or charge named by a state code is Skipped where the agency's state publishes no code list. letters, where the file has it, is taken whole: a kind of letter it leaves out goes back to the supplied wording (ResetToDefault), and a change takes the attorney's review mark off. sections narrows the comparison (default: all the file lists). "
                + "Pass baseFingerprint, and the same sections, to the import. A file over 1 MB is refused.");

        configuration.MapPost("/import", ImportAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxDocumentBytes))
            .WithSummary("Apply a configuration file to the agency, as its preview showed")
            .WithDescription("All or nothing. A 409 configuration-changed when the agency's configuration, or its region's values, changed since the preview "
                + "(preview again); a 409 last-administrator when what the file's roles grant would leave the agency with no administrator on a day, "
                + "today or later, on which it has one, with date, the first such day; a 400 with the refused rows under errors, keyed by row. Roles are applied first, then settings, "
                + "picklists, the charge search and the entry types, in one save. Every change is audited.");

        configuration.MapGet("/print-logo", GetPrintLogoAsync)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), "image/png", "image/jpeg")
            .WithSummary("The image printed at the top of the agency's reports")
            .WithDescription("The PNG or JPEG as stored, with its content type. A 404 when the agency has no print logo. "
                + "Needs config.read, as the Configurations page does.");

        configuration.MapPut("/print-logo", SetPrintLogoAsync)
            .Accepts<IFormFile>("image/png", "image/jpeg")
            .WithMetadata(new RequestSizeLimitAttribute(AgencyPrintLogo.MaxBytes))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Set the agency's print logo")
            .WithDescription("The request body is the image file itself, sent as image/png or image/jpeg (another Content-Type "
                + "is a 415). The file's first bytes decide its type, not the header: one that is neither PNG nor JPEG, an empty body, or one over "
                + $"{AgencyPrintLogo.MaxBytes / 1024} KB is a 400 under errors.Content (the server may refuse an oversized body with a "
                + "413 before reading it). Replaces any logo the agency had. Needs admin.config, checked first; audited. The "
                + "configuration export file does not carry the logo, so set it again in an agency set up from another's file.");

        configuration.MapDelete("/print-logo", RemovePrintLogoAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove the agency's print logo")
            .WithDescription("Reports print without a logo from then on. Removing a logo the agency does not have does "
                + "nothing. Needs admin.config; audited.");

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

    // Roadmap 1.3R, R10: of the settings, only this one can open restricted access.
    private const string ScopeConfirmationNote = "Taking OrganizationScope back to AgencyWide while a role holds restricted access, or a "
        + "module limited to units, at unit or division scope is refused (422 confirmation-required; permissions names what it opens and "
        + "opens describes each) until it is sent again with confirmRestrictedAccess true.";

    private static async Task<IResult> SetAsync(string key, SetSettingRequest body, ISender sender, CancellationToken ct)
    {
        await sender.Send(body.ToCommand(key), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ResetAsync(string key, bool? confirmRestrictedAccess, ISender sender, CancellationToken ct)
    {
        await sender.Send(new ResetAgencySettingCommand(key, confirmRestrictedAccess ?? false), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> GetPrintLogoAsync(ISender sender, CancellationToken ct) =>
        await sender.Send(new GetAgencyPrintLogoQuery(), ct) is { } logo
            ? TypedResults.File(logo.Content, logo.ContentType)
            : ApiProblems.Problem(StatusCodes.Status404NotFound, ApiProblems.NotFoundCode, "Not found",
                "Your agency has no print logo.");

    private static async Task<IResult> SetPrintLogoAsync(HttpRequest request, ISender sender, CancellationToken ct)
    {
        // No checks of its own before the request (routing has already refused a Content-Type the route does not
        // accept): the permission comes first, so a refusal is audited, and the
        // validator judges the file (its first bytes, not the Content-Type, decide its type; its size). Kestrel refuses
        // a body over the route's RequestSizeLimit with a 413; reading at most one byte past the logo's limit keeps the
        // buffer bounded where that limit is not applied (the test server), and the validator refuses what was read.
        var content = new byte[AgencyPrintLogo.MaxBytes + 1];
        var length = 0;
        int read;
        while (length < content.Length && (read = await request.Body.ReadAsync(content.AsMemory(length), ct)) > 0)
            length += read;

        await sender.Send(new SetAgencyPrintLogoCommand(content[..length]), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RemovePrintLogoAsync(ISender sender, CancellationToken ct)
    {
        await sender.Send(new RemoveAgencyPrintLogoCommand(), ct);
        return Results.NoContent();
    }
}
