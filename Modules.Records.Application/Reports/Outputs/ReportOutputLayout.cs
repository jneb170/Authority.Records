using System.Globalization;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Standard;

namespace Modules.Records.Application.Reports.Outputs;

/// <summary>
/// How a report's result and the daily activity report read in a file (roadmap 1.21, D32): the CSV's columns and rows, the
/// PDF's tables, and the words both print about the run. A builder report's figures print the same way, with the words of
/// <see cref="BuilderOutputLayout"/>. Pure formatting: what counts was decided by the run, and which rows a file withholds
/// by <see cref="DailyActivityJuveniles"/>.
/// </summary>
internal static class ReportOutputLayout
{
    /// <summary>The most figure columns one printed table holds; a wider result prints in parts, each repeating the row headings.</summary>
    public const int MaxPrintedColumns = 8;

    /// <summary>A table with more figure columns than this prints across the page.</summary>
    public const int PortraitColumns = 4;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // ---- What every output says about the run ----

    public const string RefreshingNote = "Figures are being refreshed: changes made in the last few minutes may not show yet.";
    public const string ProvisionalNote = "Provisional: recent reports are still being written, reviewed and classified.";
    public const string RateNote = "A rate is its first count as a share of its second; n/a where nothing was counted below the line.";
    public const string CsvRateNote = "In this file a rate is a fraction: 0.25 is 25%.";
    public const string AtRunTimePeriod = "None: the figures are as at the time of the report";
    public static readonly string ChangeNote = string.Create(Invariant,
        $"A percent change is shown only against an earlier figure of {Running.ReportTable.MinimumForPercentChange} or more.");
    public const string OverlapNote = "A record can sit in more than one row, so the rows add up to more than the records counted.";

    /// <summary>The notes a result's figures carry (D2, D3, D4, D34), in a fixed order; a CSV also says how a rate is written.</summary>
    public static IReadOnlyList<string> Notes(ReportResult result, bool csv = false)
    {
        var m = result.Metadata;
        var notes = new List<string>();
        if (m.Refreshing)
            notes.Add(RefreshingNote);
        if (m.Provisional)
            notes.Add(ProvisionalNote);
        if (m.DateEstimated > 0)
            notes.Add(m.DateEstimated == 1
                ? "Date estimated: 1 of the records counted has no known occurrence and is dated by when it was reported, else entered."
                : $"Date estimated: {Count(m.DateEstimated)} of the records counted have no known occurrence and are dated by when they were reported, else entered.");
        if (m.WaitingForReview > 0)
            notes.Add($"{Count(m.WaitingForReview)} of the records counted {(m.WaitingForReview == 1 ? "is" : "are")} waiting for review again.");
        if (m.RowsOverlap)
            notes.Add(OverlapNote);
        if (result.Measures.Any(c => ReportMeasures.Get(c.Key).Kind == MeasureKind.Rate))
            notes.Add(csv ? $"{RateNote} {CsvRateNote}" : RateNote);
        if (Compared(result) != ReportComparison.None)
            notes.Add(ChangeNote);
        return notes;
    }

    /// <summary>
    /// The comparisons the result's figures carry, whatever the run asked for: a rate, a median and a figure at the time of
    /// the run are never compared (D4), so a report of only those says nothing of a comparison.
    /// </summary>
    public static ReportComparison Compared(ReportResult result)
    {
        var cells = RowsWithTotal(result).SelectMany(r => r.Cells).ToList();
        var prior = cells.Any(c => c.PriorPeriod is not null);
        var lastYear = cells.Any(c => c.SamePeriodLastYear is not null);
        return (prior, lastYear) switch
        {
            (true, true) => ReportComparison.Both,
            (true, false) => ReportComparison.PriorPeriod,
            (false, true) => ReportComparison.SamePeriodLastYear,
            _ => ReportComparison.None,
        };
    }

    /// <summary>Every figure shown is at the time of the run (D9, D20), so the period places none of them.</summary>
    public static bool AtRunTime(ReportResult result) =>
        result.Measures.Count > 0 && result.Measures.All(c => ReportMeasures.Get(c.Key).AtRunTime);

    public static IReadOnlyList<string> NotIncluded(IEnumerable<ReportWithheld> withheld) =>
        withheld.Select(w => $"{w.What} ({w.Reason})").ToList();

    public static IReadOnlyList<ReportDocumentCounting> HowCounted(IEnumerable<ReportCountingNote> notes) =>
        notes.Select(n => new ReportDocumentCounting(ReportMeasures.Get(n.Measure).Title, n.Text)).ToList();

    /// <summary>
    /// What ran, as the PDF lists it: the report and version, the period, the choices, the filters (units by name), the
    /// comparison, how many records the figures count and when they are as of.
    /// </summary>
    public static List<ReportDocumentField> About(
        ReportResult result, StandardReportDefinition report, ReportParameters parameters, IReadOnlyList<string> unitNames, string asOf)
    {
        var m = result.Metadata;
        var about = new List<ReportDocumentField>
        {
            new("Report", $"{report.Title} (version {m.DefinitionVersion})"),
            new("Period", AtRunTime(result) ? AtRunTimePeriod : $"{PrintDate(m.From)} to {PrintDate(m.To)}"),
        };
        if (Choice(report.Rows, m.Rows) is { } rows)
            about.Add(new("Rows", rows));
        if (Choice(report.Columns, m.Columns) is { } columns && m.Columns != ReportDimensions.None)
            about.Add(new("Columns", m.Grouping is { } grouping ? $"{columns}, {GroupingLabel(grouping)}" : columns));
        if (Choice(report.Measures, parameters.Measure ?? report.DefaultMeasure) is { } measure)
            about.Add(new("Measure", measure));
        if (parameters.Split is not null && Choice(report.Splits, parameters.Split) is { } split)
            about.Add(new("Split", split));
        if (m.DateBasis is { } basis && report.DateBases.Count > 1)
            about.Add(new("Dated by", DateBasisLabel(basis)));
        if (Compared(result) is var compared and not ReportComparison.None)
            about.Add(new("Compared with", ComparisonLabel(compared, m.From, m.To)));
        if (parameters.Areas.Count > 0)
            about.Add(new(AreasOf(report, parameters) ?? "Areas", string.Join(", ", parameters.Areas.Select(a => a.Trim()))));
        if (unitNames.Count > 0)
            about.Add(new("Units", string.Join(", ", unitNames) + " (each with the units beneath it)"));
        if (parameters.Codes.Count > 0)
            about.Add(new("Codes", string.Join(", ", parameters.Codes.Select(c => c.Trim().ToUpperInvariant()))));
        about.Add(new("Records counted", Count(m.RecordsCounted)));
        about.Add(new("Figures as of", asOf));
        return about;
    }

    /// <summary>
    /// The export's filter in words for the output log (D32): the report, its period, its choices and its filters. Built
    /// here, never by the client, and never with an identifier's value (units are counted, not named). An export's access
    /// row keeps no criteria, so this is the log's whole account of what made the file: when listing the areas and codes
    /// would pass the log's column, they are counted instead, so the description is never cut.
    /// </summary>
    public static string Describe(ReportResult result, StandardReportDefinition report, ReportParameters parameters)
    {
        var listed = Describe(result, report, parameters, countLists: false);
        return listed.Length <= Domain.Common.RecordOutputs.FilterDescriptionMaxLength
            ? listed
            : Describe(result, report, parameters, countLists: true);
    }

    private static string Describe(ReportResult result, StandardReportDefinition report, ReportParameters parameters, bool countLists)
    {
        var m = result.Metadata;
        var parts = new List<string> { $"{report.Title} v{m.DefinitionVersion}", $"{Day(m.From)} to {Day(m.To)}" };
        if (Choice(report.Rows, m.Rows) is { } rows)
            parts.Add($"rows {rows}");
        if (Choice(report.Columns, m.Columns) is { } columns && m.Columns != ReportDimensions.None)
            parts.Add($"columns {columns}{(m.Grouping is { } g ? " " + GroupingLabel(g) : "")}");
        if (parameters.Measure is not null && Choice(report.Measures, parameters.Measure) is { } measure)
            parts.Add($"measure {measure}");
        if (parameters.Split is not null && Choice(report.Splits, parameters.Split) is { } split)
            parts.Add(split.ToLowerInvariant());
        if (m.DateBasis is { } basis && report.DateBases.Count > 1)
            parts.Add($"dated by {DateBasisLabel(basis)}");
        if (m.Comparison != ReportComparison.None)
            parts.Add($"compared with {ComparisonLabel(m.Comparison, null, null)}");
        static string Counted(int n, string one, string many) => $"{n.ToString(Invariant)} {(n == 1 ? one : many)}";
        if (parameters.Areas.Count > 0)
        {
            var areas = countLists
                ? Counted(parameters.Areas.Count, "area", "areas")
                : $"areas {string.Join(", ", parameters.Areas.Select(a => a.Trim()))}";
            parts.Add(AreasOf(report, parameters) is { } layer ? $"{areas} of {layer}" : areas);
        }
        if (parameters.OwningUnitIds.Count > 0)
            parts.Add($"{parameters.OwningUnitIds.Distinct().Count()} {(parameters.OwningUnitIds.Distinct().Count() == 1 ? "unit" : "units")} and those beneath");
        if (parameters.Codes.Count > 0)
            parts.Add(countLists
                ? Counted(parameters.Codes.Count, "code", "codes")
                : $"codes {string.Join(", ", parameters.Codes.Select(c => c.Trim().ToUpperInvariant()))}");
        return string.Join("; ", parts);
    }

    /// <summary>The name of the layer whose areas the run is filtered on; null where they are ZIP codes and cities.</summary>
    private static string? AreasOf(StandardReportDefinition report, ReportParameters parameters) =>
        report.AreaLayers.FirstOrDefault(l => l.Id == parameters.AreaLayerId)?.Name;

    public static string Describe(DailyActivityDto report) =>
        report.Date is { } date
            ? $"Daily activity v{DailyActivity.Version}; {Day(date)}"
            : $"Daily activity v{DailyActivity.Version}; {report.From!.Value.ToString("yyyy-MM-dd HH:mm", Invariant)} to {report.To!.Value.ToString("yyyy-MM-dd HH:mm", Invariant)} (agency time)";

    // ---- A standard report's figures ----

    /// <summary>The CSV of a result: one line per figure (a tidy table an analyst can pivot), with its comparisons.</summary>
    public static (IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string?>> Rows) Csv(ReportResult result, StandardReportDefinition report) =>
        Csv(result, Choice(report.Rows, result.Metadata.Rows) ?? "Row", Choice(report.Columns, result.Metadata.Columns) ?? "Column");

    /// <summary>The CSV of a result whose rows and columns are headed <paramref name="rowHeading"/> and <paramref name="columnHeading"/> (a builder report's).</summary>
    public static (IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string?>> Rows) Csv(ReportResult result, string rowHeading, string columnHeading)
    {
        // The comparison columns only where a figure carries one: a rate, a median or a figure at the run never does (D4).
        var compared = Compared(result);
        var prior = compared is ReportComparison.PriorPeriod or ReportComparison.Both;
        var lastYear = compared is ReportComparison.SamePeriodLastYear or ReportComparison.Both;
        var headers = new List<string> { rowHeading };
        if (result.Columns.Count > 0)
            headers.Add(columnHeading);
        headers.AddRange(["Measure", "Unit", "Value"]);
        if (prior)
            headers.AddRange(["Prior period", "Change from prior period (%)"]);
        if (lastYear)
            headers.AddRange(["Same period last year", "Change from last year (%)"]);

        var lines = new List<IReadOnlyList<string?>>();
        foreach (var row in RowsWithTotal(result))
        {
            foreach (var cell in row.Cells)
            {
                var measure = result.Measures.FirstOrDefault(c => c.Key == cell.Measure);
                var line = new List<string?> { row.Label };
                if (result.Columns.Count > 0)
                    line.Add(result.Columns.FirstOrDefault(c => c.Key == cell.Column)?.Label ?? cell.Column);
                line.AddRange([measure?.Title ?? cell.Measure, measure?.Unit, CsvValue(cell.Value)]);
                if (prior)
                    line.AddRange([CsvValue(cell.PriorPeriod?.Value, empty: cell.PriorPeriod is null), CsvChange(cell.PriorPeriod?.PercentChange)]);
                if (lastYear)
                    line.AddRange([CsvValue(cell.SamePeriodLastYear?.Value, empty: cell.SamePeriodLastYear is null), CsvChange(cell.SamePeriodLastYear?.PercentChange)]);
                lines.Add(line);
            }
        }
        return (headers, lines);
    }

    /// <summary>
    /// The columns of <see cref="Csv"/> that hold figures (the value and every comparison after it), written as numbers so
    /// a negative percent change is not taken for a formula and marked as text.
    /// </summary>
    public static IReadOnlySet<int> CsvNumericColumns(IReadOnlyList<string> headers)
    {
        var value = headers.Count - 1;
        while (value >= 0 && headers[value] != "Value")
            value--;
        return value < 0 ? new HashSet<int>() : Enumerable.Range(value, headers.Count - value).ToHashSet();
    }

    /// <summary>
    /// The printed tables of a result: with no column dimension, one table with a column per measure; otherwise one table
    /// per measure, its columns the periods or areas, in parts of at most <see cref="MaxPrintedColumns"/>. Each figure
    /// prints with its comparisons beneath it.
    /// </summary>
    public static IReadOnlyList<ReportDocumentTable> Tables(ReportResult result, StandardReportDefinition report) =>
        Tables(result, Choice(report.Rows, result.Metadata.Rows) ?? "Row");

    /// <summary>The printed tables of a result whose rows are headed <paramref name="rowHeading"/> (a builder report's).</summary>
    public static IReadOnlyList<ReportDocumentTable> Tables(ReportResult result, string rowHeading)
    {
        var rows = RowsWithTotal(result).ToList();
        if (result.Columns.Count == 0)
        {
            return Parts(result.Measures.Select(m => (Heading: m.Title, Key: m.Key)).ToList()).Select((part, index) => new ReportDocumentTable(
                    index == 0 ? null : "(continued)",
                    [rowHeading, .. part.Select(p => p.Heading)],
                    rows.Select(r => new ReportDocumentRow(
                            [r.Label, .. part.Select(p => PrintCell(r.Cells.FirstOrDefault(c => c.Measure == p.Key)))],
                            Total: ReferenceEquals(r, result.Total)))
                        .ToList(),
                    "Nothing was counted."))
                .ToList();
        }

        var tables = new List<ReportDocumentTable>();
        foreach (var measure in result.Measures)
        {
            var parts = Parts(result.Columns.Select(c => (Heading: c.Label, c.Key)).ToList());
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                var title = result.Measures.Count > 1 || parts.Count > 1
                    ? measure.Title + (parts.Count > 1 ? $" ({i + 1} of {parts.Count})" : "")
                    : null;
                tables.Add(new ReportDocumentTable(
                    title,
                    [rowHeading, .. part.Select(p => p.Heading)],
                    rows.Select(r => new ReportDocumentRow(
                            [r.Label, .. part.Select(p => PrintCell(r.Cells.FirstOrDefault(c => c.Measure == measure.Key && c.Column == p.Key)))],
                            Total: ReferenceEquals(r, result.Total)))
                        .ToList(),
                    "Nothing was counted."));
            }
        }
        return tables;
    }

    /// <summary>
    /// The rows a result's PDF is logged and capped by: the result's rows and its total, each once, however many tables and
    /// parts of columns print them (a CSV is logged by its lines, one per figure).
    /// </summary>
    public static int PrintedRows(ReportResult result) => result.Rows.Count + (result.Total is null ? 0 : 1);

    public static bool Wide(IReadOnlyList<ReportDocumentTable> tables) => tables.Any(t => t.Headers.Count - 1 > PortraitColumns);

    private static IEnumerable<ReportRow> RowsWithTotal(ReportResult result) =>
        result.Total is null ? result.Rows : [.. result.Rows, result.Total];

    private static List<List<(string Heading, string Key)>> Parts(IReadOnlyList<(string Heading, string Key)> columns) =>
        columns.Chunk(MaxPrintedColumns).Select(c => c.ToList()).ToList();

    /// <summary>A figure as printed, with its comparisons on the lines beneath: "12", "Prior: 10 (+20.0%)", "Last year: 9".</summary>
    private static string PrintCell(ReportCell? cell)
    {
        if (cell is null)
            return "";
        var kind = ReportMeasures.Get(cell.Measure).Kind;
        var lines = new List<string> { PrintValue(cell.Value, kind) };
        if (cell.PriorPeriod is { } prior)
            lines.Add($"Prior: {PrintValue(prior.Value, kind)}{PrintChange(prior.PercentChange)}");
        if (cell.SamePeriodLastYear is { } lastYear)
            lines.Add($"Last year: {PrintValue(lastYear.Value, kind)}{PrintChange(lastYear.PercentChange)}");
        return string.Join("\n", lines);
    }

    /// <summary>A figure in print: a count with separators, a median in days, a rate as a percentage; n/a for none (D4, D11).</summary>
    public static string PrintValue(decimal? value, MeasureKind kind) => value switch
    {
        null => "n/a",
        { } v when kind == MeasureKind.Rate => (v * 100m).ToString("0.0", Invariant) + "%",
        { } v when kind is MeasureKind.Median or MeasureKind.Percentile90 => v.ToString("#,##0.#", Invariant),
        { } v => v.ToString("#,##0", Invariant),
    };

    private static string PrintChange(decimal? percent) =>
        percent is { } p ? $" ({(p > 0 ? "+" : "")}{p.ToString("0.0", Invariant)}%)" : "";

    /// <summary>A figure in the CSV: the API's number as written (a rate as a fraction), n/a for none, empty where there is no comparison.</summary>
    private static string CsvValue(decimal? value, bool empty = false) =>
        empty ? "" : value is { } v ? v.ToString(Invariant) : "n/a";

    private static string CsvChange(decimal? percent) => percent is { } p ? p.ToString("0.0", Invariant) : "";

    // ---- Daily activity ----

    /// <summary>The CSV of the daily activity report: one line per record listed, its section in the first column.</summary>
    public static (IReadOnlyList<string> Headers, IReadOnlyList<DailyCsvRow> Rows) DailyCsv(
        DailyActivityDto report, DailyActivityJuveniles juveniles, bool withAddresses, TimeZoneInfo zone)
    {
        var headers = new List<string> { "Type", "Record", "Number", "Date", "Time (agency)", "Occurred (agency time)", "Entered (agency time)", "Offenses, charge or description", "Person" };
        if (withAddresses)
            headers.Add("Address");
        headers.AddRange(["Unit", "Status", "Review status", "Disposition"]);

        string? Local(DateTime? utc) => utc is { } u ? Agency(u, zone).ToString("yyyy-MM-dd HH:mm", Invariant) : null;
        IReadOnlyList<string?> Line(string type, long record, string? number, DateOnly date, DateTime? atUtc, string? occurred, string? entered,
            string? what, string? person, string? address, string? unit, string? status, string? review, string? disposition)
        {
            var cells = new List<string?> { type, record.ToString(Invariant), number, Day(date), Local(atUtc), occurred, entered, what, person };
            if (withAddresses)
                cells.Add(address);
            cells.AddRange([unit, status, review, disposition]);
            return cells;
        }

        var rows = new List<DailyCsvRow>();
        foreach (var i in report.Incidents ?? [])
        {
            var occurred = (i.OccurredAtUtc is { } at ? Local(at) : Day(i.OccurredDate)) + (i.OccurredEstimated ? " (estimated)" : "");
            rows.Add(new DailyCsvRow(Line("Incident", i.RecordNumber, i.Number, DateOnly.FromDateTime(Agency(i.ApprovedAtUtc, zone)), i.ApprovedAtUtc,
                occurred, Local(i.EnteredAtUtc), Offenses(i.Offenses), null, i.Address, i.OwningUnit, i.Status, i.ReviewStatus, null),
                OutputRecord.Incident(i.IncidentId, i.RecordNumber), juveniles.Incident(i.IncidentId)));
        }
        foreach (var a in report.Arrests ?? [])
        {
            rows.Add(new DailyCsvRow(Line("Arrest", a.RecordNumber, a.Number, a.ArrestDate, a.ArrestedAtUtc, null, null, a.MostSeriousCharge, a.Arrestee,
                null, null, a.Status, null, null), OutputRecord.Arrest(a.ArrestId, a.RecordNumber), juveniles.Arrest(a.ArrestId)));
        }
        foreach (var c in report.Citations ?? [])
        {
            rows.Add(new DailyCsvRow(Line("Citation", c.RecordNumber, c.Number, c.IssueDate, c.IssuedAtUtc, null, null, c.Description, null,
                null, null, "Issued", null, null), OutputRecord.Citation(c.CitationId, c.RecordNumber), juveniles.Citation(c.CitationId)));
        }
        foreach (var k in report.Cases ?? [])
        {
            rows.Add(new DailyCsvRow(Line($"Case {k.Event.ToLowerInvariant()}", k.IncidentRecordNumber, k.IncidentNumber, k.Date, null, null, null, null, null,
                null, null, k.Status, null, k.Disposition), OutputRecord.Case(k.CaseId, k.IncidentRecordNumber), juveniles.Case(k.CaseId)));
        }
        return (headers, rows);
    }

    /// <summary>
    /// The printed sections of the daily activity report (D15): each section a reader may read, its rows linked by number,
    /// a juvenile's row marked <c>JUVENILE</c> by 1.7's rule (the rows its CSV withholds).
    /// </summary>
    public static IReadOnlyList<ReportDocumentTable> DailyTables(
        DailyActivityDto report, DailyActivityJuveniles juveniles, bool withAddresses, Func<DateTime, string> time)
    {
        static string Marked(string number, bool juvenile) => juvenile ? $"{number} (JUVENILE)" : number;
        static string Numbered(string? number, long record) => string.IsNullOrWhiteSpace(number) ? "#" + record.ToString(Invariant) : number;

        var tables = new List<ReportDocumentTable>();
        if (report.Incidents is { } incidents)
        {
            var headers = new List<string> { "Incident", "Approved", "Entered", "Occurred", "Offenses" };
            if (withAddresses)
                headers.Add("Address");
            headers.AddRange(["Unit", "Status", "Review"]);
            tables.Add(new ReportDocumentTable("Incidents approved", headers, incidents.Select(i =>
            {
                var cells = new List<string?>
                {
                    Marked(Numbered(i.Number, i.RecordNumber), juveniles.Incident(i.IncidentId)),
                    time(i.ApprovedAtUtc),
                    time(i.EnteredAtUtc),
                    (i.OccurredAtUtc is { } at ? time(at) : PrintDate(i.OccurredDate)) + (i.OccurredEstimated ? " (date estimated)" : ""),
                    Offenses(i.Offenses),
                };
                if (withAddresses)
                    cells.Add(i.Address);
                cells.AddRange([i.OwningUnit, i.Status, i.ReviewStatus]);
                return new ReportDocumentRow(cells);
            }).ToList(), "No incident was approved."));
        }
        if (report.Arrests is { } arrests)
        {
            tables.Add(new ReportDocumentTable("Arrests made", ["Arrest", "Arrested", "Arrestee", "Most serious charge", "Status"],
                arrests.Select(a => new ReportDocumentRow([
                    Numbered(a.Number, a.RecordNumber),
                    a.ArrestedAtUtc is { } at ? time(at) : PrintDate(a.ArrestDate),
                    Marked(a.Arrestee ?? "Unknown", juveniles.Arrest(a.ArrestId)),
                    a.MostSeriousCharge ?? "Not decided",
                    a.Status,
                ])).ToList(), "No arrest was made."));
        }
        if (report.Citations is { } citations)
        {
            tables.Add(new ReportDocumentTable("Citations issued", ["Citation", "Issued", "Description"],
                citations.Select(c => new ReportDocumentRow([
                    Marked(Numbered(c.Number, c.RecordNumber), juveniles.Citation(c.CitationId)),
                    c.IssuedAtUtc is { } at ? time(at) : PrintDate(c.IssueDate),
                    c.Description,
                ])).ToList(), "No citation was issued."));
        }
        if (report.Cases is { } cases)
        {
            tables.Add(new ReportDocumentTable("Cases opened and closed", ["Incident", "Event", "Date", "Status", "Disposition"],
                cases.Select(k => new ReportDocumentRow([
                    Marked(Numbered(k.IncidentNumber, k.IncidentRecordNumber), juveniles.Case(k.CaseId)),
                    k.Event,
                    PrintDate(k.Date),
                    k.Status,
                    k.Disposition,
                ])).ToList(), "No case was opened or closed."));
        }
        return tables;
    }

    /// <summary>The daily report's notes: refreshing (D34), and the drafts counted apart (D2).</summary>
    public static IReadOnlyList<string> DailyNotes(DailyActivityDto report)
    {
        var notes = new List<string>();
        if (report.Refreshing)
            notes.Add(RefreshingNote);
        if (report.Drafts is { } drafts)
        {
            notes.Add($"Drafts not yet submitted: {Count(drafts.NotSubmitted)}.");
            notes.Add($"Submitted and waiting for their first review: {Count(drafts.WaitingForFirstReview)}.");
        }
        return notes;
    }

    // ---- Words ----

    public static string PrintDate(DateOnly date) => date.ToString("MM/dd/yyyy", Invariant);

    public static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", Invariant);

    private static string Count(int n) => n.ToString("#,##0", Invariant);

    private static string Offenses(IReadOnlyList<string> offenses) =>
        offenses.Count == 0 ? "No Group A offense" : string.Join("; ", offenses);

    private static DateTime Agency(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

    private static string? Choice(IReadOnlyList<ReportChoice> choices, string? key) =>
        key is null ? null : choices.FirstOrDefault(c => c.Key == key)?.Label;

    public static string GroupingLabel(ReportPeriodGrouping grouping) => grouping switch
    {
        ReportPeriodGrouping.Day => "by day",
        ReportPeriodGrouping.Week => "by week",
        ReportPeriodGrouping.Month => "by month",
        ReportPeriodGrouping.TwentyEightDays => "by 28-day period",
        ReportPeriodGrouping.Quarter => "by quarter",
        ReportPeriodGrouping.Year => "by year",
        ReportPeriodGrouping.FiscalYear => "by fiscal year",
        _ => grouping.ToString(),
    };

    public static string DateBasisLabel(ReportDateBasis basis) => basis switch
    {
        ReportDateBasis.Occurred => "when it occurred",
        ReportDateBasis.Entered => "when it was entered",
        ReportDateBasis.Approved => "when it was first approved",
        _ => basis.ToString(),
    };

    /// <summary>The comparison in words, with the dates each covers when the period is known (D4).</summary>
    public static string ComparisonLabel(ReportComparison comparison, DateOnly? from, DateOnly? to)
    {
        string Prior() => from is { } f && to is { } t
            ? $"the prior period ({PrintDate(f.AddDays(-(t.DayNumber - f.DayNumber + 1)))} to {PrintDate(f.AddDays(-1))})"
            : "the prior period";
        string LastYear() => from is { } f && to is { } t
            ? $"the same period last year ({PrintDate(f.AddYears(-1))} to {PrintDate(t.AddYears(-1))})"
            : "the same period last year";
        return comparison switch
        {
            ReportComparison.PriorPeriod => Prior(),
            ReportComparison.SamePeriodLastYear => LastYear(),
            ReportComparison.Both => $"{Prior()} and {LastYear()}",
            _ => "nothing",
        };
    }
}

/// <summary>One line of the daily activity CSV: its cells, the record it lists, and whether it is a juvenile's (withheld).</summary>
internal sealed record DailyCsvRow(IReadOnlyList<string?> Cells, OutputRecord Record, bool Juvenile);

/// <summary>A record a file holds, for the export's audit row (1.4, D5): its type, id and number.</summary>
internal readonly record struct OutputRecord(string Type, Guid Id, long Number)
{
    public static OutputRecord Incident(Guid id, long number) => new(Abstractions.Audit.AuditSubjects.Incident, id, number);
    public static OutputRecord Arrest(Guid id, long number) => new(Abstractions.Audit.AuditSubjects.Arrest, id, number);
    public static OutputRecord Citation(Guid id, long number) => new(Abstractions.Audit.AuditSubjects.Citation, id, number);

    /// <summary>A case, named by its id as the daily activity report names it (its number is its incident's).</summary>
    public static OutputRecord Case(Guid id, long incidentNumber) => new(Abstractions.Audit.AuditSubjects.Case, id, incidentNumber);

    public Abstractions.Audit.AuditSubject Subject => Type == Abstractions.Audit.AuditSubjects.Case
        ? Abstractions.Audit.AuditSubject.ById(Type, Id)
        : new Abstractions.Audit.AuditSubject(Type, Id, Number);
}
