using Modules.Records.Application.Printing.Reports;
using Modules.Records.UI.Printing;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Modules.Records.UI.Tests.Printing;

public class RecordReportPdfDocumentTests
{
    static RecordReportPdfDocumentTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.EnableDebugging = true;
    }

    // A 1x1 PNG.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static RecordReport Report(byte[]? logo, string? watermark, string? recipient) => new(
        new ReportHeader("Demo Police Department", logo, "Internal copy. Not a public release. Law enforcement sensitive.",
            "P-2026-000045", "Demo Admin", "11/26/2026 10:15 CST", recipient, ContainsJuvenile: true),
        "Incident report",
        "Incident 26-000123",
        watermark,
        [
            new ReportSection("front", "Incident", [
                new ReportFields([new("Incident number", "26-000123"), new("Status", "Open"), new("Empty", null), new("Location", "100 Main St, Plano")]),
                new ReportText("Description", null, "Burglary of a business."),
            ]),
            new ReportSection("persons", "Persons", [
                new ReportTable(["Role", "Name", "Date of birth"], [["Victim", "Alvarez, Sofia (JUVENILE)", "07/01/2010"], ["Witness", null, ""]]),
                new ReportTable(["Role"], [], "No persons on this report."),
            ]),
            new ReportSection("narratives", "Narratives", [
                new ReportText("Narrative: Initial report", "Demo Admin, 11/16/2026 12:18 CST", string.Join("\n\n", Enumerable.Repeat("Long narrative paragraph. ", 300))),
                new ReportNote("No supplements."),
            ]),
            new ReportSection("photo", "Photo", [new ReportImage(Png, "Photo taken 11/17/2026"), new ReportImage([1, 2, 3], "Broken")]),
        ],
        ["Case (no permission)"]);

    [Theory]
    [InlineData(true, "DRAFT", "Smith & Jones, attorneys")]
    [InlineData(false, null, null)]
    [InlineData(true, "VOID", null)]
    [InlineData(false, "NOT APPROVED", "A recipient with a long name, Collin County District Attorney's Office")]
    public void Renders_a_multi_page_pdf(bool withLogo, string? watermark, string? recipient)
    {
        var pdf = new RecordReportPdfDocument(Report(withLogo ? Png : null, watermark, recipient)).GeneratePdf();

        Assert.True(pdf.Length > 5_000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public void A_tall_photo_still_fits_the_page()
    {
        // A 100x2000 grey PNG: with a width alone, an image this tall cannot be laid out.
        var tall = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAGQAAAfQCAAAAAARdaVlAAACyElEQVR42u3NQREAAAwCIKMb3Ra7PaAA6YFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUQikUgkEolEIpFIJBKJRCKRSCQSiUTyKxlBALbb0kqrHAAAAABJRU5ErkJggg==");
        var report = Report(null, null, null) with
        {
            Sections = [new ReportSection("photo", "Photo", [new ReportImage(tall, "Tall")])],
        };

        Assert.NotEmpty(new RecordReportPdfDocument(report).GeneratePdf());
    }

    [Fact]
    public void A_return_packages_cover_and_its_records_are_one_document()
    {
        // Roadmap 1.20 PR 4a: a cover that lists the records, some cells empty, then several records' sections under their own labels.
        var one = Report(null, null, null);
        var package = one with
        {
            Header = one.Header with
            {
                Marking = "Records returned to the court under its order. Not for any other use. Contains juvenile information.",
                Recipient = "County Court at Law No. 9 of Example County, " + new string('x', 150),
            },
            Title = "Return package",
            RecordLabel = "Court order CO-2026-000012",
            Sections =
            [
                new ReportSection("front", "Records returned to the court", [
                    new ReportFields([new("Court", "County Court at Law No. 9"), new("Authority", null)]),
                    new ReportTable(["", "Record", "Report", "Standing", "Files and photos handed over apart"],
                        Enumerable.Range(1, 50).Select(i => (IReadOnlyList<string?>)[$"{i}", $"Arrest AR-26-{i:000}", "Arrest report", null, "None"]).ToList(),
                        Widths: [0.4f, 2f, 1.4f, 1.6f, 2f]),
                    new ReportNote("What is not in the package."),
                ]),
                .. one.Sections, .. one.Sections,
            ],
        };

        var pdf = new RecordReportPdfDocument(package).GeneratePdf();
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.StartsWith("Court-order-CO-2026-000012", package.FileName);
    }

    [Fact]
    public void A_table_takes_its_columns_relative_widths_and_falls_back_to_equal_ones()
    {
        // The attachments index (roadmap 1.8, D25): a narrow reference beside a 64-character SHA-256, which must fit.
        var hash = new string('a', 32) + new string('f', 32);
        var report = Report(null, null, null) with
        {
            Sections =
            [
                new ReportSection("attachments", "Attachments", [
                    new ReportTable(["Reference", "SHA-256"], [["INC-A1", hash], ["INC-A2", "Withheld"]], Widths: [1f, 5f]),
                    // A count that does not match the headers, or a width that is not positive, gives equal columns.
                    new ReportTable(["Reference", "Type", "Title"], [["INC-A1", "Scene photograph", "Front door"]], Widths: [1f, 2f]),
                    new ReportTable(["Reference", "SHA-256"], [["INC-A1", hash]], Widths: [0f, 5f]),
                ]),
            ],
        };

        var tables = report.Sections[0].Blocks.Cast<ReportTable>().ToList();
        Assert.Equal([1f, 5f], RecordReportPdfDocument.ColumnWidths(tables[0]));
        Assert.Equal([1f, 1f, 1f], RecordReportPdfDocument.ColumnWidths(tables[1]));
        Assert.Equal([1f, 1f], RecordReportPdfDocument.ColumnWidths(tables[2]));
        Assert.Equal([1f, 1f], RecordReportPdfDocument.ColumnWidths(tables[0] with { Widths = [float.NaN, 5f] }));
        Assert.Equal([1f, 1f], RecordReportPdfDocument.ColumnWidths(tables[0] with { Widths = null }));

        var pdf = new RecordReportPdfDocument(report).GeneratePdf();

        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public void A_logo_that_does_not_decode_is_left_off()
    {
        Assert.NotEmpty(new RecordReportPdfDocument(Report([0x89, 0x50, 0x4E, 0x47, 0, 0], null, null)).GeneratePdf());
    }

    [Fact]
    public void The_file_name_carries_the_record_and_output_number()
    {
        var name = Report(null, null, null).FileName;
        Assert.EndsWith(".pdf", name);
        Assert.Contains("P-2026-000045", name);
        Assert.DoesNotContain(" ", name);
    }
}
