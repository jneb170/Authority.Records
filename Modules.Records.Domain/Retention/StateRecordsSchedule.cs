using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Retention;

public enum RetentionFloorKind
{
    /// <summary>The state's period has not been read into the system.</summary>
    NotOnFile = 0,

    /// <summary>At least so many whole years after the series' clock.</summary>
    Years = 1,

    /// <summary>Kept forever.</summary>
    Permanent = 2,

    /// <summary>The state's schedule leaves the period to the agency.</summary>
    AgencyDecides = 3,
}

/// <summary>
/// The least a state's records schedule has a series, or a band of one, kept (roadmap 1.20R, D7), with the item and edition that says so.
/// </summary>
public sealed record RetentionFloor
{
    private RetentionFloor(RetentionFloorKind kind, int years, string? citation, string? item = null)
    {
        Kind = kind;
        Years = years;
        Citation = citation;
        Item = item;
    }

    public static RetentionFloor NotOnFile { get; } = new(RetentionFloorKind.NotOnFile, 0, null);

    /// <param name="item">The number of the schedule's item alone, as a rule names one (<see cref="RetentionRule.ScheduleItem"/>).</param>
    public static RetentionFloor AtLeast(int years, string citation, string? item = null) =>
        years is >= 0 and <= RetentionRule.MaxYears
            ? new(RetentionFloorKind.Years, years, citation, item)
            : throw new ArgumentOutOfRangeException(nameof(years), years, null);

    public static RetentionFloor Permanent(string citation) => new(RetentionFloorKind.Permanent, 0, citation);

    public static RetentionFloor AgencyDecides(string citation) => new(RetentionFloorKind.AgencyDecides, 0, citation);

    public RetentionFloorKind Kind { get; }

    /// <summary>The years of <see cref="RetentionFloorKind.Years"/>; 0 for any other kind.</summary>
    public int Years { get; }

    /// <summary>The state schedule's item and edition; null where nothing is on file.</summary>
    public string? Citation { get; }

    /// <summary>The item's number alone, where it is on file.</summary>
    public string? Item { get; }
}

/// <summary>
/// What the system knows of the schedule a state issues for local records (roadmap 1.20R, D7 and D8). Where the state issues one, a period
/// that has not been read into the system can't be shortened from "forever"; where none is on file for the state at all, the agency's own
/// adopted schedule is the authority and any rule may be saved.
/// </summary>
public sealed class StateRecordsSchedule
{
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, RetentionFloor>> _floors;

    /// <param name="floors">By series and then by the rule's name (<see cref="RetentionRuleSlot.Name"/>); what it leaves out is not on file.</param>
    /// <param name="offenseBands">The band of each NIBRS code the schedule sorts; what it leaves out has none.</param>
    public StateRecordsSchedule(bool isIssued,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, RetentionFloor>>? floors = null,
        IReadOnlyDictionary<string, RetentionBand>? offenseBands = null)
    {
        IsIssued = isIssued;
        _floors = floors ?? new Dictionary<string, IReadOnlyDictionary<string, RetentionFloor>>();
        OffenseBands = offenseBands ?? new Dictionary<string, RetentionBand>();
    }

    /// <summary>No schedule on file for the state.</summary>
    public static StateRecordsSchedule None { get; } = new(isIssued: false);

    /// <summary>Texas issues schedules for local governments' records (<see cref="TexasRetentionSchedule"/>).</summary>
    public static StateRecordsSchedule Texas { get; } = TexasRetentionSchedule.Schedule();

    /// <summary>The state issues a schedule its agencies can't go under.</summary>
    public bool IsIssued { get; }

    public IReadOnlyDictionary<string, RetentionBand> OffenseBands { get; }

    /// <summary>
    /// For a code <see cref="OffenseBands"/> leaves out because the schedule's table does not settle it: the least band an agency may place it
    /// in, which is that of the gravest offense the table does give it, or gives the codes the state reports in its place. Unplaced, the code is in
    /// no band, so in the gravest.
    /// </summary>
    public IReadOnlyDictionary<string, RetentionBand> LeastPlacedBands { get; init; } = new Dictionary<string, RetentionBand>();

    /// <summary>
    /// The agency's table of offense bands as it stands under this schedule: each code no lesser than <see cref="OffenseBands"/> has it, and
    /// one the agency places no lesser than <see cref="LeastPlacedBands"/> does.
    /// </summary>
    public IReadOnlyDictionary<string, RetentionBand> Graded(IReadOnlyDictionary<string, RetentionBand> agency) =>
        RetentionOffenseBands.AtLeast(agency, OffenseBands).ToDictionary(
            b => b.Key,
            b => LeastPlacedBands.TryGetValue(b.Key, out var least) && b.Value > least ? least : b.Value,
            StringComparer.Ordinal);

    /// <summary>The codes <paramref name="agency"/> has in a lesser band than the schedule allows, for a refusal.</summary>
    public IReadOnlyList<string> PlacedUnder(IReadOnlyDictionary<string, RetentionBand> agency) =>
        RetentionOffenseBands.Under(agency, OffenseBands.Concat(LeastPlacedBands).ToDictionary(b => b.Key, b => b.Value, StringComparer.Ordinal));

    /// <summary>
    /// The item that has a report kept, in every band, while no arrest or citation has cleared an offense or a charge on it, an exceptional
    /// clearance being none; null where the schedule on file says nothing of it, and each rule decides.
    /// </summary>
    public string? KeepsUncleared { get; init; }

    /// <summary>
    /// The item that lets a report go only once the end of each prosecution is known, so that no rule can do without it; null where the
    /// schedule on file says nothing of it.
    /// </summary>
    public string? AsksForConclusion { get; init; }

    public RetentionFloor Floor(RetentionRuleSlot slot) =>
        _floors.TryGetValue(slot.Series, out var ofSeries) && ofSeries.TryGetValue(slot.Name, out var floor) ? floor : RetentionFloor.NotOnFile;

    public RetentionFloor Floor(string series, RetentionBand? band) => Floor(new RetentionRuleSlot(series, band));

    /// <summary>Whether the state's schedule lists the series, so that no rule may say it doesn't.</summary>
    private bool Lists(string series) =>
        _floors.TryGetValue(series, out var ofSeries) && ofSeries.Values.Any(f => f.Kind != RetentionFloorKind.NotOnFile);

    /// <summary>Whether the schedule leaves nothing but <c>Keep</c> for <paramref name="floor"/>.</summary>
    private bool OnlyKeep(RetentionFloor floor) =>
        floor.Kind == RetentionFloorKind.Permanent || (floor.Kind == RetentionFloorKind.NotOnFile && IsIssued);

    private bool KeepsUnclearedOf(RetentionRuleSlot slot) => KeepsUncleared is not null && slot.Series == RetentionSeries.IncidentFamily;

    private bool AsksForConclusionOf(RetentionRuleSlot slot) => AsksForConclusion is not null && slot.Band is not null;

    /// <summary><paramref name="rule"/> without <see cref="RetentionRule.NotOnStateSchedule"/>, where this schedule lists the series.</summary>
    internal RetentionRule AsListed(RetentionRule rule, RetentionRuleSlot slot) =>
        rule.NotOnStateSchedule && Lists(slot.Series) ? rule.OnStateSchedule() : rule;

    /// <summary><paramref name="rule"/>, raised to the least the schedule allows.</summary>
    public RetentionRule AtLeast(RetentionRule rule, RetentionRuleSlot slot)
    {
        var floor = Floor(slot);
        return OnlyKeep(floor)
            ? RetentionRule.Keep
            : rule.WithAtLeast(floor.Years, conclusionRequired: AsksForConclusionOf(slot), unclearedKeeps: KeepsUnclearedOf(slot));
    }

    /// <summary>
    /// <paramref name="rule"/>, the rule of a whole report family, raised to what the schedule has <paramref name="report"/>, one report of it,
    /// kept by itself: a combined record is kept as long as the part of it that is kept longest. An arrest kept 75 years keeps its incident.
    /// </summary>
    /// <param name="cite">
    /// False for a state the agency has left, as another state's schedule is never cited to it; otherwise a period the schedule raises rests
    /// on the schedule's item.
    /// </param>
    public RetentionRule AtLeastWith(RetentionRule rule, RetentionRuleSlot report, bool cite)
    {
        var floor = Floor(report);
        return OnlyKeep(floor) ? RetentionRule.Keep : rule.WithAtLeast(floor.Years, scheduleItem: cite ? floor.Item : null);
    }

    /// <summary>
    /// The rule that lets records go as soon as the schedule allows, with the schedule's own item: what an agency's settings page offers, and
    /// nothing applies by itself. <c>Keep</c> where no number of years is on file.
    /// </summary>
    public RetentionRule Least(RetentionRuleSlot slot) => Floor(slot) is { Kind: RetentionFloorKind.Years, Item: { } item } floor
        ? slot.Band is { } band
            ? RetentionRule.ForReports(floor.Years, item, band, unclearedKeeps: KeepsUnclearedOf(slot) ? true : null)
            : RetentionRule.ForOthers(floor.Years, item)
        : RetentionRule.Keep;

    /// <summary>
    /// Why the schedule doesn't allow <paramref name="rule"/>, as one sentence, or null. <paramref name="cite"/> is false for a state the
    /// agency has left, as another state's schedule is never cited to it.
    /// </summary>
    public string? Problem(RetentionRule rule, RetentionRuleSlot slot, bool cite = true)
    {
        if (rule.IsKeep)
            return null;
        var floor = Floor(slot);
        string Cited(string? item) => cite && item is not null ? $" ({item})" : string.Empty;
        if (floor.Kind == RetentionFloorKind.NotOnFile && IsIssued)
            return $"{slot.Name} can only be Keep: no period of the state's records schedule can be applied to {slot.Label} here.";
        if (floor.Kind == RetentionFloorKind.Permanent)
            return $"{slot.Name} can only be Keep: the state's records schedule has {slot.Label} kept permanently{Cited(floor.Citation)}.";
        if (floor.Kind == RetentionFloorKind.Years && rule.Years < floor.Years)
            return $"{slot.Name} can't be less than {floor.Years}y, the least the state's records schedule has {slot.Label} kept{Cited(floor.Citation)}.";
        if (rule.NotOnStateSchedule && Lists(slot.Series))
            return $"{slot.Name} can't say {RetentionRule.NotOnStateScheduleWord}: the state's records schedule lists {RetentionSeries.Label(slot.Series)}.";
        if (!rule.ConclusionRequired && AsksForConclusionOf(slot))
            return $"{slot.Name} can't say {RetentionRule.WithoutConclusionWord}: the state's records schedule counts only once the end of each prosecution is known{Cited(AsksForConclusion)}.";
        if (!rule.UnclearedKeeps && KeepsUnclearedOf(slot))
            return $"{slot.Name} {(RetentionRule.UnclearedKeepsByDefault(slot.Band!.Value) ? $"can't say {RetentionRule.UnclearedTooWord}" : $"must say {RetentionRule.KeepUnclearedWord}")}: " +
                   $"the state's records schedule has a report kept while an offense on it is not cleared{Cited(KeepsUncleared)}.";
        return null;
    }

    /// <summary>The first thing in <paramref name="rules"/> the schedule doesn't allow, as one sentence, or null.</summary>
    public string? Problem(RetentionRuleSet set, IReadOnlyDictionary<string, RetentionRule> rules, bool cite = true) =>
        set.Slots.Select(s => Problem(rules[s.Name], s, cite)).FirstOrDefault(p => p is not null);
}
