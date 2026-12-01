namespace Modules.Records.Application.Reports.Running;

/// <summary>A run of agency-local days, both ends included.</summary>
public sealed record ReportDateRange(DateOnly From, DateOnly To)
{
    public int FromDay => From.DayNumber;
    public int ToDay => To.DayNumber;

    /// <summary>How many days the range holds.</summary>
    public int Days => ToDay - FromDay + 1;

    public bool Contains(DateOnly date) => date >= From && date <= To;

    /// <summary>The range moved back by <paramref name="days"/> days.</summary>
    public ReportDateRange ShiftDays(int days) => new(From.AddDays(-days), To.AddDays(-days));

    /// <summary>
    /// The same month-and-day cut-off a year earlier (D4): 29 February compares with 28 February, as
    /// <see cref="DateOnly.AddYears"/> reads it.
    /// </summary>
    public ReportDateRange YearEarlier() => new(From.AddYears(-1), To.AddYears(-1));

    /// <summary>The part of this range inside <paramref name="other"/>, or null when they do not meet.</summary>
    public ReportDateRange? Within(ReportDateRange other)
    {
        var from = From > other.From ? From : other.From;
        var to = To < other.To ? To : other.To;
        return from <= to ? new ReportDateRange(from, to) : null;
    }
}

/// <summary>
/// The period a run covers and the periods it is compared with (D4): the prior period of the same length, and the same
/// period last year. A relative period is resolved against the day of the run in the agency's calendar.
/// </summary>
public sealed record ReportPeriod(ReportDateRange Current, ReportDateRange? Prior, ReportDateRange? LastYear, DateOnly Today)
{
    /// <summary>The days within which a recent report may still be written, reviewed or classified (D4).</summary>
    public const int ProvisionalDays = 30;

    /// <summary>Every range a run reads: the period, then each comparison.</summary>
    public IReadOnlyList<ReportDateRange> Ranges =>
        new[] { Current, Prior, LastYear }.OfType<ReportDateRange>().ToList();

    /// <summary>The period ends within the last 30 days, so its figures are provisional (D4).</summary>
    public bool Provisional => Current.To.DayNumber > Today.DayNumber - ProvisionalDays;

    public static ReportPeriod Resolve(ReportParameters parameters, DateOnly today)
    {
        var current = parameters.Relative switch
        {
            ReportRelativePeriod.Last7Days => new ReportDateRange(today.AddDays(-6), today),
            ReportRelativePeriod.Last28Days => new ReportDateRange(today.AddDays(-27), today),
            ReportRelativePeriod.MonthToDate => new ReportDateRange(new DateOnly(today.Year, today.Month, 1), today),
            ReportRelativePeriod.YearToDate => new ReportDateRange(new DateOnly(today.Year, 1, 1), today),
            _ => new ReportDateRange(parameters.From!.Value, parameters.To!.Value),
        };

        // A range starting in year 1 has no year before it, nor room before it for a prior period.
        var canGoBack = current.From.Year > 1 && current.FromDay > current.Days;
        var prior = canGoBack && parameters.Comparison is ReportComparison.PriorPeriod or ReportComparison.Both
            ? current.ShiftDays(current.Days)
            : null;
        var lastYear = canGoBack && parameters.Comparison is ReportComparison.SamePeriodLastYear or ReportComparison.Both
            ? current.YearEarlier()
            : null;
        return new ReportPeriod(current, prior, lastYear, today);
    }
}
