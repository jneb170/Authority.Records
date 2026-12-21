using System.Text.Json.Serialization;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// The layers that may hold a stored value of a setting (roadmap 3.11, D4). The product's base default and the state's
/// default are code (<see cref="SettingsCatalog"/>, <c>StateProfile</c>), so every setting has them and they are not
/// listed here. A setting declares <see cref="Agency"/> alone unless it says otherwise; from PR 4a, when a setting first
/// declares another layer, a save at a layer it does not declare is refused. This is not <see cref="SettingScope"/>, which says who owns the value (an administrator, the
/// application or the audit log's own command).
/// </summary>
[Flags]
public enum SettingLayers
{
    None = 0,

    /// <summary>The jurisdiction: a default, and a lock, for every agency of it (D7, D8). No setting takes it before PR 5.</summary>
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
/// <see cref="Experience"/> setting changes only how the product looks and starts for a person, and is read through the
/// user's own reader (PR 8), never through <see cref="AgencySettings"/>. So no handler, validator or permission check can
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
public enum Stricter
{
    /// <summary>A smaller value is stricter: a session that locks sooner, a shorter deadline.</summary>
    Lower,

    /// <summary>A larger value is stricter: a longer password, an older adult age, more days kept.</summary>
    Higher,
}

/// <summary>
/// Where the value an agency uses came from (roadmap 3.11, D6 and D29), shown as "Set by" beside it. A string in the API.
/// <see cref="Region"/> is added with the region's table (PR 4a).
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

    /// <summary>The agency's own stored value, as its reader takes it.</summary>
    Agency,
}

/// <summary>A setting's value in use for an agency and the layer it came from.</summary>
public sealed record SettingInUse(string? Value, SettingSource Source);
