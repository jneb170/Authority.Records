using Modules.Records.Application.Configurations.Validators;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// What an agency has of a setting of either kind, with no user (roadmap 3.11, D3): a rule through <see cref="AgencySettings"/>,
/// an experience setting through <see cref="MySettings"/> down to the agency. For what carries or compares an agency's whole
/// configuration: its export, an import and the setup of a new agency. Never for a value to act on, whose reader says which
/// kind it is.
/// </summary>
/// <param name="context">
/// What the agency's own rules are judged by. An import gives the state the agency will be in, which may not be the state
/// <paramref name="settings"/> was read with.
/// </param>
internal sealed class AgencyLayers(AgencySettings settings, SettingContext context)
{
    private readonly MySettings _mine = MySettings.Over(settings);

    /// <summary>The value in use and the layer it came from.</summary>
    public SettingInUse InUse(SettingDefinition definition) =>
        Experience(definition) ? _mine.InUse(definition) : settings.InUse(definition, context);

    /// <summary>What the agency has without a value of its own: its region's, its state's or the product's.</summary>
    public SettingInUse Inherited(SettingDefinition definition) =>
        Experience(definition) ? _mine.Inherited(definition) : settings.Inherited(definition, context);

    /// <summary>Whether a value of the agency's own is kept and not used, because its region locked the setting (D7, D8).</summary>
    public bool OwnIsLockedOut(SettingDefinition definition) =>
        Experience(definition) ? _mine.OwnLockedOut(definition) is not null : settings.OwnIsLockedOut(definition, context);

    /// <summary>
    /// Why the region's lock would keep <paramref name="value"/>, which the rules accept, out of use as the agency's own; null
    /// when it would be used.
    /// </summary>
    public string? LockRefusal(SettingDefinition definition, string value) =>
        !Experience(definition) ? settings.LockRefusal(definition, value, context)
        : _mine.IsLocked(definition) ? SettingWrites.LockRefusal(definition, _mine.Inherited(definition).Value)
        : null;

    /// <summary>What the region's lock on the setting means for this agency; none where there is no lock or it does not count here.</summary>
    public RegionLock LockOn(SettingDefinition definition) =>
        !Experience(definition) ? settings.LockOn(definition, context)
        : _mine.IsLocked(definition) ? definition.LockMeans
        : RegionLock.None;

    private static bool Experience(SettingDefinition definition) => definition.Purpose == SettingPurpose.Experience;
}
