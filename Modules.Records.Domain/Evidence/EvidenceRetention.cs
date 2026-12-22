using System.Globalization;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Domain.Evidence;

/// <summary>What the days of a retention rule count from (roadmap 1.11, D12).</summary>
public enum EvidenceRetentionTrigger
{
    /// <summary>The day the item was taken in, by the server's time of its submission (owner, 9 December 2026).</summary>
    Intake = 0,

    /// <summary>The day the last of what keeps the item ended: see <see cref="EvidenceRetention.EligibleOn"/>.</summary>
    ReportClosed = 1,

    /// <summary>No date at all: the prosecutor's sign-off makes the item eligible (PR 5a).</summary>
    OnSignOff = 2,
}

/// <summary>
/// How long an agency keeps a kind of evidence (roadmap 1.11, D12), written <c>Intake:n</c>, <c>ReportClosed:n</c> (n whole days) or
/// <c>OnSignOff</c>.
/// </summary>
public sealed record EvidenceRetentionRule
{
    /// <summary>The most days a rule may name: about a hundred years.</summary>
    public const int MaxDays = 36_500;

    /// <summary>Forty years, the longest any class is kept by the count of days: a sexual assault kit's.</summary>
    public const int FortyYears = 14_610;

    private EvidenceRetentionRule(EvidenceRetentionTrigger trigger, int days)
    {
        Trigger = trigger;
        Days = days;
    }

    public EvidenceRetentionTrigger Trigger { get; }

    /// <summary>The days counted; 0 for <see cref="EvidenceRetentionTrigger.OnSignOff"/>.</summary>
    public int Days { get; }

    public static EvidenceRetentionRule OnSignOff { get; } = new(EvidenceRetentionTrigger.OnSignOff, 0);

    public static EvidenceRetentionRule AfterIntake(int days) => new(EvidenceRetentionTrigger.Intake, Checked(days));

    public static EvidenceRetentionRule AfterReportClosed(int days) => new(EvidenceRetentionTrigger.ReportClosed, Checked(days));

    private static int Checked(int days) =>
        days is >= 0 and <= MaxDays ? days : throw new ArgumentOutOfRangeException(nameof(days), days, $"A rule counts 0 to {MaxDays} days.");

    /// <summary>
    /// Whether no item is ever eligible sooner under this rule than under <paramref name="than"/>: the same count, no shorter, or
    /// anything instead of "at once". Two different counts are never compared: which is later depends on when the report closes,
    /// and a sign-off may come any day.
    /// </summary>
    public bool IsAtLeastAsStrictAs(EvidenceRetentionRule than) =>
        than is { Trigger: EvidenceRetentionTrigger.Intake, Days: 0 } || (Trigger == than.Trigger && Days >= than.Days);

    /// <summary>
    /// Whether new items may come under this rule instead of <paramref name="than"/> at once (<see cref="EvidenceCategoryClasses"/>): it
    /// frees none sooner, or it <see cref="OutlastsEveryReport"/>, which is let through because the wait would leave the items meanwhile in
    /// a class kept less.
    /// </summary>
    public bool MayTakeTheNewItemsOf(EvidenceRetentionRule than) => IsAtLeastAsStrictAs(than) || OutlastsEveryReport;

    /// <summary>
    /// Whether the rule asks for a sign-off, as the class of biological evidence does, or counts the 40 years of a kit. A shorter count
    /// from the intake is not one, however many days it names: it can run out while a report is still open.
    /// </summary>
    public bool OutlastsEveryReport =>
        Trigger == EvidenceRetentionTrigger.OnSignOff || (Trigger == EvidenceRetentionTrigger.Intake && Days >= FortyYears);

    /// <summary>The rule <paramref name="value"/> writes, in any letter case, or null.</summary>
    public static EvidenceRetentionRule? Find(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (string.Equals(text, nameof(EvidenceRetentionTrigger.OnSignOff), StringComparison.OrdinalIgnoreCase))
            return OnSignOff;
        var colon = text.IndexOf(':');
        if (colon < 0
            || !int.TryParse(text[(colon + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days)
            || days > MaxDays)
            return null;
        var trigger = text[..colon].Trim();
        return string.Equals(trigger, nameof(EvidenceRetentionTrigger.Intake), StringComparison.OrdinalIgnoreCase) ? AfterIntake(days)
            : string.Equals(trigger, nameof(EvidenceRetentionTrigger.ReportClosed), StringComparison.OrdinalIgnoreCase) ? AfterReportClosed(days)
            : null;
    }

    public override string ToString() => Trigger == EvidenceRetentionTrigger.OnSignOff
        ? nameof(EvidenceRetentionTrigger.OnSignOff)
        : $"{Trigger}:{Days.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>
/// The least a state's law has a class of evidence kept, whatever the agency's settings say and whatever the item is held for
/// (roadmap 1.11, D18). Declared by <see cref="StateProfile.EvidenceRetentionFloors"/>.
/// </summary>
/// <param name="YearsFromIntake">Whole years, counted from the intake (never before the collection the law counts from); null where no
/// passing of time is enough.</param>
/// <param name="Authority">The law, as cited on screen.</param>
public sealed record EvidenceRetentionFloor(string RetentionClass, int? YearsFromIntake, string Authority)
{
    /// <summary>The loosest rule the floor allows: as many days as its years ever hold, or a sign-off.</summary>
    public EvidenceRetentionRule LeastRule => YearsFromIntake is { } years
        ? EvidenceRetentionRule.AfterIntake((years * 365) + ((years + 3) / 4))
        : EvidenceRetentionRule.OnSignOff;

    /// <summary>
    /// Whether a setting may hold <paramref name="rule"/>: a rule that counts what the floor counts is no shorter, and a class kept until
    /// more than time has passed has no count at all. A rule on another count is allowed, since the floor is applied beside it.
    /// </summary>
    public bool Allows(EvidenceRetentionRule rule) => YearsFromIntake is null
        ? rule.Trigger == EvidenceRetentionTrigger.OnSignOff
        : rule.Trigger != EvidenceRetentionTrigger.Intake || rule.IsAtLeastAsStrictAs(LeastRule);

    /// <summary>
    /// The first day the floor has run for an item taken in on <paramref name="takenInOn"/>: the day after its last anniversary, so that
    /// the years are whole at whatever hour it came in. Null where time alone never ends it.
    /// </summary>
    public DateOnly? HasRunOn(DateOnly takenInOn) => YearsFromIntake is { } years ? takenInOn.AddYears(years).AddDays(1) : null;

    /// <summary>The last intake day the floor has run for by <paramref name="today"/> (<see cref="HasRunOn"/>), or null where time never ends it.</summary>
    public DateOnly? LastIntakeRunBy(DateOnly today)
    {
        if (YearsFromIntake is not { } years)
            return null;
        var day = today.AddDays(-1).AddYears(-years);
        // 28 February stands for 29 February too, in a year that has none.
        return HasRunOn(day.AddDays(1)) <= today ? day.AddDays(1) : day;
    }

    /// <summary>What the floor asks, with the law that does: for a refusal, the setting's legal basis and an item the law keeps.</summary>
    public string Text => $"{Asks} ({LeastRule}; {Authority})";

    /// <summary>What the floor asks, without the law: all an agency that has left the state is told, as another state's law is never cited to it.</summary>
    public string Asks => YearsFromIntake is { } years
        ? $"{EvidenceRetentionClasses.Label(RetentionClass)} are kept at least {years} years"
        : $"{EvidenceRetentionClasses.Label(RetentionClass)} is never released by the passing of time alone";
}

/// <summary>
/// Values for <see cref="ConfigurationKeys.EvidenceRetentionRules"/> (roadmap 1.11, D12): a rule for each retention class, for items
/// held as evidence, and for each other reason an item is held, written <c>General=ReportClosed:90,FoundProperty=Intake:30</c>. What a
/// value leaves out has its default, and the stored form names every one, so an agency reads its whole policy in one place.
/// </summary>
public static class EvidenceRetentionRules
{
    /// <summary>The recommended rules (the owner, 6 December 2026).</summary>
    public static readonly IReadOnlyDictionary<string, EvidenceRetentionRule> Default = new Dictionary<string, EvidenceRetentionRule>(StringComparer.Ordinal)
    {
        [EvidenceRetentionClasses.General] = EvidenceRetentionRule.AfterReportClosed(90),
        [EvidenceRetentionClasses.Firearm] = EvidenceRetentionRule.AfterReportClosed(90),
        [EvidenceRetentionClasses.Weapon] = EvidenceRetentionRule.AfterReportClosed(90),
        [EvidenceRetentionClasses.Contraband] = EvidenceRetentionRule.AfterReportClosed(90),
        [EvidenceRetentionClasses.Drugs] = EvidenceRetentionRule.AfterReportClosed(90),
        [EvidenceRetentionClasses.Currency] = EvidenceRetentionRule.AfterReportClosed(90),
        [EvidenceRetentionClasses.Biological] = EvidenceRetentionRule.OnSignOff,
        [EvidenceRetentionClasses.SexualAssaultKit] = EvidenceRetentionRule.AfterIntake(EvidenceRetentionRule.FortyYears), // whatever the state
        [EvidenceRetentionClasses.DigitalMedia] = EvidenceRetentionRule.AfterReportClosed(90),
        [nameof(EvidenceCustodyReason.FoundProperty)] = EvidenceRetentionRule.AfterIntake(30),
        [nameof(EvidenceCustodyReason.Safekeeping)] = EvidenceRetentionRule.AfterIntake(30),
        [nameof(EvidenceCustodyReason.ForDestruction)] = EvidenceRetentionRule.AfterIntake(0),
    };

    /// <summary>What has a rule, in the order it is written: the classes, then the reasons but <see cref="EvidenceCustodyReason.Evidence"/>.</summary>
    public static readonly IReadOnlyList<string> Names =
    [
        .. EvidenceRetentionClasses.All,
        nameof(EvidenceCustodyReason.FoundProperty), nameof(EvidenceCustodyReason.Safekeeping), nameof(EvidenceCustodyReason.ForDestruction),
    ];

    public static string DefaultValue => Write(Default);

    /// <summary>What <paramref name="name"/>'s rule is for, as shown.</summary>
    public static string Label(string name) => name switch
    {
        nameof(EvidenceCustodyReason.FoundProperty) => "Found property",
        nameof(EvidenceCustodyReason.Safekeeping) => "Safekeeping",
        nameof(EvidenceCustodyReason.ForDestruction) => "Turned in for destruction",
        _ => EvidenceRetentionClasses.Label(name),
    };

    /// <summary>The stored form: every rule, in <see cref="Names"/> order.</summary>
    public static string Write(IReadOnlyDictionary<string, EvidenceRetentionRule> rules) =>
        string.Join(",", Names.Select(n => $"{n}={rules[n]}"));

    /// <summary>Parses <c>Name=Rule</c> pairs in any order and letter case, each name once; what is not named has its default.</summary>
    public static bool TryParse(string? value, out IReadOnlyDictionary<string, EvidenceRetentionRule> rules, out string? error)
    {
        rules = Default;
        error = null;
        var parts = (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            error = "give Name=Rule pairs separated by commas, for example General=ReportClosed:90,FoundProperty=Intake:30.";
            return false;
        }

        var parsed = new Dictionary<string, EvidenceRetentionRule>(Default, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            var equals = part.IndexOf('=');
            var typed = (equals < 0 ? part : part[..equals]).Trim();
            if (equals < 0 || Names.FirstOrDefault(n => string.Equals(n, typed, StringComparison.OrdinalIgnoreCase)) is not { } name)
            {
                error = $"'{part}' does not name what the rule is for. Write Name=Rule, where the name is one of {string.Join(", ", Names)}.";
                return false;
            }
            if (EvidenceRetentionRule.Find(part[(equals + 1)..]) is not { } rule)
            {
                error = $"'{part}' has no rule. Use Intake:n or ReportClosed:n, where n is 0 to {EvidenceRetentionRule.MaxDays} whole days, or OnSignOff.";
                return false;
            }
            if (!seen.Add(name))
            {
                error = $"{name} is given two rules.";
                return false;
            }
            parsed[name] = rule;
        }
        rules = parsed;
        return true;
    }

    /// <summary>The agency's rules, or <see cref="Default"/> when the value is unset or cannot be read.</summary>
    public static IReadOnlyDictionary<string, EvidenceRetentionRule> FromSetting(string? value) =>
        value is not null && TryParse(value, out var rules, out _) ? rules : Default;

    /// <summary>
    /// <paramref name="rules"/> with each one a floor does not allow (<see cref="EvidenceRetentionFloor.Allows"/>) raised to the floor's.
    /// </summary>
    public static IReadOnlyDictionary<string, EvidenceRetentionRule> AtLeast(
        IReadOnlyDictionary<string, EvidenceRetentionRule> rules, IReadOnlyList<EvidenceRetentionFloor> floors)
    {
        if (floors.All(f => f.Allows(rules[f.RetentionClass])))
            return rules;
        var raised = new Dictionary<string, EvidenceRetentionRule>(rules, StringComparer.Ordinal);
        foreach (var floor in floors.Where(f => !f.Allows(rules[f.RetentionClass])))
            raised[floor.RetentionClass] = floor.LeastRule;
        return raised;
    }

    /// <summary>
    /// The rules that hold while a change <paramref name="from"/> one set <paramref name="to"/> another waits (D27): each rule the change
    /// makes stricter at once, each other as it was. The same as <paramref name="to"/> where nothing in it is looser.
    /// </summary>
    public static IReadOnlyDictionary<string, EvidenceRetentionRule> WhileLooseningWaits(
        IReadOnlyDictionary<string, EvidenceRetentionRule> from, IReadOnlyDictionary<string, EvidenceRetentionRule> to) =>
        Names.ToDictionary(n => n, n => to[n].IsAtLeastAsStrictAs(from[n]) ? to[n] : from[n], StringComparer.Ordinal);
}

/// <summary>
/// The last days that make an item eligible today: it was taken in on or before <paramref name="TakenInBy"/>, and, where
/// <paramref name="EndedBy"/> says one, the last of what keeps it ended on or before that.
/// </summary>
public sealed record EvidenceRetentionCutoffs(DateOnly TakenInBy, DateOnly? EndedBy);

/// <summary>What keeps an item, as far as it has ended: its reports, the cases on them and the prosecutions they lead to.</summary>
/// <param name="AllEnded">Nothing of it is still open; false too when nothing lists the item.</param>
/// <param name="AnyTimeUnknown">One closed before its time was kept (22 December 2026), so nobody can count from it.</param>
/// <param name="LastKnown">The last day one is known to have ended.</param>
public sealed record EvidenceEnds(bool AllEnded, bool AnyTimeUnknown, DateOnly? LastKnown);

/// <summary>
/// Where the agency's own rules leave an item (roadmap 1.11, D12), told apart as <see cref="EvidenceRetention.EligibleOn"/>'s null is
/// not: a disposition is refused while the days still count, but one no day can free is let go by the sign-offs.
/// </summary>
/// <param name="FreeOn">The latest day a rule gives; null when none gives one.</param>
/// <param name="StillCounting">A rule counts from a close that has not come.</param>
/// <param name="OnSignOff">A rule names no day: the prosecutor's sign-off frees the item.</param>
/// <param name="CloseTimeUnknown">A rule counts from a close whose time nobody kept: the case officer's and the prosecutor's do.</param>
public sealed record EvidenceRetentionStanding(DateOnly? FreeOn, bool StillCounting, bool OnSignOff, bool CloseTimeUnknown);

/// <summary>
/// When evidence may be looked at for disposal (roadmap 1.11, D12 and D13): the date worked out on read, never stored, from the
/// agency's rules, the law's floors and what the records say. An item on hold is never eligible, whatever its date.
/// </summary>
public static class EvidenceRetention
{
    /// <summary>
    /// The rules an item is kept by: its class's when it is held as evidence, else its reason's, and for a class the law keeps
    /// (<paramref name="floors"/>) both, so that calling a kit found property frees nothing.
    /// </summary>
    public static IReadOnlyList<EvidenceRetentionRule> RulesFor(
        EvidenceCustodyReason reason, string retentionClass,
        IReadOnlyDictionary<string, EvidenceRetentionRule> rules, IReadOnlyList<EvidenceRetentionFloor> floors)
    {
        var ofClass = rules[retentionClass];
        if (reason == EvidenceCustodyReason.Evidence)
            return [ofClass];
        return floors.Any(f => f.RetentionClass == retentionClass) ? [rules[reason.ToString()], ofClass] : [rules[reason.ToString()]];
    }

    /// <summary>
    /// The first day an item may be looked at, all days on the agency's calendar: the latest its rules and the floors give. Null when
    /// there is none: a rule waits for a sign-off, a floor no time ends, or a rule counts from a close that has not come.
    /// </summary>
    /// <param name="endedOn">
    /// The day the last of the item's reports, the cases on them and the prosecutions they lead to ended; null while one has not, or
    /// closed before the day was kept.
    /// </param>
    public static DateOnly? EligibleOn(
        EvidenceCustodyReason reason, string retentionClass, DateOnly takenInOn, DateOnly? endedOn,
        IReadOnlyDictionary<string, EvidenceRetentionRule> rules, IReadOnlyList<EvidenceRetentionFloor> floors)
    {
        var latest = DateOnly.MinValue;
        foreach (var date in RulesFor(reason, retentionClass, rules, floors)
                     .Select(r => r.Trigger switch
                     {
                         EvidenceRetentionTrigger.Intake => takenInOn.AddDays(r.Days),
                         EvidenceRetentionTrigger.ReportClosed => endedOn?.AddDays(r.Days),
                         _ => null,
                     })
                     .Concat(floors.Where(f => f.RetentionClass == retentionClass).Select(f => f.HasRunOn(takenInOn))))
        {
            if (date is not { } day)
                return null;
            if (day > latest)
                latest = day;
        }
        return latest;
    }

    /// <summary>
    /// What the agency's rules say of an item for its disposition. The floors only choose the rules here, as in
    /// <see cref="RulesFor"/>: whether one has run is asked beside this (<see cref="EvidenceDispositionRules"/>), as an order can set it aside.
    /// </summary>
    public static EvidenceRetentionStanding StandingOf(
        EvidenceCustodyReason reason, string retentionClass, DateOnly takenInOn, EvidenceEnds ends,
        IReadOnlyDictionary<string, EvidenceRetentionRule> rules, IReadOnlyList<EvidenceRetentionFloor> floors)
    {
        var standing = new EvidenceRetentionStanding(null, false, false, false);
        foreach (var rule in RulesFor(reason, retentionClass, rules, floors))
        {
            var from = rule.Trigger switch
            {
                EvidenceRetentionTrigger.Intake => takenInOn,
                EvidenceRetentionTrigger.ReportClosed => ends.LastKnown,
                _ => null,
            };
            var day = from?.AddDays(rule.Days);
            standing = new EvidenceRetentionStanding(
                day is null || standing.FreeOn > day ? standing.FreeOn : day,
                standing.StillCounting || (rule.Trigger == EvidenceRetentionTrigger.ReportClosed && !ends.AllEnded),
                standing.OnSignOff || rule.Trigger == EvidenceRetentionTrigger.OnSignOff,
                standing.CloseTimeUnknown || (rule.Trigger == EvidenceRetentionTrigger.ReportClosed && ends.AnyTimeUnknown));
        }
        return standing;
    }

    /// <summary>
    /// <see cref="EligibleOn"/> turned around, for a query over many items: the items of this kind eligible by
    /// <paramref name="today"/> are those within these days. Null when none ever is by time.
    /// </summary>
    public static EvidenceRetentionCutoffs? CutoffsOn(
        DateOnly today, EvidenceCustodyReason reason, string retentionClass,
        IReadOnlyDictionary<string, EvidenceRetentionRule> rules, IReadOnlyList<EvidenceRetentionFloor> floors)
    {
        var takenInBy = today;
        DateOnly? endedBy = null;
        foreach (var rule in RulesFor(reason, retentionClass, rules, floors))
        {
            var day = today.AddDays(-rule.Days);
            switch (rule.Trigger)
            {
                case EvidenceRetentionTrigger.Intake:
                    takenInBy = day < takenInBy ? day : takenInBy;
                    break;
                case EvidenceRetentionTrigger.ReportClosed:
                    endedBy = endedBy is { } other && other < day ? other : day;
                    break;
                default:
                    return null;
            }
        }
        foreach (var floor in floors.Where(f => f.RetentionClass == retentionClass))
        {
            if (floor.LastIntakeRunBy(today) is not { } day)
                return null;
            takenInBy = day < takenInBy ? day : takenInBy;
        }
        return new EvidenceRetentionCutoffs(takenInBy, endedBy);
    }
}
