using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// One way the product knows to ask for a report (roadmap 4.13, entry by type, E1). A fixed list in code: a new pattern is a code
/// change with its own row in the specification. A pattern says nothing of what a report is, which stays what its offenses and
/// charges say; it is read by the entry page alone (E5).
/// </summary>
/// <param name="Name">The name it is stored by.</param>
/// <param name="Group">The group a type on it is in unless the agency moves it (<see cref="EntryTypeGroups"/>).</param>
/// <param name="OffenseCodes">The NIBRS offense codes the entry page may file for it; none for a pattern that is no crime.</param>
/// <param name="Kinds">The kinds the page asks to choose between, each with the code it files; none where the pattern has no kinds.</param>
/// <param name="Parts">The optional parts a type may have start open (<see cref="EntryParts"/>).</param>
public sealed record EntryPattern(
    string Name, string Group, IReadOnlyList<string> OffenseCodes, IReadOnlyList<EntryPatternKind> Kinds, IReadOnlyList<string> Parts)
{
    public bool FilesAnOffense => OffenseCodes.Count > 0;

    public EntryPatternKind? FindKind(string? code) =>
        Kinds.FirstOrDefault(k => string.Equals(k.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>One kind of a pattern (a kind of theft, of fraud, of assault): its stored code and the NIBRS offense code it files.</summary>
public sealed record EntryPatternKind(string Code, string OffenseCode);

/// <summary>The two groups of an agency's "What happened?" list (E1).</summary>
public static class EntryTypeGroups
{
    /// <summary>"What happened?"</summary>
    public const string Crime = "Crime";

    /// <summary>"No crime, but worth a report"</summary>
    public const string NoCrime = "NoCrime";

    public static readonly IReadOnlyList<string> All = [Crime, NoCrime];

    public static string? Find(string? value) =>
        All.FirstOrDefault(g => string.Equals(g, value?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>The optional parts of an entry page a type may have start open (E3). What each opens is the page's to say.</summary>
public static class EntryParts
{
    /// <summary>The vehicle something was taken from.</summary>
    public const string VictimVehicle = "VictimVehicle";
    public const string SuspectVehicle = "SuspectVehicle";
    public const string Witness = "Witness";

    /// <summary>Photographs and other files.</summary>
    public const string Files = "Files";
    public const string Evidence = "Evidence";
    public const string Arrest = "Arrest";

    /// <summary>The victim's choice of a pseudonym, where the product offers one.</summary>
    public const string Pseudonym = "Pseudonym";
}

/// <summary>The closed list of patterns (E1), in the order of the default list.</summary>
public static class EntryPatterns
{
    public const string Theft = "Theft";
    public const string VehicleBurglary = "VehicleBurglary";
    public const string Assault = "Assault";
    public const string Vandalism = "Vandalism";
    public const string Burglary = "Burglary";
    public const string StolenVehicle = "StolenVehicle";
    public const string DrugsOrWeapon = "DrugsOrWeapon";
    public const string Fraud = "Fraud";
    public const string MissingPerson = "MissingPerson";
    public const string FoundProperty = "FoundProperty";
    public const string WelfareCheck = "WelfareCheck";
    public const string Information = "Information";

    /// <summary>The longest name, for the columns that hold one.</summary>
    public const int NameMaxLength = 30;

    /// <summary>The longest code of a kind or name of a part.</summary>
    public const int KindMaxLength = 30;

    public static readonly IReadOnlyList<EntryPattern> All =
    [
        new(Theft, EntryTypeGroups.Crime, ["23A", "23B", "23C", "23D", "23E", "23F", "23G", "23H"],
        [
            new("Shoplifting", "23C"), new("FromBuilding", "23D"), new("FromVehicle", "23F"), new("VehiclePart", "23G"),
            new("FromPocket", "23A"), new("PurseSnatched", "23B"), new("CoinMachine", "23E"), new("Other", "23H"),
        ],
        [EntryParts.SuspectVehicle, EntryParts.Witness, EntryParts.Files, EntryParts.Evidence, EntryParts.Arrest]),

        // A theft from a motor vehicle, never a burglary (220), and no 290 for the broken window: which of the two by the items.
        new(VehicleBurglary, EntryTypeGroups.Crime, ["23F", "23G"], [],
            [EntryParts.VictimVehicle, EntryParts.SuspectVehicle, EntryParts.Witness, EntryParts.Files, EntryParts.Evidence, EntryParts.Arrest]),

        new(Assault, EntryTypeGroups.Crime, ["13A", "13B", "13C"],
        [
            new("Threat", "13C"), new("HitPushedOrGrabbed", "13B"), new("ChokedOrSeriousRisk", "13A"), new("WeaponOrSeriousInjury", "13A"),
        ],
        [EntryParts.Witness, EntryParts.Files, EntryParts.Arrest, EntryParts.Pseudonym]),

        new(Vandalism, EntryTypeGroups.Crime, ["290"], [], [EntryParts.Files, EntryParts.Witness, EntryParts.SuspectVehicle]),

        new(Burglary, EntryTypeGroups.Crime, ["220"], [],
            [EntryParts.SuspectVehicle, EntryParts.Witness, EntryParts.Files, EntryParts.Evidence]),

        new(StolenVehicle, EntryTypeGroups.Crime, ["240"], [], [EntryParts.Witness, EntryParts.Files]),

        new(DrugsOrWeapon, EntryTypeGroups.Crime, ["35A", "35B", "520"], [], []),

        new(Fraud, EntryTypeGroups.Crime, ["26A", "26B", "26C", "26D", "26E", "26F", "26G"],
        [
            new("FalseStory", "26A"), new("CardOrCashMachine", "26B"), new("Impersonation", "26C"), new("BenefitClaim", "26D"),
            new("WireOrPhone", "26E"), new("IdentityUsed", "26F"), new("AccountBrokenInto", "26G"),
        ],
        [EntryParts.Files, EntryParts.Witness]),

        new(MissingPerson, EntryTypeGroups.NoCrime, [], [], []),
        new(FoundProperty, EntryTypeGroups.NoCrime, [], [], []),
        new(WelfareCheck, EntryTypeGroups.NoCrime, [], [], []),
        new(Information, EntryTypeGroups.NoCrime, [], [], []),
    ];

    /// <summary>The pattern of that name, matched without regard to case, or null when it is not one.</summary>
    public static EntryPattern? Find(string? name) =>
        All.FirstOrDefault(p => string.Equals(p.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static EntryPattern Get(string? name) =>
        Find(name) ?? throw new DomainException("entry-type.pattern", $"'{name}' is not a pattern of entry. Choose one of: {string.Join(", ", All.Select(p => p.Name))}.");

    /// <summary>
    /// The Texas DPS offense codes a default type on each pattern names (E4), read row by row from the DPS offense code list,
    /// version 20 (<c>Documents/dps/v20offensecodes.xls</c>), on 27 December 2026. Where the list gives several offenses that
    /// fit (a theft by value, an assault by injury) the type names them all, in this order, and the officer chooses (E3). Read
    /// only through <see cref="StateProfile.EntryTypeChargeCodes"/>, so no other state's agency is given one.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> TexasChargeCodes = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        // Penal Code 31.03, by value: the Class C row, then (e)(2)(A), (e)(3), (e)(4)(A), (e)(5), (e)(6)(A), (e)(7).
        [Theft] = ["23999999", "23990191", "23990193", "23990194", "23990198", "23990201", "23990203"],
        // Penal Code 30.04(d), Burglary of Vehicles.
        [VehicleBurglary] = ["22990011"],
        // Penal Code 22.01: the Class C row (threat or contact), (a)(1) bodily injury, (a)(1) to a family member, (b)(2)(B) impeding breath.
        [Assault] = ["13999999", "13990001", "13990031", "13990076"],
        // Penal Code 28.03, by the loss: the Class C row, then (b)(2), (b)(3)(A), (b)(4)(A), (b)(5)(A), (b)(6)(A), (b)(7).
        [Vandalism] = ["29999999", "29990042", "29990043", "29990044", "29990065", "29990070", "29990048"],
        // Penal Code 30.02: (c)(2) a habitation, (c)(1) a building.
        [Burglary] = ["22990002", "22990001"],
        // Penal Code 31.07, Unauthorized Use of a Vehicle.
        [StolenVehicle] = ["24110003"],
        // Penal Code 32.51, by the number of items: (c)(1) to (c)(4).
        [Fraud] = ["26040042", "26040043", "26040044", "26040045"],
        // Drugs or weapon found: the drug and weapon chapters were not read for the specification, so no charge is named.
    };
}

/// <summary>
/// The limits of an agency's entry types (E1 to E3): fixed in code because they are column sizes. A name and a hint are an
/// administrator's words on a list of choices and hold no fact of a record.
/// </summary>
public static class ReportEntryTypes
{
    public const int NameMaxLength = 60;
    public const int HintMaxLength = 120;
    public const int KeyMaxLength = 40;

    /// <summary>The most types an agency has switched on at once (E2).</summary>
    public const int MaxActive = 40;

    /// <summary>The most an agency keeps, on or off: a type is never deleted.</summary>
    public const int MaxPerAgency = 200;

    /// <summary>The last place in the order: far past the most types, and far from the end of the column, so one more always fits.</summary>
    public const int MaxSortOrder = 9_999;

    /// <summary>The most charges one type names.</summary>
    public const int MaxCharges = 20;

    /// <summary>The charge ids, space-separated without hyphens, as stored.</summary>
    public const int ChargeIdsMaxLength = MaxCharges * 33;

    /// <summary>The default's offense codes, space-separated, as stored.</summary>
    public const int ChargeCodesMaxLength = MaxCharges * 9;

    /// <summary>The optional parts, space-separated, as stored.</summary>
    public const int PartsMaxLength = 200;

    /// <summary>Refuses one more type switched on when <paramref name="activeNow"/> are already (E2).</summary>
    public static void EnsureRoomForAnotherActive(int activeNow)
    {
        if (activeNow >= MaxActive)
            throw new DomainException("entry-type.too-many-active",
                $"At most {MaxActive} types can be on at once. Switch one off first.");
    }
}

/// <summary>
/// What a type says, checked and in the form it is stored: a trimmed name and hint, its group, its pattern, the kind chosen
/// ahead (one of the pattern's, or none), and the optional parts that start open (the pattern's, in the pattern's order).
/// </summary>
public readonly record struct EntryTypeContent(
    string Name, string Hint, string Group, string Pattern, string? Kind, string OpenParts, bool SentencesStartNarrative)
{
    public static EntryTypeContent Of(
        string? name, string? hint, string? group, string? pattern, string? kind, IEnumerable<string?>? openParts, bool sentencesStartNarrative)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > ReportEntryTypes.NameMaxLength || HasControl(trimmed))
            throw new DomainException("entry-type.name", $"Give the type a name of 1 to {ReportEntryTypes.NameMaxLength} characters, on one line.");
        var hintText = hint?.Trim() ?? string.Empty;
        if (hintText.Length > ReportEntryTypes.HintMaxLength || HasControl(hintText))
            throw new DomainException("entry-type.hint", $"The hint is at most {ReportEntryTypes.HintMaxLength} characters, on one line.");

        var found = EntryPatterns.Get(pattern);
        var groupFound = string.IsNullOrWhiteSpace(group)
            ? found.Group
            : EntryTypeGroups.Find(group) ?? throw new DomainException("entry-type.group", $"'{group}' is not a group. Choose one of: {string.Join(", ", EntryTypeGroups.All)}.");

        string? kindFound = null;
        if (!string.IsNullOrWhiteSpace(kind))
            kindFound = found.FindKind(kind)?.Code
                ?? throw new DomainException("entry-type.kind", found.Kinds.Count == 0
                    ? $"The {found.Name} pattern has no kinds to choose ahead."
                    : $"'{kind}' is not a kind of the {found.Name} pattern. Choose one of: {string.Join(", ", found.Kinds.Select(k => k.Code))}.");

        var asked = (openParts ?? []).Select(p => p?.Trim() ?? string.Empty).Where(p => p.Length > 0).ToList();
        var unknown = asked.Where(p => !found.Parts.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
        if (unknown.Count > 0)
            throw new DomainException("entry-type.parts", found.Parts.Count == 0
                ? $"The {found.Name} pattern has no optional parts to open."
                : $"Not optional parts of the {found.Name} pattern: {string.Join(", ", unknown)}. Choose among: {string.Join(", ", found.Parts)}.");
        var parts = found.Parts.Where(p => asked.Contains(p, StringComparer.OrdinalIgnoreCase));

        return new EntryTypeContent(trimmed, hintText, groupFound, found.Name, kindFound, string.Join(' ', parts), sentencesStartNarrative);
    }

    /// <summary>A stored word list, one by one.</summary>
    public static IReadOnlyList<string> WordsOf(string? stored) => (stored ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static bool HasControl(string text) => text.Any(char.IsControl);
}
