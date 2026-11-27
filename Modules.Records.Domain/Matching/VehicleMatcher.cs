using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Matching;

/// <summary>A plate as the vehicle matcher compares it: normalised number, state code (null when unknown), current or ended.</summary>
public sealed record VehicleMatchPlate(string Number, string? StateCode, bool IsCurrent, string? PlateTypeCode = null);

/// <summary>
/// What the vehicle matcher compares (roadmap 1.9, D11): normalised numbers and codes only. Removed
/// plates are never in a profile.
/// </summary>
public sealed record VehicleMatchProfile
{
    public bool IsIdentified { get; init; } = true;

    /// <summary>Normalised VIN; null unless the VIN state is Known.</summary>
    public string? Vin { get; init; }

    public IReadOnlyList<VehicleMatchPlate> Plates { get; init; } = [];

    /// <summary>Normalised owner-applied number.</summary>
    public string? OwnerAppliedNumber { get; init; }

    /// <summary>NCIC VMA code.</summary>
    public string? MakeCode { get; init; }

    public int? ModelYear { get; init; }
}

/// <summary>
/// The fixed catalogue of vehicle match evidence, from section 5.2 of the master indices
/// specification. Descriptions never contain the compared values, so a candidate list can be
/// shown, logged or audited without a VIN or plate in it.
/// </summary>
public static class VehicleMatchEvidence
{
    public static readonly MatchEvidence SameVin =
        new("VIN", MatchStrength.Definitive, 95, "Same VIN, a conforming VIN that passes its check digit");
    public static readonly MatchEvidence SameVinUnchecked =
        new("VIN_UNCHECKED", MatchStrength.VeryStrong, 80, "Same VIN, which does not pass the checks for a standard VIN");
    public static readonly MatchEvidence SameVinShort =
        new("VIN_SHORT", MatchStrength.Moderate, 35, "Same short VIN; older serial numbers repeat across makes");
    public static readonly MatchEvidence VinLookAlike =
        new("VIN_LOOK_ALIKE", MatchStrength.Moderate, 35,
            "VINs that differ only in characters often misread, such as the letter S and the digit five");
    public static readonly MatchEvidence SamePlateCurrent =
        new("PLATE_CURRENT", MatchStrength.Strong, 60, "Same plate and state, current on this vehicle");
    public static readonly MatchEvidence SamePlatePast =
        new("PLATE_PAST", MatchStrength.Moderate, 35, "Same plate and state, formerly on this vehicle");
    public static readonly MatchEvidence SamePlateNoState =
        new("PLATE_NO_STATE", MatchStrength.Supporting, 15, "Same plate number; the state is unknown on one side");
    public static readonly MatchEvidence SameDealerPlate =
        new("PLATE_DEALER", MatchStrength.Supporting, 15, "Same dealer plate, which moves between many vehicles");
    public static readonly MatchEvidence SameOwnerAppliedNumber =
        new("OWNER_APPLIED_NUMBER", MatchStrength.Strong, 60, "Same owner-applied number");
    public static readonly MatchEvidence DifferentVin =
        new("DIFFERENT_VIN", MatchStrength.Conflict, -60, "Different conforming VINs");
    public static readonly MatchEvidence DifferentMake =
        new("DIFFERENT_MAKE", MatchStrength.Conflict, -30, "Different make");
    public static readonly MatchEvidence DifferentYear =
        new("DIFFERENT_YEAR", MatchStrength.Conflict, -20, "Model years more than one apart");

    public static IReadOnlyList<MatchEvidence> All { get; } =
    [
        SameVin, SameVinUnchecked, SameVinShort, VinLookAlike, SamePlateCurrent, SamePlatePast, SamePlateNoState, SameDealerPlate,
        SameOwnerAppliedNumber, DifferentVin, DifferentMake, DifferentYear
    ];
}

/// <summary>The outcome of comparing a probe with one candidate vehicle.</summary>
public sealed record VehicleMatchResult(int Score, MatchStrength Strength, IReadOnlyList<MatchEvidence> Evidence)
{
    public static VehicleMatchResult None { get; } = new(0, MatchStrength.Conflict, []);

    /// <summary>
    /// Worth showing: some evidence for the match, and either a score above nothing or something saying it is another
    /// vehicle (a different VIN, make or year), which makes it a cross-reference: a plate moved, or one entry is wrong, and
    /// the user should see where else the plate is (D4). See <see cref="VehicleMatcher"/>.
    /// </summary>
    public bool IsCandidate =>
        Evidence.Any(e => e.Points > 0) && (Score > 0 || Evidence.Any(e => e.Strength == MatchStrength.Conflict));
}

/// <summary>
/// Scores how likely an existing vehicle is to be the vehicle being entered. Pure and deterministic,
/// like <see cref="PropertyMatcher"/>. It never merges or links. Fixed rules (no agency wants them
/// otherwise): unidentified vehicles are never compared, plates and owner-applied numbers shorter than
/// <see cref="VehicleNumbers.MinimumPlateMatchLength"/> never match, year, make, model and colour
/// never match on their own (they only count against a match), and a vehicle whose conforming VIN differs
/// is only ever a cross-reference.
/// </summary>
public static class VehicleMatcher
{
    public static VehicleMatchResult Compare(VehicleMatchProfile probe, VehicleMatchProfile candidate)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(candidate);
        if (!probe.IsIdentified || !candidate.IsIdentified)
            return VehicleMatchResult.None;

        var evidence = new List<MatchEvidence>();
        AddVinEvidence(probe.Vin, candidate.Vin, evidence);
        AddPlateEvidence(probe.Plates, candidate.Plates, evidence);

        if (IsMatchable(probe.OwnerAppliedNumber)
            && string.Equals(probe.OwnerAppliedNumber, candidate.OwnerAppliedNumber, StringComparison.Ordinal))
            evidence.Add(VehicleMatchEvidence.SameOwnerAppliedNumber);

        if (!evidence.Any(e => e.Points > 0))
            return VehicleMatchResult.None;

        if (MakesDiffer(probe.MakeCode, candidate.MakeCode))
            evidence.Add(VehicleMatchEvidence.DifferentMake);
        if (YearsDiffer(probe.ModelYear, candidate.ModelYear))
            evidence.Add(VehicleMatchEvidence.DifferentYear);

        var ordered = evidence.OrderByDescending(e => e.Strength).ToList();
        var score = Math.Clamp(ordered.Sum(e => e.Points), 0, 100);
        var strength = ordered.Where(e => e.Points > 0).Max(e => e.Strength);

        // Two different conforming VINs are two vehicles. A plate or owner-applied number they share (a plate moved to
        // a new car, or a keying error) is still shown, so the user can end the plate on the other vehicle (D4), but as
        // a cross-reference: at most supporting, it never stops a save as a possible duplicate (D10).
        // So is any match whose conflicts cancel its evidence out: listed, never gating.
        if (evidence.Contains(VehicleMatchEvidence.DifferentVin) || score == 0)
            strength = MatchStrength.Supporting;
        return new VehicleMatchResult(score, strength, ordered);
    }

    private static void AddVinEvidence(string? probe, string? candidate, List<MatchEvidence> evidence)
    {
        if (string.IsNullOrEmpty(probe) || string.IsNullOrEmpty(candidate))
            return;

        if (string.Equals(probe, candidate, StringComparison.Ordinal))
        {
            evidence.Add(VehicleNumbers.IsConforming(probe) ? VehicleMatchEvidence.SameVin
                : probe.Length >= UncheckedVinMinLength ? VehicleMatchEvidence.SameVinUnchecked
                : VehicleMatchEvidence.SameVinShort);
            return;
        }

        if (probe.Length == candidate.Length && probe.Length >= UncheckedVinMinLength
            && string.Equals(VehicleNumbers.LookAlikeKey(probe), VehicleNumbers.LookAlikeKey(candidate), StringComparison.Ordinal))
        {
            evidence.Add(VehicleMatchEvidence.VinLookAlike);
            return;
        }

        if (VehicleNumbers.IsConforming(probe) && VehicleNumbers.IsConforming(candidate))
            evidence.Add(VehicleMatchEvidence.DifferentVin);
    }

    /// <summary>The single strongest plate evidence: a current plate beats a past one, which beats one with no state.</summary>
    private static void AddPlateEvidence(
        IReadOnlyList<VehicleMatchPlate> probe, IReadOnlyList<VehicleMatchPlate> candidate, List<MatchEvidence> evidence)
    {
        MatchEvidence? best = null;
        foreach (var p in probe.Where(p => IsMatchable(p.Number)))
        {
            foreach (var c in candidate.Where(c => string.Equals(c.Number, p.Number, StringComparison.Ordinal)))
            {
                // Numbers repeat across plate types; two different known types are two plates.
                if (p.PlateTypeCode is not null && c.PlateTypeCode is not null
                    && !string.Equals(p.PlateTypeCode, c.PlateTypeCode, StringComparison.Ordinal))
                    continue;

                // Two known, different states are two plates, a dealer plate included.
                var stateKnown = p.StateCode is not null && c.StateCode is not null;
                if (stateKnown && !string.Equals(p.StateCode, c.StateCode, StringComparison.Ordinal))
                    continue;

                var found = IsDealer(p) || IsDealer(c)
                    ? VehicleMatchEvidence.SameDealerPlate
                    : !stateKnown
                    ? VehicleMatchEvidence.SamePlateNoState
                    : c.IsCurrent ? VehicleMatchEvidence.SamePlateCurrent : VehicleMatchEvidence.SamePlatePast;
                if (best is null || found.Points > best.Points)
                    best = found;
            }
        }

        if (best is not null)
            evidence.Add(best);
    }

    /// <summary>Whether a make or model year says two vehicles are not the same one (the conflicts of the evidence table).</summary>
    public static bool Contradicts(string? makeA, int? yearA, string? makeB, int? yearB) =>
        MakesDiffer(makeA, makeB) || YearsDiffer(yearA, yearB);

    private static bool MakesDiffer(string? a, string? b) =>
        a is not null && b is not null && !string.Equals(a, b, StringComparison.Ordinal);

    private static bool YearsDiffer(int? a, int? b) => a is { } x && b is { } y && Math.Abs(x - y) > 1;

    /// <summary>VINs this long or longer that differ from a standard VIN are still specific enough to be very strong.</summary>
    public const int UncheckedVinMinLength = 11;

    /// <summary>NCIC LIT for a dealer plate.</summary>
    public const string DealerPlateType = "DL";

    private static bool IsDealer(VehicleMatchPlate plate) =>
        string.Equals(plate.PlateTypeCode, DealerPlateType, StringComparison.Ordinal);

    private static bool IsMatchable(string? normalized) =>
        normalized is not null && normalized.Length >= VehicleNumbers.MinimumPlateMatchLength;
}
