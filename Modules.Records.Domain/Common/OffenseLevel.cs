namespace Modules.Records.Domain.Common;

/// <summary>
/// The level and degree of a Texas offense, as stated in the statute and in the DPS offense code
/// list ("L/D" column of the Appendix K spreadsheet). Stored by name, so do not rename members.
/// </summary>
public enum OffenseLevel
{
    CapitalFelony,
    FirstDegreeFelony,
    SecondDegreeFelony,
    ThirdDegreeFelony,
    StateJailFelony,

    /// <summary>Felony whose degree the DPS list does not fix ("F*"): read the statute or the enhancement.</summary>
    FelonyUnspecified,

    ClassAMisdemeanor,
    ClassBMisdemeanor,
    ClassCMisdemeanor,

    /// <summary>Misdemeanor whose class the DPS list does not fix ("M*"): read the statute.</summary>
    MisdemeanorUnspecified,
}

public static class OffenseLevels
{
    private static readonly (OffenseLevel Level, string DpsCode, string Label)[] Table =
    [
        (OffenseLevel.CapitalFelony, "FX", "Capital felony"),
        (OffenseLevel.FirstDegreeFelony, "F1", "Felony, 1st degree"),
        (OffenseLevel.SecondDegreeFelony, "F2", "Felony, 2nd degree"),
        (OffenseLevel.ThirdDegreeFelony, "F3", "Felony, 3rd degree"),
        (OffenseLevel.StateJailFelony, "FS", "State jail felony"),
        (OffenseLevel.FelonyUnspecified, "F*", "Felony, degree per statute"),
        (OffenseLevel.ClassAMisdemeanor, "MA", "Class A misdemeanor"),
        (OffenseLevel.ClassBMisdemeanor, "MB", "Class B misdemeanor"),
        (OffenseLevel.ClassCMisdemeanor, "MC", "Class C misdemeanor"),
        (OffenseLevel.MisdemeanorUnspecified, "M*", "Misdemeanor, class per statute"),
    ];

    public static IReadOnlyList<OffenseLevel> All { get; } = Table.Select(t => t.Level).ToArray();

    /// <summary>Maps a DPS "L/D" code (FX, F1, F2, F3, FS, F*, MA, MB, MC, M*) to a level.</summary>
    public static bool TryFromDpsCode(string? code, out OffenseLevel level)
    {
        var normalized = code?.Trim().ToUpperInvariant();
        foreach (var entry in Table)
        {
            if (entry.DpsCode == normalized)
            {
                level = entry.Level;
                return true;
            }
        }

        level = default;
        return false;
    }

    public static string ToDpsCode(this OffenseLevel level) => Find(level).DpsCode;

    public static string Label(this OffenseLevel level) => Find(level).Label;

    public static bool IsFelony(this OffenseLevel level) => level <= OffenseLevel.FelonyUnspecified;

    /// <summary>Class C misdemeanors are punishable by fine only (Penal Code 12.23).</summary>
    public static bool IsFineOnly(this OffenseLevel level) => level == OffenseLevel.ClassCMisdemeanor;

    /// <summary>The legacy <c>Charge.ChargeLevel</c> value: "Felony" or "Misdemeanor".</summary>
    public static string ChargeLevelName(this OffenseLevel level) => level.IsFelony() ? "Felony" : "Misdemeanor";

    /// <summary>The legacy <c>Charge.StateClass</c> value: "Class A", "Class B", "Class C" or null.</summary>
    public static string? StateClassName(this OffenseLevel level) => level switch
    {
        OffenseLevel.ClassAMisdemeanor => "Class A",
        OffenseLevel.ClassBMisdemeanor => "Class B",
        OffenseLevel.ClassCMisdemeanor => "Class C",
        _ => null,
    };

    /// <summary>
    /// Best-effort reading of the legacy free-text pair (<c>ChargeLevel</c>, <c>StateClass</c>),
    /// for catalog rows created before the level was recorded. Returns null when it cannot tell.
    /// </summary>
    public static OffenseLevel? FromLegacy(string? chargeLevel, string? stateClass)
    {
        var level = chargeLevel?.Trim();
        var cls = stateClass?.Trim();

        if (string.Equals(level, "Felony", StringComparison.OrdinalIgnoreCase))
            return OffenseLevel.FelonyUnspecified;

        if (!string.Equals(level, "Misdemeanor", StringComparison.OrdinalIgnoreCase))
            return null;

        return cls?.ToUpperInvariant() switch
        {
            "CLASS A" => OffenseLevel.ClassAMisdemeanor,
            "CLASS B" => OffenseLevel.ClassBMisdemeanor,
            "CLASS C" => OffenseLevel.ClassCMisdemeanor,
            null or "" => OffenseLevel.MisdemeanorUnspecified,
            _ => null,
        };
    }

    private static (OffenseLevel Level, string DpsCode, string Label) Find(OffenseLevel level)
    {
        foreach (var entry in Table)
            if (entry.Level == level)
                return entry;
        throw new ArgumentOutOfRangeException(nameof(level), level, "Unknown offense level.");
    }
}
