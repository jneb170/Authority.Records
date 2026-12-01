using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;

namespace Modules.Records.Application.Reports.Running;

/// <summary>A record a counted row belongs to: its type (an audit subject type), id and record number.</summary>
public readonly record struct ReportRecordKey(string Type, Guid Id, long Number);

/// <summary>
/// One row a measure counts (D1): which measure, in which row and column of the table, on which date (null for a figure
/// at the time of the run), the record it belongs to, the unit a distinct count counts, and the value a median reads.
/// Both a figure and its drill-down are made from the same items, so a cell's drill-down lists exactly what it counted
/// (D19). A custom report's item also names its <c>Source</c>, the row of its source it came from (its place in the run),
/// so one row in several rows or columns of a multi-valued dimension is told apart from two rows.
/// </summary>
internal sealed record ReportItem(
    string Measure,
    string Row,
    string? Column,
    DateOnly? Date,
    ReportRecordKey Record,
    string Unit,
    decimal? Value = null,
    string? Detail = null,
    int? Source = null);

/// <summary>How a table's columns are made.</summary>
internal enum ReportColumnKind
{
    /// <summary>One column for the whole period.</summary>
    None,

    /// <summary>One column per period of a grouping (D3), placed by each item's date.</summary>
    Period,

    /// <summary>One column per value of a dimension (an area, a status), placed by each item's column key.</summary>
    Categorical,
}

/// <summary>
/// What a report's evaluation hands the table: the measures shown in order, the rows and columns, the items, and the
/// measures only computed beside them (a rate's terms). <see cref="Build"/> makes the result's cells, totals and
/// comparisons; <see cref="Select"/> picks a cell's items for its drill-down. Neither decides what counts: the items do.
/// </summary>
internal sealed class ReportTable
{
    /// <summary>The key of the column, and of the drill-down's column, that totals the other columns.</summary>
    public const string TotalColumn = "total";

    public required IReadOnlyList<string> Measures { get; init; }
    public required IReadOnlyList<ReportHeading> Rows { get; init; }
    public ReportColumnKind ColumnKind { get; init; } = ReportColumnKind.None;

    /// <summary>The period grouping, for <see cref="ReportColumnKind.Period"/>.</summary>
    public ReportPeriodGrouping Grouping { get; init; } = ReportPeriodGrouping.Month;

    /// <summary>The column headings, for <see cref="ReportColumnKind.Categorical"/>.</summary>
    public IReadOnlyList<ReportHeading> CategoricalColumns { get; init; } = [];

    public required IReadOnlyList<ReportItem> Items { get; init; }

    /// <summary>Whether the result has a total row (false where rows overlap and a total would mislead).</summary>
    public bool HasTotalRow { get; init; } = true;

    /// <summary>
    /// Counts each unit once in every figure, a total included (a builder report, 1.28): a row whose dimension holds several
    /// values (an offense's weapons) is an item in each of their rows, and is still one offense in the total. A count is
    /// then of distinct units, and a median reads each unit's value once; the drill-down lists each unit once.
    /// </summary>
    public bool CountsUnits { get; init; }

    /// <summary>The headings of the columns, the total column included where there are several.</summary>
    public IReadOnlyList<ReportHeading> Columns(ReportPeriod period, ReportSettings settings) => ColumnKind switch
    {
        ReportColumnKind.None => [],
        ReportColumnKind.Categorical => [.. CategoricalColumns, new ReportHeading(TotalColumn, "Total")],
        _ => [.. PeriodColumns(period.Current, settings).Select(c => c.Heading), new ReportHeading(TotalColumn, "Total")],
    };

    /// <summary>The result's rows, total and comparisons.</summary>
    public (IReadOnlyList<ReportHeading> Columns, IReadOnlyList<ReportRow> Rows, ReportRow? Total) Build(ReportPeriod period, ReportSettings settings)
    {
        var columns = ColumnWindows(period, settings);
        var cellCount = (Rows.Count + (HasTotalRow ? 1 : 0)) * Math.Max(1, columns.Count) * Measures.Count;
        if (cellCount > ReportLimits.MaxCells)
            throw new ReportTooLargeException(
                $"This report would have {cellCount:N0} figures; the most one report shows is {ReportLimits.MaxCells:N0}. Narrow the period, choose a coarser grouping, or filter it.");

        var byRow = Items.ToLookup(i => (i.Measure, i.Row));
        var byMeasure = Items.ToLookup(i => i.Measure);

        var rows = Rows
            .Select(row => new ReportRow(row.Key, row.Label, Cells(m => byRow[(m, row.Key)], columns, period)))
            .ToList();
        var total = HasTotalRow ? new ReportRow(TotalColumn, "Total", Cells(m => byMeasure[m], columns, period)) : null;
        return (columns.Count == 0 ? [] : columns.Select(c => c.Heading).ToList(), rows, total);
    }

    /// <summary>
    /// The items a cell counted (D19): those of <paramref name="measure"/> in its row (all rows for null) and column (all
    /// columns for null or <see cref="TotalColumn"/>), in the period or the comparison asked for.
    /// </summary>
    public IReadOnlyList<ReportItem> Select(
        string measure, string? row, string? column, ReportCellPeriod which, ReportPeriod period, ReportSettings settings)
    {
        var definition = ReportMeasures.Get(measure);
        var window = WindowOf(column, period, settings);
        row = RowKey(row);
        if (row is not null && Rows.All(r => r.Key != row))
            throw new ReportCellNotFoundException();

        var range = RangeOf(window, definition, which, period);
        return Items
            .Where(i => i.Measure == measure && (row is null || i.Row == row))
            .Where(i => window.Category is null || i.Column == window.Category)
            .Where(i => definition.AtRunTime ? i.Date is null : i.Date is { } d && range.Contains(d))
            .ToList();
    }

    /// <summary>
    /// The days a cell's drill-down lists, for <paramref name="column"/>'s window (the whole period for null or
    /// <see cref="TotalColumn"/>) in the period or the comparison asked for.
    /// </summary>
    public ReportDateRange CellRange(string measure, string? column, ReportCellPeriod which, ReportPeriod period, ReportSettings settings) =>
        RangeOf(WindowOf(column, period, settings), ReportMeasures.Get(measure), which, period);

    /// <summary>
    /// A drill-down's row: null for the total row, which a result names <see cref="TotalColumn"/> (unless a row of the
    /// report's own has that key).
    /// </summary>
    public string? RowKey(string? row) => row == TotalColumn && Rows.All(r => r.Key != row) ? null : row;

    private ColumnWindow WindowOf(string? column, ReportPeriod period, ReportSettings settings) =>
        column is null || column == TotalColumn
            ? new ColumnWindow(new ReportHeading(TotalColumn, "Total"), null, period.Current)
            : ColumnWindows(period, settings).FirstOrDefault(c => c.Heading.Key == column) ?? throw new ReportCellNotFoundException();

    private static ReportDateRange RangeOf(ColumnWindow window, MeasureDefinition definition, ReportCellPeriod which, ReportPeriod period) => which switch
    {
        ReportCellPeriod.Current => window.Range,
        ReportCellPeriod.PriorPeriod when period.Prior is not null && !definition.AtRunTime => window.Range.ShiftDays(period.Current.Days),
        ReportCellPeriod.SamePeriodLastYear when period.LastYear is not null && !definition.AtRunTime => window.Range.YearEarlier(),
        _ => throw new ReportCellNotFoundException(),
    };

    private sealed record ColumnWindow(ReportHeading Heading, string? Category, ReportDateRange Range);

    private List<ColumnWindow> ColumnWindows(ReportPeriod period, ReportSettings settings) => ColumnKind switch
    {
        ReportColumnKind.None => [],
        ReportColumnKind.Categorical =>
        [
            .. CategoricalColumns.Select(c => new ColumnWindow(c, c.Key, period.Current)),
            new ColumnWindow(new ReportHeading(TotalColumn, "Total"), null, period.Current),
        ],
        _ =>
        [
            .. PeriodColumns(period.Current, settings).Select(c => new ColumnWindow(c.Heading, null, c.Range)),
            new ColumnWindow(new ReportHeading(TotalColumn, "Total"), null, period.Current),
        ],
    };

    /// <summary>Each period of the grouping that meets the range, with the part of it inside the range.</summary>
    private IEnumerable<(ReportHeading Heading, ReportDateRange Range)> PeriodColumns(ReportDateRange range, ReportSettings settings)
    {
        var day = range.From;
        while (day <= range.To)
        {
            var key = ReportPeriodKeys.KeyOf(Grouping, settings, day);
            var first = ReportPeriodKeys.FirstDayOf(Grouping, settings, key);
            var next = NextFirstDay(first, settings);
            var part = new ReportDateRange(first, next.AddDays(-1)).Within(range)!;
            yield return (new ReportHeading(key.ToString(System.Globalization.CultureInfo.InvariantCulture), PeriodLabels.Of(Grouping, first, settings)), part);
            day = next;
        }
    }

    private DateOnly NextFirstDay(DateOnly first, ReportSettings settings) => Grouping switch
    {
        ReportPeriodGrouping.Day => first.AddDays(1),
        ReportPeriodGrouping.Week => first.AddDays(7),
        ReportPeriodGrouping.TwentyEightDays => first.AddDays(28),
        ReportPeriodGrouping.Month => first.AddMonths(1),
        ReportPeriodGrouping.Quarter => first.AddMonths(3),
        ReportPeriodGrouping.Year or ReportPeriodGrouping.FiscalYear => first.AddYears(1),
        _ => throw new ArgumentOutOfRangeException(nameof(Grouping)),
    };

    private IReadOnlyList<ReportCell> Cells(Func<string, IEnumerable<ReportItem>> itemsOf, IReadOnlyList<ColumnWindow> columns, ReportPeriod period)
    {
        var windows = columns.Count == 0
            ? [new ColumnWindow(new ReportHeading(TotalColumn, "Total"), null, period.Current)]
            : columns;
        var cells = new List<ReportCell>(windows.Count * Measures.Count);
        foreach (var window in windows)
        {
            foreach (var measure in Measures)
            {
                var definition = ReportMeasures.Get(measure);
                decimal? Figure(ReportDateRange range) => Value(definition, itemsOf, window.Category, range, CountsUnits);
                var cell = new ReportCell(measure, columns.Count == 0 ? null : window.Heading.Key, Figure(window.Range));
                if (!definition.AtRunTime && definition.Kind is MeasureKind.Count or MeasureKind.DistinctCount)
                {
                    cell = cell with
                    {
                        PriorPeriod = period.Prior is null ? null : Compare(cell.Value, Figure(window.Range.ShiftDays(period.Current.Days))),
                        SamePeriodLastYear = period.LastYear is null ? null : Compare(cell.Value, Figure(window.Range.YearEarlier())),
                    };
                }
                cells.Add(cell);
            }
        }
        return cells;
    }

    private static decimal? Value(
        MeasureDefinition definition, Func<string, IEnumerable<ReportItem>> itemsOf, string? category, ReportDateRange range, bool countsUnits)
    {
        IEnumerable<ReportItem> In(string measure)
        {
            var atRunTime = ReportMeasures.Get(measure).AtRunTime;
            var items = itemsOf(measure)
                .Where(i => category is null || i.Column == category)
                .Where(i => atRunTime ? i.Date is null : i.Date is { } d && range.Contains(d));
            return countsUnits ? items.DistinctBy(i => i.Unit, StringComparer.Ordinal) : items;
        }

        switch (definition.Kind)
        {
            case MeasureKind.Count:
                return In(definition.Key).Count();
            case MeasureKind.DistinctCount:
                return In(definition.Key).Select(i => i.Unit).Distinct(StringComparer.Ordinal).Count();
            case MeasureKind.Median:
                return ReportStatistics.Median(In(definition.Key).Select(i => i.Value).OfType<decimal>());
            case MeasureKind.Percentile90:
                return ReportStatistics.Percentile(In(definition.Key).Select(i => i.Value).OfType<decimal>(), 0.9m);
            case MeasureKind.Rate:
                var numerator = In(definition.Numerator!).Count();
                var denominator = In(definition.Denominator!).Count();
                return denominator == 0 ? null : Math.Round((decimal)numerator / denominator, 4);
            default:
                throw new ArgumentOutOfRangeException(nameof(definition));
        }
    }

    /// <summary>
    /// A comparison (D4): the earlier figure always; the percent change only when the earlier figure is at least
    /// <see cref="MinimumForPercentChange"/>, so "robbery up 100%" from 1 to 2 is never printed.
    /// </summary>
    internal static ReportComparisonValue Compare(decimal? current, decimal? earlier) =>
        new(earlier, current is { } now && earlier is { } then && then >= MinimumForPercentChange
            ? Math.Round((now - then) / then * 100m, 1)
            : null);

    /// <summary>The smallest earlier count a percent change is shown against (D4).</summary>
    public const int MinimumForPercentChange = 10;
}

/// <summary>Which of a cell's figures a drill-down lists (D1: a percent change drills into each of its two counts).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ReportCellPeriod>))]
public enum ReportCellPeriod
{
    Current,
    PriorPeriod,
    SamePeriodLastYear,
}

/// <summary>Which side of a rate a drill-down lists (D1: a rate lists its numerator's rows and its denominator's apart).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ReportCellPart>))]
public enum ReportCellPart
{
    Numerator,
    Denominator,
}

/// <summary>A drill-down asked for a row, column, comparison or part the report does not have: a 404.</summary>
public sealed class ReportCellNotFoundException() : InvalidOperationException("Report cell not found.");

/// <summary>Medians and percentiles, computed in the application over at most <see cref="ReportLimits.MaxRowsRead"/> values (D35).</summary>
internal static class ReportStatistics
{
    public static decimal? Median(IEnumerable<decimal> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0)
            return null;
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m;
    }

    /// <summary>The nearest-rank percentile: the smallest value with at least <paramref name="fraction"/> of the values at or below it.</summary>
    public static decimal? Percentile(IEnumerable<decimal> values, decimal fraction)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0)
            return null;
        var rank = (int)Math.Ceiling(fraction * sorted.Count);
        return sorted[Math.Clamp(rank, 1, sorted.Count) - 1];
    }
}

/// <summary>How a period column is labelled.</summary>
internal static class PeriodLabels
{
    public static string Of(ReportPeriodGrouping grouping, DateOnly first, ReportSettings settings) => grouping switch
    {
        ReportPeriodGrouping.Day => first.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        ReportPeriodGrouping.Week => "Week of " + first.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        ReportPeriodGrouping.TwentyEightDays => "28 days from " + first.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        ReportPeriodGrouping.Month => first.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
        ReportPeriodGrouping.Quarter => $"Q{(first.Month - 1) / 3 + 1} {first.Year}",
        ReportPeriodGrouping.Year => first.Year.ToString(System.Globalization.CultureInfo.InvariantCulture),
        // Named by the year it ends in (Review, PR 3, item 10).
        ReportPeriodGrouping.FiscalYear => settings.FiscalYearStartMonth == 1
            ? $"Fiscal year {first.Year}"
            : $"Fiscal year {first.Year + 1}",
        _ => first.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
    };
}
