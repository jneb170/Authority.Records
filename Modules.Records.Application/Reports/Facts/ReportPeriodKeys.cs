using System.Linq.Expressions;

namespace Modules.Records.Application.Reports.Facts;

/// <summary>
/// How a fact row's stored date (D3) places it in a period of a grouping: integer arithmetic on the date's year, month
/// and day number, so the same query translates on PostgreSQL and on the SQLite tests, and no time-zone conversion ever
/// runs in SQL. Each key is a whole number that sorts as the periods do:
/// <list type="bullet">
/// <item>a day: its day number (<see cref="DateOnly.DayNumber"/>);</item>
/// <item>a week: the day number of its first day, the agency's <c>ReportWeekStartsOn</c>;</item>
/// <item>a 28-day period: the day number of its first day, counted in steps of 28 from <c>ReportPeriodAnchorDate</c>
/// (before the anchor as well as after it);</item>
/// <item>a month: year × 100 + month (202611);</item>
/// <item>a quarter: year × 10 + quarter (20264);</item>
/// <item>a year: the year;</item>
/// <item>a fiscal year: the year it ends in, starting in <c>ReportFiscalYearStartMonth</c> (October 2026 starts fiscal
/// 2027 for an October start; a January start makes it the calendar year).</item>
/// </list>
/// <see cref="KeyOf(ReportPeriodGrouping, ReportSettings, DateOnly)"/> is the same rule in memory, and
/// <see cref="FirstDayOf"/> turns a key back into the period's first day.
/// </summary>
public static class ReportPeriodKeys
{
    /// <summary>
    /// The key of a fact's date under <paramref name="grouping"/>, as an expression over the fact's stored year, month
    /// and day number.
    /// </summary>
    public static Expression<Func<TFact, int>> Of<TFact>(
        ReportPeriodGrouping grouping,
        ReportSettings settings,
        Expression<Func<TFact, int>> year,
        Expression<Func<TFact, int>> month,
        Expression<Func<TFact, int>> day)
    {
        var rule = Rule(grouping, settings);
        var fact = Expression.Parameter(typeof(TFact), "fact");
        var body = new Substitute(new Dictionary<ParameterExpression, Expression>
        {
            [rule.Parameters[0]] = Rebind(year, fact),
            [rule.Parameters[1]] = Rebind(month, fact),
            [rule.Parameters[2]] = Rebind(day, fact),
        }).Visit(rule.Body);
        return Expression.Lambda<Func<TFact, int>>(body, fact);
    }

    /// <summary>The key of <paramref name="date"/> under <paramref name="grouping"/>, as the query computes it.</summary>
    public static int KeyOf(ReportPeriodGrouping grouping, ReportSettings settings, DateOnly date) =>
        Rule(grouping, settings).Compile()(date.Year, date.Month, date.DayNumber);

    /// <summary>The first day of the period whose key is <paramref name="key"/>.</summary>
    public static DateOnly FirstDayOf(ReportPeriodGrouping grouping, ReportSettings settings, int key) => grouping switch
    {
        ReportPeriodGrouping.Day or ReportPeriodGrouping.Week or ReportPeriodGrouping.TwentyEightDays => DateOnly.FromDayNumber(key),
        ReportPeriodGrouping.Month => new DateOnly(key / 100, key % 100, 1),
        ReportPeriodGrouping.Quarter => new DateOnly(key / 10, (key % 10 - 1) * 3 + 1, 1),
        ReportPeriodGrouping.Year => new DateOnly(key, 1, 1),
        ReportPeriodGrouping.FiscalYear => settings.FiscalYearStartMonth == 1
            ? new DateOnly(key, 1, 1)
            : new DateOnly(key - 1, settings.FiscalYearStartMonth, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(grouping), grouping, null),
    };

    private static Expression<Func<int, int, int, int>> Rule(ReportPeriodGrouping grouping, ReportSettings settings)
    {
        switch (grouping)
        {
            case ReportPeriodGrouping.Day:
                return (y, m, d) => d;

            case ReportPeriodGrouping.Week:
                // Day number 0 (1 January of year 1) was a Monday, so a day's DayOfWeek is (d + 1) % 7. Every operand is
                // positive, so % means the same on both providers.
                var start = (int)settings.WeekStartsOn;
                return (y, m, d) => d - (d + 1 - start + 7) % 7;

            case ReportPeriodGrouping.TwentyEightDays:
                // Days before the anchor fall in the periods before it: the remainder is made positive first, because %
                // keeps the sign of a negative dividend in C#, in PostgreSQL and in SQLite alike.
                var anchor = settings.PeriodAnchorDate.DayNumber;
                return (y, m, d) => d - ((d - anchor) % 28 + 28) % 28;

            case ReportPeriodGrouping.Month:
                return (y, m, d) => y * 100 + m;

            case ReportPeriodGrouping.Quarter:
                return (y, m, d) => y * 10 + (m - 1) / 3 + 1;

            case ReportPeriodGrouping.Year:
                return (y, m, d) => y;

            case ReportPeriodGrouping.FiscalYear:
                var first = settings.FiscalYearStartMonth;
                return first == 1
                    ? (y, m, d) => y
                    : (y, m, d) => m >= first ? y + 1 : y;

            default:
                throw new ArgumentOutOfRangeException(nameof(grouping), grouping, null);
        }
    }

    private static Expression Rebind<TFact>(Expression<Func<TFact, int>> selector, ParameterExpression fact) =>
        new Substitute(new Dictionary<ParameterExpression, Expression> { [selector.Parameters[0]] = fact }).Visit(selector.Body);

    private sealed class Substitute(IReadOnlyDictionary<ParameterExpression, Expression> map) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            map.TryGetValue(node, out var replacement) ? replacement : base.VisitParameter(node);
    }
}

/// <summary>A date as a fact row stores it (D3): the date, its year and month, and its day number.</summary>
public readonly record struct ReportDate(DateOnly Date, int Year, int Month, int Day)
{
    public static ReportDate Of(DateOnly date) => new(date, date.Year, date.Month, date.DayNumber);

    public static ReportDate Of(DateTime wallClock) => Of(DateOnly.FromDateTime(wallClock));
}
