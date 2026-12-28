using System.Runtime.CompilerServices;
using Modules.Records.Application.Printing.Reports;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Modules.Records.UI.Printing;

/// <summary>
/// Draws a <see cref="RecordReport"/> (1.7): the incident, arrest and case reports share this one layout. Every page
/// carries the agency header and logo, the record, the handling marking, the output number, who printed it and when,
/// and "Page N of M". Pure layout: the report holds every word.
/// </summary>
public sealed class RecordReportPdfDocument : IDocument
{
    // Arimo is embedded in this assembly and registered by the citation document's static constructor.
    private const string FontFamily = "Arimo";

    static RecordReportPdfDocument() => RuntimeHelpers.RunClassConstructor(typeof(CitationTexasPdfDocument).TypeHandle);

    private const float BodySize = 9.5f;
    private const float SmallSize = 8f;
    private const string Rule = "#9CA3AF";
    private const string Muted = "#4B5563";
    private const string Shade = "#F3F4F6";

    private readonly RecordReport _r;
    private readonly Image? _logo;

    public RecordReportPdfDocument(RecordReport report)
    {
        _r = report;
        _logo = LoadLogo(report.Header.Logo);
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
        Title = $"{_r.Title}: {_r.RecordLabel}",
        Author = _r.Header.AgencyHeader,
        Subject = $"{_r.Title}, output {_r.Header.OutputNumber}",
    };

    public void Compose(IDocumentContainer container)
    {
        container.Page(page =>
        {
            page.Size(PageSizes.Letter);
            page.Margin(0.6f, Unit.Inch);
            page.DefaultTextStyle(t => t.FontSize(BodySize).FontFamily(FontFamily).FontColor(Colors.Black));

            page.Header().Element(Header);
            page.Content().PaddingTop(8).Element(Content);
            page.Footer().Element(Footer);

            if (_r.Watermark is { } mark)
                page.Foreground().AlignCenter().AlignMiddle().Rotate(-30).Text(mark).FontSize(56).Bold().FontColor("#D1D5DB");
        });
    }

    private void Header(IContainer c) => c.BorderBottom(1).BorderColor(Rule).PaddingBottom(4).Row(row =>
    {
        if (_logo is not null)
            row.ConstantItem(48).Height(40).Image(_logo).FitArea();
        row.RelativeItem().PaddingLeft(_logo is null ? 0 : 6).Column(col =>
        {
            col.Item().Text(_r.Header.AgencyHeader).Bold().FontSize(11);
            col.Item().Text(_r.Title).FontSize(SmallSize).FontColor(Muted);
        });
        row.ConstantItem(200).AlignRight().Column(col =>
        {
            col.Item().AlignRight().Text(_r.RecordLabel).Bold();
            col.Item().AlignRight().Text($"Output {_r.Header.OutputNumber}").FontSize(SmallSize).FontColor(Muted);
        });
    });

    private void Footer(IContainer c) => c.BorderTop(1).BorderColor(Rule).PaddingTop(4).Column(col =>
    {
        col.Item().Text(_r.Header.Marking).FontSize(7).FontColor(Muted);
        col.Item().Row(row =>
        {
            row.RelativeItem().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(7).FontColor(Muted));
                t.Span($"Printed by {_r.Header.PrintedBy}, {_r.Header.PrintedAt}. Output {_r.Header.OutputNumber}.");
                if (_r.Header.Recipient is { } recipient)
                    t.Span($" Prepared for {recipient}.");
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
        col.Spacing(10);
        if (_r.Header.Recipient is { } recipient)
            col.Item().Text($"Prepared for: {recipient}").Bold();
        if (_r.NotIncluded.Count > 0)
            col.Item().Background(Shade).Padding(4).Text($"Not included: {string.Join("; ", _r.NotIncluded)}.").FontSize(SmallSize);

        foreach (var section in _r.Sections)
            col.Item().Element(x => Section(x, section));
    });

    private static void Section(IContainer c, ReportSection section) => c.Column(col =>
    {
        col.Spacing(4);
        col.Item().BorderBottom(0.5f).BorderColor(Rule).PaddingBottom(2).Text(section.Title).FontSize(12).Bold();
        foreach (var block in section.Blocks)
            col.Item().Element(x => Block(x, block));
    });

    /// <summary>
    /// A table's relative column widths: its own (<see cref="ReportTable.Widths"/>) when it gives one positive, finite width per
    /// header, else equal ones, as every table had before widths existed.
    /// </summary>
    internal static IReadOnlyList<float> ColumnWidths(ReportTable table) =>
        table.Widths is { } widths && widths.Count == table.Headers.Count && widths.All(w => w > 0 && float.IsFinite(w))
            ? widths
            : table.Headers.Select(_ => 1f).ToList();

    private static void Block(IContainer c, ReportBlock block)
    {
        switch (block)
        {
            case ReportFields fields:
                c.Table(t =>
                {
                    t.ColumnsDefinition(d => { d.ConstantColumn(110); d.RelativeColumn(); d.ConstantColumn(110); d.RelativeColumn(); });
                    foreach (var f in fields.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Value)))
                    {
                        t.Cell().PaddingVertical(1).Text(f.Label).FontColor(Muted).FontSize(SmallSize);
                        t.Cell().PaddingVertical(1).PaddingRight(6).Text(f.Value!);
                    }
                });
                break;

            case ReportTable table when table.Rows.Count == 0:
                c.Text(table.Empty ?? "None.").Italic().FontColor(Muted);
                break;

            case ReportTable table:
                c.Table(t =>
                {
                    t.ColumnsDefinition(d =>
                    {
                        foreach (var width in ColumnWidths(table))
                            d.RelativeColumn(width);
                    });
                    t.Header(h =>
                    {
                        foreach (var header in table.Headers)
                            h.Cell().Background(Shade).Padding(2).Text(header).Bold().FontSize(SmallSize);
                    });
                    foreach (var row in table.Rows)
                        foreach (var cell in row)
                            t.Cell().BorderBottom(0.25f).BorderColor(Rule).Padding(2).Text(cell ?? "").FontSize(SmallSize);
                });
                break;

            case ReportText text:
                c.Column(col =>
                {
                    col.Item().Text(text.Heading).Bold();
                    if (text.Meta is { } meta)
                        col.Item().Text(meta).FontSize(SmallSize).FontColor(Muted);
                    col.Item().PaddingTop(2).Text(text.Body);
                });
                break;

            case ReportImage image:
                c.Column(col =>
                {
                    var decoded = LoadLogo(image.Content);
                    if (decoded is null)
                        col.Item().Text("Photo could not be printed.").Italic().FontColor(Muted);
                    else
                        // Bounded both ways: a tall image with only a width would not fit the page.
                        col.Item().Width(150).MaxHeight(250).Image(decoded).FitArea();
                    col.Item().Text(image.Caption).FontSize(SmallSize).FontColor(Muted);
                });
                break;

            case ReportNote note:
                c.Text(note.Text).Italic().FontColor(Muted);
                break;

            case ReportSigning signing:
                c.ShowEntire().Column(col =>
                {
                    col.Spacing(6);
                    foreach (var part in signing.Parts)
                    {
                        if (part.Text is { } words)
                            col.Item().Text(words);
                        if (part.Line is { } under)
                        {
                            col.Item().Width(300).Height(28).BorderBottom(0.75f).BorderColor(Colors.Black);
                            col.Item().Text(under).FontSize(SmallSize).FontColor(Muted);
                        }
                    }
                });
                break;

            case ReportSignatures signatures:
                c.ShowEntire().Row(row =>
                {
                    row.Spacing(24);
                    foreach (var signature in signatures.Signatures)
                        row.RelativeItem().Element(x => Signature(x, signature));
                });
                break;
        }
    }

    private static void Signature(IContainer c, ReportSignature signature) => c.Column(col =>
    {
        col.Item().Text(signature.Role).FontColor(Muted).FontSize(SmallSize);
        col.Item().Text(signature.Name).Bold();
        if (signature.Detail is { } detail)
            col.Item().Text(detail).FontSize(SmallSize);
        foreach (var line in (string[])["Signature", "Date and time"])
        {
            col.Item().Height(26).BorderBottom(0.75f).BorderColor(Colors.Black);
            col.Item().Text(line).FontSize(SmallSize).FontColor(Muted);
        }
    });
}
