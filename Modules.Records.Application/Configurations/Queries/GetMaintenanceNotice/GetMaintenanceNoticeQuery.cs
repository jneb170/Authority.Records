using System.Globalization;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;

/// <summary>
/// The maintenance notice the agency's administrator scheduled (roadmap 2.9), while it still applies: a message and the
/// UTC instant the maintenance begins. Null once that time has passed, or when no message or time is set. Every signed-in
/// user of the agency reads it, so it needs only <see cref="Permissions.ConfigRead"/>, which every role holds by default;
/// the agency is the caller's own (the tenant provider). The notice is the agency's own setting; the one for every agency, which
/// Super sets, is <see cref="InstallationNotices.Queries.GetInstallationNoticeQuery"/>, and a user is shown both.
/// </summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetMaintenanceNoticeQuery : IRequest<MaintenanceNoticeDto?>;

/// <param name="Message">The text to show.</param>
/// <param name="AtUtc">When the maintenance begins; the banner shows until then.</param>
public sealed record MaintenanceNoticeDto(string Message, DateTime AtUtc);

public sealed class GetMaintenanceNoticeHandler(IApplicationDbContext db, ITenantProvider tenantProvider, TimeProvider time)
    : IRequestHandler<GetMaintenanceNoticeQuery, MaintenanceNoticeDto?>
{
    public async Task<MaintenanceNoticeDto?> Handle(GetMaintenanceNoticeQuery request, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, tenantProvider.GetAgencyId(), cancellationToken);
        return MaintenanceNotice.Current(
            settings.Effective(ConfigurationKeys.MaintenanceNoticeMessage),
            settings.Effective(ConfigurationKeys.MaintenanceNoticeAtUtc),
            time.GetUtcNow().UtcDateTime);
    }
}

/// <summary>How the notice's two settings are read, shared by the settings catalog and the query.</summary>
public static class MaintenanceNotice
{
    /// <summary>The trimmed message when it is 1 to <see cref="ConfigurationKeys.MaxMaintenanceNoticeLength"/> characters, otherwise null.</summary>
    public static string? Message(string? stored) =>
        stored?.Trim() is { Length: > 0 } message && message.Length <= ConfigurationKeys.MaxMaintenanceNoticeLength ? message : null;

    /// <summary>A UTC instant: it must carry <c>Z</c> or an offset, so the notice never depends on a server's clock zone.</summary>
    public static bool TryParseAt(string? value, out DateTime atUtc)
    {
        atUtc = default;
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || !(text.EndsWith('Z') || text.EndsWith('z') || HasOffset(text))) return false;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
        atUtc = parsed.UtcDateTime;
        return true;
    }

    private static bool HasOffset(string text) =>
        text.Length > 6 && (text[^6] is '+' or '-') && text[^3] == ':';

    public static string Canonical(DateTime atUtc) => atUtc.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The notice to show at <paramref name="nowUtc"/>, or null when it has no message, no time or the time has passed.</summary>
    public static MaintenanceNoticeDto? Current(string? message, string? atUtc, DateTime nowUtc) =>
        Message(message) is { } text && TryParseAt(atUtc, out var at) && at > nowUtc
            ? new MaintenanceNoticeDto(text, DateTime.SpecifyKind(at, DateTimeKind.Utc))
            : null;
}
