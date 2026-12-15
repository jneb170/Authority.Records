namespace Modules.Records.Domain.Common;

/// <summary>Values for <see cref="ConfigurationKeys.VehicleDuplicateMatch"/> (roadmap 1.9, D10), as for property.</summary>
public static class VehicleDuplicateMatchModes
{
    /// <summary>Create the vehicle and return the candidates.</summary>
    public const string Advise = "Advise";

    /// <summary>Create only once the user has reviewed the candidates shown. The default.</summary>
    public const string Confirm = "Confirm";

    /// <summary>As <see cref="Confirm"/>, and the user has to give a reason.</summary>
    public const string RequireReason = "RequireReason";

    public const string Default = Confirm;

    public static readonly IReadOnlyList<string> All = [Advise, Confirm, RequireReason];

    /// <summary>The mode an agency's stored value means; unset or unknown is the default.</summary>
    public static string Resolve(string? value) =>
        All.FirstOrDefault(m => string.Equals(m, value?.Trim(), StringComparison.Ordinal)) ?? Default;
}

/// <summary>
/// Values for <see cref="ConfigurationKeys.VehicleDuplicateVinMatch"/> (roadmap 1.9, D10): what creating a
/// vehicle does when its VIN is a conforming VIN that another vehicle in the jurisdiction already has.
/// </summary>
public static class VehicleDuplicateVinMatchModes
{
    /// <summary>Refuse, and offer the existing vehicle. The default.</summary>
    public const string Block = "Block";

    /// <summary>Allow it with a reason, which is audited.</summary>
    public const string RequireReason = "RequireReason";

    public const string Default = Block;

    public static readonly IReadOnlyList<string> All = [Block, RequireReason];

    public static string Resolve(string? value) =>
        All.FirstOrDefault(m => string.Equals(m, value?.Trim(), StringComparison.Ordinal)) ?? Default;
}


/// <summary>The values of <see cref="ConfigurationKeys.VehicleIndexFromCitations"/> (roadmap 1.9, D17).</summary>
public static class VehicleIndexFromCitationsModes
{
    /// <summary>The indexer links and makes vehicle records from issued citations. The default.</summary>
    public const string On = "On";

    /// <summary>The indexer marks the citations it reaches Off and makes nothing.</summary>
    public const string Off = "Off";

    public const string Default = On;

    public static readonly IReadOnlyList<string> All = [On, Off];

    public static string Resolve(string? value) =>
        All.FirstOrDefault(m => string.Equals(m, value?.Trim(), StringComparison.Ordinal)) ?? Default;
}
