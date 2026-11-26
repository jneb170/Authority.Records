using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Matching;

/// <summary>
/// What the property matcher compares (roadmap 1.10, D8): normalised numbers and codes only.
/// </summary>
public sealed record PropertyMatchProfile
{
    public string? PropertyDescriptionCode { get; init; }
    public bool IsIdentifiable { get; init; } = true;

    /// <summary>Normalised make text (<see cref="PropertyNumbers.NormalizeMake"/>).</summary>
    public string? Make { get; init; }

    /// <summary>NCIC gun make code, when the item is a firearm.</summary>
    public string? GunMakeCode { get; init; }

    /// <summary>Normalised serial; null unless the serial state is Known.</summary>
    public string? SerialNumber { get; init; }

    /// <summary>Normalised owner-applied number.</summary>
    public string? OwnerAppliedNumber { get; init; }
}

/// <summary>
/// The fixed catalogue of property match evidence, from section 6.2 of the master indices
/// specification. Descriptions never contain the compared values, so a candidate list can be
/// shown, logged or audited without a serial number in it.
/// </summary>
public static class PropertyMatchEvidence
{
    public static readonly MatchEvidence SameSerialAndMake =
        new("SERIAL_AND_MAKE", MatchStrength.VeryStrong, 80, "Same serial number and the same make");
    public static readonly MatchEvidence SameSerial =
        new("SERIAL", MatchStrength.Strong, 60, "Same serial number; the make cannot be compared");
    public static readonly MatchEvidence SameOwnerAppliedNumber =
        new("OWNER_APPLIED_NUMBER", MatchStrength.Strong, 60, "Same owner-applied number");
    public static readonly MatchEvidence SerialLookAlike =
        new("SERIAL_LOOK_ALIKE", MatchStrength.Moderate, 35,
            "Serial numbers that differ only in characters often misread, such as the letter O and the digit zero");
    public static readonly MatchEvidence SameSerialDifferentMake =
        new("SERIAL_DIFFERENT_MAKE", MatchStrength.Supporting, 15,
            "Same serial number but a different gun make code; manufacturers reuse serial numbers");
    public static readonly MatchEvidence DifferentCategory =
        new("DIFFERENT_CATEGORY", MatchStrength.Conflict, -30, "Different property description");

    public static IReadOnlyList<MatchEvidence> All { get; } =
    [
        SameSerialAndMake, SameSerial, SameOwnerAppliedNumber, SerialLookAlike, SameSerialDifferentMake, DifferentCategory
    ];
}

/// <summary>The outcome of comparing a probe with one candidate item.</summary>
public sealed record PropertyMatchResult(int Score, MatchStrength Strength, IReadOnlyList<MatchEvidence> Evidence)
{
    public static PropertyMatchResult None { get; } = new(0, MatchStrength.Conflict, []);

    public bool IsCandidate => Score > 0 && Evidence.Any(e => e.Points > 0);
}

/// <summary>
/// Scores how likely an existing item is to be the item being entered. Pure and deterministic,
/// like <see cref="NameMatcher"/>. It never merges or links: it ranks candidates for a person to
/// weigh. Fixed rules (not settings, since no agency wants them otherwise): numbers shorter than
/// <see cref="PropertyNumbers.MinimumMatchLength"/> never match, a serial of None or Unknown
/// never matches, description alone never matches, and items that cannot be told apart are never
/// compared. Makes typed as text never count against a match ("APPLE" and "APPLE INC"); only two
/// different gun make codes do.
/// </summary>
public static class PropertyMatcher
{
    public static PropertyMatchResult Compare(PropertyMatchProfile probe, PropertyMatchProfile candidate)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(candidate);
        if (!probe.IsIdentifiable || !candidate.IsIdentifiable)
            return PropertyMatchResult.None;

        var evidence = new List<MatchEvidence>();

        if (PropertyNumbers.IsMatchable(probe.SerialNumber) && PropertyNumbers.IsMatchable(candidate.SerialNumber))
        {
            if (string.Equals(probe.SerialNumber, candidate.SerialNumber, StringComparison.Ordinal))
                evidence.Add(SerialEvidence(probe, candidate));
            else if (string.Equals(PropertyNumbers.LookAlikeKey(probe.SerialNumber),
                         PropertyNumbers.LookAlikeKey(candidate.SerialNumber), StringComparison.Ordinal))
                evidence.Add(PropertyMatchEvidence.SerialLookAlike);
        }

        if (PropertyNumbers.IsMatchable(probe.OwnerAppliedNumber)
            && string.Equals(probe.OwnerAppliedNumber, candidate.OwnerAppliedNumber, StringComparison.Ordinal))
            evidence.Add(PropertyMatchEvidence.SameOwnerAppliedNumber);

        if (evidence.Count == 0)
            return PropertyMatchResult.None;

        if (probe.PropertyDescriptionCode is not null && candidate.PropertyDescriptionCode is not null
            && !string.Equals(probe.PropertyDescriptionCode, candidate.PropertyDescriptionCode, StringComparison.Ordinal))
            evidence.Add(PropertyMatchEvidence.DifferentCategory);

        var ordered = evidence.OrderByDescending(e => e.Strength).ToList();
        var score = Math.Clamp(ordered.Sum(e => e.Points), 0, 100);
        var strength = ordered.Where(e => e.Points > 0).Max(e => e.Strength);
        return new PropertyMatchResult(score, strength, ordered);
    }

    private static MatchEvidence SerialEvidence(PropertyMatchProfile probe, PropertyMatchProfile candidate)
    {
        if (probe.GunMakeCode is not null && candidate.GunMakeCode is not null)
            return string.Equals(probe.GunMakeCode, candidate.GunMakeCode, StringComparison.Ordinal)
                ? PropertyMatchEvidence.SameSerialAndMake
                : PropertyMatchEvidence.SameSerialDifferentMake;

        return probe.Make is not null && string.Equals(probe.Make, candidate.Make, StringComparison.Ordinal)
            ? PropertyMatchEvidence.SameSerialAndMake
            : PropertyMatchEvidence.SameSerial;
    }
}
