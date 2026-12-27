using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// One thing a shorthand finds, or a charge an agency moved up (post-MVP item 11, <c>Documents/specs/charge-search.md</c>): the
/// state's code for a charge (the DPS offense code in Texas), or a statute code and section, which stands for every row that
/// cites the section or a part of it. Never a row's id: a new state list closes rows and adds others, and the same words must
/// go on finding the charge.
/// </summary>
public readonly partial record struct ChargeTarget
{
    /// <summary>The longest a target is as text: a statute code of 10 letters, a space and a section of 50, as a charge holds them.</summary>
    public const int MaxLength = 61;

    /// <summary>The state's code for the charge, or null for a statute.</summary>
    public string? StateCode { get; }

    /// <summary>The statute's code, upper-case ("PC"), or null for a state code.</summary>
    public string? StatuteCode { get; }

    /// <summary>The section as cited ("30.04", "31.03(e)(1)"), or null for a state code.</summary>
    public string? Section { get; }

    private ChargeTarget(string? stateCode, string? statuteCode, string? section) =>
        (StateCode, StatuteCode, Section) = (stateCode, statuteCode, section);

    public static ChargeTarget Code(string stateCode) => new(stateCode.Trim(), null, null);

    public static ChargeTarget Statute(string statuteCode, string section) =>
        new(null, statuteCode.Trim().ToUpperInvariant(), section.Trim());

    public bool IsStateCode => StateCode is not null;

    /// <summary>
    /// Reads "22990011", "DPS 22990011" or "PC 30.04". A state code is the eight digits of the DPS list; anything else must be
    /// a statute code (letters) and a section, which has a digit in it: a charge's name typed here ("burglary of a vehicle") is
    /// refused, not kept as a statute nothing cites.
    /// </summary>
    public static bool TryParse(string? text, out ChargeTarget target)
    {
        target = default;
        var value = (text ?? string.Empty).Trim();
        if (value.Length is 0 or > MaxLength)
            return false;

        if (CodeText().Match(value) is { Success: true } code)
        {
            target = Code(code.Groups["code"].Value);
            return true;
        }

        if (StatuteText().Match(value) is { Success: true } statute)
        {
            target = Statute(statute.Groups["code"].Value, statute.Groups["section"].Value);
            return true;
        }

        return false;
    }

    /// <summary>Whether a row with these codes is what the target names.</summary>
    public bool Matches(string? stateCode, string? statuteCode, string? statuteCitation) =>
        Fit(stateCode, statuteCode, statuteCitation) is not null;

    /// <summary>
    /// How a row fits: 0 when it is the code or cites exactly the section, 1 when it cites a part of the section
    /// ("30.04(d)" for "30.04"), null when it is something else. "31.035" is never a part of "31.03".
    /// </summary>
    public int? Fit(string? stateCode, string? statuteCode, string? statuteCitation)
    {
        if (StateCode is not null)
            return string.Equals(StateCode, stateCode?.Trim(), StringComparison.OrdinalIgnoreCase) ? 0 : null;
        if (StatuteCode is null || Section is null || !string.Equals(StatuteCode, statuteCode?.Trim(), StringComparison.OrdinalIgnoreCase))
            return null;
        return SectionFit(Section, statuteCitation);
    }

    /// <summary>
    /// The same test on a section alone: 0 for the section itself, 1 for a part of it, null for another section. The DPS list
    /// writes some parts after a space ("42.06 (b)"): the space is not read, and what follows one is a part.
    /// </summary>
    public static int? SectionFit(string section, string? statuteCitation)
    {
        var (asked, cited) = (Compact(section), Compact(statuteCitation));
        if (cited.Length == 0 || asked.Length == 0)
            return null;
        if (string.Equals(cited, asked, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (cited.Length <= asked.Length || !cited.StartsWith(asked, StringComparison.OrdinalIgnoreCase))
            return null;
        var written = statuteCitation!.Trim();
        return cited[asked.Length] == '('
            || (written.StartsWith(asked, StringComparison.OrdinalIgnoreCase) && char.IsWhiteSpace(written[asked.Length])) ? 1 : null;
    }

    /// <summary>A section without its spaces: "42.06 (b)" and "42.06(b)" are one.</summary>
    public static string Compact(string? section) =>
        section is null ? string.Empty
        : section.Any(char.IsWhiteSpace) ? string.Concat(section.Where(c => !char.IsWhiteSpace(c)))
        : section;

    /// <summary>"22990011" or "PC 30.04": what <see cref="TryParse"/> reads back.</summary>
    public override string ToString() => StateCode ?? $"{StatuteCode} {Section}";

    [GeneratedRegex(@"^(?:DPS\s+)?(?<code>\d{8})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodeText();

    [GeneratedRegex(@"^(?<code>[A-Za-z]{1,10})\s+(?<section>(?=.*\d)\S(?:.*\S)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex StatuteText();
}

/// <summary>Words officers type for a charge, and what they find, in order.</summary>
public sealed record ChargeShorthand(string Words, IReadOnlyList<ChargeTarget> Finds)
{
    /// <summary>The longest words an entry holds.</summary>
    public const int MaxWordsLength = 60;

    /// <summary>The most a shorthand finds.</summary>
    public const int MaxFinds = 10;

    /// <summary>
    /// The form two spellings of the same words share: case, dots and the spaces at the ends are ignored, and several spaces
    /// count as one ("D.W.I." and "dwi", "crim  mischief" and "Crim Mischief").
    /// </summary>
    public static string Normalize(string? words)
    {
        var text = new StringBuilder();
        foreach (var c in (words ?? string.Empty).Trim())
        {
            if (c == '.')
                continue;
            if (char.IsWhiteSpace(c))
            {
                if (text.Length > 0 && text[^1] != ' ')
                    text.Append(' ');
                continue;
            }
            text.Append(char.ToLowerInvariant(c));
        }
        return text.ToString().TrimEnd();
    }
}

/// <summary>One step of a ladder: the row for a value of <paramref name="From"/> or more, up to the next step.</summary>
/// <param name="Cited">
/// The paragraph of the statute that sets the grade by value, where <paramref name="Row"/> is a state code: an agency's own row,
/// which has no state code, is the step's when it cites exactly this.
/// </param>
/// <param name="Else">The row that stands for the step in a catalog without one of its own: the state list's general one.</param>
public sealed record ChargeValueStep(decimal From, ChargeTarget Row, ChargeTarget? Cited = null, ChargeTarget? Else = null)
{
    /// <summary>Whether a row is this grade's: the state's, or the agency's own.</summary>
    public bool Holds(string? stateCode, string? statuteCode, string? statuteCitation) =>
        Row.Matches(stateCode, statuteCode, statuteCitation)
        || (Cited is { } cited && string.IsNullOrWhiteSpace(stateCode) && cited.Fit(null, statuteCode, statuteCitation) == 0);
}

/// <summary>
/// The rows of one offense graded by a value (the property stolen, the loss caused), lowest first. The grade it suggests is
/// by value alone: the statute grades some cases without regard to value, and the search says so.
/// </summary>
public sealed record ChargeValueLadder(string Name, IReadOnlyList<ChargeValueStep> Steps)
{
    /// <summary>The step for <paramref name="value"/>: the highest that starts at or under it.</summary>
    public ChargeValueStep? StepFor(decimal value) => Steps.LastOrDefault(s => s.From <= value);

    /// <summary>The step for less than <paramref name="value"/> ("under $750"): the highest that starts under it.</summary>
    public ChargeValueStep? StepUnder(decimal value) => Steps.LastOrDefault(s => s.From < value);
}

/// <summary>A section whose charges are another section's: Texas TRC 545.352 (what speed is evidence of speeding) leads to 545.351.</summary>
public sealed record ChargeSectionAlias(string StatuteCode, string Section, string LeadsTo);

/// <summary>
/// What a state supplies for finding a charge (post-MVP item 11): the shorthand its officers use, the charges patrol reaches
/// for most (a starting order until the agency's own use takes over), names easier to read than the state list's literals,
/// the ladders by value, and how its statute codes are commonly mistyped. Only Texas has one (<see cref="StateProfile.ChargeSearch"/>);
/// an agency's own shorthand and order work in any state.
/// </summary>
public sealed class ChargeSearchProfile
{
    private readonly Dictionary<string, ChargeShorthand> _byWords;

    public ChargeSearchProfile(
        IReadOnlyList<ChargeShorthand> shorthands,
        IReadOnlyDictionary<string, string> readableNames,
        IReadOnlyList<ChargeValueLadder> ladders,
        IReadOnlyDictionary<string, string> statuteCodeFallbacks,
        IReadOnlyList<ChargeSectionAlias> sectionAliases,
        IReadOnlyList<string> laterNameEndings)
    {
        Shorthands = shorthands;
        ReadableNames = readableNames;
        Ladders = ladders;
        StatuteCodeFallbacks = statuteCodeFallbacks;
        SectionAliases = sectionAliases;
        LaterNameEndings = laterNameEndings;
        _byWords = shorthands.ToDictionary(s => ChargeShorthand.Normalize(s.Words), StringComparer.Ordinal);

        // The starting order: the first row of each shorthand, in the list's order, a ladder's rows together and in step.
        var common = new List<ChargeTarget>();
        foreach (var shorthand in shorthands)
        {
            var first = shorthand.Finds[0];
            var ladder = ladders.FirstOrDefault(l => l.Steps.Any(s => s.Row == first));
            foreach (var target in ladder is null ? [first] : ladder.Steps.Select(s => s.Row))
            {
                if (!common.Contains(target))
                    common.Add(target);
            }
        }
        CommonCharges = common;
    }

    /// <summary>No state's list: no shorthand, no starting order, no ladder.</summary>
    public static ChargeSearchProfile None { get; } = new(
        [], new Dictionary<string, string>(), [], new Dictionary<string, string>(), [], []);

    public IReadOnlyList<ChargeShorthand> Shorthands { get; }

    /// <summary>The charges that come first until the agency's own use says otherwise: our judgment, not a statistic.</summary>
    public IReadOnlyList<ChargeTarget> CommonCharges { get; }

    /// <summary>A name easier to read than the state's literal, by state code. The literal stays on the row and on every print.</summary>
    public IReadOnlyDictionary<string, string> ReadableNames { get; }

    public IReadOnlyList<ChargeValueLadder> Ladders { get; }

    /// <summary>
    /// A statute code tried when the one typed finds nothing: in Texas "TC" as "TRC", because the DPS list writes the
    /// Transportation Code TRC and its TC is the Tax Code.
    /// </summary>
    public IReadOnlyDictionary<string, string> StatuteCodeFallbacks { get; }

    public IReadOnlyList<ChargeSectionAlias> SectionAliases { get; }

    /// <summary>Name endings listed after the other rows of the same use (the DPS list's "IAT" forms).</summary>
    public IReadOnlyList<string> LaterNameEndings { get; }

    public bool IsEmpty => Shorthands.Count == 0;

    /// <summary>The supplied shorthand for words typed any way <see cref="ChargeShorthand.Normalize"/> reads alike, or null.</summary>
    public ChargeShorthand? Find(string normalizedWords) => _byWords.GetValueOrDefault(normalizedWords);

    /// <summary>Whether a row's name ends as the forms listed later do.</summary>
    public bool IsListedLater(string offenseName) =>
        LaterNameEndings.Any(ending => offenseName.TrimEnd().EndsWith(" " + ending, StringComparison.Ordinal));

    /// <summary>"$450" or "$1,200.50": an amount as the search says it back.</summary>
    public static string Money(decimal value) =>
        value == decimal.Truncate(value)
            ? "$" + value.ToString("#,##0", CultureInfo.InvariantCulture)
            : "$" + value.ToString("#,##0.00", CultureInfo.InvariantCulture);
}

/// <summary>
/// The Texas list. Section titles and the value ladders were read on the official text (tcss.legis.texas.gov, 24 December
/// 2026); the codes are rows of the DPS offense code list, version 20 (<c>Documents/dps/v20offensecodes.xls</c>), and
/// <c>ChargeRankingTests</c> holds every one to that file. The abbreviations are common usage and <b>not verified against any
/// source</b>, which is why an agency can switch each one off or give it another meaning. The order is our judgment of what
/// patrol charges most, not a statistic: it is only where a new agency starts.
/// </summary>
public static class TexasChargeSearch
{
    private static ChargeTarget Dps(string code) => ChargeTarget.Code(code);
    private static ChargeTarget Pc(string section) => ChargeTarget.Statute("PC", section);
    private static ChargeTarget Hsc(string section) => ChargeTarget.Statute("HSC", section);
    private static ChargeTarget Trc(string section) => ChargeTarget.Statute("TRC", section);

    // Penal Code 31.03(e) and 28.03(b): the same steps. The Class C step has no DPS code of its own (the list itemises no
    // Class C offense), so it is found by its section, as the agency's own row cites it; a catalog without that row has only
    // the list's general Class C codes ("THEFT CLASS C", "DAMAGE PROPERTY CLASS C"). Each other step names the paragraph that
    // sets it by value too (the official text, 27 December 2026), for an agency that keeps rows of its own.
    private static readonly ChargeValueLadder Theft = new("Theft",
    [
        new(0m, Pc("31.03(e)(1)"), Else: Dps("23999999")),
        new(100m, Dps("23990191"), Pc("31.03(e)(2)(A)")),
        new(750m, Dps("23990193"), Pc("31.03(e)(3)")),
        new(2_500m, Dps("23990194"), Pc("31.03(e)(4)(A)")),
        new(30_000m, Dps("23990198"), Pc("31.03(e)(5)")),
        new(150_000m, Dps("23990201"), Pc("31.03(e)(6)(A)")),
        new(300_000m, Dps("23990203"), Pc("31.03(e)(7)")),
    ]);

    private static readonly ChargeValueLadder Mischief = new("Criminal mischief",
    [
        new(0m, Pc("28.03(b)(1)(A)"), Else: Dps("29999999")),
        new(100m, Dps("29990042"), Pc("28.03(b)(2)")),
        new(750m, Dps("29990043"), Pc("28.03(b)(3)(A)")),
        new(2_500m, Dps("29990044"), Pc("28.03(b)(4)(A)")),
        new(30_000m, Dps("29990065"), Pc("28.03(b)(5)(A)")),
        new(150_000m, Dps("29990070"), Pc("28.03(b)(6)(A)")),
        new(300_000m, Dps("29990048"), Pc("28.03(b)(7)")),
    ]);

    private static ChargeTarget[] Rows(ChargeValueLadder ladder) => [.. ladder.Steps.Select(s => s.Row)];

    private static IEnumerable<ChargeShorthand> Each(string[] words, params ChargeTarget[] finds) =>
        words.Select(w => new ChargeShorthand(w, finds));

    public static ChargeSearchProfile Profile { get; } = new(
        shorthands:
        [
            .. Each(["theft", "shoplift", "shoplifting"], Rows(Theft)),
            .. Each(["FV", "AFV", "family violence"], Dps("13990031"), Dps("13990075"), Dps("13990076")),
            .. Each(["DWI"], Dps("54040009"), Pc("49.04"), Dps("54040010"), Dps("54040011")),
            .. Each(["POM"], Hsc("481.121")),
            .. Each(["PCS"], Hsc("481.115"), Hsc("481.1151"), Hsc("481.116"), Hsc("481.1161"), Hsc("481.117"), Hsc("481.118")),
            .. Each(["POP", "paraphernalia"], Hsc("481.125")),
            .. Each(["PI"], Pc("49.02")),
            .. Each(["CT", "criminal trespass"], Dps("57070020"), Pc("30.05")),
            .. Each(["BMV"], Dps("22990011"), Pc("30.04")),
            // The general row last: its name ("DAMAGE PROPERTY CLASS C") holds none of these words, and with the state's list alone
            // it is all a citation offers for them.
            .. Each(["criminal mischief", "crim mischief"], [.. Rows(Mischief), Dps("29999999")]),
            .. Each(["graffiti"], Pc("28.08")),
            .. Each(["evading"], Dps("48010017"), Pc("38.04")),
            .. Each(["resisting", "resisting arrest"], Dps("48010006"), Pc("38.03")),
            .. Each(["DWLI"], Trc("521.457")),
            .. Each(["speeding"], Trc("545.351")),
            .. Each(["BOH"], Dps("22990002"), Pc("30.02(c)(2)")),
            .. Each(["BOB"], Dps("22990001"), Pc("30.02(c)(1)")),
            .. Each(["UUMV", "UUV"], Dps("24110003"), Pc("31.07")),
            .. Each(["DWI 2nd", "DWI 2"], Dps("54040010")),
            .. Each(["DWI 3rd", "DWI 3"], Dps("54040011")),
            .. Each(["FTI"], Pc("38.02")),
            .. Each(["UCW"], Dps("52030027"), Pc("46.02")),
            .. Each(["UPF"], Dps("52120009"), Pc("46.04")),
            .. Each(["VPO", "protective order"], Dps("38990027"), Pc("25.07")),
            .. Each(["911", "interference 911"], Dps("53990010"), Pc("42.062")),
            .. Each(["FSRA"], Trc("550.021")),
            .. Each(["FSGI"], Trc("550.022"), Trc("550.024")),
            // Said of a crash with somebody hurt as well.
            .. Each(["hit and run"], Trc("550.022"), Trc("550.024"), Trc("550.021")),
            .. Each(["MIP"], ChargeTarget.Statute("ABC", "106.05")),
        ],
        readableNames: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["22990011"] = "Burglary of a vehicle",
            ["22990002"] = "Burglary of a habitation",
            ["22990001"] = "Burglary of a building",
            ["24110003"] = "Unauthorized use of a vehicle",
            ["57070020"] = "Criminal trespass",
            ["23990191"] = "Theft, $100 to under $750",
            ["23990193"] = "Theft, $750 to under $2,500",
            ["23990194"] = "Theft, $2,500 to under $30,000",
            ["23990198"] = "Theft, $30,000 to under $150,000",
            ["23990201"] = "Theft, $150,000 to under $300,000",
            ["23990203"] = "Theft, $300,000 or more",
            ["29990042"] = "Criminal mischief, $100 to under $750",
            ["29990043"] = "Criminal mischief, $750 to under $2,500",
            ["29990044"] = "Criminal mischief, $2,500 to under $30,000",
            ["29990065"] = "Criminal mischief, $30,000 to under $150,000",
            ["29990070"] = "Criminal mischief, $150,000 to under $300,000",
            ["29990048"] = "Criminal mischief, $300,000 or more",
            ["54040009"] = "Driving while intoxicated",
            ["54040010"] = "Driving while intoxicated, second offense",
            ["54040011"] = "Driving while intoxicated, third or more",
            ["13990031"] = "Assault causing bodily injury, family member",
            ["13990075"] = "Assault of a family or household member, previous conviction",
            ["13990076"] = "Assault of a family or household member, impeding breath or circulation",
            ["48010006"] = "Resisting arrest, search or transport",
            ["48010017"] = "Evading arrest or detention",
            ["52030027"] = "Unlawful carrying of a weapon",
            ["52120009"] = "Unlawful possession of a firearm by a felon",
            ["38990027"] = "Violation of a bond or protective order",
            ["53990010"] = "Interference with an emergency request for assistance",
            ["35620008"] = "Possession of marijuana, 2 oz or less",
            ["35620009"] = "Possession of marijuana, over 2 oz to 4 oz",
        },
        ladders: [Theft, Mischief],
        statuteCodeFallbacks: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["TC"] = "TRC" },
        sectionAliases: [new("TRC", "545.352", "545.351")],
        laterNameEndings: ["IAT"]);
}
