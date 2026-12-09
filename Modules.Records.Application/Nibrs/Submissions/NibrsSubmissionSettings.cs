using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>
/// What a month's NIBRS submission reads of the agency's settings (roadmap 1.15, "Settings"), read once per preparation and
/// passed to every report's build, so every report in it is built against the same values: what the projection reads
/// (<see cref="Nibrs"/>: the state, ORI, cargo theft, time zone, arrest type map and drug priority, exactly as the tracker
/// reads them), the first month reported from here (D21), whether a report with errors is held (D5) and the day a month falls
/// due. D19's re-check, which runs first and updates only stored statuses, reads the projection's settings itself.
/// </summary>
/// <param name="StartMonth">The first day of <c>NibrsSubmissionStartMonth</c>; null when it is not set (preparing is refused until it is).</param>
/// <param name="HoldsReportsWithErrors"><c>NibrsHoldReportsWithErrors</c>, Yes by default (owner decision 2).</param>
/// <param name="DueDay"><c>NibrsSubmissionDueDay</c>, the 15th of the following month by default.</param>
public sealed record NibrsSubmissionSettings(AgencyNibrsSettings Nibrs, DateOnly? StartMonth, bool HoldsReportsWithErrors, int DueDay)
{
    public StateProfile State => Nibrs.State;

    public string? Ori => Nibrs.Ori;

    public Guid AgencyId => Nibrs.AgencyId;

    /// <summary>The agency's date now.</summary>
    public DateOnly Today(DateTime utcNow) => Nibrs.Today(utcNow);

    public static async Task<NibrsSubmissionSettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var nibrs = await AgencyNibrsSettings.GetAsync(db, agencyId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        DateOnly? start = NibrsSettings.TryParseStartMonth(settings.Effective(ConfigurationKeys.NibrsSubmissionStartMonth), out var first)
            ? first
            : null;
        return new NibrsSubmissionSettings(
            nibrs,
            start,
            NibrsSettings.HoldsReportsWithErrors(settings.Effective(ConfigurationKeys.NibrsHoldReportsWithErrors)),
            NibrsSettings.SubmissionDueDay(settings.Effective(ConfigurationKeys.NibrsSubmissionDueDay)));
    }
}
