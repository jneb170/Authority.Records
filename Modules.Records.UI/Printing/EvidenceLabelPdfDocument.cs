using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Evidence;
using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Modules.Records.UI.Printing;

/// <summary>
/// Draws barcode labels for evidence items and storage locations (roadmap 1.11, D20) on the agency's label stock: one label a page
/// for a label printer, or a letter sheet of 30. Pure layout: <see cref="EvidenceLabelPrint"/> holds every word. The tag is always
/// printed whole; a long name or category is cut short rather than running onto a second label.
/// </summary>
public sealed class EvidenceLabelPdfDocument : IDocument
{
    // Arimo is embedded in this assembly and registered by the citation document's static constructor.
    private const string FontFamily = "Arimo";

    static EvidenceLabelPdfDocument() => RuntimeHelpers.RunClassConstructor(typeof(CitationTexasPdfDocument).TypeHandle);

    private const float PointsPerInch = 72f;

    /// <summary>One dot of a 203 dpi label printer, the common resolution: bars a whole number of dots wide print evenly.</summary>
    private const float Dot = PointsPerInch / 203f;

    /// <summary>The widest a Code 128 module is drawn, 4 dots (about 20 mil): wider bars only make a scanner stand further off.</summary>
    private const int MaxModuleDots = 4;

    /// <summary>Bars of one dot are too fine for many printers, so below two dots a module fills the room there is instead of whole dots.</summary>
    private const int MinModuleDots = 2;

    /// <summary>A label stock, in points: one label's width and height, the margin inside it, its type sizes and its barcode's.</summary>
    /// <param name="BarHeight">The height of Code 128 bars.</param>
    /// <param name="QrSide">The side of a QR code, its blank edge included.</param>
    /// <param name="QrBeside">Whether the words stand beside a QR code; else it takes the bars' place, below the tag.</param>
    internal sealed record Stock(
        float Width, float Height, float Padding, float TagSize, float TextSize, float BarHeight, float QrSide, bool QrBeside = true);

    private static readonly Stock Small = new(2.25f * PointsPerInch, 1.25f * PointsPerInch, 4.5f, 11, 6.5f, 28, 62);
    private static readonly Stock Medium = new(4 * PointsPerInch, 2 * PointsPerInch, 9, 17, 9, 46, 100);
    private static readonly Stock Large = new(4 * PointsPerInch, 6 * PointsPerInch, 14, 22, 13, 110, 150, QrBeside: false);

    // The letter sheet of 30: 3 columns of 10, half an inch from the top, 3/16 from the left, 1/8 between columns.
    private static readonly Stock SheetLabel = new(2.625f * PointsPerInch, 1 * PointsPerInch, 5, 9, 6, 20, 58);
    private const int SheetColumns = 3;
    private const int SheetRows = 10;
    private const float SheetTop = 0.5f * PointsPerInch;
    private const float SheetLeft = 0.1875f * PointsPerInch;
    private const float SheetColumnGap = 0.125f * PointsPerInch;

    private readonly EvidenceLabelPrint _print;
    private readonly Stock _stock;

    public EvidenceLabelPdfDocument(EvidenceLabelPrint print)
    {
        _print = print;
        _stock = StockFor(print.Size);
    }

    internal static Stock StockFor(string size) => size switch
    {
        EvidenceLabelSizes.Small => Small,
        EvidenceLabelSizes.Medium => Medium,
        EvidenceLabelSizes.Large => Large,
        EvidenceLabelSizes.Sheet => SheetLabel,
        _ => throw new ArgumentOutOfRangeException(nameof(size), size, "No such label stock."),
    };

    public DocumentMetadata GetMetadata() => new()
    {
        Title = "Evidence labels",
        Subject = $"Evidence labels, output {_print.OutputNumber}",
    };

    public void Compose(IDocumentContainer container)
    {
        if (_print.Size == EvidenceLabelSizes.Sheet)
        {
            foreach (var labels in _print.Labels.Chunk(SheetColumns * SheetRows))
                container.Page(page => Sheet(page, labels));
            return;
        }
        foreach (var label in _print.Labels)
            container.Page(page =>
            {
                Page(page, _stock.Width, _stock.Height);
                page.Content().Element(c => Label(c, label));
            });
    }

    private static void Page(PageDescriptor page, float width, float height)
    {
        page.Size(width, height);
        page.Margin(0);
        page.DefaultTextStyle(t => t.FontFamily(FontFamily).FontColor(Colors.Black));
    }

    private void Sheet(PageDescriptor page, EvidenceLabel[] labels)
    {
        Page(page, PageSizes.Letter.Width, PageSizes.Letter.Height);
        page.Content().PaddingTop(SheetTop).PaddingLeft(SheetLeft).Column(rows =>
        {
            foreach (var row in labels.Chunk(SheetColumns))
                rows.Item().Height(_stock.Height).Row(columns =>
                {
                    columns.Spacing(SheetColumnGap);
                    foreach (var label in row)
                        columns.ConstantItem(_stock.Width).Element(c => Label(c, label));
                });
        });
    }

    private void Label(IContainer c, EvidenceLabel label)
    {
        // A fixed box, so nothing on one label moves another.
        var box = c.Width(_stock.Width).Height(_stock.Height).Padding(_stock.Padding);
        var qr = _print.Symbology == EvidenceBarcodeSymbologies.QrCode;
        if (qr && _stock.QrBeside)
            box.Row(row =>
            {
                row.ConstantItem(_stock.QrSide).Element(q => Qr(q, label.Barcode));
                row.RelativeItem().PaddingLeft(_stock.Padding / 2).Column(col => Words(col, label));
            });
        else if (qr)
            box.Column(col => Words(col, label, _stock.QrSide, q => Qr(q, label.Barcode)));
        else
            box.Column(col => Words(col, label, _stock.BarHeight, b => Bars(b, label.Barcode)));
    }

    /// <summary>The agency, the tag, the barcode when it stands below the tag, then the rest in what room is left.</summary>
    private void Words(ColumnDescriptor col, EvidenceLabel label, float barcodeHeight = 0, Action<IContainer>? barcode = null)
    {
        var agencyLine = label.Agency is null ? 0 : LineHeight(_stock.TextSize);
        if (label.Agency is { } agency)
            col.Item().Height(agencyLine).Text(agency).FontSize(_stock.TextSize).ClampLines(1);
        // Whole, always: a tag too long for the line is printed smaller, never cut.
        var tagLine = LineHeight(_stock.TagSize);
        col.Item().Height(tagLine).ScaleToFit().Text(label.Text).FontSize(_stock.TagSize).Bold();
        if (barcode is not null)
            col.Item().Height(barcodeHeight).Element(barcode);
        col.Item().Height(_stock.Height - 2 * _stock.Padding - agencyLine - tagLine - barcodeHeight).PaddingTop(1).ScaleToFit().Column(lines =>
        {
            // The first line names the report, or the location: whole. A long category gives way before it.
            foreach (var (line, index) in label.Lines.Select((line, index) => (line, index)))
            {
                var text = lines.Item().Text(line).FontSize(_stock.TextSize);
                if (index > 0)
                    text.ClampLines(2);
            }
        });
    }

    /// <summary>A line of Arimo needs about 1.15 times its size; a little more keeps a descender off the bars.</summary>
    private static float LineHeight(float size) => size * 1.2f;

    private void Bars(IContainer c, string text)
    {
        var widths = Code128.Encode(text);
        var module = ModuleWidth(widths.Sum(), _stock.Width - 2 * _stock.Padding);
        var width = module * (widths.Sum() + 2 * Code128.QuietZoneModules);
        c.Width(width).Height(_stock.BarHeight).Svg(BarsSvg(widths, module, width, _stock.BarHeight));
    }

    /// <summary>
    /// How wide one module of a symbol <paramref name="modules"/> wide is drawn, in points, for it and its quiet zones to fit
    /// <paramref name="available"/>: whole printer dots, at most <see cref="MaxModuleDots"/>; when not even
    /// <see cref="MinModuleDots"/> fit, whatever fills the room.
    /// </summary>
    internal static float ModuleWidth(int modules, float available)
    {
        var room = available / (modules + 2 * Code128.QuietZoneModules);
        var dots = Math.Min((int)(room / Dot), MaxModuleDots);
        return dots >= MinModuleDots ? dots * Dot : room;
    }

    private void Qr(IContainer c, string text) => c.Width(_stock.QrSide).Height(_stock.QrSide).Svg(QrSvg(text, _stock.QrSide));

    /// <summary>One path for all the bars, so a viewer draws no hairlines between shapes that touch.</summary>
    private static string BarsSvg(IReadOnlyList<int> widths, float module, float width, float height)
    {
        var path = new StringBuilder();
        var at = Code128.QuietZoneModules;
        for (var i = 0; i < widths.Count; i++)
        {
            // Bars and spaces in turn, a bar first.
            if (i % 2 == 0)
                Rectangle(path, at * module, 0, widths[i] * module, height);
            at += widths[i];
        }
        return Svg(path, width, height);
    }

    private static string QrSvg(string text, float side)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix; // Its blank edge of four modules included.
        var module = side / matrix.Count;
        var path = new StringBuilder();
        for (var y = 0; y < matrix.Count; y++)
            for (var x = 0; x < matrix.Count; x++)
            {
                if (!matrix[y][x])
                    continue;
                var from = x;
                while (x + 1 < matrix.Count && matrix[y][x + 1])
                    x++;
                Rectangle(path, from * module, y * module, (x - from + 1) * module, module);
            }
        return Svg(path, side, side);
    }

    private static void Rectangle(StringBuilder path, float x, float y, float width, float height) =>
        path.Append(CultureInfo.InvariantCulture, $"M{x:0.####} {y:0.####}h{width:0.####}v{height:0.####}h{-width:0.####}z");

    private static string Svg(StringBuilder path, float width, float height) => string.Create(CultureInfo.InvariantCulture,
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width:0.####}\" height=\"{height:0.####}\" viewBox=\"0 0 {width:0.####} {height:0.####}\"><path d=\"{path}\" fill=\"#000000\"/></svg>");
}
