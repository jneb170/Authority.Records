using System.Runtime.CompilerServices;
using Modules.Records.Application.Reports.Outputs;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Modules.Records.UI.Printing;

/// <summary>
/// Draws a <see cref="ReportDocument"/> (roadmap 1.21, D32): a standard report's figures or the daily activity report. Every
/// page carries the agency header and logo, the report, the output number, the handling marking (the internal-copy line and
/// the agency's own), the internal line "Counts include only the records you may open", who printed it and when, and
/// "Page N of M"; each table's header row repeats on every page. Pure layout: the document holds every word.
/// </summary>
public sealed class ReportPdfDocument : IDocument
{
    // Arimo is embedded in this assembly and registered by the citation document's static constructor.
    private const string FontFamily = "Arimo";

    static ReportPdfDocument() => RuntimeHelpers.RunClassConstructor(typeof(CitationTexasPdfDocument).TypeHandle);

    private const float BodySize = 9f;
    private const float SmallSize = 7.5f;
    private const string Rule = "#9CA3AF";
    private const string Muted = "#4B5563";
    private const string Shade = "#F3F4F6";

    private readonly ReportDocument _d;
    private readonly Image? _logo;

    public ReportPdfDocument(ReportDocument document)
    {
        _d = document;
        _logo = LoadLogo(document.Header.Logo);
    }

    /// <summary>A logo that will not decode is left off, so one bad upload never stops an agency's prints.</summary>
    private static Image? LoadLogo(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        try { return Image.FromBinaryData(bytes); }
        catch { return null; }
    }

    public DocumentMetadata GetMetadata() => new()
    {
        Title = _d.Title,
        Author = _d.Header.AgencyHeader,
        Subject = $"{_d.Title}, output {_d.Header.OutputNumber}",
    };

    public void Compose(IDocumentContainer container)
    {
        container.Page(page =>
        {
            page.Size(_d.Landscape ? PageSizes.Letter.Landscape() : PageSizes.Letter);
            page.Margin(0.5f, Unit.Inch);
            page.DefaultTextStyle(t => t.FontSize(BodySize).FontFamily(FontFamily).FontColor(Colors.Black));

            page.Header().Element(Header);
            page.Content().PaddingTop(8).Element(Content);
            page.Footer().Element(Footer);
        });
    }

    private void Header(IContainer c) => c.BorderBottom(1).BorderColor(Rule).PaddingBottom(4).Row(row =>
    {
        if (_logo is not null)
            row.ConstantItem(48).Height(40).Image(_logo).FitArea();
        row.RelativeItem().PaddingLeft(_logo is null ? 0 : 6).Column(col =>
        {
            col.Item().Text(_d.Header.AgencyHeader).Bold().FontSize(11);
            col.Item().Text("Report").FontSize(SmallSize).FontColor(Muted);
        });
        row.ConstantItem(240).AlignRight().Column(col =>
        {
            col.Item().AlignRight().Text(_d.Title).Bold();
            col.Item().AlignRight().Text($"Output {_d.Header.OutputNumber}").FontSize(SmallSize).FontColor(Muted);
        });
    });

    private void Footer(IContainer c) => c.BorderTop(1).BorderColor(Rule).PaddingTop(4).Column(col =>
    {
        col.Item().Text(_d.Header.Marking).FontSize(7).FontColor(Muted);
        // D32: every page says whose records it counts and where its definitions are, so a page apart still says so.
        col.Item().Text(t =>
        {
            t.DefaultTextStyle(s => s.FontSize(7).FontColor(Muted));
            if (_d.Captions.Count > 0)
                t.Span(_d.Captions[0] + " ");
            if (_d.HowCounted.Count > 0)
                t.Span("How this is counted: in the last section of this report.");
        });
        col.Item().Row(row =>
        {
            row.RelativeItem().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(7).FontColor(Muted));
                t.Span($"Printed by {_d.Header.PrintedBy}, {_d.Header.PrintedAt}. Output {_d.Header.OutputNumber}.");
            });
            row.ConstantItem(90).AlignRight().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(SmallSize).FontColor(Muted));
                t.Span("Page ");
                t.CurrentPageNumber();
                t.Span(" of ");
                t.TotalPages();
            });
        });
    });

    private void Content(IContainer c) => c.Column(col =>
    {
        col.Spacing(8);
        col.Item().Text(_d.Title).FontSize(14).Bold();

        if (_d.About.Count > 0)
        {
            col.Item().Table(t =>
            {
                t.ColumnsDefinition(d => { d.ConstantColumn(100); d.RelativeColumn(); });
                foreach (var field in _d.About)
                {
                    t.Cell().PaddingVertical(1).Text(field.Label).FontColor(Muted).FontSize(SmallSize);
                    t.Cell().PaddingVertical(1).Text(field.Value);
                }
            });
        }

        if (_d.Captions.Count > 0)
        {
            col.Item().Background(Shade).Padding(4).Column(box =>
            {
                foreach (var caption in _d.Captions)
                    box.Item().Text(caption).FontSize(SmallSize);
            });
        }

        foreach (var note in _d.Notes)
            col.Item().Text(note).FontSize(SmallSize).Italic();

        if (_d.NotIncluded.Count > 0)
            col.Item().Background(Shade).Padding(4).Text($"Not included: {string.Join("; ", _d.NotIncluded)}.").FontSize(SmallSize);

        foreach (var table in _d.Tables)
            col.Item().Element(x => Table(x, table));

        if (_d.HowCounted.Count > 0)
        {
            col.Item().PaddingTop(6).Column(section =>
            {
                section.Spacing(3);
                section.Item().BorderBottom(0.5f).BorderColor(Rule).PaddingBottom(2).Text("How this is counted").FontSize(12).Bold();
                foreach (var note in _d.HowCounted)
                {
                    section.Item().Text(t =>
                    {
                        t.Span(note.Measure + ". ").Bold().FontSize(SmallSize);
                        t.Span(note.Text).FontSize(SmallSize);
                    });
                }
            });
        }
    });

    private static void Table(IContainer c, ReportDocumentTable table) => c.Column(col =>
    {
        col.Spacing(3);
        if (table.Title is { } title)
            col.Item().BorderBottom(0.5f).BorderColor(Rule).PaddingBottom(2).Text(title).FontSize(11).Bold();

        if (table.Rows.Count == 0)
        {
            col.Item().Text(table.Empty).Italic().FontColor(Muted);
            return;
        }

        col.Item().Table(t =>
        {
            t.ColumnsDefinition(d =>
            {
                // The first column names the row; it takes twice the width of a figure.
                d.RelativeColumn(2);
                for (var i = 1; i < table.Headers.Count; i++)
                    d.RelativeColumn();
            });
            t.Header(h =>
            {
                foreach (var header in table.Headers)
                    h.Cell().Background(Shade).Padding(2).Text(header).Bold().FontSize(SmallSize);
            });
            foreach (var row in table.Rows)
            {
                foreach (var cell in row.Cells)
                {
                    var text = t.Cell().BorderBottom(0.25f).BorderColor(Rule).Padding(2).Text(cell ?? "").FontSize(SmallSize);
                    if (row.Total)
                        text.Bold();
                }
            }
        });
    });
}
