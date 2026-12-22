using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// The reader of experience settings (roadmap 3.11, D3 and D20): how the product looks and starts for a person, never what
/// is recorded, required or allowed. It refuses a rule setting, as <see cref="AgencySettings"/> refuses an experience one,
/// and no validator, permission check or record handler takes it (D19, held by <c>SettingsTableAccessTests</c>).
/// <para>
/// So far it is the chain down to the agency, with no user: the agency's value, else its region's, else the product's. A
/// region's locked value stops the agency's. The user's own shortcuts are laid over it by their reader
/// (<c>MyHotkeysReader</c>) until the user's rows join the chain (PRs 8 and 9a), and a role's do in PR 10.
/// </para>
/// </summary>
public sealed class MySettings
{
    private readonly AgencySettings _layers;

    private MySettings(AgencySettings layers) => _layers = layers;

    /// <summary>
    /// The experience settings of the agency and of the signed-in user's region. With no agency (<see cref="Guid.Empty"/>)
    /// the region's still apply.
    /// </summary>
    public static async Task<MySettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        new(await AgencySettings.ReadAsync(db, agencyId, cancellationToken));

    /// <summary>For a caller that has read the agency's settings already: the same rows, with no second read.</summary>
    public static MySettings Over(AgencySettings settings) => new(settings);

    /// <summary>The value in use.</summary>
    public string? Effective(string key) => InUse(key).Value;

    /// <summary>The value in use and the layer it came from.</summary>
    public SettingInUse InUse(string key) => InUse(SettingsCatalog.Get(key));

    internal SettingInUse InUse(SettingDefinition definition)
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
