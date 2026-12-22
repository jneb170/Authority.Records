using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Evidence;
using Modules.Records.UI.Printing;
using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;

namespace Modules.Records.UI.Tests.Printing;

/// <summary>
/// Roadmap 1.11 PR 7a (D20): evidence labels on each label stock with each barcode. One page a label (30 to a letter sheet) whatever
/// the words are, the tag always whole, and bars a label printer can print and a scanner can find the ends of.
/// </summary>
public sealed class EvidenceLabelPdfDocumentTests
{
    static EvidenceLabelPdfDocumentTests() => QuestPDF.Settings.License = LicenseType.Community;

    private const string Tag = "EV-2026-000123";

    private static readonly EvidenceLabel Item = new("Demo Police Department", Tag, Tag, ["Incident 26-004512, item 2", "General evidence", "Taken in 12/01/2026"]);

    private static byte[] Pdf(string size, string symbology, params EvidenceLabel[] labels) =>
        new EvidenceLabelPdfDocument(new EvidenceLabelPrint("P-2026-000045", size, symbology, "labels.pdf", labels, [])).GeneratePdf();

    public static TheoryData<string, string> Stocks()
    {
        var stocks = new TheoryData<string, string>();
        foreach (var size in EvidenceLabelSizes.All)
            foreach (var symbology in EvidenceBarcodeSymbologies.All)
                stocks.Add(size, symbology);
        return stocks;
    }

    private static string Words(UglyToad.PdfPig.Content.Page page) => string.Join(' ', page.GetWords().Select(w => w.Text));

    [Theory]
    [MemberData(nameof(Stocks))]
    public void A_label_prints_every_word_on_one_page_of_its_stock(string size, string symbology)
    {
        using var pdf = PdfDocument.Open(Pdf(size, symbology, Item));

        var page = Assert.Single(pdf.GetPages());
        var (width, height) = size switch
        {
            EvidenceLabelSizes.Small => (162, 90),
            EvidenceLabelSizes.Medium => (288, 144),
            EvidenceLabelSizes.Large => (288, 432),
            _ => (612, 792),
        };
        Assert.Equal((width, height), ((int)Math.Round(page.Width), (int)Math.Round(page.Height)));
        var words = Words(page);
        foreach (var expected in (string[])["Demo Police Department", Tag, "Incident 26-004512, item 2", "General evidence", "Taken in 12/01/2026"])
            Assert.Contains(expected, words);
        // The output number is the log's, never the label's (D20).
        Assert.DoesNotContain("P-2026", words);
    }

    [Theory]
    [MemberData(nameof(Stocks))]
    public void The_longest_words_never_run_onto_another_label_and_the_tag_stays_whole(string size, string symbology)
    {
        var tag = "EV-" + new string('9', EvidenceTags.MaxLength - 3);
        var longest = new EvidenceLabel(string.Join(' ', Enumerable.Repeat("Metropolitan", 16)), tag, tag,
            [$"Citation {new string('8', 50)}, item 200", string.Join(' ', Enumerable.Repeat("Electronics", 8)), "Taken in 12/01/2026"]);
        var location = new EvidenceLabel(null, new string('W', 20), "LOC:" + new string('W', 20), [string.Join(' ', Enumerable.Repeat("Mezzanine", 10))]);

        using var pdf = PdfDocument.Open(Pdf(size, symbology, longest, location));

        var pages = pdf.GetPages().ToList();
        Assert.Equal(size == EvidenceLabelSizes.Sheet ? 1 : 2, pages.Count);
        Assert.Contains(tag, string.Concat(pages[0].Letters.Select(l => l.Value)));
        Assert.Contains(new string('W', 20), string.Concat(pages[^1].Letters.Select(l => l.Value)));
        Assert.All(pages, p => Assert.All(p.Letters, l => Assert.True(
            l.GlyphRectangle.Left >= 0 && l.GlyphRectangle.Right <= p.Width && l.GlyphRectangle.Bottom >= 0 && l.GlyphRectangle.Top <= p.Height,
            $"'{l.Value}' is off the label")));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(30, 1)]
    [InlineData(31, 2)]
    public void A_letter_sheet_holds_thirty_labels(int labels, int pages)
    {
        var items = Enumerable.Range(1, labels).Select(n => Item with { Text = $"EV-2026-{n:D6}", Barcode = $"EV-2026-{n:D6}" }).ToArray();

        using var pdf = PdfDocument.Open(Pdf(EvidenceLabelSizes.Sheet, EvidenceBarcodeSymbologies.Code128, items));

        Assert.Equal(pages, pdf.NumberOfPages);
        var printed = pdf.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text).Where(w => w.StartsWith("EV-", StringComparison.Ordinal));
        Assert.Equal(items.Select(i => i.Text).Order(), printed.Order());
    }

    /// <summary>
    /// The barcode as the PDF draws it, read back from its shapes: what it says is the label's barcode, not the words beside it, or a
    /// location's label would scan as a tag (D10).
    /// </summary>
    [Theory]
    [MemberData(nameof(Stocks))]
    public void The_barcode_drawn_says_the_tag_or_the_locations_code_after_LOC(string size, string symbology)
    {
        foreach (var label in (EvidenceLabel[])[Item, new(null, "MAIN-VAULT", "LOC:MAIN-VAULT", ["Vault"])])
        {
            using var pdf = PdfDocument.Open(Pdf(size, symbology, label));
            var drawn = pdf.GetPage(1).Paths.MaxBy(p => p.Count)!.Select(s => s.GetBoundingRectangle()!.Value).ToList();
            if (symbology == EvidenceBarcodeSymbologies.QrCode)
                Assert.Equal(Modules(label.Barcode), Modules(drawn));
            else
                Assert.Equal(Code128.Encode(label.Barcode), Widths(drawn));
        }
    }

    /// <summary>The width of each bar and of the space after it, in modules (the narrowest is one).</summary>
    private static List<int> Widths(List<PdfRectangle> bars)
    {
        var module = bars.Min(b => b.Width);
        var inOrder = bars.OrderBy(b => b.Left).ToList();
        var widths = new List<int>();
        for (var i = 0; i < inOrder.Count; i++)
        {
            widths.Add((int)Math.Round(inOrder[i].Width / module));
            if (i + 1 < inOrder.Count)
                widths.Add((int)Math.Round((inOrder[i + 1].Left - inOrder[i].Right) / module));
        }
        return widths;
    }

    /// <summary>The dark modules drawn, by row from the top and column from the left; each shape is a run of them in one row.</summary>
    private static List<(int Row, int Column)> Modules(List<PdfRectangle> runs)
    {
        var (module, left, top) = (runs.Min(r => r.Height), runs.Min(r => r.Left), runs.Max(r => r.Top));
        return runs.SelectMany(r => Enumerable.Range((int)Math.Round((r.Left - left) / module), (int)Math.Round(r.Width / module))
            .Select(column => ((int)Math.Round((top - r.Top) / module), column))).Order().ToList();
    }

    private static List<(int Row, int Column)> Modules(string text)
    {
        using var data = new QRCodeGenerator().CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var blank = data.ModuleMatrix.TakeWhile(row => !row.Cast<bool>().Any(dark => dark)).Count();
        return data.ModuleMatrix.SelectMany((row, y) => row.Cast<bool>().Select((dark, x) => (dark, y, x)))
            .Where(m => m.dark).Select(m => (m.y - blank, m.x - blank)).Order().ToList();
    }

    [Theory]
    [MemberData(nameof(Stocks))]
    public void Bars_are_whole_printer_dots_with_their_quiet_zones_inside_the_label(string size, string symbology)
    {
        _ = symbology;
        var stock = EvidenceLabelPdfDocument.StockFor(size);
        var available = stock.Width - 2 * stock.Padding;
        var modules = Code128.Encode(Tag).Sum();

        var module = EvidenceLabelPdfDocument.ModuleWidth(modules, available);

        var dots = module / (72f / 203f);
        Assert.Equal(Math.Round(dots), dots, 3);
        Assert.InRange(dots, 2, 4);
        Assert.True(module * (modules + 2 * Code128.QuietZoneModules) <= available + 0.001f);
    }

    [Fact]
    public void A_tag_too_long_for_whole_dots_fills_the_room_there_is()
    {
        var modules = Code128.Encode(new string('9', EvidenceTags.MaxLength)).Sum();

        var module = EvidenceLabelPdfDocument.ModuleWidth(modules, 150);

        Assert.Equal(150f / (modules + 20), module, 4);
    }
}
