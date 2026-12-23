using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// The reader of experience settings (roadmap 3.11, D3 and D20): how the product looks and starts for a person, never what
/// is recorded, required or allowed. It refuses a rule setting, as <see cref="AgencySettings"/> refuses an experience one,
/// and no validator, permission check or record handler takes it (D19, held by <c>SettingsTableAccessTests</c>).
/// <para>
/// The person's own value, else the one their agency gave their role, else the agency's, else its region's, else the
/// product's; <see cref="ReadMineAsync"/> alone reads the first two. Somebody with several roles gets the settings of the
/// highest-ranked one (D21). A locked value stops every value below it, whichever layer locked it; one naming a screen the
/// person can't open is passed over for them, its lock with it; and a person's own shortcut gives way where another action
/// already has its keys (D25).
/// </para>
/// <para>
/// It says nothing about access: the roles and permissions are asked here, and nothing here is asked for a permission (D24).
/// </para>
/// </summary>
public sealed class MySettings
{
    private readonly AgencySettings _layers;

    /// <summary>What the agency gave the person's highest-ranked role, by key; empty where they have none, or were not asked for.</summary>
    private readonly IReadOnlyDictionary<string, RoleSetting> _role;

    /// <summary>The person's own rows, by key; empty where the settings were read with no user.</summary>
    private readonly IReadOnlyDictionary<string, string> _own;

    /// <summary>Whether the person holds a permission; null where the settings were read with no user, and then no value is passed over.</summary>
    private readonly Func<string, bool>? _holds;

    /// <summary>The person's own shortcuts another action already has the keys of, each with that action's setting.</summary>
    private readonly Lazy<IReadOnlyDictionary<string, SettingDefinition>> _keysTaken;

    private MySettings(
        AgencySettings layers, IReadOnlyDictionary<string, string>? own = null, IReadOnlyDictionary<string, RoleSetting>? role = null,
        Func<string, bool>? holds = null)
    {
        _layers = layers;
        _own = own ?? NoneOfTheirOwn;
        _role = role ?? NoneOfTheirRole;
        _holds = holds;
        _keysTaken = new(() => AgencyShortcuts.OwnKeysTaken(this));
    }

    /// <summary>
    /// The signed-in person's, their role's and their own values included, in the agency they are working in (D20, D25). Somebody
    /// who works in none has their region's and their own; a Super user, who has no region either, the product's and their own (D23).
    /// </summary>
    /// <param name="currentUser">Which roles they hold, as every permission check asks it, and which screens they can open.</param>
    /// <param name="roles">The agency's roles, for whose settings they get.</param>
    /// <param name="read">That agency's settings where the caller has read them already; null reads them.</param>
    public static async Task<MySettings> ReadMineAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles,
        CancellationToken cancellationToken, AgencySettings? read = null)
    {
        var (_, agencyId, _) = AuditActor.Of(tenant);
        var region = RegionOf(tenant);
        var layers = read ?? (region is null ? AgencySettings.From([]) : await AgencySettings.ReadAsync(db, agencyId ?? Guid.Empty, cancellationToken));
        var own = await OwnRows(db, region, tenant.GetUserId()).AsNoTracking()
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
        var role = region is not null && agencyId is { } agency && RoleOf(layers, agency, currentUser, roles) is { } highest
            ? await RoleRows(db, agency).Where(s => s.RoleName == highest).Select(s => new RoleSetting(s.Key, s.Value, s.Locked))
                .ToDictionaryAsync(s => s.Key, StringComparer.Ordinal, cancellationToken)
            : null;
        return new MySettings(layers, own, role, currentUser.HasPermission);
    }

    /// <summary>
    /// The highest-ranked of the active roles the person holds in the agency (D20, D21), by its key; null when they hold none.
    /// Its settings alone are used: where it has none of a setting the agency's applies, not a lower role's.
    /// </summary>
    private static string? RoleOf(AgencySettings layers, Guid agencyId, ICurrentUserContext currentUser, IAgencyRolePermissions roles) =>
        RoleOrder.Rank(OrderOf(layers), roles.ActiveRoles(agencyId)).FirstOrDefault(currentUser.IsInRole);

    /// <summary>The agency's order of its roles as it is used; null for the product's.</summary>
    internal static string? OrderOf(AgencySettings layers) => Over(layers).Effective(ConfigurationKeys.RoleOrder);

    /// <summary>
    /// The one place a role's value is read from its table: the rows of the agency's roles, a retired role's included, and none
    /// that was taken away.
    /// </summary>
    internal static IQueryable<AgencyRoleSetting> RoleRows(IApplicationDbContext db, Guid agencyId) =>
        db.AgencyRoleSettings.AsNoTracking().Where(s => s.AgencyId == agencyId);

    /// <summary>The signed-in person's region, or null for a Super user, who has none.</summary>
    internal static Guid? RegionOf(ITenantProvider tenant)
    {
        try
        {
            return tenant.GetJurisdictionId() is var region && region != Guid.Empty ? region : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The person's own rows, theirs alone. A Super user's are the rows of no region: the region's filter cannot run for them,
    /// since it asks the session for one.
    /// </summary>
    internal static IQueryable<UserSetting> OwnRows(IApplicationDbContext db, Guid? region, Guid userId) =>
        region is null
            ? db.UserSettings.IgnoreQueryFilters([QueryFilterNames.Jurisdiction]).Where(s => s.JurisdictionId == Guid.Empty && s.UserId == userId)
            : db.UserSettings.Where(s => s.UserId == userId);

    /// <summary>For tests and callers that hold the rows already: the person's own, their role's, and what they may open.</summary>
    public static MySettings Over(
        AgencySettings settings, IReadOnlyDictionary<string, string> own, IEnumerable<RoleSetting>? role = null, Func<string, bool>? holds = null) =>
        new(settings, own, role?.ToDictionary(s => s.Key, StringComparer.Ordinal), holds);

    /// <summary>
    /// What the people of one role have with nothing of their own (D3): the chain down to the role, for the request that sets its
    /// values and the screen that shows them. There is no person to ask what they may open, so <paramref name="holds"/> answers for
    /// somebody with this role and no other.
    /// </summary>
    internal static MySettings OverRole(AgencySettings settings, IEnumerable<RoleSetting> role, Func<string, bool> holds) =>
        new(settings, role: role.ToDictionary(s => s.Key, StringComparer.Ordinal), holds: holds);

    private static readonly Dictionary<string, string> NoneOfTheirOwn = [];
    private static readonly Dictionary<string, RoleSetting> NoneOfTheirRole = [];

    /// <summary>
    /// The experience settings of the agency and of the signed-in user's region, with no person's own. With no agency
    /// (<see cref="Guid.Empty"/>) the region's still apply.
    /// </summary>
    public static async Task<MySettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        new(await AgencySettings.ReadAsync(db, agencyId, cancellationToken));

    /// <summary>For a caller that has read the agency's settings already: the same rows, with no second read and no person's own.</summary>
    public static MySettings Over(AgencySettings settings) => new(settings);

    /// <summary>The value in use.</summary>
    public string? Effective(string key) => InUse(key).Value;

    /// <summary>The value in use and the layer it came from.</summary>
    public SettingInUse InUse(string key) => InUse(SettingsCatalog.Get(key));

    internal SettingInUse InUse(SettingDefinition definition)
    {
        var without = WithoutOwn(definition);
        return LockedBy(definition) is null && Own(definition) is { } own && CanOpen(definition, own) && KeysTakenBy(definition) is null
            ? new SettingInUse(own, SettingSource.User)
            : without;
    }

    /// <summary>
    /// Whether the person can open the screen the value names (D20); true for a value that names none, and where the settings were
    /// read with no user to ask about.
    /// </summary>
    internal bool CanOpen(SettingDefinition definition, string value) => _holds is null || definition.CanOpen(value, _holds);

    /// <summary>
    /// The setting of the action that already has the keys of the person's own shortcut, which is then not used here (D25): theirs
    /// is one for every agency, and each agency has keys of its own. Null for any other setting, and where it is used.
    /// </summary>
    internal SettingDefinition? KeysTakenBy(SettingDefinition definition) =>
        definition.Kind == SettingKind.KeyCombination ? _keysTaken.Value.GetValueOrDefault(definition.Key) : null;

    /// <summary>The same layers with these values of the person's own instead of theirs: null for a key they would no longer have.</summary>
    internal MySettings WithOwn(IReadOnlyDictionary<string, string?> changes)
    {
        var own = new Dictionary<string, string>(_own, StringComparer.Ordinal);
        foreach (var (key, value) in changes)
            if (value is null)
                own.Remove(key);
            else
                own[key] = value;
        return new MySettings(_layers, own, _role, _holds);
    }

    /// <summary>The layer whose lock stops a person's own value (D20): the highest that locked one, or null when none did.</summary>
    internal SettingSource? LockedBy(SettingDefinition definition) => Above(definition).FirstOrDefault(v => v.Locked)?.Source;

    /// <summary>One layer's value of a setting, and whether it stops the layers below.</summary>
    private sealed record LayerValue(string Value, SettingSource Source, bool Locked);

    /// <summary>
    /// The values above the person's own, from the region down to their role: each as its reader takes it, and none that names a
    /// screen the person can't open.
    /// </summary>
    private IEnumerable<LayerValue> Above(SettingDefinition definition)
    {
        if (_layers.Region(definition) is { } region && Taken(definition, region.Value) is { } regions && CanOpen(definition, regions))
            yield return new LayerValue(regions, SettingSource.Region, region.Locked);
        if (_layers.Row(definition) is { } agency && Taken(definition, agency.Value) is { } agencys && CanOpen(definition, agencys))
            yield return new LayerValue(agencys, SettingSource.Agency, agency.Locked && SettingLayerRules.AgencyMayLock(definition));
        if (SettingLayerRules.HeldByRole(definition) && _role.GetValueOrDefault(definition.Key) is { } role
            && Taken(definition, role.Value) is { } roles && CanOpen(definition, roles))
            yield return new LayerValue(roles, SettingSource.Role, role.Locked && SettingLayerRules.RoleMayLock(definition));
    }

    /// <summary>The person's own value as it is stored, used here or not: a value the setting no longer has is none.</summary>
    internal string? Own(SettingDefinition definition) =>
        definition.Layers.HasFlag(SettingLayers.User) ? Taken(definition, _own.GetValueOrDefault(definition.Key)) : null;

    /// <summary>What the person would have with no value of their own, which taking theirs away goes back to.</summary>
    internal SettingInUse WithoutOwn(SettingDefinition definition)
    {
        if (definition.Purpose != SettingPurpose.Experience)
            throw new InvalidOperationException(
                $"\"{definition.Key}\" is a rule setting, the same for everyone in the agency: read it through {nameof(AgencySettings)}, " +
                "so that no rule depends on who asks (roadmap 3.11, D3).");

        // The lowest value, unless one above it is locked: that one stops every value below it (D7, D20).
        var above = Above(definition).ToList();
        return (above.FirstOrDefault(v => v.Locked) ?? above.LastOrDefault()) is { } used
            ? new SettingInUse(used.Value, used.Source)
            : new SettingInUse(definition.Default(_layers.State), definition.InheritedSource(_layers.State));
    }

    /// <summary>What the agency uses without a value of its own: its region's or the product's. What a reset goes back to.</summary>
    internal SettingInUse Inherited(SettingDefinition definition) =>
        Taken(definition, _layers.Region(definition)?.Value) is { } regions
            ? new SettingInUse(regions, SettingSource.Region)
            : new SettingInUse(definition.Default(_layers.State), definition.InheritedSource(_layers.State));

    /// <summary>Whether the region's lock stops a value of the agency's own (D7).</summary>
    internal bool IsLocked(SettingDefinition definition) =>
        _layers.Region(definition) is { Locked: true } region && Taken(definition, region.Value) is not null;

    /// <summary>
    /// Whether the agency locked its value against its roles and people (D20). Under the region's lock the agency's value is out of
    /// use, and its own lock with it.
    /// </summary>
    internal bool AgencyLocked(SettingDefinition definition) => LockedBy(definition) == SettingSource.Agency;

    /// <summary>The agency's own value while the region's lock keeps it out of use, to return with the lock's end (D7); null when there is none.</summary>
    internal string? OwnLockedOut(SettingDefinition definition) =>
        IsLocked(definition) ? Taken(definition, _layers.Row(definition)?.Value) : null;

    /// <summary>
    /// The stored value as the setting's reader takes it, or null when there is none or the default would replace it. A
    /// value stored before the setting had rules is still taken where its reader takes it (<see cref="SettingDefinition.ResolveWith"/>):
    /// a region's shortcut the rules would refuse today stays the shortcut its officers use.
    /// </summary>
    private string? Taken(SettingDefinition definition, string? stored)
    {
        if (stored is null)
            return null;
        var value = definition.Resolve(stored, _layers.State);
        return definition.Validate(stored) is null || !string.Equals(value, definition.Resolve(null, _layers.State), StringComparison.Ordinal)
            ? value
            : null;
    }
}
