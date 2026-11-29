namespace Modules.Records.Domain.Common;

/// <summary>
/// The <c>VehicleStatus</c> values the two status settings may list (roadmap 1.9, D7 and D8): the standard
/// statuses of the picklist's defaults. A list names values, not picklist items, so it means the same after an
/// agency relabels an item; a value the agency's list does not hold is ignored.
/// </summary>
public static class VehicleStatusValues
{
    public const string Stolen = "Stolen";
    public const string Recovered = "Recovered";
    public const string Towed = "Towed";
    public const string Impounded = "Impounded";
    public const string Evidence = "Evidence";
    public const string Released = "Released";

    /// <summary>Nothing is listed.</summary>
    public const string None = "None";

    public static readonly IReadOnlyList<string> All = [Stolen, Recovered, Towed, Impounded, Evidence, Released];

    /// <summary>
    /// <see cref="ConfigurationKeys.VehicleStatusSupervised"/>'s default: a release ends an impound or an evidence hold
    /// and hands a vehicle back, so a supervisor records it (D8).
    /// </summary>
    public static readonly IReadOnlyList<string> SupervisedDefault = [Released];

    /// <summary><see cref="ConfigurationKeys.VehicleStatusNotice"/>'s default: another agency learns of no status (D7).</summary>
    public static readonly IReadOnlyList<string> NoticeDefault = [];

    /// <summary>Parses a comma-separated list of values, or <see cref="None"/>, matched without regard to case.</summary>
    public static bool TryParse(string? value, out IReadOnlyList<string> values, out string? error)
    {
        values = [];
        error = null;

        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            error = $"Give a comma-separated list of {string.Join(", ", All)}, or {None}.";
            return false;
        }

        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
            return true;

        var parsed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in trimmed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var known = All.FirstOrDefault(v => string.Equals(v, part, StringComparison.OrdinalIgnoreCase));
            if (known is null)
            {
                error = $"'{part}' is not a vehicle status. Use {string.Join(", ", All)}, or {None}.";
                return false;
            }
            parsed.Add(known);
        }

        values = All.Where(parsed.Contains).ToList();
        return true;
    }

    /// <summary>The agency's list, or <paramref name="fallback"/> when the value is unset or invalid.</summary>
    public static IReadOnlyList<string> FromSetting(string? value, IReadOnlyList<string> fallback) =>
        value is not null && TryParse(value, out var values, out _) ? values : fallback;

    /// <summary>The setting's canonical form of a list.</summary>
    public static string Join(IReadOnlyList<string> values) => values.Count == 0 ? None : string.Join(",", values);
}
