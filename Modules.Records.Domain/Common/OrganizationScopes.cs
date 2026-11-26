namespace Modules.Records.Domain.Common;

/// <summary>The values of <see cref="ConfigurationKeys.OrganizationScope"/> (roadmap 1.3).</summary>
public static class OrganizationScopes
{
    /// <summary>Unit and division scope behave as agency scope: the default, and a small agency's choice.</summary>
    public const string AgencyWide = "AgencyWide";

    /// <summary>Unit and division scope cover the records owned by the user's units.</summary>
    public const string Units = "Units";

    public static readonly IReadOnlyList<string> All = [AgencyWide, Units];

    /// <summary>The stored value, or the default for an unset or unknown one.</summary>
    public static string FromConfigValue(string? value)
        => All.FirstOrDefault(v => string.Equals(v, value?.Trim(), StringComparison.Ordinal)) ?? AgencyWide;

    /// <summary>True when unit and division scope follow the structure.</summary>
    public static bool FollowsUnits(string? value) => FromConfigValue(value) == Units;
}
