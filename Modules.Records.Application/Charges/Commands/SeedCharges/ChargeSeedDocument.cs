using System.Text.Json;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Charges.Commands.SeedCharges;

/// <summary>
/// Parsed contents of a charge catalog seed file (<c>Documents/charges.{state}.json</c>).
/// <see cref="State"/> is the state whose law the levels, classes and citation eligibility follow.
/// </summary>
internal sealed record ChargeSeedDocument(string? State, IReadOnlyList<ChargeSeedItem> Offenses)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static ChargeSeedDocument Parse(string json) =>
        JsonSerializer.Deserialize<ChargeSeedDocument>(json, Options)
        ?? throw new InvalidOperationException("Charge seed file is empty or invalid.");
}

/// <summary>
/// One seed catalog entry. <see cref="IsActive"/> false marks a retired entry: the seed keeps the row, inactive,
/// so records already linked to it still load, but pickers no longer offer it and it cannot be linked again.
/// A retired entry is never deleted from the file, or a re-seed could no longer find the row it retires.
/// <see cref="EffectiveFrom"/> and <see cref="EffectiveTo"/> ("2023-09-01") are the offense dates the row applies
/// to, as the statute that created or repealed the offense sets them; absent means always (roadmap 1.2, section 2A).
/// </summary>
internal sealed record ChargeSeedItem(
    string OffenseName,
    string UcrCategory,
    string NibrsGroup,
    string CrimeAgainst,
    string UcrCode,
    string ChargeLevel,
    string? StateClass,
    bool IsCitationEligible,
    string? StatuteCode = null,
    string? StatuteCitation = null,
    string? DpsOffenseCode = null,
    string? Level = null,
    bool IsActive = true,
    DateOnly? EffectiveFrom = null,
    DateOnly? EffectiveTo = null)
{
    /// <summary>
    /// The offense level. <see cref="Level"/>, a DPS level and degree code such as "F2" or "FS",
    /// is used when present, because <see cref="ChargeLevel"/> and <see cref="StateClass"/> cannot
    /// state a felony's degree; it must be a specific code and agree with <see cref="ChargeLevel"/> and,
    /// when set, <see cref="StateClass"/>. Without it, the level
    /// is read from <see cref="ChargeLevel"/> and <see cref="StateClass"/>.
    /// <para>
    /// Both are the Texas level vocabulary, so a seed for a state without it
    /// (<paramref name="texasLevels"/> false) may give only <see cref="ChargeLevel"/>, which records a
    /// felony or misdemeanor with the degree or class left to the statute.
    /// </para>
    /// </summary>
    public OffenseLevel ResolveLevel(bool texasLevels)
    {
        var name = OffenseName.Trim();
        if (!texasLevels)
        {
            if (!string.IsNullOrWhiteSpace(Level) || !string.IsNullOrWhiteSpace(StateClass))
                throw new InvalidOperationException(
                    $"Charge seed '{name}': \"level\" and \"stateClass\" are Texas offense levels and can only be used in a Texas seed.");
            return ChargeLevel?.Trim().ToUpperInvariant() switch
            {
                "FELONY" => OffenseLevel.FelonyUnspecified,
                "MISDEMEANOR" => OffenseLevel.MisdemeanorUnspecified,
                _ => throw new InvalidOperationException(
                    $"Charge seed '{name}': level '{ChargeLevel}' is not Felony or Misdemeanor."),
            };
        }

        if (string.IsNullOrWhiteSpace(Level))
            return OffenseLevels.FromLegacy(ChargeLevel, StateClass)
                ?? throw new InvalidOperationException(
                    $"Charge seed '{name}': level '{ChargeLevel}' / class '{StateClass}' is not a recognised level.");

        // The wildcard codes (F*, M*) say less than a seed row can, so only the specific codes are accepted.
        if (!OffenseLevels.TryFromDpsCode(Level, out var level) ||
            level is OffenseLevel.FelonyUnspecified or OffenseLevel.MisdemeanorUnspecified)
            throw new InvalidOperationException(
                $"Charge seed '{name}': level '{Level}' is not a specific DPS level code (FX, F1, F2, F3, FS, MA, MB or MC).");
        if (!string.Equals(level.ChargeLevelName(), ChargeLevel?.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Charge seed '{name}': level '{Level}' is a {level.ChargeLevelName().ToLowerInvariant()}, not a {ChargeLevel}.");
        var stateClass = string.IsNullOrWhiteSpace(StateClass) ? null : StateClass.Trim();
        if (stateClass is not null && !string.Equals(stateClass, level.StateClassName(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Charge seed '{name}': level '{Level}' ({level.Label()}) disagrees with class '{stateClass}'.");
        return level;
    }
}

/// <summary>
/// Seed catalog entries that were corrected after databases had already been seeded with them
/// (NIBRS Technical Specification 2025.0). Each entry records the values the stale row was seeded
/// with and the offense name and code of the corrected entry in the seed file. Charges are matched
/// on offense name and UCR code, so without this map a re-seed would insert the corrected entry
/// beside the stale row instead of fixing it.
/// </summary>
public static class ChargeCodeCorrections
{
    public sealed record Correction(
        string OldOffenseName,
        string OldUcrCode,
        string OldUcrCategory,
        string OldCrimeAgainst,
        string OffenseName,
        string UcrCode);

    public static readonly IReadOnlyList<Correction> All =
    [
        // 11A is "Rape"; "Forcible" was dropped from the definition.
        new("Forcible Rape", "11A", "Part I", "Person", "Rape", "11A"),
        // 23A is Pocket-picking only; generic larceny is 23H All Other Larceny.
        new("Larceny-Theft", "23A", "Part I", "Property", "Larceny-Theft", "23H"),
        // Value does not decide the NIBRS larceny type; larceny of any value is SRS Part I.
        new("Theft Under $100", "23A", "Part II", "Property", "Theft Under $100", "23H"),
        // 13C is Intimidation; Simple Assault is 13B.
        new("Simple Assault", "13C", "Part II", "Person", "Simple Assault", "13B"),
        // Texas Class A assault (bodily injury, no weapon or serious injury) is Simple Assault, not 13A.
        new("Assault Causing Bodily Injury", "13A", "Part II", "Person", "Assault Causing Bodily Injury", "13B"),
        // 90A Bad Checks was retired 2021-01-01.
        new("Bad Checks", "90A", "Part II", "Property", "Bad Checks", "90Z"),
        // 90E Drunkenness was retired 2021-01-01.
        new("Public Intoxication", "90E", "Part II", "Society", "Public Intoxication", "90Z"),
        // 90J Trespass of Real Property is a Crime Against Society.
        new("Criminal Trespass", "90J", "Part II", "Property", "Criminal Trespass", "90J"),
        // Texas UCR Offense Code Table maps Harassment, PC 42.07(c) (Class B), to 13C Intimidation.
        new("Harassment", "90Z", "Part II", "Person", "Harassment", "13C"),
        // The UCR Program does not collect traffic offenses (other than DUI, hit and run of a person and
        // vehicular manslaughter), so these carry no NIBRS code. The Texas table maps TRC 545.401(b)
        // Reckless Driving and TRC 521.025 to 999, not reportable.
        new("Reckless Driving", "90Z", "Part II", "Society", "Reckless Driving", ""),
        new("Driving Without License", "90Z", "Part II", "Society", "Driving Without License", ""),
        new("No Insurance (FMFR)", "90Z", "Part II", "Society", "No Insurance (FMFR)", ""),
    ];
}
