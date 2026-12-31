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
    private RetentionFloor(RetentionFloorKind kind, int years, string? citation)
    {
        Kind = kind;
        Years = years;
        Citation = citation;
    }

    public static RetentionFloor NotOnFile { get; } = new(RetentionFloorKind.NotOnFile, 0, null);

    public static RetentionFloor AtLeast(int years, string citation) =>
        years is >= 0 and <= RetentionRule.MaxYears
            ? new(RetentionFloorKind.Years, years, citation)
            : throw new ArgumentOutOfRangeException(nameof(years), years, null);

    public static RetentionFloor Permanent(string citation) => new(RetentionFloorKind.Permanent, 0, citation);

    public static RetentionFloor AgencyDecides(string citation) => new(RetentionFloorKind.AgencyDecides, 0, citation);

    public RetentionFloorKind Kind { get; }

    /// <summary>The years of <see cref="RetentionFloorKind.Years"/>; 0 for any other kind.</summary>
    public int Years { get; }

    /// <summary>The state schedule's item and edition; null where nothing is on file.</summary>
    public string? Citation { get; }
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
    /// <param name="offenseBands">The band of each NIBRS Group A code the schedule sorts; what it leaves out has none.</param>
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

    /// <summary>
    /// Texas issues schedules for local governments' records. Their periods are not on file: roadmap 1.20R PR 3 enters them from the
    /// schedules' own text, and until then an agency there can only keep.
    /// </summary>
    public static StateRecordsSchedule Texas { get; } = new(isIssued: true);

    /// <summary>The state issues a schedule its agencies can't go under.</summary>
    public bool IsIssued { get; }

    public IReadOnlyDictionary<string, RetentionBand> OffenseBands { get; }

    public RetentionFloor Floor(RetentionRuleSlot slot) =>
        _floors.TryGetValue(slot.Series, out var ofSeries) && ofSeries.TryGetValue(slot.Name, out var floor) ? floor : RetentionFloor.NotOnFile;

    public RetentionFloor Floor(string series, RetentionBand? band) => Floor(new RetentionRuleSlot(series, band));

    /// <summary>Whether the state's schedule lists the series, so that no rule may say it doesn't.</summary>
    private bool Lists(string series) =>
        _floors.TryGetValue(series, out var ofSeries) && ofSeries.Values.Any(f => f.Kind != RetentionFloorKind.NotOnFile);

    /// <summary>Whether the schedule leaves nothing but <c>Keep</c> for <paramref name="floor"/>.</summary>
    private bool OnlyKeep(RetentionFloor floor) =>
        floor.Kind == RetentionFloorKind.Permanent || (floor.Kind == RetentionFloorKind.NotOnFile && IsIssued);

    /// <summary><paramref name="rule"/>, raised to the least the schedule allows.</summary>
    public RetentionRule AtLeast(RetentionRule rule, RetentionRuleSlot slot)
    {
        var floor = Floor(slot);
        return OnlyKeep(floor) ? RetentionRule.Keep : floor.Kind == RetentionFloorKind.Years ? rule.WithAtLeast(floor.Years) : rule;
    }

    /// <summary>
    /// Why the schedule doesn't allow <paramref name="rule"/>, as one sentence, or null. <paramref name="cite"/> is false for a state the
    /// agency has left, as another state's schedule is never cited to it.
    /// </summary>
    public string? Problem(RetentionRule rule, RetentionRuleSlot slot, bool cite = true)
    {
        if (rule.IsKeep)
            return null;
        var floor = Floor(slot);
        var source = cite && floor.Citation is { } citation ? $" ({citation})" : string.Empty;
        if (floor.Kind == RetentionFloorKind.NotOnFile && IsIssued)
            return $"{slot.Name} can only be Keep: the period the state's records schedule sets for {slot.Label} is not on file.";
        if (floor.Kind == RetentionFloorKind.Permanent)
            return $"{slot.Name} can only be Keep: the state's records schedule has {slot.Label} kept permanently{source}.";
        if (floor.Kind == RetentionFloorKind.Years && rule.Years < floor.Years)
            return $"{slot.Name} can't be less than {floor.Years}y, the least the state's records schedule has {slot.Label} kept{source}.";
        if (rule.NotOnStateSchedule && Lists(slot.Series))
            return $"{slot.Name} can't say {RetentionRule.NotOnStateScheduleWord}: the state's records schedule lists {RetentionSeries.Label(slot.Series)}.";
        return null;
    }

    /// <summary>The first thing in <paramref name="rules"/> the schedule doesn't allow, as one sentence, or null.</summary>
    public string? Problem(RetentionRuleSet set, IReadOnlyDictionary<string, RetentionRule> rules, bool cite = true) =>
        set.Slots.Select(s => Problem(rules[s.Name], s, cite)).FirstOrDefault(p => p is not null);
}
