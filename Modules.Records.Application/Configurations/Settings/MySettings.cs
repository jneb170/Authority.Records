using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// The reader of experience settings (roadmap 3.11, D3 and D20): how the product looks and starts for a person, never what
/// is recorded, required or allowed. It refuses a rule setting, as <see cref="AgencySettings"/> refuses an experience one,
/// and no validator, permission check or record handler takes it (D19, held by <c>SettingsTableAccessTests</c>).
/// <para>
/// The person's own value (<see cref="ReadMineAsync"/> alone reads it), else the agency's, else its region's, else the
/// product's. A region's locked value stops every value below it, and a person's own shortcut gives way where another action
/// already has its keys (D25). A role's values join in PR 10.
/// </para>
/// </summary>
public sealed class MySettings
{
    private readonly AgencySettings _layers;

    /// <summary>The person's own rows, by key; empty where the settings were read with no user.</summary>
    private readonly IReadOnlyDictionary<string, string> _own;

    /// <summary>The person's own shortcuts another action already has the keys of, each with that action's setting.</summary>
    private readonly Lazy<IReadOnlyDictionary<string, SettingDefinition>> _keysTaken;

    private MySettings(AgencySettings layers, IReadOnlyDictionary<string, string> own)
    {
        _layers = layers;
        _own = own;
        _keysTaken = new(() => AgencyShortcuts.OwnKeysTaken(this));
    }

    /// <summary>
    /// The signed-in person's, their own values included, in the agency they are working in (D20, D25). Somebody who works in
    /// none has their region's and their own; a Super user, who has no region either, the product's and their own (D23).
    /// </summary>
    /// <param name="read">That agency's settings where the caller has read them already; null reads them.</param>
    public static async Task<MySettings> ReadMineAsync(
        IApplicationDbContext db, ITenantProvider tenant, CancellationToken cancellationToken, AgencySettings? read = null)
    {
        var (_, agencyId, _) = AuditActor.Of(tenant);
        var region = RegionOf(tenant);
        var layers = read ?? (region is null ? AgencySettings.From([]) : await AgencySettings.ReadAsync(db, agencyId ?? Guid.Empty, cancellationToken));
        var own = await OwnRows(db, region, tenant.GetUserId()).AsNoTracking()
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
        return new MySettings(layers, own);
    }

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

    /// <summary>For tests and callers that hold the person's own rows already.</summary>
    public static MySettings Over(AgencySettings settings, IReadOnlyDictionary<string, string> own) => new(settings, own);

    private static readonly Dictionary<string, string> NoneOfTheirOwn = [];

    /// <summary>
    /// The experience settings of the agency and of the signed-in user's region, with no person's own. With no agency
    /// (<see cref="Guid.Empty"/>) the region's still apply.
    /// </summary>
    public static async Task<MySettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        new(await AgencySettings.ReadAsync(db, agencyId, cancellationToken), NoneOfTheirOwn);

    /// <summary>For a caller that has read the agency's settings already: the same rows, with no second read and no person's own.</summary>
    public static MySettings Over(AgencySettings settings) => new(settings, NoneOfTheirOwn);

    /// <summary>The value in use.</summary>
    public string? Effective(string key) => InUse(key).Value;

    /// <summary>The value in use and the layer it came from.</summary>
    public SettingInUse InUse(string key) => InUse(SettingsCatalog.Get(key));

    internal SettingInUse InUse(SettingDefinition definition)
    {
        var without = WithoutOwn(definition);
        return LockedBy(definition) is null && Own(definition) is { } own && KeysTakenBy(definition) is null
            ? new SettingInUse(own, SettingSource.User)
            : without;
    }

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
        return new MySettings(_layers, own);
    }

    /// <summary>The layer whose lock stops a person's own value (D20), or null when none does. So far only a region can lock.</summary>
    internal SettingSource? LockedBy(SettingDefinition definition) => IsLocked(definition) ? SettingSource.Region : null;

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

        var agency = Taken(definition, _layers.Row(definition)?.Value);
        var region = _layers.Region(definition);
        if (Taken(definition, region?.Value) is { } regions && (region!.Locked || agency is null))
            return new SettingInUse(regions, SettingSource.Region);
        return agency is not null
            ? new SettingInUse(agency, SettingSource.Agency)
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
