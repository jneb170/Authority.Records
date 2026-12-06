using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>
/// The hot-spot layer's settings (roadmap 2.8), read the one way the catalog's <c>Resolve</c> and the handler share: a
/// whole number inside the setting's range, otherwise the default. A stored value below the minimum count's floor is never
/// used, so a hand-edited row cannot make a square point at one or two records.
/// </summary>
public static class HotSpotSettings
{
    public static int CellMeters(string? stored) =>
        Whole(stored, ConfigurationKeys.MinHotSpotCellMeters, ConfigurationKeys.MaxHotSpotCellMeters, ConfigurationKeys.DefaultHotSpotCellMeters);

    public static int WindowDays(string? stored) =>
        Whole(stored, ConfigurationKeys.MinHotSpotWindowDays, ConfigurationKeys.MaxHotSpotWindowDays, ConfigurationKeys.DefaultHotSpotWindowDays);

    /// <summary>
    /// A value above the range is the largest allowed, never the default: a disclosure floor is not made looser by a stored
    /// value that asks for more than the range holds. A value below the floor, or no number, is the default.
    /// </summary>
    public static int MinimumCount(string? stored) =>
        System.Numerics.BigInteger.TryParse(stored?.Trim(), out var value) && value > ConfigurationKeys.MaxHotSpotMinimumCount
            ? ConfigurationKeys.MaxHotSpotMinimumCount
            : Whole(stored, ConfigurationKeys.MinHotSpotMinimumCount, ConfigurationKeys.MaxHotSpotMinimumCount, ConfigurationKeys.DefaultHotSpotMinimumCount);

    public static (int CellMeters, int WindowDays, int MinimumCount) Read(AgencySettings settings) => (
        CellMeters(settings.StoredValue(ConfigurationKeys.HotSpotCellMeters)),
        WindowDays(settings.StoredValue(ConfigurationKeys.HotSpotWindowDays)),
        MinimumCount(settings.StoredValue(ConfigurationKeys.HotSpotMinimumCount)));

    private static int Whole(string? stored, int min, int max, int fallback) =>
        int.TryParse(stored?.Trim(), out var value) && value >= min && value <= max ? value : fallback;
}
