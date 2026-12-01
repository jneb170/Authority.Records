using Modules.Records.Application.Printing.Reports;

namespace Modules.Records.Application.Reports.Outputs;

/// <summary>
/// A report's result, or the daily activity report, as a printed document (roadmap 1.21, D15, D32). Like 1.7's
/// <see cref="RecordReport"/> it holds every word already formatted, so <c>ReportPdfDocument</c> in the UI is pure
/// layout and a test can check what prints without rendering. Built by <see cref="ExportReportResultCommand"/> after the
/// output is logged.
/// </summary>
/// <param name="Header">The agency, its logo and marking, the output number, who printed it and when (1.7).</param>
/// <param name="Title">The report's title: "Offenses by period and area", "Daily activity".</param>
/// <param name="About">What ran: the period, the choices, the filters, the comparison and the time the figures are as of.</param>
/// <param name="Captions">
/// The lines every internal output carries, in order: "Counts include only the records you may open." (D10), then what the
/// report itself must say (D7, D16).
/// </param>
/// <param name="Notes">What the figures say about themselves: provisional (D4), refreshing (D34), estimated dates (D3), waiting for review (D2), the drafts (D15).</param>
/// <param name="NotIncluded">What was left out and why (D11), e.g. "Arrests (needs arrest.read)".</param>
/// <param name="Tables">The figures, or the daily activity's sections.</param>
/// <param name="HowCounted">"How this is counted" for every measure the output shows (D1).</param>
/// <param name="Landscape">The tables are wide enough to print across the page.</param>
/// <param name="FileName">The PDF's file name, with the output number.</param>
public sealed record ReportDocument(
    ReportHeader Header,
    string Title,
    IReadOnlyList<ReportDocumentField> About,
    IReadOnlyList<string> Captions,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> NotIncluded,
    IReadOnlyList<ReportDocumentTable> Tables,
    IReadOnlyList<ReportDocumentCounting> HowCounted,
    bool Landscape,
    string FileName);

/// <summary>One line of what ran: "Period", "03/01/2026 to 04/30/2026".</summary>
public sealed record ReportDocumentField(string Label, string Value);

/// <summary>
/// A table of the document, with a header row repeated on every page. Every row has one cell per header; a cell may hold
/// several lines (a figure and its comparisons).
/// </summary>
/// <param name="Title">The table's heading (a measure, a section), or null for the report's one table.</param>
/// <param name="Empty">What prints in place of a table with no rows.</param>
public sealed record ReportDocumentTable(
    string? Title,
    IReadOnlyList<string> Headers,
    IReadOnlyList<ReportDocumentRow> Rows,
    string Empty = "None.");

/// <summary>A row of a table; a total row prints in bold.</summary>
public sealed record ReportDocumentRow(IReadOnlyList<string?> Cells, bool Total = false);

/// <summary>A measure's "How this is counted" (D1): its title and the text.</summary>
public sealed record ReportDocumentCounting(string Measure, string Text);
