using System.Text.Json.Serialization;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Builder;

/// <summary>What a builder report shows (D24).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportOutput>))]
public enum ReportOutput
{
    /// <summary>A table of the measures.</summary>
    Table,

    /// <summary>A bar chart over one row dimension, with its table.</summary>
    BarChart,

    /// <summary>A line chart over the period (a period column), with its table.</summary>
    LineChart,

    /// <summary>A list of the source's records with the chosen columns (row-level output), read a page at a time.</summary>
    Rows,
}

/// <summary>
/// A custom report's definition (roadmap 1.28, <c>Documents/specs/1.21-reports.md</c>, D22 to D24): one source, up to two
/// dimensions plus a period, up to six of the source's measures, filters on catalog fields ("is one of"), the sort and the
/// output, every key from the allow-list (<see cref="ReportFieldCatalog"/>). It holds no period: each run gives one
/// (<see cref="ReportParameters"/>). Sent with a run, a drill-down or a save, or kept by a saved report.
/// </summary>
/// <remarks>
/// Every property is kept on a run's audit row (D30), each text a key of the catalog (<c>[AuditKeep]</c>), so the row says
/// precisely what ran. The type is an audit container, so a filter nested in a reference keeps its values on the row too
/// (<see cref="AuditContainerAttribute"/>).
/// </remarks>
[AuditContainer]
public sealed record ReportDefinition
{
    /// <summary>The source (D22): incidents, offenses, victims, arrests, arrest-charges, citations, violations or cases.</summary>
    [AuditKeep]
    public string Source { get; init; } = string.Empty;

    /// <summary>The row dimensions: none, one or two fields; with two, each row is a pair of values.</summary>
    [AuditKeep]
    public IReadOnlyList<string> Rows { get; init; } = [];

    /// <summary>The columns: <c>period</c>, a dimension field not in the rows, or none.</summary>
    [AuditKeep]
    public string? Columns { get; init; }

    /// <summary>The period's grouping, for period columns (Month when none is given).</summary>
    public ReportPeriodGrouping? Grouping { get; init; }

    /// <summary>One to six of the source's measures; none for a row-level output.</summary>
    [AuditKeep]
    public IReadOnlyList<string> Measures { get; init; } = [];

    /// <summary>The date that places a record in the period, among the source's; null for its first.</summary>
    [AuditKeep]
    public string? DateField { get; init; }

    /// <summary>The filters: each a field of the source and the values it is one of, one filter per field.</summary>
    public IReadOnlyList<ReportFilter> Filters { get; init; } = [];

    /// <summary>
    /// A row dimension or a measure to sort the rows by (a row-level output: one of its columns); null for the first row
    /// dimension's own order. Officers and investigators sort by name only (D16, D24).
    /// </summary>
    [AuditKeep]
    public string? SortBy { get; init; }

    public bool SortDescending { get; init; }

    public ReportOutput Output { get; init; } = ReportOutput.Table;

    /// <summary>The columns of a row-level output: fields the catalog allows in rows (D23).</summary>
    [AuditKeep]
    public IReadOnlyList<string> RowFields { get; init; } = [];

    /// <summary>The definition as a saved report keeps it.</summary>
    public SavedReportDefinition ToSaved() => new()
    {
        Source = Source,
        Rows = Rows ?? [],
        Columns = Columns,
        Grouping = Columns == SavedReports.PeriodDimension ? (Grouping ?? ReportPeriodGrouping.Month).ToString() : null,
        Measures = Measures ?? [],
        DateField = DateField,
        Filters = (Filters ?? []).Select(f => new SavedReportFilter(f.Field, f.Values ?? [])).ToList(),
        SortBy = SortBy,
        SortDescending = SortDescending,
        Output = Output.ToString(),
        RowFields = RowFields ?? [],
    };

    /// <summary>A saved report's definition.</summary>
    public static ReportDefinition FromSaved(SavedReportDefinition saved) => new()
    {
        Source = saved.Source,
        Rows = saved.Rows,
        Columns = saved.Columns,
        Grouping = Enum.TryParse<ReportPeriodGrouping>(saved.Grouping, out var grouping) ? grouping : null,
        Measures = saved.Measures,
        DateField = saved.DateField,
        Filters = saved.Filters.Select(f => new ReportFilter(f.Field, f.Values)).ToList(),
        SortBy = saved.SortBy,
        SortDescending = saved.SortDescending,
        Output = Enum.TryParse<ReportOutput>(saved.Output, out var output) ? output : ReportOutput.Table,
        RowFields = saved.RowFields,
    };
}

/// <summary>A filter (D24): the records whose <paramref name="Field"/> is one of <paramref name="Values"/>.</summary>
/// <param name="Field">A field of the source the catalog allows in filters.</param>
/// <param name="Values">Its values' keys ("none" for a record without one); a code group's id for <c>code-group</c>.</param>
public sealed record ReportFilter([property: AuditKeep] string Field, [property: AuditKeep] IReadOnlyList<string> Values);
