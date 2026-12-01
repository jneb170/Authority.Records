namespace Modules.Records.Application.Reports;

/// <summary>
/// Limits fixed in code, not agency settings (roadmap 1.21, D34): a report over them is refused, never cut short.
/// </summary>
public static class ReportLimits
{
    /// <summary>The longest period one run may cover, in years.</summary>
    public const int MaxPeriodYears = 10;

    /// <summary>
    /// The most areas, codes and units one run may name. Small enough that the run's audit row keeps every parameter whole
    /// (D30): the criteria a row keeps are cut to a note of their length past 4,000 characters, and to 50 items a list.
    /// </summary>
    public const int MaxAreas = 30;

    /// <inheritdoc cref="MaxAreas"/>
    public const int MaxCodes = 50;

    /// <inheritdoc cref="MaxAreas"/>
    public const int MaxOwningUnits = 20;

    /// <summary>The longest area name: a ZIP code or a city (D6).</summary>
    public const int MaxAreaLength = 40;

    /// <summary>The longest code: a NIBRS offense code, a charge's code, or a DPS offense code (D44).</summary>
    public const int MaxCodeLength = 20;

    /// <summary>The earliest day a period may start on: room before it for its comparisons.</summary>
    public static readonly DateOnly EarliestDate = new(1900, 1, 1);

    /// <summary>The latest day a period may end on: room after it for its last grouping period (a fiscal year included).</summary>
    public static readonly DateOnly LatestDate = new(2199, 12, 31);

    /// <summary>The longest choice of rows, columns, measure or split (<see cref="ReportParameters.Rows"/>).</summary>
    public const int MaxChoiceLength = 40;

    /// <summary>
    /// The longest row key a drill-down names, as the audit row writes it (<c>SavedReports.WrittenLength</c>): a custom
    /// report's two dimension values joined, the longest a hundred block (200) and a city (100), with room for marks and
    /// letters outside ASCII. With <see cref="MaxCellColumnLength"/> and the largest definition it keeps the drill-down's
    /// audit row whole (tested).
    /// </summary>
    public const int MaxCellRowLength = 480;

    /// <summary>The longest column key a drill-down names, as the audit row writes it: a period's, or one dimension value.</summary>
    public const int MaxCellColumnLength = 300;

    /// <summary>The most cells one result may hold (D34); more is refused with <c>report-too-large</c>.</summary>
    public const int MaxCells = 5_000;

    /// <summary>
    /// The most fact rows one run reads (D34's limit for a median or percentile). Every figure of a standard report is
    /// tallied in the application over the rows its filters select, so its drill-down applies the very same rule (D1,
    /// D19); a run whose filters select more is refused with <c>report-too-large</c>, never cut short.
    /// </summary>
    public const int MaxRowsRead = 100_000;

    /// <summary>The command timeout of a report's reads, in seconds (D34); a timeout is refused with <c>report-too-large</c>.</summary>
    public const int TimeoutSeconds = 30;
}
