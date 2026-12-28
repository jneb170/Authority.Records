using System.Globalization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Release;

/// <summary>
/// The agency's records release settings (roadmap 1.19), read through the settings catalog, and the calendar and
/// deadline policy they make. Every release command reads them here, so the request log, the queue and the settings
/// page agree.
/// </summary>
public sealed record ReleaseSettings(
    StateProfile State,
    int ResponseDays,
    string ResponseDayKind,
    int DueSoonBusinessDays,
    IReadOnlyList<string> ObservedOptionalHolidays,
    IReadOnlyList<DateOnly> ObservedHolidayDays,
    IReadOnlyList<DateOnly> NonBusinessDays,
    string IssueSeparation,
    string CopyMarking,
    string RedactionNotice,
    string NondisclosureCitation,
    string OfficerTitle = "",
    string LetterAddressLine = "",
    string? FeeRatesStored = null,
    string? LargeStaffStored = null)
{
    /// <summary>The agency's confirmed rates for copies (roadmap 3.4); null until an administrator saved them: no estimate is made.</summary>
    public ReleaseFeeRates? FeeRates { get; } = ReleaseFeeRates.TryParse(FeeRatesStored);

    /// <summary>Whether the body has more than 15 full-time employees, for the deposit threshold; null until answered.</summary>
    public bool? LargeStaff { get; } = NibrsSettings.Canonical(LargeStaffStored) switch
    {
        NibrsSettings.Yes => true,
        NibrsSettings.No => false,
        _ => null,
    };

    /// <summary>The line every page of a release copy starts with, before the request number and the agency's own line.</summary>
    public const string PublicCopyLine = "Public release copy.";

    public PublicRecordsCalendar Calendar { get; } = new(State, ObservedOptionalHolidays, ObservedHolidayDays, NonBusinessDays);

    public ReleaseDeadlinePolicy Policy => new(State, Calendar, ResponseDays, ResponseDayKind);

    /// <summary>True when nobody who decided a copy's contents may issue it (decision D19).</summary>
    public bool RequiresAnotherIssuer => IssueSeparation != ReleaseRequests.PreparerMayIssue;

    public static async Task<ReleaseSettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return new ReleaseSettings(
            settings.State,
            settings.EffectiveInt(ConfigurationKeys.ReleaseResponseDays),
            settings.Effective(ConfigurationKeys.ReleaseResponseDayKind) ?? ReleaseRequests.BusinessDays,
            settings.EffectiveInt(ConfigurationKeys.ReleaseDueSoonBusinessDays),
            ReleaseSettingValues.OptionalHolidays(settings.Effective(ConfigurationKeys.ReleaseObservedOptionalHolidays)),
            ReleaseSettingValues.Dates(settings.Effective(ConfigurationKeys.ReleaseObservedHolidayDays)),
            ReleaseSettingValues.Dates(settings.Effective(ConfigurationKeys.ReleaseNonBusinessDays)),
            settings.Effective(ConfigurationKeys.ReleaseIssueSeparation) ?? ReleaseRequests.AnotherUser,
            settings.Effective(ConfigurationKeys.ReleaseCopyMarking) ?? "",
            settings.Effective(ConfigurationKeys.ReleaseRedactionNotice) ?? "",
            NondisclosureReleaseCitations.FromConfigValue(settings.Effective(ConfigurationKeys.NondisclosureReleaseCitation)),
            settings.Effective(ConfigurationKeys.ReleaseOfficerTitle) ?? "",
            settings.Effective(ConfigurationKeys.ReleaseLetterAddressLine) ?? "",
            settings.Effective(ConfigurationKeys.ReleaseFeeRates),
            settings.Effective(ConfigurationKeys.ReleaseLargeStaff));
    }
}

/// <summary>Parsing and checking the stored forms of the release settings, shared by the catalog and the reader.</summary>
public static class ReleaseSettingValues
{
    public const string None = "None";
    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>Optional holiday codes in catalog order, or null when a code is unknown. "None" or blank is the empty list.</summary>
    public static IReadOnlyList<string>? TryParseOptionalHolidays(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), None, StringComparison.OrdinalIgnoreCase))
            return [];
        var asked = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var known = asked.Select(a => global::Modules.Records.Domain.Common.OptionalHolidays.All
            .FirstOrDefault(c => string.Equals(c, a, StringComparison.OrdinalIgnoreCase))).ToList();
        return known.Any(k => k is null) ? null : global::Modules.Records.Domain.Common.OptionalHolidays.All.Where(known.Contains).ToList();
    }

    public static IReadOnlyList<string> OptionalHolidays(string? value) => TryParseOptionalHolidays(value) ?? [];

    public static string CanonicalOptionalHolidays(string value) =>
        TryParseOptionalHolidays(value) is { } codes ? (codes.Count == 0 ? None : string.Join(",", codes)) : value.Trim();

    /// <summary>The dates of a comma-separated list, distinct and in order; null when one does not parse or is out of range.</summary>
    public static IReadOnlyList<DateOnly>? TryParseDates(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];
        var dates = new SortedSet<DateOnly>();
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!DateOnly.TryParseExact(part, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                || date.Year is < 2000 or > 2100)
                return null;
            dates.Add(date);
        }
        return dates.ToList();
    }

    public static IReadOnlyList<DateOnly> Dates(string? value) => TryParseDates(value) ?? [];

    public static string CanonicalDates(string value) =>
        TryParseDates(value) is { } dates
            ? string.Join(",", dates.Select(d => d.ToString(DateFormat, CultureInfo.InvariantCulture)))
            : value.Trim();

    /// <summary>The years in which <paramref name="dates"/> holds more than <paramref name="perYear"/> days.</summary>
    public static IReadOnlyList<int> YearsOver(IEnumerable<DateOnly> dates, int perYear) =>
        dates.GroupBy(d => d.Year).Where(g => g.Count() > perYear).Select(g => g.Key).Order().ToList();
}
