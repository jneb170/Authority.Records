using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;
using Modules.Records.Application.DemoVisits;
using Modules.Records.Application.InstallationNotices;
using Modules.Records.Application.InstallationNotices.Commands;
using Modules.Records.Application.InstallationNotices.Queries;
using Modules.Records.Application.Narratives.Templates;

namespace Modules.Records.UI.Api;

/// <summary>
/// The maintenance notice for every agency of the installation (roadmap 1.6, D32): what every user is shown, and, for Super, setting it
/// and taking it away; and, for Super, the narrative templates that former jurisdiction administrators left (roadmap 3.11, D32), and who
/// has tried the public demo (roadmap 0.1). None of it belongs to an agency, so nothing here depends on the one the session works in.
/// </summary>
public static class InstallationApiEndpoints
{
    public static RouteGroupBuilder MapInstallationApi(this RouteGroupBuilder api)
    {
        var installation = api.MapGroup("/installation").WithTags("Installation");

        installation.MapGet("/maintenance-notice", async (ISender sender, CancellationToken ct) =>
                await sender.Send(new GetInstallationNoticeQuery(), ct) is { } notice ? Results.Ok(notice) : Results.NoContent())
            .Produces<MaintenanceNoticeDto>()
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("The maintenance notice for every agency, for a banner")
            .WithDescription("Needs config.read, which every role holds. The notice Super set for the whole installation: its message and atUtc, the UTC instant "
                + "the maintenance begins. The same for every agency, and shown beside the agency's own (GET /agency/maintenance-notice). 204 when none is set or its "
                + "time has passed.");

        installation.MapGet("/maintenance-notice/setting", async (ISender sender, CancellationToken ct) =>
                await sender.Send(new GetInstallationNoticeForSuperQuery(), ct) is { } notice ? Results.Ok(notice) : Results.NoContent())
            .Produces<InstallationNoticeDto>()
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Super: the notice as it was set, by whom and when")
            .WithDescription("Needs super.jurisdictions (the Super role), which no agency role holds. The notice stays here once its time has passed, until it is replaced "
                + "or taken away. setAtUtc is when this message and time were set: a release checks how long ahead that was. 204 when none is set.");

        installation.MapPut("/maintenance-notice/setting", (SetInstallationNoticeRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(body.ToCommand(), ct))
            .WithSummary("Super: set the notice for every agency, in place of the one there")
            .WithDescription("Needs super.jurisdictions. message is 1 to 300 characters of plain text; atUtc is a time still to come, with Z or an offset, and is kept to the minute. expectedVersion is "
                + "the version of the notice being replaced, null when there was none: another one there now is a 409 (concurrency) and nothing changes. The same message and time "
                + "again change nothing, when it was set included; any other change counts as told from now on. Audited.");

        installation.MapDelete("/maintenance-notice/setting", async (Guid expectedVersion, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ClearInstallationNoticeCommand(expectedVersion), ct);
                return Results.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Super: take the notice for every agency away")
            .WithDescription("Needs super.jurisdictions. expectedVersion is the version read; another notice there now, or none, is a 409 (concurrency). Audited.");

        installation.MapGet("/former-administrators/narrative-templates", (ISender sender, CancellationToken ct) =>
                sender.Send(new GetFormerAdministratorTemplatesQuery(), ct))
            .WithSummary("Super: who was a jurisdiction administrator and left narrative templates of their own, and how many")
            .WithDescription("Needs super.jurisdictions. The accounts with no home agency, in every jurisdiction, that still have templates and no longer write reports: the "
                + "account is not active, or no role of theirs grants records.write. No template's name or text is ever part of it. jurisdiction is null when it is gone. The "
                + "people of an agency are its administrator's to manage (GET /users/{id}/narrative-templates) and are not listed.");

        installation.MapDelete("/former-administrators/{userId:guid}/narrative-templates", async (Guid userId, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeleteFormerAdministratorTemplatesCommand(userId), ct);
                return Results.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Super: delete, unread and for good, the narrative templates a former jurisdiction administrator left")
            .WithDescription("Needs super.jurisdictions. 422 narrative-template.still-writes while the person can still write reports: take their Admin role away first. 404 for "
                + "an account that is not there or has a home agency. 204 too when none are left. 409 concurrency when one changes at the same moment: then none is deleted. "
                + "Narratives already written from them are not changed. Audited.");

        installation.MapGet("/demo-visits", (ISender sender, CancellationToken ct, bool automatic = false, int page = 1, int pageSize = ListPaging.DefaultPageSize) =>
                sender.Send(new GetDemoVisitsQuery(automatic, page, pageSize), ct))
            .WithSummary("Super: who has tried the public demo, the newest first")
            .WithDescription("Needs super.audit-read (the Super role), which no agency role and so no visitor of the demo holds. Each visit: when it began, when its visitor "
                + "was last active, the roles they took, the address they came from and roughly where that is (city, region and country, each null when not known or "
                + "not looked up yet). Never what they opened. automatic=true lists the project's own checks of the site instead. Kept a year, through every reset of the demo's "
                + "data. Empty on a server that never offered the demo. Audited.");

        return installation;
    }
}

/// <summary>The installation's notice to set. Every property is required, so a client never replaces a notice it did not know of.</summary>
public sealed record SetInstallationNoticeRequest(
    [property: JsonRequired] string Message,
    [property: JsonRequired, JsonConverter(typeof(InstantJsonConverter))] DateTimeOffset AtUtc,
    [property: JsonRequired] Guid? ExpectedVersion)
{
    public SetInstallationNoticeCommand ToCommand() => new(Message, AtUtc, ExpectedVersion);
}

/// <summary>
/// Reads an instant, which needs its Z or offset. The serializer's own reading takes a time without one as the server's local time, so
/// what was stored would depend on the host's clock zone.
/// </summary>
public sealed class InstantJsonConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && MaintenanceNotice.TryParseAt(reader.GetString(), out var at)
            ? new DateTimeOffset(at, TimeSpan.Zero)
            : throw new JsonException("Expected a time with Z or an offset, such as 2027-01-10T04:00:00Z.");

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
