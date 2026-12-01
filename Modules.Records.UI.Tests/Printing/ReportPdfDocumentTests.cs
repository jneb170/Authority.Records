using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.UI.Printing;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Modules.Records.UI.Tests.Printing;

/// <summary>
/// The report PDF (roadmap 1.21, D32) lays out whatever its document holds: a wide table across the page, cells of several
/// lines, an empty section, long counting notes over several pages, with or without a logo.
/// </summary>
public class ReportPdfDocumentTests
{
    static ReportPdfDocumentTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.EnableDebugging = true;
    }

    // A 1x1 PNG.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static ReportDocument Document(byte[]? logo, bool landscape, bool juvenile)
    {
        var headers = new List<string> { "FBI category" };
        headers.AddRange(Enumerable.Range(1, ReportOutputLayout.MaxPrintedColumns).Select(m => $"Month {m} 2026"));
        var rows = Enumerable.Range(1, 60)
            .Select(r => new ReportDocumentRow(
                [$"Row {r} with a long label that wraps", .. Enumerable.Range(1, ReportOutputLayout.MaxPrintedColumns).Select(c => $"{r * c}\nPrior: {r}\nLast year: {c} (+12.5%)")],
                Total: r == 60))
            .ToList();
        return new ReportDocument(
            new ReportHeader("Demo Police Department", logo, "Internal copy. Not a public release. Law enforcement sensitive." + (juvenile ? " Contains juvenile information." : ""),
                "P-2026-000045", "Demo Admin", "12/01/2026 10:15 CST", null, juvenile),
            "Offenses by period and area",
            [new("Report", "Offenses by period and area (version 1)"), new("Period", "01/01/2026 to 11/30/2026"), new("Figures as of", "12/01/2026 10:15 CST")],
            ["Counts include only the records you may open.", "Citation counts are not a quota or a measure of officer performance."],
            [ReportOutputLayout.ProvisionalNote, ReportOutputLayout.ChangeNote],
            ["Arrests (needs arrest.read)"],
            [
                new ReportDocumentTable("Offenses (1 of 2)", headers, rows),
                new ReportDocumentTable("Arrests made", ["Arrest", "Arrested", "Arrestee", "Most serious charge", "Status"], [], "No arrest was made."),
                new ReportDocumentTable(null, ["Arrest", "Arrestee"], [new ReportDocumentRow(["26-0001", "Doe, Jo (JUVENILE)"]), new ReportDocumentRow(["26-0002", null])]),
            ],
            Enumerable.Range(1, 8).Select(i => new ReportDocumentCounting($"Measure {i}", string.Join(" ", Enumerable.Repeat("How this measure counts its records.", 30)))).ToList(),
            landscape,
            "offenses-P-2026-000045.pdf");
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public void Renders_a_multi_page_pdf(bool withLogo, bool landscape, bool juvenile)
    {
        var pdf = new ReportPdfDocument(Document(withLogo ? Png : null, landscape, juvenile)).GeneratePdf();

        Assert.True(pdf.Length > 5_000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public void A_wide_document_prints_across_the_page_and_a_long_one_runs_to_several_pages()
    {
        // Each page drawn as a PNG: its width and height are the IHDR chunk's first two numbers.
        static (int Width, int Height) Size(byte[] png) =>
            (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));

        var across = new ReportPdfDocument(Document(null, landscape: true, juvenile: false)).GenerateImages().ToList();
        var upright = new ReportPdfDocument(Document(null, landscape: false, juvenile: false)).GenerateImages().ToList();

        Assert.True(across.Count > 1);
        Assert.True(upright.Count > 1);
        Assert.All(across, page => Assert.True(Size(page).Width > Size(page).Height));
        Assert.All(upright, page => Assert.True(Size(page).Height > Size(page).Width));
    }

    [Fact]
    public void A_logo_that_will_not_decode_is_left_off()
    {
        var pdf = new ReportPdfDocument(Document([1, 2, 3], landscape: false, juvenile: false)).GeneratePdf();

        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }
}
