using System.Text.Json.Serialization;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// The layers that may hold a stored value of a setting (roadmap 3.11, D4). The product's base default and the state's
/// default are code (<see cref="SettingsCatalog"/>, <c>StateProfile</c>), so every setting has them and they are not
/// listed here. A setting declares <see cref="Agency"/> alone unless it says otherwise, and a save at a layer it does not
/// declare is refused (<see cref="SettingLayerRules.HeldByAgency"/>). This is not <see cref="SettingScope"/>, which says who
/// owns the value (an administrator, the application or the audit log's own command).
/// </summary>
[Flags]
public enum SettingLayers
{
    None = 0,

    /// <summary>The jurisdiction's rows in <c>JurisdictionSettings</c>: a default, and a lock, for every agency of it (D7, D8, D11).</summary>
    Region = 1,

    /// <summary>The agency's own rows in <c>AgencyConfigurations</c>.</summary>
    Agency = 2,

    /// <summary>A role of the agency (D20 to D22): experience settings only.</summary>
    Role = 4,

    /// <summary>The signed-in user (D25 to D28): experience settings only.</summary>
    User = 8,
}

/// <summary>
/// The two kinds of setting (roadmap 3.11, D3). A <see cref="Rule"/> changes what is recorded, required, allowed, numbered,
/// printed or sent, and is read through <see cref="AgencySettings"/>, which takes an agency and never a user. An
/// <see cref="Experience"/> setting changes only how the product looks and starts for a person, and is read through
/// <see cref="MySettings"/>, never through <see cref="AgencySettings"/>. So no handler, validator or permission check can
/// give two users of one agency a different answer because of a setting.
/// </summary>
public enum SettingPurpose
{
    Rule,
    Experience,
}

/// <summary>
/// Which way a whole-number setting bounded by law or by the CJIS Security Policy gets stricter (roadmap 3.11, D8): a
/// region may tighten it and never loosen it, and a region's lock on it is a limit, not a fixed value.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<Stricter>))]
public enum Stricter
{
    /// <summary>A smaller value is stricter: a session that locks sooner, a shorter deadline.</summary>
    Lower,

    /// <summary>A larger value is stricter: a longer password, an older adult age, more days kept.</summary>
    Higher,
}

/// <summary>
/// Where the value in use, an agency's or a person's, came from (roadmap 3.11, D6, D20 and D29), shown as "Set by" beside
/// it. A string in the API.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SettingSource>))]
public enum SettingSource
{
    /// <summary>The product's own default: no stored value is in use and the agency's state does not change it.</summary>
    Default,

    /// <summary>
    /// The agency's state: no stored value is in use, and the state's default, or the state's floor, makes the value differ
    /// from the product's default.
    /// </summary>
    State,

    /// <summary>The region's (the jurisdiction's) value, a default for its agencies or a locked one.</summary>
    Region,

    /// <summary>The agency's own stored value, as its reader takes it.</summary>
    Agency,

    /// <summary>
    /// The value the agency gave the person's highest-ranked role (D20 to D22): an experience setting only, read through
    /// <see cref="MySettings"/>.
    /// </summary>
    Role,

    /// <summary>The signed-in user's own (D20, D25): an experience setting only, read through <see cref="MySettings"/>.</summary>
    User,
}

/// <summary>A setting's value in use, for an agency or a person, and the layer it came from.</summary>
public sealed record SettingInUse(string? Value, SettingSource Source);

/// <summary>A region's value of a setting, as stored, and whether it stops an agency's own (roadmap 3.11, D7 and D11).</summary>
public sealed record RegionSetting(string Key, string Value, bool Locked = false);

/// <summary>
/// An agency's value of an experience setting for one of its roles, as stored, and whether it stops a person's own (roadmap
/// 3.11, D20 and D22).
/// </summary>
public sealed record RoleSetting(string Key, string Value, bool Locked = false);

/// <summary>
/// What a region's lock on a setting means for an agency's own value (roadmap 3.11, D7 and D8). A string in the API.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RegionLock>))]
public enum RegionLock
{
    /// <summary>No lock: the region's value, if it has one, is a default.</summary>
    None,

    /// <summary>The region's value is used, and no value of the agency's own.</summary>
    Fixed,

    /// <summary>
    /// The region's value is a limit, on a setting bounded by law or by the CJIS Security Policy: an agency's own value at
    /// least as strict stays in use, a looser one does not.
    /// </summary>
    Limit,
}
