using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Printing;
using UglyToad.PdfPig;

namespace Modules.Records.UI.Tests.Printing;

/// <summary>
/// A real PDF of an issued media blotter and of a public statistics table (roadmap 1.21, D40): every page is marked for the
/// public, a held row or a suppressed value never reaches the renderer, so neither the page text nor the document's metadata
/// holds them.
/// </summary>
public sealed class PublicOutputPdfRendererTests
{
    public PublicOutputPdfRendererTests() => QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

    private static ReportHeader Header() =>
        new("Demo Police Department", null, "", "P-2026-000123", "Demo Police Department", "12/04/2026 10:00 CST", null, false);

    private static (string Text, string Metadata) Read(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var text = string.Join("\n", document.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
        var info = document.Information;
        return (text, string.Join(" ", info.Title, info.Subject, info.Keywords, info.Author, info.Creator, info.Producer));
    }

    [Fact]
    public void A_blotter_prints_its_full_and_reduced_rows_and_never_a_held_one()
    {
        var full = new BlotterRowContent("incident.1", "Incident", Guid.NewGuid(), "26-990001", BlotterTreatment.Full, [], false,
            new BlotterPrintedRow("Incident", "26-990001", "12/02/2026, between 14:00 and 15:00", "Burglary/Breaking & Entering",
                "1200 block of Main St", "Open", null));
        var reduced = new BlotterRowContent("incident.2", "Incident", Guid.NewGuid(), "26-990002", BlotterTreatment.Reduced, [], false,
            new BlotterPrintedRow("Incident", null, "12/02/2026", "Crime against a person", null, null, null));
        var held = new BlotterRowContent("incident.3", "Incident", Guid.NewGuid(), "26-990003", BlotterTreatment.Held,
            [new BlotterHeldPerson("incident.3.name.x", "A victim", false)], false,
            new BlotterPrintedRow("Incident", "26-990003", "12/02/2026, between 09:00 and 10:00", "Robbery", "4500 block of Maple Ave", "Open", null));
        var content = new BlotterContent(new DateOnly(2026, 12, 2), [full, reduced, held], "Preliminary information.", ["No entry names a person."]);

        var pdf = new PublicOutputPdfRenderer().Render(PublicOutputDocument.Blotter(content, Header(), replaces: null));
        var (text, metadata) = Read(pdf);

        Assert.Contains(PublicOutputDocument.PublicLine, text);
        Assert.Contains("Preliminary information.", text);
        Assert.Contains("26-990001", text);
        Assert.Contains("1200 block of Main St", text);
        Assert.Contains("Crime against a person", text);
        foreach (var never in new[] { "26-990002", "26-990003", "Robbery", "4500 block", "Maple" })
        {
            Assert.DoesNotContain(never, text);
            Assert.DoesNotContain(never, metadata);
        }
    }

    [Fact]
    public void A_statistics_table_prints_fewer_than_and_withheld_never_the_values()
    {
        var content = new PublicTableContent("victims-by-sex", "Victims by sex, 2025", PublicOutputs.Year, new DateOnly(2025, 1, 1),
            new DateOnly(2025, 12, 31), "Victims", "Sex", [new PublicHeading("count", "Victims")],
            [
                new PublicTableRow("F", "Female", [new PublicTableCell("count", 3, PublicSuppression.Small)]),
                new PublicTableRow("M", "Male", [new PublicTableCell("count", 877, PublicSuppression.Complementary)]),
                new PublicTableRow("U", "Unknown", [new PublicTableCell("count", 0, PublicSuppression.None)]),
            ],
            new PublicTableRow("total", "All victims", [new PublicTableCell("count", 880, PublicSuppression.None)]),
            "Preliminary information.", ["Preliminary as of 12/04/2026."], "Victims of Group A offenses.", 5, 880);

        var pdf = new PublicOutputPdfRenderer().Render(PublicOutputDocument.Statistics(content, Header(), replaces: "Replaces output P-2026-000100."));
        var (text, metadata) = Read(pdf);

        Assert.Contains(PublicOutputDocument.PublicLine, text);
        Assert.Contains("fewer than 5", text);
        Assert.Contains("withheld", text);
        Assert.Contains("880", text);
        Assert.Contains("Replaces output P-2026-000100.", text);
        Assert.DoesNotContain("877", text);
        Assert.DoesNotContain("877", metadata);
    }
}
