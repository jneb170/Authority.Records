namespace Modules.Records.Domain.Common;

/// <summary>
/// The solvability factors: facts in the initial report that research found to predict whether
/// follow-up can identify an offender. Fixed codes, answered yes or no for a case; the label and
/// hint are what the form shows. The order is the order the form asks them in.
/// <para>
/// A factor answered "yes" is stored by its code; one answered "no" is simply absent from an
/// assessment. Codes are stored, so do not rename them.
/// </para>
/// </summary>
public static class SolvabilityFactors
{
    public const string WitnessExists       = "WitnessExists";
    public const string SuspectNamed        = "SuspectNamed";
    public const string SuspectLocated      = "SuspectLocated";
    public const string SuspectDescribed    = "SuspectDescribed";
    public const string SuspectIdentifiable = "SuspectIdentifiable";
    public const string SuspectVehicle      = "SuspectVehicle";
    public const string TraceableProperty   = "TraceableProperty";
    public const string ModusOperandi       = "ModusOperandi";
    public const string PhysicalEvidence    = "PhysicalEvidence";
    public const string LimitedOpportunity  = "LimitedOpportunity";

    public sealed record Factor(string Code, string Label, string Hint);

    public static readonly IReadOnlyList<Factor> All =
    [
        new(WitnessExists,       "A witness to the offense",            "Someone other than the victim saw or heard it."),
        new(SuspectNamed,        "Suspect named",                       "The victim or a witness knows who did it, or the suspect was arrested or cited."),
        new(SuspectLocated,      "Suspect can be located",              "An address, workplace or place the suspect is known to be."),
        new(SuspectDescribed,    "Suspect can be described",            "Enough description (sex, race, age, build, clothing, marks) to look for someone."),
        new(SuspectIdentifiable, "Suspect could be identified",         "The victim or a witness would recognise the suspect again."),
        new(SuspectVehicle,      "Suspect vehicle identified",          "A plate, or a description specific enough to find the vehicle."),
        new(TraceableProperty,   "Stolen property is traceable",        "Serial numbers, owner-applied numbers or unique marks."),
        new(ModusOperandi,       "Significant method of operation",     "A method distinctive enough to link this to other offenses."),
        new(PhysicalEvidence,    "Significant physical evidence",       "Prints, DNA, video or other evidence collected or available."),
        new(LimitedOpportunity,  "Limited number of possible offenders", "Only a few people had the access or opportunity."),
    ];

    public static bool IsKnown(string? code) => All.Any(f => f.Code == code);

    public static string Label(string code) => All.FirstOrDefault(f => f.Code == code)?.Label ?? code;

    /// <summary>
    /// Trims, drops duplicates and puts <paramref name="codes"/> in form order. Returns false with
    /// the first unknown code when one is not a factor.
    /// </summary>
    public static bool TryNormalize(IEnumerable<string>? codes, out IReadOnlyList<string> normalized, out string? unknown)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        unknown = null;
        foreach (var raw in codes ?? [])
        {
            var code = raw?.Trim();
            if (string.IsNullOrEmpty(code))
                continue;
            if (!IsKnown(code))
            {
                unknown = code;
                normalized = [];
                return false;
            }
            set.Add(code);
        }

        normalized = All.Where(f => set.Contains(f.Code)).Select(f => f.Code).ToList();
        return true;
    }

    /// <summary>Stored form: codes in form order, comma-separated. Empty string for "no factors".</summary>
    public static string Join(IEnumerable<string> codes) => string.Join(',', codes);

    /// <summary>The codes in a stored value. An empty or null value has none.</summary>
    public static IReadOnlyList<string> Split(string? stored) =>
        string.IsNullOrWhiteSpace(stored)
            ? []
            : stored.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// Optional weights for the solvability score, from the agency setting
/// <see cref="ConfigurationKeys.CaseSolvabilityWeights"/>. Without weights every factor counts
/// one. The score only sorts the screening queue and flags cases under the agency's threshold;
/// it never decides a case, which stays the screener's call.
/// </summary>
public sealed class SolvabilityWeights
{
    public const int MaxWeight = 100;

    private readonly IReadOnlyDictionary<string, int> _weights;

    private SolvabilityWeights(IReadOnlyDictionary<string, int> weights) => _weights = weights;

    /// <summary>Every factor counts one: the score is the number of factors present.</summary>
    public static SolvabilityWeights Unweighted { get; } = new(new Dictionary<string, int>());

    public bool IsWeighted => _weights.Count > 0;

    /// <summary>The weight of <paramref name="code"/>: its configured value, or 0 when weights are set but this factor has none.</summary>
    public int WeightOf(string code) => IsWeighted ? _weights.GetValueOrDefault(code) : 1;

    public int Score(IEnumerable<string> presentCodes) => presentCodes.Sum(WeightOf);

    /// <summary>The highest score an assessment can reach (every factor present).</summary>
    public int MaxScore => SolvabilityFactors.All.Sum(f => WeightOf(f.Code));

    /// <summary>
    /// Reads "SuspectNamed=5; WitnessExists=3, PhysicalEvidence=2" (commas or semicolons). Empty
    /// means unweighted. Returns false with a message for an unknown factor, a repeated factor or a
    /// weight that is not a whole number from 0 to <see cref="MaxWeight"/>.
    /// </summary>
    public static bool TryParse(string? value, out SolvabilityWeights weights, out string? error)
    {
        weights = Unweighted;
        error = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;

        var parsed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var part in value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || !SolvabilityFactors.IsKnown(pair[0]))
            {
                error = $"\"{part}\" is not FactorCode=weight with a known factor. Factors: {string.Join(", ", SolvabilityFactors.All.Select(f => f.Code))}.";
                return false;
            }
            if (!int.TryParse(pair[1], out var w) || w is < 0 or > MaxWeight)
            {
                error = $"The weight for {pair[0]} must be a whole number from 0 to {MaxWeight}.";
                return false;
            }
            if (!parsed.TryAdd(pair[0], w))
            {
                error = $"{pair[0]} is listed more than once.";
                return false;
            }
        }

        weights = new SolvabilityWeights(parsed);
        return true;
    }

    /// <summary>Like <see cref="TryParse"/>, but an invalid value falls back to unweighted.</summary>
    public static SolvabilityWeights FromConfigValue(string? value) =>
        TryParse(value, out var weights, out _) ? weights : Unweighted;
}

/// <summary>The screening decision on a case and the reasons a case is not assigned.</summary>
public static class CaseScreening
{
    /// <summary>Accepted for follow-up: the case waits for (or goes straight to) an investigator.</summary>
    public const string Accepted = "Accepted";

    /// <summary>Not assigned: the case is closed at intake with a reason.</summary>
    public const string Declined = "Declined";

    // ---- Reasons a case is not assigned ----
    public const string NoSolvabilityFactors   = "NoSolvabilityFactors";
    public const string VictimDeclines         = "VictimDeclines";
    public const string NonCriminal            = "NonCriminal";
    public const string HandledByPatrol        = "HandledByPatrol";
    public const string ReferredToOtherAgency  = "ReferredToOtherAgency";

    public static readonly IReadOnlyList<(string Code, string Label)> DeclineReasons =
    [
        (NoSolvabilityFactors,  "No workable solvability factors"),
        (VictimDeclines,        "Victim declines prosecution"),
        (NonCriminal,           "Civil or non-criminal matter"),
        (HandledByPatrol,       "Handled by patrol, no follow-up needed"),
        (ReferredToOtherAgency, "Referred to another agency"),
    ];

    public static bool IsDeclineReason(string? code) => DeclineReasons.Any(r => r.Code == code);

    public static string DeclineReasonLabel(string? code) =>
        DeclineReasons.FirstOrDefault(r => r.Code == code).Label ?? code ?? string.Empty;

    // ---- How the victim was told ----
    public static readonly IReadOnlyList<(string Code, string Label)> VictimNotificationMethods =
    [
        ("Letter",   "Letter"),
        ("Phone",    "Phone call"),
        ("Email",    "Email"),
        ("InPerson", "In person"),
    ];

    public static bool IsVictimNotificationMethod(string? code) => VictimNotificationMethods.Any(m => m.Code == code);

    public static string VictimNotificationLabel(string? code) =>
        VictimNotificationMethods.FirstOrDefault(m => m.Code == code).Label ?? code ?? string.Empty;
}
