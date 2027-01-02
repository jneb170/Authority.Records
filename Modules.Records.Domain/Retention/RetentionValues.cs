using System.Globalization;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Retention;

/// <summary>
/// What kinds of record a retention schedule sets a period for (roadmap 1.20R, D2). Fixed, because a series decides which tables a
/// destruction would reach; an agency maps each to the item of its own control schedule (<see cref="RetentionRule.ScheduleItem"/>).
/// </summary>
public static class RetentionSeries
{
    /// <summary>An incident with its case and every arrest and citation linked to it (D1): kept or destroyed whole.</summary>
    public const string IncidentFamily = "IncidentFamily";

    /// <summary>An arrest linked to no incident.</summary>
    public const string ArrestAlone = "ArrestAlone";

    /// <summary>A citation linked to no incident.</summary>
    public const string CitationAlone = "CitationAlone";

    /// <summary>A name, vehicle or property item that no record refers to any more.</summary>
    public const string IndexEntry = "IndexEntry";

    public static readonly IReadOnlyList<string> All = [IncidentFamily, ArrestAlone, CitationAlone, IndexEntry];

    /// <summary>The series whose period goes by the gravest offense (<see cref="RetentionBand"/>).</summary>
    public static readonly IReadOnlyList<string> Reports = [IncidentFamily, ArrestAlone, CitationAlone];

    public static bool IsReport(string series) => Reports.Contains(series);

    /// <summary>What the series holds, as written in a sentence.</summary>
    public static string Label(string series) => series switch
    {
        IncidentFamily => "incident reports with their arrests, citations and cases",
        ArrestAlone => "arrests with no incident",
        CitationAlone => "citations with no incident",
        IndexEntry => "names, vehicles and property no record refers to",
        _ => throw new ArgumentOutOfRangeException(nameof(series), series, null),
    };
}

/// <summary>
/// How grave the gravest offense of a report is, for its retention period (roadmap 1.20R, D4). The bands are the product's, so that an
/// agency can express its schedule; which offense level is in which comes from <see cref="StateProfile.RetentionBand"/>.
/// </summary>
public enum RetentionBand
{
    /// <summary>The gravest, and anything not known: a gap in the data keeps the record.</summary>
    A = 0,
    B = 1,
    C = 2,
    D = 3,
    E = 4,

    /// <summary>No offense at all.</summary>
    N = 5,
}

public static class RetentionBands
{
    public static readonly IReadOnlyList<RetentionBand> All = Enum.GetValues<RetentionBand>();

    /// <summary>The bands an offense can be in, the gravest first.</summary>
    public static readonly IReadOnlyList<RetentionBand> OfOffenses = [.. All.Where(b => b != RetentionBand.N)];

    /// <summary>The gravest of <paramref name="bands"/>, or <see cref="RetentionBand.N"/> when there is none.</summary>
    public static RetentionBand Gravest(IEnumerable<RetentionBand> bands) => bands.Append(RetentionBand.N).Min();

    /// <summary>The band <paramref name="value"/> names by its letter, in either case, or null. A number names none.</summary>
    public static RetentionBand? Find(string value) =>
        All.Where(b => string.Equals(b.ToString(), value.Trim(), StringComparison.OrdinalIgnoreCase)).Select(b => (RetentionBand?)b).FirstOrDefault();

    /// <summary>The band as written in a sentence.</summary>
    public static string Label(RetentionBand band) => band == RetentionBand.N ? "band N (no offense)" : $"band {band}";
}

/// <summary>
/// How long an agency keeps a series, or one band of a report series (roadmap 1.20R, D5): forever, or whole years after the series' clock
/// (<see cref="RetentionEligibility"/>), with the item of its control schedule that says so. Written <c>Keep</c> or
/// <c>10y|item</c> followed by any of the flag words below, each after a <c>|</c>.
/// </summary>
public sealed record RetentionRule
{
    public const int MaxYears = 100;
    public const int MaxScheduleItemLength = 40;

    /// <summary>The characters the written form uses between its parts, which an item can't hold.</summary>
    public const string Separators = ",|=";

    /// <summary>Flag words of the written form. A rule that has no word for a flag has the flag's default.</summary>
    public const string NotOnStateScheduleWord = "NotOnStateSchedule";
    public const string WithoutConclusionWord = "WithoutConclusion";
    public const string KeepUnclearedWord = "KeepUncleared";
    public const string UnclearedTooWord = "UnclearedToo";

    private RetentionRule(int? years, string? scheduleItem, bool notOnStateSchedule, bool conclusionRequired, bool unclearedKeeps)
    {
        Years = years;
        ScheduleItem = scheduleItem;
        NotOnStateSchedule = notOnStateSchedule;
        ConclusionRequired = conclusionRequired;
        UnclearedKeeps = unclearedKeeps;
    }

    /// <summary>Kept forever: every rule's default. A schedule that destroys is a decision only the agency takes.</summary>
    public static RetentionRule Keep { get; } = new(null, null, false, true, true);

    /// <summary>The whole years counted after the clock; null where the records are kept.</summary>
    public int? Years { get; }

    public bool IsKeep => Years is null;

    /// <summary>The item of the agency's control schedule the years rest on; null only for <see cref="Keep"/>.</summary>
    public string? ScheduleItem { get; }

    /// <summary>The state's schedule doesn't list these records, so a destruction asks for the notice such records take (D20).</summary>
    public bool NotOnStateSchedule { get; }

    /// <summary>An arrest, a citation or a filing whose prosecution isn't recorded as concluded keeps the report (D12).</summary>
    public bool ConclusionRequired { get; }

    /// <summary>
    /// An offense that isn't cleared keeps the report: a Group A one, and where the state's schedule keeps every uncleared report, any
    /// (<see cref="StateRecordsSchedule.KeepsUncleared"/>).
    /// </summary>
    public bool UnclearedKeeps { get; }

    /// <summary>The rule for one band of a report series.</summary>
    public static RetentionRule ForReports(
        int years, string scheduleItem, RetentionBand band, bool notOnStateSchedule = false, bool conclusionRequired = true, bool? unclearedKeeps = null) =>
        new(Checked(years), CheckedItem(scheduleItem), notOnStateSchedule, conclusionRequired, unclearedKeeps ?? UnclearedKeepsByDefault(band));

    /// <summary>The rule for a series that isn't a report's: it has no prosecution and no offense to wait for.</summary>
    public static RetentionRule ForOthers(int years, string scheduleItem, bool notOnStateSchedule = false) =>
        new(Checked(years), CheckedItem(scheduleItem), notOnStateSchedule, conclusionRequired: false, unclearedKeeps: false);

    /// <summary>Whether an uncleared offense keeps a report of <paramref name="band"/> unless the rule says otherwise: the two gravest.</summary>
    public static bool UnclearedKeepsByDefault(RetentionBand band) => band is RetentionBand.A or RetentionBand.B;

    private static int Checked(int years) =>
        years is >= 0 and <= MaxYears ? years : throw new ArgumentOutOfRangeException(nameof(years), years, $"A rule counts 0 to {MaxYears} years.");

    private static string CheckedItem(string item) =>
        ItemProblem(item) is { } problem ? throw new ArgumentException(problem, nameof(item)) : item.Trim();

    /// <summary>Why <paramref name="item"/> can't name an item of the agency's schedule, or null.</summary>
    public static string? ItemProblem(string? item)
    {
        var text = item?.Trim() ?? string.Empty;
        return text.Length == 0 ? "a period needs the item of the agency's records schedule it rests on, for example 10y|item"
            : text.Length > MaxScheduleItemLength ? $"a schedule item has at most {MaxScheduleItemLength} characters"
            : text.Any(c => Separators.Contains(c) || char.IsControl(c)) ? "a schedule item can't hold a comma, an equals sign or a vertical bar"
            : null;
    }

    /// <summary>
    /// Whether nothing kept under <paramref name="than"/> is let go sooner, or with less asked first, under this rule. The schedule item
    /// is only a reference: changing it alone is neither.
    /// </summary>
    public bool IsAtLeastAsStrictAs(RetentionRule than) =>
        KeepsAtLeastAsLongAs(than) && (IsKeep || NotOnStateSchedule || !than.NotOnStateSchedule);

    /// <summary>
    /// <see cref="IsAtLeastAsStrictAs"/> but for the notice (<see cref="NotOnStateSchedule"/>), which one band may take and another not.
    /// </summary>
    public bool KeepsAtLeastAsLongAs(RetentionRule than) =>
        IsKeep || (Years >= than.Years && (ConclusionRequired || !than.ConclusionRequired) && (UnclearedKeeps || !than.UnclearedKeeps));

    /// <summary>The loosest rule at least as strict as this one and <paramref name="other"/>; the item is that of whichever gives the years.</summary>
    public RetentionRule StricterWith(RetentionRule other)
    {
        if (IsAtLeastAsStrictAs(other))
            return this;
        if (other.IsAtLeastAsStrictAs(this))
            return other;
        var longer = other.Years > Years ? other : this;
        return new RetentionRule(longer.Years, longer.ScheduleItem, NotOnStateSchedule || other.NotOnStateSchedule,
            ConclusionRequired || other.ConclusionRequired, UnclearedKeeps || other.UnclearedKeeps);
    }

    /// <summary>
    /// The rule counting at least <paramref name="years"/>, and waiting for what is asked here as well. The item stays, or is
    /// <paramref name="scheduleItem"/> where that is given and the years are raised.
    /// </summary>
    internal RetentionRule WithAtLeast(int years, bool conclusionRequired = false, bool unclearedKeeps = false, string? scheduleItem = null) =>
        IsKeep
            ? this
            : new RetentionRule(Math.Max(Years!.Value, years), Years < years ? scheduleItem ?? ScheduleItem : ScheduleItem, NotOnStateSchedule,
                ConclusionRequired || conclusionRequired, UnclearedKeeps || unclearedKeeps);

    /// <summary>The same rule of records the state's schedule lists (<see cref="NotOnStateSchedule"/>).</summary>
    internal RetentionRule OnStateSchedule() => new(Years, ScheduleItem, notOnStateSchedule: false, ConclusionRequired, UnclearedKeeps);

    /// <summary>The written form, for <paramref name="band"/> of a report series, or for another series where it is null.</summary>
    public string Write(RetentionBand? band)
    {
        if (IsKeep)
            return nameof(Keep);
        var parts = new List<string> { $"{Years!.Value.ToString(CultureInfo.InvariantCulture)}y", ScheduleItem! };
        if (NotOnStateSchedule)
            parts.Add(NotOnStateScheduleWord);
        if (band is { } of)
        {
            if (!ConclusionRequired)
                parts.Add(WithoutConclusionWord);
            if (UnclearedKeeps != UnclearedKeepsByDefault(of))
                parts.Add(UnclearedKeeps ? KeepUnclearedWord : UnclearedTooWord);
        }
        return string.Join('|', parts);
    }

    /// <summary>Reads a written rule for <paramref name="band"/> of a report series, or for another series where it is null.</summary>
    internal static bool TryParse(string text, RetentionBand? band, out RetentionRule rule, out string? error)
    {
        rule = Keep;
        error = null;
        var parts = text.Split('|', StringSplitOptions.TrimEntries);
        if (parts.Length == 1 && string.Equals(parts[0], nameof(Keep), StringComparison.OrdinalIgnoreCase))
            return true;

        if (parts[0].Length < 2 || parts[0][^1] is not ('y' or 'Y')
            || !int.TryParse(parts[0][..^1].TrimEnd(), NumberStyles.None, CultureInfo.InvariantCulture, out var years) || years > MaxYears)
        {
            error = $"write Keep, or 0y to {MaxYears}y (whole years) and the item of the agency's records schedule, for example 10y|item";
            return false;
        }

        var item = parts.Length > 1 ? parts[1] : null;
        if (ItemProblem(item) is { } problem)
        {
            error = problem;
            return false;
        }
        if (FlagWords.Contains(item!, StringComparer.OrdinalIgnoreCase))
        {
            error = $"the schedule item comes before {item}";
            return false;
        }

        bool notOnSchedule = false, conclusionRequired = band is not null;
        bool? unclearedKeeps = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var word in parts.Skip(2))
        {
            var known = FlagWords.FirstOrDefault(w => string.Equals(w, word, StringComparison.OrdinalIgnoreCase));
            if (known is null || !seen.Add(known))
            {
                error = $"'{word}' is not one of {string.Join(", ", band is null ? [NotOnStateScheduleWord] : FlagWords)}, or is written twice";
                return false;
            }
            if (band is null && known != NotOnStateScheduleWord)
            {
                error = $"{known} is for reports only";
                return false;
            }
            switch (known)
            {
                case NotOnStateScheduleWord:
                    notOnSchedule = true;
                    break;
                case WithoutConclusionWord:
                    conclusionRequired = false;
                    break;
                default:
                    if (unclearedKeeps is not null)
                    {
                        error = $"write {KeepUnclearedWord} or {UnclearedTooWord}, not both";
                        return false;
                    }
                    unclearedKeeps = known == KeepUnclearedWord;
                    break;
            }
        }
        rule = band is { } of ? ForReports(years, item!, of, notOnSchedule, conclusionRequired, unclearedKeeps) : ForOthers(years, item!, notOnSchedule);
        return true;
    }

    private static readonly string[] FlagWords = [NotOnStateScheduleWord, WithoutConclusionWord, KeepUnclearedWord, UnclearedTooWord];

    public override string ToString() => IsKeep ? nameof(Keep) : $"{Years}y|{ScheduleItem}";
}

/// <summary>What one rule of a <see cref="RetentionRuleSet"/> is for: a band of a report series, or a whole other series.</summary>
public sealed record RetentionRuleSlot(string Series, RetentionBand? Band)
{
    /// <summary>The name the rule is written under.</summary>
    public string Name => Band?.ToString() ?? Series;

    /// <summary>What the rule keeps, as written in a sentence.</summary>
    public string Label => Band is { } band ? $"{RetentionSeries.Label(Series)}, {RetentionBands.Label(band)}" : RetentionSeries.Label(Series);
}

/// <summary>
/// The part of an agency's schedule one setting holds (roadmap 1.20R, D5), written <c>A=Keep,B=25y|item</c>. The schedule is one setting
/// for each report series and one for the rest, because a stored value has 500 characters and a rule names its schedule item. What a value
/// leaves out is kept, and the stored form names every rule, so an agency reads its whole policy in one place.
/// </summary>
public sealed class RetentionRuleSet
{
    private RetentionRuleSet(string key, IReadOnlyList<RetentionRuleSlot> slots)
    {
        Key = key;
        Slots = slots;
        DefaultValue = Write(slots.ToDictionary(s => s.Name, _ => RetentionRule.Keep, StringComparer.Ordinal));
    }

    public static readonly RetentionRuleSet Incidents = Report(ConfigurationKeys.RecordsRetentionRulesIncidents, RetentionSeries.IncidentFamily);
    public static readonly RetentionRuleSet Arrests = Report(ConfigurationKeys.RecordsRetentionRulesArrests, RetentionSeries.ArrestAlone);
    public static readonly RetentionRuleSet Citations = Report(ConfigurationKeys.RecordsRetentionRulesCitations, RetentionSeries.CitationAlone);

    /// <summary>The series that are not reports; roadmap 1.20R PR 7 adds its own here.</summary>
    public static readonly RetentionRuleSet Others = new(ConfigurationKeys.RecordsRetentionRulesOther, [new RetentionRuleSlot(RetentionSeries.IndexEntry, null)]);

    public static readonly IReadOnlyList<RetentionRuleSet> All = [Incidents, Arrests, Citations, Others];

    private static RetentionRuleSet Report(string key, string series) =>
        new(key, [.. RetentionBands.All.Select(b => new RetentionRuleSlot(series, b))]);

    /// <summary>The set that holds <paramref name="series"/>.</summary>
    public static RetentionRuleSet Of(string series) => All.First(s => s.Slots.Any(r => r.Series == series));

    public string Key { get; }

    /// <summary>What has a rule, in the order it is written: the gravest band first.</summary>
    public IReadOnlyList<RetentionRuleSlot> Slots { get; }

    /// <summary>Every rule <c>Keep</c>.</summary>
    public string DefaultValue { get; }

    /// <summary>The stored form: every rule, in <see cref="Slots"/> order.</summary>
    public string Write(IReadOnlyDictionary<string, RetentionRule> rules) =>
        string.Join(",", Slots.Select(s => $"{s.Name}={rules[s.Name].Write(s.Band)}"));

    /// <summary>Reads <c>Name=Rule</c> pairs in any order and letter case, each name once; what is not named is kept.</summary>
    public bool TryParse(string? value, out IReadOnlyDictionary<string, RetentionRule> rules, out string? error)
    {
        var parsed = Slots.ToDictionary(s => s.Name, _ => RetentionRule.Keep, StringComparer.Ordinal);
        rules = parsed;
        error = null;
        var parts = (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            error = $"give Name=Rule pairs separated by commas, for example {Slots[0].Name}=Keep.";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var read = new Dictionary<string, RetentionRule>(parsed, StringComparer.Ordinal);
        foreach (var part in parts)
        {
            var equals = part.IndexOf('=');
            var typed = (equals < 0 ? part : part[..equals]).Trim();
            if (equals < 0 || Slots.FirstOrDefault(s => string.Equals(s.Name, typed, StringComparison.OrdinalIgnoreCase)) is not { } slot)
            {
                error = $"'{part}' does not name what the rule is for. Write Name=Rule, where the name is one of {string.Join(", ", Slots.Select(s => s.Name))}.";
                return false;
            }
            if (!RetentionRule.TryParse(part[(equals + 1)..], slot.Band, out var rule, out var problem))
            {
                error = $"'{part}' has no rule: {problem}.";
                return false;
            }
            if (!seen.Add(slot.Name))
            {
                error = $"{slot.Name} is given two rules.";
                return false;
            }
            read[slot.Name] = rule;
        }
        rules = read;
        return true;
    }

    /// <summary>The agency's rules. Everything is kept when the value is unset or cannot be read.</summary>
    public IReadOnlyDictionary<string, RetentionRule> FromSetting(string? value)
    {
        TryParse(value, out var rules, out _);
        return rules;
    }

    public static bool KeepsEverything(IReadOnlyDictionary<string, RetentionRule> rules) => rules.Values.All(r => r.IsKeep);

    /// <summary>
    /// Why the rules can't stand together, or null: a graver band is kept at least as long as a lesser one, with no less asked. A graver
    /// offense added to a report that has one, or an offense put in a graver band, then never lets the report go sooner.
    /// </summary>
    public string? OrderProblem(IReadOnlyDictionary<string, RetentionRule> rules)
    {
        var bands = Slots.Where(s => s.Band is not (null or RetentionBand.N)).ToList();
        foreach (var (graver, lesser) in bands.Zip(bands.Skip(1)))
        {
            if (!rules[graver.Name].KeepsAtLeastAsLongAs(rules[lesser.Name]))
                return $"{graver.Name} is graver than {lesser.Name}, so it must be kept at least as long, and wait for a prosecution or an uncleared offense wherever {lesser.Name} does.";
        }
        return null;
    }

    /// <summary>
    /// <paramref name="rules"/> with each one a state's schedule does not allow raised to what it asks (D7), and then each graver band to
    /// what the lesser ones have come to (<see cref="OrderProblem"/>).
    /// </summary>
    public IReadOnlyDictionary<string, RetentionRule> AtLeast(IReadOnlyDictionary<string, RetentionRule> rules, IEnumerable<StateRecordsSchedule> schedules)
    {
        var raised = new Dictionary<string, RetentionRule>(rules, StringComparer.Ordinal);
        foreach (var schedule in schedules)
        {
            foreach (var slot in Slots)
                raised[slot.Name] = schedule.AtLeast(raised[slot.Name], slot);
        }

        var ofOffenses = Slots.Where(s => s.Band is not (null or RetentionBand.N)).Reverse().ToList();
        foreach (var (lesser, graver) in ofOffenses.Zip(ofOffenses.Skip(1)))
        {
            if (!raised[graver.Name].KeepsAtLeastAsLongAs(raised[lesser.Name]))
                raised[graver.Name] = raised[graver.Name].StricterWith(raised[lesser.Name]);
        }
        return raised;
    }

    /// <summary>
    /// <paramref name="rules"/> as they stand in the agency's own state, whose schedule is <paramref name="own"/>: raised to what it asks
    /// (<see cref="AtLeast"/>), and no longer saying that it doesn't list what it does, which a rule written in another state may. A state the agency
    /// has left takes that word out of nothing: its schedule is not the one the word is about.
    /// </summary>
    public IReadOnlyDictionary<string, RetentionRule> InState(IReadOnlyDictionary<string, RetentionRule> rules, StateRecordsSchedule own) =>
        AtLeast(Slots.ToDictionary(s => s.Name, s => own.AsListed(rules[s.Name], s), StringComparer.Ordinal), [own]);

    /// <summary>
    /// The rules that hold while a change <paramref name="from"/> one set <paramref name="to"/> another waits (D6): each at least as strict
    /// as both. The same as <paramref name="to"/> where nothing in it is looser.
    /// </summary>
    public IReadOnlyDictionary<string, RetentionRule> WhileLooseningWaits(
        IReadOnlyDictionary<string, RetentionRule> from, IReadOnlyDictionary<string, RetentionRule> to) =>
        Slots.ToDictionary(s => s.Name, s => to[s.Name].StricterWith(from[s.Name]), StringComparer.Ordinal);
}
