using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Admin.Queries.GetAuditSettings;

/// <summary>
/// The agency's audit settings (roadmap 1.4, D6 and D20), each with its range or choices, its default and floor, the value
/// stored and the value the application uses. Needs <see cref="Permissions.AuditManage"/>, as changing them does
/// (<c>SetAuditSettingsCommand</c>): whether removing entries is suspended would tell someone being looked into that they are.
/// </summary>
[RequiresPermission(Permissions.AuditManage)]
[Audited(AuditKind.AuditRead)]
public sealed record GetAuditSettingsQuery : IRequest<AuditSettingsView>;

/// <param name="Effective">The values the application uses.</param>
/// <param name="Settings">Each setting as the catalog declares it, in the order they are shown.</param>
public sealed record AuditSettingsView(AuditSettings Effective, IReadOnlyList<AuditSettingDto> Settings);

public sealed record AuditSettingDto(
    string Key,
    string Title,
    string Description,
    SettingKind Kind,
    int? Minimum,
    int? Maximum,
    IReadOnlyList<SettingChoice> AllowedValues,
    string? LegalBasis,
    string? DefaultValue,
    string? StoredValue,
    string? EffectiveValue,
    DateTime? ChangedAtUtc);

public sealed class GetAuditSettingsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetAuditSettingsQuery, AuditSettingsView>
{
    public async Task<AuditSettingsView> Handle(GetAuditSettingsQuery request, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken);
        var state = settings.State;
        var described = AuditSettings.Keys
            .Select(SettingsCatalog.Get)
            .Select(d => new AuditSettingDto(
                d.Key, d.Title, d.Description, d.Kind, d.MinimumFor(state), d.Maximum, d.AllowedValues, d.LegalBasis(state),
                d.Default(state), settings.StoredValue(d.Key), settings.Effective(d.Key), settings.ChangedAt(d.Key)))
            .ToList();
        return new AuditSettingsView(AuditSettings.From(settings), described);
    }
}
