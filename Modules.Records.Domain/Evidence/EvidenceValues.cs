using System.Text.RegularExpressions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Evidence;

/// <summary>
/// The fixed retention classes of evidence (roadmap 1.11, D12): the kinds of evidence the law and the separation rules name,
/// so fixed in code, not a setting. An item's class is the one <see cref="ConfigurationKeys.EvidenceCategoryClasses"/> gives its
/// category, raised by the item's own facts (from 1.11 PR 3a). Stored by name in settings.
/// </summary>
public static class EvidenceRetentionClasses
{
    public const string General = "General";
    public const string Firearm = "Firearm";
    public const string Weapon = "Weapon";
    public const string Contraband = "Contraband";
    public const string Drugs = "Drugs";
    public const string Currency = "Currency";
    public const string Biological = "Biological";
    public const string SexualAssaultKit = "SexualAssaultKit";
    public const string DigitalMedia = "DigitalMedia";

    /// <summary>A list setting that names no class.</summary>
    public const string None = "None";

    public static readonly IReadOnlyList<string> All =
        [General, Firearm, Weapon, Contraband, Drugs, Currency, Biological, SexualAssaultKit, DigitalMedia];

    public static string Label(string code) => code switch
    {
        General => "General evidence",
        Firearm => "Firearms",
        Weapon => "Other weapons",
        Contraband => "Contraband (prohibited items)",
        Drugs => "Drugs",
        Currency => "Currency",
        Biological => "Biological evidence",
        SexualAssaultKit => "Sexual assault kits",
        DigitalMedia => "Digital media",
        _ => code,
    };

    /// <summary>The class named <paramref name="value"/> in any letter case, or null.</summary>
    public static string? Find(string? value)
        => All.FirstOrDefault(c => string.Equals(c, value?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The NIBRS property description code of firearms (D12).</summary>
    public const string FirearmDescriptionCode = "13";

    /// <summary>The NIBRS property description code of drugs and narcotics (D12).</summary>
    public const string DrugDescriptionCode = "10";

    /// <summary>
    /// The classes a firearm's or drug's own facts raise (D12): those with no rules of their own for such an item. A category the
    /// agency mapped to a class with its own floor or law (contraband, biological evidence, a sexual assault kit) keeps it.
    /// </summary>
    private static readonly IReadOnlyList<string> RaisedByFacts = [General, Weapon, Currency, DigitalMedia];

    /// <summary>
    /// An item's class at intake (D12): <paramref name="mappedClass"/>, the class <c>EvidenceCategoryClasses</c> gives its
    /// category, raised by the item's own facts. Description code 13 or any firearm field (gun type, make, caliber, barrel length)
    /// makes it at least <see cref="Firearm"/>; code 10 or a drug line on the report at least <see cref="Drugs"/>. "At least": a
    /// class in <see cref="RaisedByFacts"/> gives way; any other stays. Firearm facts are read first.
    /// </summary>
    public static string AtIntake(string? mappedClass, string? propertyDescriptionCode, bool hasFirearmFields, bool hasDrugLines)
    {
        var code = propertyDescriptionCode?.Trim();
        return Raised(Find(mappedClass) ?? General,
            code == FirearmDescriptionCode || hasFirearmFields ? Firearm : code == DrugDescriptionCode || hasDrugLines ? Drugs : null);
    }

    /// <summary>What an item's own facts can raise a class to (<see cref="AtIntake"/>): nothing (null) where it has none.</summary>
    internal static readonly IReadOnlyList<string?> ByFacts = [null, Firearm, Drugs];

    /// <summary><paramref name="mapped"/>, or for a class in <see cref="RaisedByFacts"/> the class of <see cref="ByFacts"/> the item's facts ask for.</summary>
    internal static string Raised(string mapped, string? byFacts) => byFacts is not null && RaisedByFacts.Contains(mapped) ? byFacts : mapped;

    /// <summary>
    /// Parses a comma-separated list of classes, or <see cref="None"/>, matched without regard to case; the classes come back in
    /// <see cref="All"/> order, each once.
    /// </summary>
    public static bool TryParseList(string? value, out IReadOnlyList<string> codes, out string? error)
    {
        codes = [];
        error = null;

        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            error = $"give a comma-separated list of {string.Join(", ", All)}, or {None}.";
            return false;
        }
        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
            return true;

        var parsed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in trimmed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (Find(part) is not { } code)
            {
                error = $"'{part}' is not a retention class. Use {string.Join(", ", All)}, or {None}.";
                return false;
            }
            parsed.Add(code);
        }

        codes = All.Where(parsed.Contains).ToList();
        return true;
    }
}

/// <summary>
/// Values for <see cref="ConfigurationKeys.EvidenceIntakeWitness"/> (roadmap 1.11, D5): the classes whose submission names a
/// second person present, who confirms in their own session before a custodian may accept the item.
/// </summary>
public static class EvidenceIntakeWitness
{
    /// <summary>Two-person counts of cash and drugs: common policy (the spec's settings table).</summary>
    public static readonly IReadOnlyList<string> Default = [EvidenceRetentionClasses.Drugs, EvidenceRetentionClasses.Currency];

    /// <summary>The stored default, in <see cref="EvidenceRetentionClasses.All"/> order.</summary>
    public static string DefaultValue => string.Join(",", Default);

    /// <summary>The agency's classes, or <see cref="Default"/> when the value is unset or cannot be read.</summary>
    public static IReadOnlyList<string> FromSetting(string? value) =>
        value is not null && EvidenceRetentionClasses.TryParseList(value, out var codes, out _) ? codes : Default;

    /// <summary>
    /// The classes witnessed while a change <paramref name="from"/> one list <paramref name="to"/> another waits (D27): a class added is
    /// witnessed at once, and one taken out until the change takes effect. <paramref name="to"/> itself where nothing is taken out.
    /// </summary>
    public static IReadOnlyList<string> WhileLooseningWaits(IReadOnlyList<string> from, IReadOnlyList<string> to) =>
        from.All(to.Contains) ? to : EvidenceRetentionClasses.All.Where(c => from.Contains(c) || to.Contains(c)).ToList();
}

/// <summary>Values for <see cref="ConfigurationKeys.EvidenceTagSource"/> (roadmap 1.11, D3).</summary>
public static class EvidenceTagSources
{
    /// <summary>The next number from <see cref="ConfigurationKeys.EvidenceTagFormat"/>. The default.</summary>
    public const string Generated = "Generated";

    /// <summary>The number printed on the agency's pre-numbered bag, typed or scanned.</summary>
    public const string PrePrinted = "PrePrinted";

    public const string Default = Generated;

    public static readonly IReadOnlyList<string> All = [Generated, PrePrinted];

    /// <summary>The source an agency's stored value means; unset or unknown is the default.</summary>
    public static string FromSetting(string? value)
        => All.FirstOrDefault(s => string.Equals(s, value?.Trim(), StringComparison.Ordinal)) ?? Default;
}

/// <summary>Values for <see cref="ConfigurationKeys.EvidenceBarcodeSymbology"/> (roadmap 1.11, D20).</summary>
public static class EvidenceBarcodeSymbologies
{
    /// <summary>Bars (<see cref="Evidence.Code128"/>), which every barcode scanner reads. The default.</summary>
    public const string Code128 = "Code128";

    /// <summary>A QR code, which needs a scanner that reads two-dimensional codes.</summary>
    public const string QrCode = "QrCode";

    public const string Default = Code128;

    public static readonly IReadOnlyList<string> All = [Code128, QrCode];

    /// <summary>The symbology an agency's stored value means; unset or unknown is the default.</summary>
    public static string FromSetting(string? value)
        => All.FirstOrDefault(s => string.Equals(s, value?.Trim(), StringComparison.Ordinal)) ?? Default;
}

/// <summary>Values for <see cref="ConfigurationKeys.EvidenceLabelSize"/> (roadmap 1.11, D20).</summary>
public static class EvidenceLabelSizes
{
    /// <summary>2.25 by 1.25 inches, one a page.</summary>
    public const string Small = "Small";

    /// <summary>4 by 2 inches, one a page. The default (owner, 6 December 2026).</summary>
    public const string Medium = "Medium";

    /// <summary>4 by 6 inches, one a page.</summary>
    public const string Large = "Large";

    /// <summary>A letter sheet of 30 labels, 2.625 by 1 inches.</summary>
    public const string Sheet = "Sheet";

    public const string Default = Medium;

    public static readonly IReadOnlyList<string> All = [Small, Medium, Large, Sheet];

    /// <summary>The size an agency's stored value means; unset or unknown is the default.</summary>
    public static string FromSetting(string? value)
        => All.FirstOrDefault(s => string.Equals(s, value?.Trim(), StringComparison.Ordinal)) ?? Default;
}

/// <summary>
/// The rules of an evidence tag number (roadmap 1.11, D3 and D10). A tag names one item for ever, is printed on a bag and
/// cited in court, and travels in a URL (<c>/evidence/by-tag/{tag}</c>): so it is letters, digits and dashes only, which also
/// keeps it from ever being read as a location label (<c>LOC:</c> and a code).
/// </summary>
public static partial class EvidenceTags
{
    public const int MinLength = 4;
    public const int MaxLength = 30;

    [GeneratedRegex("^[A-Z0-9-]+$")]
    private static partial Regex TagShape();

    [GeneratedRegex("x+", RegexOptions.IgnoreCase)]
    private static partial Regex SequenceRun();

    /// <summary>
    /// Null when <paramref name="template"/> can number evidence tags, otherwise why not. As a record number format (the year,
    /// <c>yyyy</c> or <c>yy</c>; <c>mm</c>; <c>dd</c>; one run of <c>x</c> for the sequence), and besides those, only capital
    /// letters, digits and dashes, so a generated tag has the shape a pre-printed one has and never holds a colon (D10). From 4
    /// to 30 characters: every token keeps its length, so the tag has the format's length while the sequence fits its run.
    /// </summary>
    public static string? FormatProblem(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
            return "a format is required.";
        if (template.Length < MinLength || template.Length > MaxLength)
            return $"a tag format is {MinLength} to {MaxLength} characters long.";
        var runs = SequenceRun().Matches(template).Count;
        if (runs == 0)
            return "a format needs a run of x for the sequence number, for example EV-yyyy-xxxxxx.";
        if (runs > 1)
            return "a format can have only one run of x, which becomes the sequence number; any other x would be replaced by digits too.";
        if (!template.Contains("yy", StringComparison.Ordinal))
            return "a format needs the year (yyyy or yy), because the sequence restarts every year and tags would repeat.";
        var literal = SequenceRun().Replace(template.Replace("yyyy", "").Replace("yy", "").Replace("mm", "").Replace("dd", ""), "");
        if (literal.Length > 0 && !TagShape().IsMatch(literal))
            return "besides yyyy, yy, mm, dd and the run of x, a tag format holds only capital letters, digits and dashes, so a tag " +
                   "can travel in a link and is never read as a location label.";
        return null;
    }

    /// <summary>The format the tag generator uses: a stored format that passes <see cref="FormatProblem"/>, trimmed, else the default.</summary>
    public static string FormatFromSetting(string? stored)
    {
        var trimmed = stored?.Trim();
        return trimmed is not null && FormatProblem(trimmed) is null ? trimmed : ConfigurationKeys.DefaultEvidenceTagFormat;
    }

    /// <summary>
    /// The tag typed or scanned for a pre-printed bag, upper-cased and trimmed, or null when it is not 4 to 30 letters, digits and
    /// dashes (D3).
    /// </summary>
    public static string? NormalizePrePrinted(string? tag)
    {
        var normalized = tag?.Trim().ToUpperInvariant();
        return normalized is { Length: >= MinLength and <= MaxLength } && TagShape().IsMatch(normalized) ? normalized : null;
    }
}

/// <summary>
/// Values for <see cref="ConfigurationKeys.EvidenceCategoryClasses"/> (roadmap 1.11, D12 and D27): the retention class of each
/// value of the agency's <c>EvidenceCategory</c> picklist, written <c>Value=Class</c>, comma-separated. A category the value
/// does not map is <see cref="EvidenceRetentionClasses.General"/>. The class is not stored in the picklist value, because values
/// are unique within a picklist and many categories share a class.
/// </summary>
public static class EvidenceCategoryClasses
{
    /// <summary>
    /// The longest stored value: the agency configuration column (<c>AgencyConfiguration.Value</c>, 500 characters), which
    /// every setting's value must fit.
    /// </summary>
    public const int MaxValueLength = ConfigurationKeys.MaxValueLength;

    /// <summary>A mapping that maps nothing: every category is <see cref="EvidenceRetentionClasses.General"/>.</summary>
    public const string None = "None";

    /// <summary>The longest picklist value (<c>PicklistItems.Value</c>).</summary>
    public const int MaxCategoryLength = 100;

    /// <summary>The classes of the starter categories (the picklist defaults); the rest of those defaults are General.</summary>
    public static readonly IReadOnlyList<(string Category, string Class)> Default =
    [
        (EvidenceCategories.Firearm, EvidenceRetentionClasses.Firearm),
        (EvidenceCategories.KnifeOrOtherWeapon, EvidenceRetentionClasses.Weapon),
        (EvidenceCategories.ProhibitedItem, EvidenceRetentionClasses.Contraband),
        (EvidenceCategories.Drugs, EvidenceRetentionClasses.Drugs),
        (EvidenceCategories.DrugParaphernalia, EvidenceRetentionClasses.Drugs),
        (EvidenceCategories.Currency, EvidenceRetentionClasses.Currency),
        (EvidenceCategories.BiologicalSample, EvidenceRetentionClasses.Biological),
        (EvidenceCategories.BloodOrUrineKit, EvidenceRetentionClasses.Biological),
        (EvidenceCategories.SexualAssaultKit, EvidenceRetentionClasses.SexualAssaultKit),
        (EvidenceCategories.DigitalMedia, EvidenceRetentionClasses.DigitalMedia),
    ];

    /// <summary>The stored default.</summary>
    public static string DefaultValue => Write(Default);

    /// <summary>
    /// Parses <c>Value=Class</c> pairs, or <see cref="None"/>. Categories are matched without regard to case (a picklist value is
    /// unique in any case) and may each be named once; classes are any of <see cref="EvidenceRetentionClasses.All"/>.
    /// </summary>
    public static bool TryParse(string? value, out IReadOnlyList<(string Category, string Class)> mapping, out string? error)
    {
        mapping = [];
        error = null;

        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            error = $"give Category=Class pairs separated by commas, for example Firearm=Firearm,Currency=Currency, or {None}.";
            return false;
        }
        if (trimmed.Length > MaxValueLength)
        {
            error = $"the mapping can be at most {MaxValueLength} characters.";
            return false;
        }
        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
            return true;

        var pairs = new List<(string Category, string Class)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in trimmed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            var category = equals < 0 ? part : part[..equals].Trim();
            var className = equals < 0 ? null : part[(equals + 1)..].Trim();
            if (className is null || category.Length is 0 or > MaxCategoryLength || category.Any(char.IsControl))
            {
                error = $"'{part}' is not Category=Class: the category is an EvidenceCategory picklist value, at most {MaxCategoryLength} characters.";
                return false;
            }
            if (EvidenceRetentionClasses.Find(className) is not { } code)
            {
                error = $"'{className}' is not a retention class. Use {string.Join(", ", EvidenceRetentionClasses.All)}.";
                return false;
            }
            if (!seen.Add(category))
            {
                error = $"the category {category} is mapped twice.";
                return false;
            }
            pairs.Add((category, code));
        }

        mapping = pairs;
        return true;
    }

    /// <summary>The stored form of a mapping: pairs in the order given, or <see cref="None"/>.</summary>
    public static string Write(IEnumerable<(string Category, string Class)> mapping)
    {
        var pairs = mapping.Select(p => $"{p.Category}={p.Class}").ToList();
        return pairs.Count == 0 ? None : string.Join(",", pairs);
    }

    /// <summary>The agency's mapping, or <see cref="Default"/> when the value is unset or cannot be read.</summary>
    public static IReadOnlyList<(string Category, string Class)> FromSetting(string? value) =>
        value is not null && TryParse(value, out var mapping, out _) ? mapping : Default;

    /// <summary>
    /// The starter categories <paramref name="mapping"/> takes out from under the law (D18), each with the floor of the class it starts in:
    /// a kit called general evidence would be free 90 days after its report closed. One may still go to a class that time never frees.
    /// A category of the agency's own says nothing of what it holds, so the law is the agency's to follow there.
    /// </summary>
    public static IReadOnlyList<(string Category, EvidenceRetentionFloor Floor)> UnderAFloor(
        IReadOnlyList<(string Category, string Class)> mapping, IReadOnlyList<EvidenceRetentionFloor> floors) =>
        Default.SelectMany(start => floors.Where(f => f.RetentionClass == start.Class), (start, floor) => (start.Category, Floor: floor))
            .Where(s => ClassOf(mapping, s.Category) is var given && given != s.Floor.RetentionClass
                        && !floors.Any(f => f.RetentionClass == given && f.YearsFromIntake is null))
            .DistinctBy(s => s.Category)
            .ToList();

    /// <summary><paramref name="mapping"/> with each category of <see cref="UnderAFloor"/> back in the class it starts in.</summary>
    public static IReadOnlyList<(string Category, string Class)> AtLeast(
        IReadOnlyList<(string Category, string Class)> mapping, IReadOnlyList<EvidenceRetentionFloor> floors)
    {
        var under = UnderAFloor(mapping, floors);
        return under.Count == 0
            ? mapping
            : [.. mapping.Where(p => !under.Any(u => string.Equals(u.Category, p.Category, StringComparison.OrdinalIgnoreCase))),
                .. under.Select(u => (u.Category, u.Floor.RetentionClass))];
    }

    /// <summary>The class <paramref name="mapping"/> gives <paramref name="category"/>; <see cref="EvidenceRetentionClasses.General"/> when unmapped.</summary>
    public static string ClassOf(IReadOnlyList<(string Category, string Class)> mapping, string? category)
        => mapping.FirstOrDefault(p => string.Equals(p.Category, category?.Trim(), StringComparison.OrdinalIgnoreCase)).Class
           ?? EvidenceRetentionClasses.General;

    /// <summary>
    /// The mapping in use while a change <paramref name="from"/> one <paramref name="to"/> another waits (D27). A category leaves a class
    /// only when the change takes effect, whichever class it goes to, because each class carries rules of its own (a kit's 40 years, a
    /// firearm's checks). One that was General, which carries none, takes its class at once, unless the rule of that class may not take
    /// General's new items (<see cref="EvidenceRetentionRule.MayTakeTheNewItemsOf"/>) or it loses the second person at intake. The same is
    /// asked for the items whose own facts made them a firearm or drugs while the category was General, where they do not in the new class
    /// (<see cref="EvidenceRetentionClasses.AtIntake"/>). <paramref name="to"/> itself where nothing waits, and <paramref name="from"/>
    /// where everything does.
    /// </summary>
    /// <param name="rules">The agency's rules: those in use, and those that wait to be, so that neither change shortens the other's wait.</param>
    /// <param name="witnessed">The classes witnessed at intake, likewise.</param>
    public static IReadOnlyList<(string Category, string Class)> WhileLooseningWaits(
        IReadOnlyList<(string Category, string Class)> from, IReadOnlyList<(string Category, string Class)> to,
        IReadOnlyList<IReadOnlyDictionary<string, EvidenceRetentionRule>> rules, IReadOnlyList<IReadOnlyList<string>> witnessed)
    {
        const string general = EvidenceRetentionClasses.General;
        bool Waits(string was, string becomes) =>
            was != becomes && (was != general || EvidenceRetentionClasses.ByFacts.Any(fact =>
                Loses(EvidenceRetentionClasses.Raised(general, fact), EvidenceRetentionClasses.Raised(becomes, fact), fact is not null)));
        // An item with such facts may lose the second person for a class that outlasts every report: the wait would leave the category's
        // other items, a swab of a new one, meanwhile in a class kept less.
        bool Loses(string was, string becomes, bool byFacts) =>
            was != becomes
            && (rules.Any(r => !r[becomes].MayTakeTheNewItemsOf(r[was]))
                || (witnessed.Any(w => w.Contains(was) && !w.Contains(becomes)) && !(byFacts && rules.All(r => r[becomes].OutlastsEveryReport))));

        var kept = new List<(string Category, string Class)>();
        foreach (var category in to.Concat(from).Select(p => p.Category).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var (was, becomes) = (ClassOf(from, category), ClassOf(to, category));
            kept.Add((category, Waits(was, becomes) ? was : becomes));
        }
        // The merged mapping can outgrow the column; the whole change waits then.
        return Same(kept, to) ? to : Same(kept, from) || Write(kept).Length > MaxValueLength ? from : kept;
    }

    /// <summary>Whether two mappings give every category the same class: order, and a category written as General, change nothing.</summary>
    private static bool Same(IReadOnlyList<(string Category, string Class)> a, IReadOnlyList<(string Category, string Class)> b) =>
        a.Concat(b).All(p => ClassOf(a, p.Category) == ClassOf(b, p.Category));
}

/// <summary>
/// The values of the starter <c>EvidenceCategory</c> picklist items (roadmap 1.11, its picklists table), which the default of
/// <see cref="ConfigurationKeys.EvidenceCategoryClasses"/> maps. Agencies may rename, add and switch off categories; the value
/// of an item never changes.
/// </summary>
public static class EvidenceCategories
{
    public const string GeneralEvidence = "GeneralEvidence";
    public const string Ammunition = "Ammunition";
    public const string Clothing = "Clothing";
    public const string Documents = "Documents";
    public const string Electronics = "Electronics";
    public const string Jewelry = "Jewelry";
    public const string Vehicle = "Vehicle";
    public const string Firearm = "Firearm";
    public const string KnifeOrOtherWeapon = "KnifeOrOtherWeapon";
    public const string ProhibitedItem = "ProhibitedItem";
    public const string Drugs = "Drugs";
    public const string DrugParaphernalia = "DrugParaphernalia";
    public const string Currency = "Currency";
    public const string BiologicalSample = "BiologicalSample";
    public const string BloodOrUrineKit = "BloodOrUrineKit";
    public const string SexualAssaultKit = "SexualAssaultKit";
    public const string DigitalMedia = "DigitalMedia";
}
