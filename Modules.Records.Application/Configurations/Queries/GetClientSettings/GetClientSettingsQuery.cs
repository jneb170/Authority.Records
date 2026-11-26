using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Incidents;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Queries.GetClientSettings;

/// <summary>
/// The settings a client needs to behave as the agency is configured: how to show and enter times, how long a
/// record lock lasts, which incident fields the agency requires, and the jurisdiction's keyboard shortcuts. Each
/// is the agency's value when set and valid, otherwise its code default. Read by the React front end
/// (<c>GET /api/v1/agency/settings</c>); later modules add their client-facing settings here.
/// </summary>
/// <remarks>
/// Every value here is one the pages already read for any signed-in user, so it needs only
/// <see cref="Permissions.ConfigRead"/>, which every role holds by default. The agency and jurisdiction are the
/// caller's own (the tenant provider); nothing in the request can choose another.
/// </remarks>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetClientSettingsQuery : IRequest<ClientSettingsDto>;

/// <param name="AgencyId">The agency the caller acts in (their primary agency through the API).</param>
/// <param name="AgencyName">That agency's name, or null when it cannot be read.</param>
/// <param name="TimeZoneId">The agency's IANA time zone, such as <c>America/Chicago</c>.</param>
/// <param name="State">The two-letter code of the state whose law the agency works under; empty when unknown.</param>
/// <param name="TimeDisplayFormat"><c>24h</c> or <c>12h</c>.</param>
/// <param name="AmbiguousLocalTime">How an entered time in the repeated hour is taken: <c>Ask</c>, <c>AssumeDaylight</c> or <c>AssumeStandard</c>.</param>
/// <param name="NonexistentLocalTime">How an entered time in the skipped hour is taken: <c>Reject</c> or <c>ShiftForward</c>.</param>
/// <param name="LockTimeoutSeconds">How long a record lock lasts without renewal.</param>
/// <param name="NarrativeLockTimeoutSeconds">How long a narrative lock lasts without renewal.</param>
/// <param name="IncidentRequiredFields">The incident fields the agency requires before a report opens or closes.</param>
/// <param name="Hotkeys">The jurisdiction's keyboard shortcuts.</param>
public sealed record ClientSettingsDto(
    Guid AgencyId,
    string? AgencyName,
    string TimeZoneId,
    string State,
    string TimeDisplayFormat,
    string AmbiguousLocalTime,
    string NonexistentLocalTime,
    int LockTimeoutSeconds,
    int NarrativeLockTimeoutSeconds,
    IReadOnlyList<string> IncidentRequiredFields,
    ClientHotkeysDto Hotkeys);

/// <summary>Keyboard shortcuts as the browser names them, such as <c>Alt+N</c> or <c>F2</c>.</summary>
public sealed record ClientHotkeysDto(string New, string Modify, string Save, string Release)
{
    /// <summary>The shortcuts a jurisdiction gets until it sets its own.</summary>
    public static ClientHotkeysDto Default { get; } = new("Alt+N", "F2", "Alt+S", "Escape");
}

public sealed class GetClientSettingsHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IJurisdictionConfigurationRepository jurisdictionConfiguration,
    IAgencyNameLookup agencyNames)
    : IRequestHandler<GetClientSettingsQuery, ClientSettingsDto>
{
    private static readonly string[] Keys =
    [
        ConfigurationKeys.TimeZoneId,
        ConfigurationKeys.AgencyState,
        ConfigurationKeys.TimeDisplayFormat,
        ConfigurationKeys.AmbiguousLocalTime,
        ConfigurationKeys.NonexistentLocalTime,
        ConfigurationKeys.LockTimeoutSeconds,
        ConfigurationKeys.NarrativeLockTimeoutSeconds,
        ConfigurationKeys.IncidentRequiredFields,
    ];

    public async Task<ClientSettingsDto> Handle(GetClientSettingsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenantProvider.GetAgencyId();
        var values = await db.AgencyConfigurations.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && Keys.Contains(c.Key))
            .Select(c => new { c.Key, c.Value })
            .ToListAsync(cancellationToken);
        string? Value(string key) => values.FirstOrDefault(v => v.Key == key)?.Value;

        var narrativeSeconds = int.TryParse(Value(ConfigurationKeys.NarrativeLockTimeoutSeconds), out var n) && n > 0
            ? n
            : ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds;

        return new ClientSettingsDto(
            AgencyId: agencyId,
            AgencyName: agencyId == Guid.Empty ? null : await agencyNames.GetNameAsync(agencyId, cancellationToken),
            TimeZoneId: AgencyTimeZone.IanaId(AgencyTimeZone.FromConfigValue(Value(ConfigurationKeys.TimeZoneId))),
            State: StateProfile.FromConfigValue(Value(ConfigurationKeys.AgencyState)).Code,
            TimeDisplayFormat: TimeDisplayFormats.Normalize(Value(ConfigurationKeys.TimeDisplayFormat)),
            AmbiguousLocalTime: AmbiguousLocalTimeModes.Normalize(Value(ConfigurationKeys.AmbiguousLocalTime)),
            NonexistentLocalTime: NonexistentLocalTimeModes.Normalize(Value(ConfigurationKeys.NonexistentLocalTime)),
            LockTimeoutSeconds: (int)LockTimeout.FromConfigValue(Value(ConfigurationKeys.LockTimeoutSeconds)).TotalSeconds,
            NarrativeLockTimeoutSeconds: narrativeSeconds,
            IncidentRequiredFields: IncidentReportRequirements.FromSetting(Value(ConfigurationKeys.IncidentRequiredFields)),
            Hotkeys: await HotkeysAsync(cancellationToken));
    }

    private async Task<ClientHotkeysDto> HotkeysAsync(CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        if (jurisdictionId == Guid.Empty)
            return ClientHotkeysDto.Default;

        var config = await jurisdictionConfiguration.GetByJurisdictionIdAsync(jurisdictionId, cancellationToken);
        var d = ClientHotkeysDto.Default;
        return new ClientHotkeysDto(
            config?.HotkeyNew ?? d.New,
            config?.HotkeyModify ?? d.Modify,
            config?.HotkeySave ?? d.Save,
            config?.HotkeyRelease ?? d.Release);
    }
}
