using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Queries.GetAgencySettings;

/// <summary>
/// Every setting the agency can change, by area, with its recommended default, its stored value, the value the
/// application uses and whether the agency changed it (roadmap 1.26). Stored keys the catalog does not declare are
/// listed apart so they can be seen and deleted.
/// </summary>
[RequiresPermission(Permissions.ConfigRead)]
public sealed record GetAgencySettingsQuery : IRequest<AgencySettingsView>;

/// <summary>Where a setting stands against its default.</summary>
public enum SettingStatus
{
    /// <summary>No stored value: the recommended default applies.</summary>
    Default,

    /// <summary>A stored value different from the default.</summary>
    Changed,

    /// <summary>A stored value equal to the default. Pinned: a later change of the recommended value does not reach it.</summary>
    SetToDefault,

    /// <summary>A stored value the setting's rules now refuse. <see cref="AgencySettingDto.EffectiveValue"/> says what is used instead.</summary>
    Refused,
}

public sealed record AgencySettingsView(
    string State,
    IReadOnlyList<AgencySettingAreaDto> Areas,
    IReadOnlyList<UnrecognisedSettingDto> UnrecognisedKeys);

public sealed record AgencySettingAreaDto(string Name, IReadOnlyList<AgencySettingDto> Settings);

public sealed record AgencySettingDto(
    string Key,
    string Title,
    string Description,
    SettingKind Kind,
    int? Minimum,
    int? Maximum,
    IReadOnlyList<SettingChoice> AllowedValues,
    string? LegalBasis,
    bool Required,
    bool CanChange,
    string? DefaultValue,
    string? StoredValue,
    string? EffectiveValue,
    SettingStatus Status,
    string? Problem,
    DateTime? ChangedAtUtc);

public sealed record UnrecognisedSettingDto(string Key, string Value);

public sealed class GetAgencySettingsHandler : IRequestHandler<GetAgencySettingsQuery, AgencySettingsView>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyRolePermissions _agencyRoles;
    private readonly ICurrentUserContext? _currentUser;

    public GetAgencySettingsHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyRolePermissions agencyRoles,
        ICurrentUserContext? currentUser = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _agencyRoles = agencyRoles;
        _currentUser = currentUser;
    }

    public async Task<AgencySettingsView> Handle(GetAgencySettingsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        var context = new SettingContext(settings.State, agencyId, _agencyRoles);

        var areas = SettingsCatalog.All
            .Where(d => d.Scope == SettingScope.Agency)
            .GroupBy(d => d.Area)
            .OrderBy(g => IndexOf(g.Key))
            .Select(g => new AgencySettingAreaDto(g.Key, g.Select(d => Describe(d, settings, context)).ToList()))
            .ToList();

        var unrecognised = settings.Stored
            .Where(s => SettingsCatalog.Find(s.Key) is null)
            .OrderBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => new UnrecognisedSettingDto(s.Key, s.Value))
            .ToList();

        return new AgencySettingsView(settings.State.Code, areas, unrecognised);
    }

    private static int IndexOf(string area)
    {
        var index = SettingAreas.All.ToList().IndexOf(area);
        return index < 0 ? int.MaxValue : index;
    }

    private AgencySettingDto Describe(SettingDefinition d, AgencySettings settings, SettingContext context)
    {
        var state = settings.State;
        var stored = settings.StoredValue(d.Key);
        var defaultValue = d.Default(state);
        var problem = stored is null ? null : d.Validate(stored, context);
        var status = stored is null ? SettingStatus.Default
            : problem is not null ? SettingStatus.Refused
            : string.Equals(d.Canonical(stored), defaultValue, StringComparison.Ordinal) ? SettingStatus.SetToDefault
            : SettingStatus.Changed;
        var canChange = _currentUser is not null
            && _currentUser.HasPermission(Permissions.AdminConfig) && _currentUser.HasPermission(d.Permission);

        return new AgencySettingDto(
            d.Key, d.Title, d.Description, d.Kind, d.MinimumFor(state), d.Maximum, d.AllowedValues, d.LegalBasis(state),
            d.Required, canChange, defaultValue, stored, d.Resolve(stored, state), status, problem, settings.ChangedAt(d.Key));
    }
}
