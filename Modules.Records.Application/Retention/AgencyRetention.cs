using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Application.Retention;

/// <summary>
/// The agency's records schedule as it is in force (roadmap 1.20R, D5 to D7): its rules and offense bands, with what waits left out and
/// never under the schedule of its state, or of one it left within 30 days. Everything that asks how long a record is kept reads it here.
/// </summary>
internal sealed class AgencyRetention
{
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, RetentionRule>> _rules;
    private readonly IReadOnlyDictionary<string, RetentionBand> _offenseBands;
    private readonly StateProfile _state;

    private AgencyRetention(AgencySettings settings)
    {
        _state = settings.State;
        var schedules = settings.RecordsSchedules;
        _rules = RetentionRuleSet.All.ToDictionary(set => set.Key,
            set => set.AtLeast(set.FromSetting(settings.Effective(set.Key)), schedules), StringComparer.Ordinal);
        _offenseBands = schedules.Aggregate(
            RetentionOffenseBands.FromSetting(settings.Effective(ConfigurationKeys.RetentionOffenseBands)),
            (bands, schedule) => RetentionOffenseBands.AtLeast(bands, schedule.OffenseBands));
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

    /// <summary>The band of an incident's offense, by its NIBRS code.</summary>
    public RetentionBand BandOfOffense(string? nibrsCode) => RetentionOffenseBands.Of(_offenseBands, nibrsCode);

    /// <summary>The band of a charge, by its offense level.</summary>
    public RetentionBand BandOfCharge(OffenseLevel? level) => _state.RetentionBand(level);
}
