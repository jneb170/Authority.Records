namespace Modules.Records.Domain.Common;

/// <summary>
/// Values for <see cref="ConfigurationKeys.LocationDuplicateOnCreate"/> (roadmap 1.12, D12). There is no mode that blocks: a duplicate
/// location costs a search, not a wrong identity.
/// </summary>
public static class LocationDuplicateOnCreateModes
{
    /// <summary>Save the location; its matches are only shown beside the form.</summary>
    public const string Advise = "Advise";

    /// <summary>Save only once the user has said that each strong match is a different place. The default.</summary>
    public const string Confirm = "Confirm";

    public const string Default = Confirm;

    public static readonly IReadOnlyList<string> All = [Advise, Confirm];

    /// <summary>The mode an agency's stored value means; unset or unknown is the default.</summary>
    public static string Resolve(string? value) =>
        All.FirstOrDefault(m => string.Equals(m, value?.Trim(), StringComparison.Ordinal)) ?? Default;
}
