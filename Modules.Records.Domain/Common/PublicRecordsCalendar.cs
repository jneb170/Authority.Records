using System.Globalization;

namespace Modules.Records.Domain.Common;

/// <summary>A holiday a state's public records law does not count as a business day.</summary>
/// <param name="Code">Stable code, e.g. "Thanksgiving".</param>
/// <param name="Name">As the statute names it, e.g. "Thanksgiving Day".</param>
/// <param name="Citation">The provision that makes it a holiday, e.g. "Gov't Code 662.003(a)(8)".</param>
/// <param name="DateIn">The day it falls on in a given year.</param>
public sealed record StatutoryHoliday(string Code, string Name, string Citation, Func<int, DateOnly> DateIn);

/// <summary>
/// The optional holidays an agency's officer for public information may observe, which then are not business days
/// (Texas: Gov't Code 552.0031(c) and 662.003(c), read 2026-11-27). Stored by code in
/// <see cref="ConfigurationKeys.ReleaseObservedOptionalHolidays"/>.
/// </summary>
public static class OptionalHolidays
{
    public const string GoodFriday = "GoodFriday";
    public const string RoshHashanah = "RoshHashanah";
    public const string YomKippur = "YomKippur";

    public static readonly IReadOnlyList<string> All = [GoodFriday, RoshHashanah, YomKippur];

    public static string Label(string code) => code switch
    {
        GoodFriday => "Good Friday",
        RoshHashanah => "Rosh Hashanah",
        YomKippur => "Yom Kippur",
        _ => code,
    };

    /// <summary>
    /// The days the optional holiday falls on in <paramref name="year"/> (the days themselves, not the evening before).
    /// 662.003(c) speaks of "the days on which" each falls: Rosh Hashanah is two days, 1 and 2 Tishrei.
    /// </summary>
    public static IReadOnlyList<DateOnly> DatesIn(string code, int year) => code switch
    {
        GoodFriday => [HolidayRules.EasterSunday(year).AddDays(-2)],
        RoshHashanah => [Tishrei(year, 1), Tishrei(year, 2)],
        YomKippur => [Tishrei(year, 10)],
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Unknown optional holiday."),
    };

    // The Hebrew year that begins in the autumn of a Gregorian year is that year plus 3761; .NET numbers Tishrei 1.
    private static DateOnly Tishrei(int year, int day) =>
        DateOnly.FromDateTime(new HebrewCalendar().ToDateTime(year + 3761, 1, day, 0, 0, 0, 0));
}

/// <summary>Date rules the holiday statutes use.</summary>
public static class HolidayRules
{
    /// <summary>The <paramref name="n"/>th <paramref name="day"/> of a month, e.g. the third Monday in January.</summary>
    public static DateOnly Nth(int year, int month, DayOfWeek day, int n)
    {
        var first = new DateOnly(year, month, 1);
        var offset = ((int)day - (int)first.DayOfWeek + 7) % 7;
        return first.AddDays(offset + (7 * (n - 1)));
    }

    /// <summary>The last <paramref name="day"/> of a month, e.g. the last Monday in May.</summary>
    public static DateOnly Last(int year, int month, DayOfWeek day)
    {
        var last = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var offset = ((int)last.DayOfWeek - (int)day + 7) % 7;
        return last.AddDays(-offset);
    }

    /// <summary>Easter Sunday in the Gregorian calendar (the anonymous Gregorian algorithm).</summary>
    public static DateOnly EasterSunday(int year)
    {
        var a = year % 19;
        var b = year / 100;
        var c = year % 100;
        var d = b / 4;
        var e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = ((19 * a) + b - d - g + 15) % 30;
        var i = c / 4;
        var k = c % 4;
        var l = (32 + (2 * e) + (2 * i) - h - k) % 7;
        var m = (a + (11 * h) + (22 * l)) / 451;
        var month = (h + l - (7 * m) + 114) / 31;
        var day = ((h + l - (7 * m) + 114) % 31) + 1;
        return new DateOnly(year, month, day);
    }
}

/// <summary>
/// The business days of one agency for public records deadlines (roadmap 1.19): weekends; the statutory holidays of
/// its state's profile; the optional holidays it observes; the Friday or Monday on which it observes a weekend
/// holiday, where it records one; and the days it designated as nonbusiness days. Texas: Gov't Code 552.0031 (read
/// 2026-11-27). An agency can add only the days the statute lets it add; a statutory holiday is never a business day.
/// </summary>
public sealed class PublicRecordsCalendar
{
    private readonly StateProfile _state;
    private readonly IReadOnlySet<string> _optional;
    private readonly IReadOnlySet<DateOnly> _observed;
    private readonly IReadOnlySet<DateOnly> _designated;
    private readonly Dictionary<int, IReadOnlyDictionary<DateOnly, string>> _byYear = [];

    /// <param name="observedOptionalHolidays">Codes from <see cref="OptionalHolidays"/>; ignored where the state has none.</param>
    /// <param name="observedHolidayDays">
    /// The days on which the agency observes a statutory holiday that falls on a weekend (Texas: 552.0031(e), the
    /// Friday before or the Monday after, whichever the body observes). Only such days count; any other is ignored.
    /// </param>
    /// <param name="designatedNonBusinessDays">The agency's designated nonbusiness days (Texas: 552.0031(f)).</param>
    public PublicRecordsCalendar(
        StateProfile state,
        IEnumerable<string>? observedOptionalHolidays = null,
        IEnumerable<DateOnly>? observedHolidayDays = null,
        IEnumerable<DateOnly>? designatedNonBusinessDays = null)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _optional = state.HasOptionalPublicRecordsHolidays
            ? (observedOptionalHolidays ?? []).Where(OptionalHolidays.All.Contains).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>();
        _observed = (observedHolidayDays ?? []).Where(d => WeekendHolidayObservedOn(state, d) is not null).ToHashSet();
        _designated = (designatedNonBusinessDays ?? []).ToHashSet();
    }

    /// <summary>
    /// The statutory holiday a day could be the observed day of: the Friday before a Saturday holiday or the Monday after
    /// a Sunday one, or the Monday after a Saturday holiday or the Friday before a Sunday one (552.0031(e) lets the body
    /// choose). Null when the day is no such day.
    /// </summary>
    public static StatutoryHoliday? WeekendHolidayObservedOn(StateProfile state, DateOnly day)
    {
        if (day.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Monday))
            return null;
        // A Friday observes the next day or two (Saturday, Sunday); a Monday the previous day or two (Sunday, Saturday).
        var weekend = day.DayOfWeek == DayOfWeek.Friday ? new[] { day.AddDays(1), day.AddDays(2) } : [day.AddDays(-1), day.AddDays(-2)];
        foreach (var holiday in state.StatutoryPublicRecordsHolidays)
            foreach (var date in weekend)
                if (holiday.DateIn(date.Year) == date)
                    return holiday;
        return null;
    }

    /// <summary>True when <paramref name="day"/> counts as a business day.</summary>
    public bool IsBusinessDay(DateOnly day) => WhyNotBusinessDay(day) is null;

    /// <summary>Why <paramref name="day"/> is not a business day ("Saturday", "Thanksgiving Day, Gov't Code 662.003(a)(8)"), or null.</summary>
    public string? WhyNotBusinessDay(DateOnly day)
    {
        if (day.DayOfWeek == DayOfWeek.Saturday) return "Saturday";
        if (day.DayOfWeek == DayOfWeek.Sunday) return "Sunday";
        if (HolidaysIn(day.Year).TryGetValue(day, out var why))
            return why;
        if (_observed.Contains(day) && WeekendHolidayObservedOn(_state, day) is { } observed)
            return $"{observed.Name} observed, {_state.WeekendHolidayObservanceCitation}";
        return _designated.Contains(day) ? "Designated nonbusiness day" : null;
    }

    /// <summary>
    /// The <paramref name="days"/>th business day after <paramref name="from"/>: the day itself is not counted, as the
    /// statute counts "the 10th business day after the date of receiving". Zero returns <paramref name="from"/>.
    /// </summary>
    public DateOnly AddBusinessDays(DateOnly from, int days)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(days);
        var day = from;
        var counted = 0;
        while (counted < days)
        {
            day = day.AddDays(1);
            if (IsBusinessDay(day))
                counted++;
        }
        return day;
    }

    /// <summary>
    /// Business days from the day after <paramref name="from"/> up to and including <paramref name="to"/>: how many
    /// business days remain until a deadline. Negative when <paramref name="to"/> is earlier.
    /// </summary>
    public int BusinessDaysUntil(DateOnly from, DateOnly to)
    {
        if (to == from) return 0;
        var (start, end, sign) = to > from ? (from, to, 1) : (to, from, -1);
        var count = 0;
        for (var day = start.AddDays(1); day <= end; day = day.AddDays(1))
            if (IsBusinessDay(day))
                count++;
        return sign * count;
    }

    /// <summary>The days that are not business days for a reason other than the weekend, between two dates inclusive.</summary>
    public IReadOnlyList<(DateOnly Date, string Reason)> NonBusinessWeekdays(DateOnly from, DateOnly to)
    {
        var result = new List<(DateOnly, string)>();
        for (var day = from; day <= to; day = day.AddDays(1))
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && WhyNotBusinessDay(day) is { } why)
                result.Add((day, why));
        return result;
    }

    private IReadOnlyDictionary<DateOnly, string> HolidaysIn(int year)
    {
        if (_byYear.TryGetValue(year, out var cached))
            return cached;

        var days = new Dictionary<DateOnly, string>();
        void Add(DateOnly date, string why) => days.TryAdd(date, why);

        foreach (var holiday in _state.StatutoryPublicRecordsHolidays)
            Add(holiday.DateIn(year), $"{holiday.Name}, {holiday.Citation}");

        foreach (var code in _optional)
            foreach (var date in OptionalHolidays.DatesIn(code, year))
                Add(date, $"{OptionalHolidays.Label(code)} (observed optional holiday), {_state.OptionalHolidayCitation}");

        _byYear[year] = days;
        return days;
    }
}
