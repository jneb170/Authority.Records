using System.Text.Json.Serialization;
using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Queries.GetAgencySettings;

/// <summary>
/// Every setting the agency can change, by area, with its recommended default, its stored value, the value the
/// application uses and whether the agency changed it (roadmap 1.26), where that value came from and who last changed the
/// stored one (roadmap 3.11, D29). Stored keys the catalog does not declare are listed apart so they can be seen and
/// deleted.
/// </summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Admin)]
public sealed record GetAgencySettingsQuery : IRequest<AgencySettingsView>;

/// <summary>Where a setting stands against its default. A string in the API.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SettingStatus>))]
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
    int? MaxLength,
    IReadOnlyList<SettingChoice> AllowedValues,
    string? LegalBasis,
    bool Required,
    bool CanChange,
    string? DefaultValue,
    string? UnsetMeans,
    string? StoredValue,
    string? EffectiveValue,
    SettingStatus Status,
    string? Problem,
    DateTime? ChangedAtUtc,
    SettingSource Source,
    bool AtStateMinimum,
    string? ChangedBy,
    string? InheritedValue,
    SettingSource InheritedSource,
    RegionLock RegionLock,
    bool StoredValueLockedOut,
    WaitingSettingDto? Waiting = null,
    IReadOnlyList<SettingWords>? FixedWords = null);

/// <summary>
/// A change that has not taken effect yet (roadmap 1.11, D27): the value the application will use (its default after a reset), and
/// from when. Saving the value in use again withdraws it.
/// </summary>
public sealed record WaitingSettingDto(string? Value, DateTime TakesEffectAtUtc);

public sealed record UnrecognisedSettingDto(string Key, string Value);

public sealed class GetAgencySettingsHandler : IRequestHandler<GetAgencySettingsQuery, AgencySettingsView>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyRolePermissions _agencyRoles;
    private readonly ICurrentUserContext? _currentUser;
    private readonly IUserDirectory? _users;

    public GetAgencySettingsHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyRolePermissions agencyRoles,
        ICurrentUserContext? currentUser = null, IUserDirectory? users = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _agencyRoles = agencyRoles;
        _currentUser = currentUser;
        _users = users;
    }

    public async Task<AgencySettingsView> Handle(GetAgencySettingsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        var context = new SettingContext(settings.State, agencyId, _agencyRoles);
        var names = await ChangedByNamesAsync(settings, agencyId, cancellationToken);

        var areas = SettingsCatalog.All
            .Where(d => d.Scope == SettingScope.Agency)
            // An experience setting is read with the user (roadmap 3.11, D3), and has its own page.
            .Where(d => d.Purpose == SettingPurpose.Rule)
            // One the agency may not hold is its region's, shown and changed elsewhere (D4).
            .Where(SettingLayerRules.HeldByAgency)
            // A setting for another state's form is not shown, unless a value is stored (then it shows as refused).
            .Where(d => d.Applies(settings.State) || settings.StoredValue(d.Key) is not null)
            .GroupBy(d => d.Area)
            .OrderBy(g => IndexOf(g.Key))
            .Select(g => new AgencySettingAreaDto(g.Key, g.Select(d => Describe(d, settings, context, names)).ToList()))
            .ToList();

        var unrecognised = settings.StoredRows
            // A retired setting's row is not offered for deletion: the release before this one still reads it (roadmap 1G.0 PR 22, A25).
            .Where(s => SettingsCatalog.Find(s.Key) is null && !ConfigurationKeys.RetiredSettings.ContainsKey(s.Key))
            .OrderBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => new UnrecognisedSettingDto(s.Key, s.Value))
            .ToList();

        return new AgencySettingsView(settings.State.Code, areas, unrecognised);
    }

    /// <summary>
    /// The names of the accounts that last changed a stored setting, for "Changed ... by" (roadmap 3.11): the agency's
    /// users with a name. An account the directory leaves out (a demo visitor, the shared demo sign-in, a Super user) or
    /// one with no name of its own is not named, so the page never shows an email address in place of a name.
    /// Only a reader who may change the settings (admin.config) or read the audit log (audit.read) is told who changed
    /// one: every role reads the settings (config.read), and who changed the agency's configuration has been the audit
    /// log's to say, not every officer's (D29 gives config.read a value's source, not a person).
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, string>> ChangedByNamesAsync(
        AgencySettings settings, Guid agencyId, CancellationToken cancellationToken)
    {
        var mayName = _currentUser is not null
            && (_currentUser.HasPermission(Permissions.AdminConfig) || _currentUser.HasPermission(Permissions.AuditRead));
        if (!mayName || _users is null || !settings.StoredRows.Any(s => s.ChangedBy is { } by && by != Guid.Empty))
            return new Dictionary<Guid, string>();
        var users = await _users.GetAgencyUsersAsync(agencyId, cancellationToken);
        return users.Where(u => u.HasName).GroupBy(u => u.UserId).ToDictionary(g => g.Key, g => g.First().DisplayName);
    }

    private static int IndexOf(string area)
    {
        var index = SettingAreas.All.ToList().IndexOf(area);
        return index < 0 ? int.MaxValue : index;
    }

    /// <summary>
    /// A stored value the rules accept in its saved form but whose reader takes it as stored, differently: a number
    /// format saved with spaces around it, before formats were trimmed, puts the spaces into every number.
    /// </summary>
    private static string? StoredFormProblem(SettingDefinition d, string stored, Domain.Common.StateProfile state)
    {
        var canonical = d.Canonical(stored);
        return d.Resolve(stored, state) == d.Resolve(canonical, state)
            ? null
            : $"It is stored as \"{stored}\", which is used exactly as it is. Save the setting again to store it as \"{canonical}\".";
    }

    private AgencySettingDto Describe(
        SettingDefinition d, AgencySettings settings, SettingContext context, IReadOnlyDictionary<Guid, string> names)
    {
        var state = settings.State;
        var stored = settings.StoredValue(d.Key);
        var defaultValue = d.Default(state);
        var problem = stored is null ? null
            : d.Validate(stored, context) is { } refusal ? $"The stored value \"{(d.NamesRoles ? d.Shown(stored, context) : stored)}\" is no longer accepted: {refusal}"
            : StoredFormProblem(d, stored, state);
        var status = stored is null ? SettingStatus.Default
            : problem is not null ? SettingStatus.Refused
            : d.IsDefault(stored, state) ? SettingStatus.SetToDefault
            : SettingStatus.Changed;
        // A setting for another state's form, still stored, can only be reset: every save is refused.
        var canChange = _currentUser is not null && d.Applies(state)
            && _currentUser.HasPermission(Permissions.AdminConfig) && _currentUser.HasPermission(d.Permission);
        // Only the choices the agency's rules accept (a lock takeover role must edit records), so the page offers no
        // value a save refuses; the roles are the agency's own, by name (1.3R, R16).
        var allowed = d.AllowedValuesFor(context);
        var choices = d.Kind == SettingKind.ChoiceList && d.CheckForAgency is not null
            ? allowed.Where(c => d.CheckForAgency(c.Code, context) is null).ToList()
            : allowed;
        // Nor a value the user may not move to: OrganizationScope back to AgencyWide also needs admin.roles (1.3 PR 5).
        if (d.AlsoNeedsToChange is not null)
        {
            var current = settings.Effective(d.Key);
            choices = choices.Where(c => d.PermissionToMove(current, d.Resolve(c.Code, state)) is not { } needed
                                         || _currentUser?.HasPermission(needed) == true).ToList();
        }
        // The agency's roles are listed for whoever may choose among them; a reader is told only the roles the setting names.
        if (d.NamesRoles && !canChange)
        {
            var named = NamedRoles.KeysIn(stored, defaultValue, settings.Effective(d.Key));
            choices = choices.Where(c => named.Contains(c.Code)).ToList();
        }
        var maxLength = d.Kind is SettingKind.Text or SettingKind.Structured ? d.MaxLength ?? Domain.Common.ConfigurationKeys.MaxValueLength : (int?)null;

        var inUse = settings.InUse(d.Key, context);
        var inherited = settings.Inherited(d, context);
        var regionLock = settings.LockOn(d, context);
        var changedBy = stored is not null && settings.ChangedBy(d.Key) is { } by ? names.GetValueOrDefault(by) : null;

        return new AgencySettingDto(
            d.Key, d.Title, d.Description, d.Kind, d.MinimumFor(state), d.Maximum, maxLength, choices, d.LegalBasis(state),
            d.Required, canChange, defaultValue, d.UnsetMeans, stored, inUse.Value, status, problem, settings.ChangedAt(d.Key),
            inUse.Source, d.IsStateFloor(inUse.Value, state), changedBy,
            inherited.Value, inherited.Source, regionLock, settings.OwnIsLockedOut(d, context),
            settings.Waiting(d.Key) is { } waiting ? new WaitingSettingDto(d.Resolve(waiting.Value, state), waiting.TakesEffectAtUtc) : null,
            d.FixedWordsFor?.Invoke(state));
    }
}
