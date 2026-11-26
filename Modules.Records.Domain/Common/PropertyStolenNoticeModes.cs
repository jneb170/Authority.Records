namespace Modules.Records.Domain.Common;

/// <summary>Values for <see cref="ConfigurationKeys.PropertyStolenNotice"/> (roadmap 1.10, D10).</summary>
public static class PropertyStolenNoticeModes
{
    /// <summary>Other agencies learn nothing about this agency's reports. The default.</summary>
    public const string None = "None";

    /// <summary>
    /// Other agencies viewing the item see "reported stolen by" this agency's name while it holds a
    /// theft of the item with no recovery after it; never the report, its number, date, owner,
    /// value or remarks.
    /// </summary>
    public const string AgencyName = "AgencyName";

    public const string Default = None;

    public static readonly IReadOnlyList<string> All = [None, AgencyName];

    /// <summary>The mode an agency's stored value means; unset or unknown is the default.</summary>
    public static string Resolve(string? value) =>
        All.FirstOrDefault(m => string.Equals(m, value?.Trim(), StringComparison.Ordinal)) ?? Default;
}
