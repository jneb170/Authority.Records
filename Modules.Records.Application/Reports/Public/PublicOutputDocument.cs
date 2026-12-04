using System.Globalization;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Reports.Outputs;

namespace Modules.Records.Application.Reports.Public;

/// <summary>
/// Draws an issued public output (roadmap 1.21, D40): the host renders the print model to the PDF that is stored and handed
/// out, with 1.7's report document (<c>ReportPdfDocument</c>). It is called inside the issue command, before the save, so an
/// output that cannot be drawn is never recorded as issued.
/// </summary>
public interface IPublicOutputRenderer
{
    byte[] Render(ReportDocument document);
}

/// <summary>
/// The print model of a media blotter or a public statistics table (D38, D41), composed from what was prepared and nothing
/// else: a blotter prints only each row's <see cref="BlotterPrintedRow"/>, a table only each figure as it prints, never a
/// suppressed value. The header is the public one (1.19 D20): the agency, not a staff member, as who printed it.
/// </summary>
internal static class PublicOutputDocument
{
    /// <summary>The line a public output's every page starts its marking with, before the agency's own.</summary>
    public const string PublicLine = "Issued for the public.";

    public static ReportDocument Blotter(BlotterContent content, ReportHeader header, string? replaces)
    {
        var printed = content.Rows.Where(r => r.Prints).Select(r => r.Printed).ToList();
        var incidents = printed.Where(r => r.Kind == Modules.Records.Application.Abstractions.Audit.AuditSubjects.Incident)
            .Select(r => new ReportDocumentRow([r.Number ?? "", r.When, r.What, r.Where ?? "", r.Status ?? ""]))
            .ToList();
        var arrests = printed.Where(r => r.Kind == Modules.Records.Application.Abstractions.Audit.AuditSubjects.Arrest)
            .Select(r => new ReportDocumentRow([r.When, r.What, r.Where ?? "", r.LinkedIncident ?? ""]))
            .ToList();
        IReadOnlyList<ReportDocumentTable> tables =
        [
            new("Incidents", ["Incident", "When", "Offenses", "Where", "Status"], incidents, "No incidents."),
            new("Arrests", ["When", "Most serious charge", "Where", "Incident"], arrests, "No arrests."),
        ];
        var date = content.Date.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
        return new ReportDocument(header with { Marking = Marking(content.Marking) }, $"Media blotter, {date}",
            [new("Date", content.Date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)), new("Entries", printed.Count.ToString(CultureInfo.InvariantCulture))],
            Captions(content.Notes, replaces), [], [], tables, [], Landscape: true,
            $"media-blotter-{content.Date:yyyy-MM-dd}-{header.OutputNumber}.pdf");
    }

    public static ReportDocument Statistics(PublicTableContent content, ReportHeader header, string? replaces)
    {
        var headers = new[] { content.RowHeading }.Concat(content.Columns.Select(c => c.Label)).ToList();
        var rows = content.Rows.Select(r => Row(r, content, total: false)).ToList();
        if (content.Total is { } total)
            rows.Add(Row(total, content, total: true));
        // The counting text is the last section, which every page's footer points to (as PR 5's reports print it).
        return new ReportDocument(header with { Marking = Marking(content.Marking) }, content.Title,
            [
                new("Period", $"{content.From.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)} to {content.To.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)}"),
                new("Unit", content.Unit),
            ],
            Captions(content.Notes, replaces), [], [], [new ReportDocumentTable(null, headers, rows)],
            [new ReportDocumentCounting(content.Unit, content.Counting)],
            Landscape: headers.Count > 6,
            $"public-statistics-{content.Table}-{content.From:yyyy-MM}-{header.OutputNumber}.pdf");
    }

    /// <summary>
    /// The lines under the title, the first of which every page's footer repeats: what the output says about itself, and, for
    /// a correction, the issue it replaces (D40), first. The agency's marking is in every page's marking.
    /// </summary>
    private static IReadOnlyList<string> Captions(IReadOnlyList<string> notes, string? replaces) =>
        replaces is null ? notes : [replaces, .. notes];

    private static ReportDocumentRow Row(PublicTableRow row, PublicTableContent content, bool total) =>
        new([row.Label, .. row.Cells.Select(c => c.Printed(content.Minimum))], total);

    /// <summary>The page marking of a public output: the public line and the agency's own (D41).</summary>
    public static string Marking(string? blotterMarking) =>
        string.IsNullOrWhiteSpace(blotterMarking) ? PublicLine : $"{PublicLine} {blotterMarking.Trim()}";
}
