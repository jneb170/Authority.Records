using System.Text.Json.Serialization;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Reports;

/// <summary>
/// The filters a standard or saved report runs with (roadmap 1.21, <c>Documents/specs/1.21-reports.md</c>, "Application
/// Layer"): the period, the comparison, the date basis where the measure allows one, the areas, the owning units and the
/// codes. <see cref="ReportParametersValidator"/> checks their shape and the fixed limits (D34); the report's own
/// validator checks them against its measures (D24).
/// </summary>
/// <remarks>
/// Every property is kept on the run's audit row (D30), precisely enough to run the report again, so none holds typed
/// text: each text is a code or a choice from a list, and the lists are short enough that the row keeps them whole
/// (<see cref="ReportLimits"/>).
/// </remarks>
public sealed record ReportParameters
{
    /// <summary>The first day of the period, an agency-local date, included. Given with <see cref="To"/>, unless <see cref="Relative"/> is.</summary>
    public DateOnly? From { get; init; }

    /// <summary>The last day of the period, an agency-local date, included.</summary>
    public DateOnly? To { get; init; }

    /// <summary>A period counted back from the day of the run in the agency's calendar, instead of <see cref="From"/> and <see cref="To"/>.</summary>
    public ReportRelativePeriod? Relative { get; init; }

    /// <summary>How the period is broken down where the report has a period dimension (D3); null for the report's own default.</summary>
    public ReportPeriodGrouping? Grouping { get; init; }

    /// <summary>The periods each figure is compared with (D4).</summary>
    public ReportComparison Comparison { get; init; } = ReportComparison.None;

    /// <summary>Which date places a record in the period, where the measure allows a choice (D3); null for the measure's own.</summary>
    public ReportDateBasis? DateBasis { get; init; }

    /// <summary>The areas to count: ZIP codes or cities (D6), or codes of <see cref="AreaLayerId"/>'s areas; empty for the whole agency.</summary>
    [AuditKeep]
    public IReadOnlyList<string> Areas { get; init; } = [];

    /// <summary>The layer of the agency's whose areas <see cref="Areas"/> names, its beats or its districts (1.12, D24); null for ZIP codes and cities.</summary>
    public Guid? AreaLayerId { get; init; }

    /// <summary>The owning units to count, each with the units beneath it; empty for every unit.</summary>
    public IReadOnlyList<Guid> OwningUnitIds { get; init; } = [];

    /// <summary>The offense or charge codes to count, as the measure takes them; empty for every code.</summary>
    [AuditKeep]
    public IReadOnlyList<string> Codes { get; init; } = [];

    /// <summary>
    /// What the rows are, among the report's own choices (D18: an offense's FBI category or its code; D8: the most serious
    /// charge, its level or its NIBRS category); null for the report's default. The catalog lists each report's choices.
    /// </summary>
    [AuditKeep]
    public string? Rows { get; init; }

    /// <summary>What the columns are: the period, an area, a status, or none (D18); null for the report's default.</summary>
    [AuditKeep]
    public string? Columns { get; init; }

    /// <summary>Which measure the report counts, among its choices (D18: offenses, the NIBRS convention); null for its default.</summary>
    [AuditKeep]
    public string? Measure { get; init; }

    /// <summary>A split of the measure into parts shown side by side (D18: attempted and completed; D11: juvenile and adult); null for none.</summary>
    [AuditKeep]
    public string? Split { get; init; }
}

/// <summary>A period counted back from the day of the run, in the agency's calendar (D20, D24).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportRelativePeriod>))]
public enum ReportRelativePeriod
{
    /// <summary>The 7 days ending on the day of the run.</summary>
    Last7Days,

    /// <summary>The 28 days ending on the day of the run.</summary>
    Last28Days,

    /// <summary>From the first of the month to the day of the run.</summary>
    MonthToDate,

    /// <summary>From 1 January to the day of the run.</summary>
    YearToDate,
}

/// <summary>
/// How a period is broken down (D3). Weeks start on <c>ReportWeekStartsOn</c>, 28-day periods run from
/// <c>ReportPeriodAnchorDate</c>, and fiscal years start in <c>ReportFiscalYearStartMonth</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportPeriodGrouping>))]
public enum ReportPeriodGrouping
{
    Day,
    Week,
    Month,
    TwentyEightDays,
    Quarter,
    Year,
    FiscalYear,
}

/// <summary>The periods a figure is compared with (D4): the prior period of the same length, and the same period last year.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportComparison>))]
public enum ReportComparison
{
    None,
    PriorPeriod,
    SamePeriodLastYear,
    Both,
}

/// <summary>Which date places a record in a period (D3).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportDateBasis>))]
public enum ReportDateBasis
{
    /// <summary>When the offense occurred, in the incident's own zone; the reported date, else the entered date, when that is unknown, as NIBRS DE 3.</summary>
    Occurred,

    /// <summary>The agency-local date the record was entered.</summary>
    Entered,

    /// <summary>The agency-local date the incident first left Draft: a processing date, never the default basis of a count.</summary>
    Approved,
}
