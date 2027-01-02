using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Application.Retention;

/// <summary>
/// The agency's records schedule as it is in force (roadmap 1.20R, D5 to D7): its rules and offense bands, with what waits left out and
/// never under the schedule of its state, or of one it left within 30 days. An offense is as grave as the gravest of those states has it, so a
/// move to a state that tells offenses apart more finely lets nothing go sooner for those days either. Everything that asks how long a record
/// is kept reads it here.
/// </summary>
internal sealed class AgencyRetention
{
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, RetentionRule>> _rules;

    /// <summary>The agency's state first, then those it left; with each, the bands the agency's own table comes to there.</summary>
    private readonly IReadOnlyList<(StateProfile State, IReadOnlyDictionary<string, RetentionBand> OffenseBands)> _states;

    private AgencyRetention(AgencySettings settings)
    {
        _states =
        [
            .. settings.RetentionStates.Select(s =>
                (s, RetentionOffenseBands.FromSetting(settings.EffectiveIn(s, ConfigurationKeys.RetentionOffenseBands)))),
        ];
        _rules = RetentionRuleSet.All.ToDictionary(set => set.Key,
            set => set.AtLeast(set.FromSetting(settings.Effective(set.Key)), settings.RecordsSchedules), StringComparer.Ordinal);
        Zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        Today = DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(settings.ReadAtUtc, Zone));
    }

    public static AgencyRetention Of(AgencySettings settings) => new(settings);

    /// <summary>The agency's calendar, which every day of the schedule is on.</summary>
    public TimeZoneInfo Zone { get; }

    /// <summary>The agency's day when its settings were read.</summary>
    public DateOnly Today { get; }

    public RetentionRule Rule(string series, RetentionBand? band) =>
        _rules[RetentionRuleSet.Of(series).Key][new RetentionRuleSlot(series, band).Name];

    /// <summary>
    /// The rule of a family of reports: the one for its gravest offense, and never under what a state's schedule has any of its
    /// <paramref name="reports"/> kept by itself (<see cref="StateRecordsSchedule.AtLeastWith"/>).
    /// </summary>
    public RetentionRule Rule(string series, RetentionBand? band, IEnumerable<RetentionRuleSlot> reports) =>
        reports.Aggregate(Rule(series, band), (rule, report) => _states.Aggregate(rule,
            (raised, s) => s.State.RecordsSchedule.AtLeastWith(raised, report, cite: s.State.Code == _states[0].State.Code)));

    /// <summary>
    /// Whether a report counts as uncleared for any offense or charge of it that no arrest or citation has cleared
    /// (<see cref="StateRecordsSchedule.KeepsUncleared"/>), rather than for a Group A offense not cleared in any way.
    /// </summary>
    public bool CountsEveryUnclearedReport => _states.Any(s => s.State.RecordsSchedule.KeepsUncleared is not null);

    /// <summary>The band of an incident's offense, by its NIBRS code.</summary>
    public RetentionBand BandOfOffense(string? nibrsCode) => _states.Min(s => RetentionOffenseBands.Of(s.OffenseBands, nibrsCode));

    /// <summary>The band of a charge, by its offense level.</summary>
    public RetentionBand BandOfCharge(OffenseLevel? level) => _states.Min(s => s.State.RetentionBand(level));
}
