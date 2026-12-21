using Modules.Records.Domain.Common.Violations;
using Modules.Records.UI.Printing;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Modules.Records.UI.Tests.Printing;

public class CitationTexasPdfDocumentTests
{
    static CitationTexasPdfDocumentTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.EnableDebugging = true;
    }

    private static CitationTexasPrintModel SampleModel() => new()
    {
        RecordNumber = 10000,
        DocumentTitle = "Citation CT-2026-000001",
        IsIssued = true,
        CaseNo = "CT-2026-000001",
        DocketNo = "DK-99",
        PageNo = "8-8",
        CourtLabel = "Municipal",
        AffidavitCourtName = "Municipal",
        AffidavitCourtOf = "Plano",
        IssueDate = "05/24/2026",
        IssueDayOfMonth = "24",
        IssueMonthYear = "May 2026",
        IssueTime = "2:30",
        IssueAmPm = "PM",
        LastName = "Perez",
        FirstName = "Mary",
        Initial = "L",
        FullName = "Perez, Mary",
        AddressStreet = "5445 Legacy Dr #100",
        CityState = "Plano, TX 75024",
        Age = "34",
        BirthDate = "03/02/1992",
        Race = "White",
        Sex = "Female",
        Height = "65",
        Weight = "140",
        SocialSecurityNumber = "xxx-xx-1234",
        DriversLicenseNumber = "12345678",
        DriversLicenseState = "TX",
        VehicleIsCommercial = false,
        VehicleCarriesHazmat = false,
        PlateNumber = "ABC1234",
        PlateYear = "2026",
        PlateState = "TX",
        ModelYear = "2021",
        Make = "Toyota",
        Style = "4DR",
        Color = "Blue",
        OccurredAt = "Legacy Dr near Preston Rd",
        SpeedRangeOver15 = true,
        SpeedMph = "47",
        ZoneMph = "30",
        OtherViolations = "Failure to control speed",
        SourceStateStatute = true,
        ViolationSection = "545.351",
        AcceptedBondNotes = "$250 cash",
        ReceiptNumber = "R-5567",
        AffidavitSignedDate = "05/24/2026",
        ComplainantSignature = "Ofc. J. Doe",
        OfficerNameAndTitle = "Police Officer",
        UnitNumber = "12",
        CourtAppearanceDay = "06/20/2026",
        CourtAppearanceTime = "9:00 AM",
        CourtAddress = "1400 Ave K, Plano, TX",
        DefendantSignature = "",
        AreaResidential = true,
        Highway4LaneDivided = true,
        VisibleFlags = new HashSet<ViolationFlagKey>
        {
            ViolationFlagKey.ImproperLeftTurn,
            ViolationFlagKey.NoSignal,
            ViolationFlagKey.CollisionRearEnd,
            ViolationFlagKey.Ice,
        },
    };

    [Theory]
    [InlineData(CitationPrintSize.Letter)]
    [InlineData(CitationPrintSize.FourInch)]
    public void GeneratePdf_ProducesValidPdfBytes(CitationPrintSize size)
    {
        var pdf = new CitationTexasPdfDocument(SampleModel(), size).GeneratePdf();

        Assert.NotNull(pdf);
        Assert.True(pdf.Length > 1000, $"PDF unexpectedly small ({pdf.Length} bytes).");

        // Valid PDFs start with the "%PDF-" magic header.
        var header = System.Text.Encoding.ASCII.GetString(pdf, 0, 5);
        Assert.Equal("%PDF-", header);
    }

    [Theory]
    [InlineData(CitationPrintSize.Letter)]
    [InlineData(CitationPrintSize.FourInch)]
    public void GeneratePdf_HandlesLongValues_WithoutThrowing(CitationPrintSize size)
    {
        // Guards against layout overflow from oversized field content (long notes, pasted text,
        // long unbreakable tokens). The font-metric overflow that broke prod is covered by the
        // sample/empty tests rendering under the bundled Lato font; this adds a long-content guard.
        var longToken = new string('A', 80);
        var longProse = string.Join(" ", System.Linq.Enumerable.Repeat("failure to maintain a single marked lane and control of speed", 60));
        var model = SampleModel() with
        {
            AcceptedBondNotes = longToken,
            SocialSecurityNumber = longToken,
            OtherViolations = longProse,
            OccurredAt = longProse,
            CourtAddress = longToken,
            AddressStreet = longToken,
            DriversLicenseNumber = longToken,
            FullName = longToken,
            CityState = longToken,
            ComplainantSignature = longToken,
            OfficerNameAndTitle = longToken,
        };

        var pdf = new CitationTexasPdfDocument(model, size).GeneratePdf();

        Assert.True(pdf.Length > 1000);
    }

    [Theory]
    [InlineData(CitationPrintSize.Letter)]
    [InlineData(CitationPrintSize.FourInch)]
    public void GeneratePdf_HandlesEmptyModel_WithoutThrowing(CitationPrintSize size)
    {
        var empty = new CitationTexasPrintModel { RecordNumber = 1, DocumentTitle = "Citation 1" };
        var pdf = new CitationTexasPdfDocument(empty, size).GeneratePdf();

        Assert.True(pdf.Length > 1000);
    }

    // ---- Issue #124 ----

    [Theory]
    [InlineData(CitationPrintSize.Letter)]
    [InlineData(CitationPrintSize.FourInch)]
    public void DraftCitation_RendersWithWatermarkAndBanner_WithoutThrowing(CitationPrintSize size)
    {
        var model = SampleModel() with
        {
            IsIssued = false,
            MissingElements = ["Court", "Officer's name", "Court appearance date and time", "Statute or ordinance, and section"],
        };

        Assert.True(model.IsDraft);
        Assert.Single(new CitationTexasPdfDocument(model, size).GenerateImages());
    }

    [Theory]
    [InlineData("Failure to control speed")]
    [InlineData("Open container of alcohol in a vehicle parked on E 15th St outside The Fillmore Pub.")]
    public void OffenseLayout_ShortText_PrintsInFull_AtTheFormSize(string text)
    {
        var layout = CitationTexasPdfDocument.OffenseLayout.For(text);

        Assert.Equal(text, layout.FormText);
        Assert.False(layout.NeedsContinuation);
        Assert.Equal(6.6f, layout.FontSize);
    }

    [Fact]
    public void OffenseLayout_LongerText_ShrinksRatherThanCuts()
    {
        var text = new string('x', 200);

        var layout = CitationTexasPdfDocument.OffenseLayout.For(text);

        Assert.Equal(text, layout.FormText);
        Assert.False(layout.NeedsContinuation);
        Assert.True(layout.FontSize < 6.6f);
    }

    [Fact]
    public void OffenseLayout_TextTooLongForTheBox_GoesToAContinuationSheet()
    {
        var layout = CitationTexasPdfDocument.OffenseLayout.For(new string('x', 600));

        Assert.True(layout.NeedsContinuation);
        Assert.Equal(CitationTexasPdfDocument.OffenseLayout.ContinuationPointer, layout.FormText);
    }

    [Theory]
    [InlineData(CitationPrintSize.Letter)]
    [InlineData(CitationPrintSize.FourInch)]
    public void LongOffense_AddsAContinuationPage(CitationPrintSize size)
    {
        var longProse = string.Join(" ", Enumerable.Repeat("failure to maintain a single marked lane and control of speed", 20));

        var pages = new CitationTexasPdfDocument(SampleModel() with { OtherViolations = longProse }, size).GenerateImages().Count();

        Assert.Equal(2, pages);
    }

    [Theory]
    [InlineData(CitationPrintSize.Letter)]
    [InlineData(CitationPrintSize.FourInch)]
    public void OffenseAtEachSizeStep_FitsOnTheFormPage(CitationPrintSize size)
    {
        // Real prose at the upper bound of each step, so a wrong threshold overflows or adds a page.
        const string words = "Open container of alcohol in a motor vehicle on a public highway, with the driver seated behind the wheel; ";
        foreach (var length in new[] { 138, 228, 330 })
        {
            var text = string.Concat(Enumerable.Repeat(words, 5))[..length];
            var pages = new CitationTexasPdfDocument(SampleModel() with { OtherViolations = text }, size).GenerateImages().Count();
            Assert.Equal(1, pages);
        }
    }

    // ---- The "Sec." blank (issue #124: a charging document never truncates silently) ----

    // What CitationChargeStatutes gives when the citation's own section is blank and several charges are linked.
    private const string SeveralStatutes =
        "TRC 545.351(b)(2); TRC 545.060(a)(1); TRC 545.401(a); PC 49.04(a); TRC 521.025(a); HSC 481.121(b)(1); TRC 601.191(a)";

    private static string TooLongSection => string.Join("; ", Enumerable.Repeat(SeveralStatutes, 3));

    [Theory]
    [InlineData("545.351")]
    [InlineData("PC 31.03")]
    [InlineData("")]
    public void SectionLayout_ShortSection_PrintsInItsBlank_AtTheFormSize(string section)
    {
        var layout = CitationTexasPdfDocument.SectionLayout.For(section);

        Assert.True(layout.Inline);
        Assert.False(layout.NeedsContinuation);
        Assert.Equal(section, layout.FormText);
        Assert.Equal(6.6f, layout.FontSize);
    }

    [Theory]
    [InlineData("TRC 545.351(b)(2); PC 49.04(a)")]
    [InlineData(SeveralStatutes)]
    public void SectionLayout_SeveralStatutes_TakeALineOfTheirOwn_InFull(string section)
    {
        var layout = CitationTexasPdfDocument.SectionLayout.For(section);

        Assert.False(layout.Inline);
        Assert.False(layout.NeedsContinuation);
        Assert.Equal(section, layout.FormText);
        Assert.True(layout.FontSize >= 4.6f);
    }

    [Fact]
    public void SectionLayout_TooLongForTheForm_GoesToTheContinuationSheet_InFull()
    {
        var layout = CitationTexasPdfDocument.SectionLayout.For(TooLongSection);

        Assert.True(layout.NeedsContinuation);
        Assert.Equal(CitationTexasPdfDocument.SectionLayout.ContinuationPointer, layout.FormText);
        Assert.Equal(TooLongSection, layout.FullText);
    }

    [Theory]
    [InlineData(CitationPrintSize.Letter)]
    [InlineData(CitationPrintSize.FourInch)]
    public void SeveralLongStatutes_PrintOnTheFormPage_AtEachSizeStep(CitationPrintSize size)
    {
        // The longest section at each step, with the longest offense that fits, the draft banner and the
        // notices, so a wrong threshold overflows or adds a page.
        const string words = "Open container of alcohol in a motor vehicle on a public highway, with the driver seated behind the wheel; ";
        var offense = string.Concat(Enumerable.Repeat(words, 5))[..330];
        var steps = LongestAtEachStep(TooLongSection).ToList();
        Assert.Equal(4, steps.Count); // inline, then its own line at 6.6, 5.4 and 4.6 pt

        foreach (var section in steps)
        {
            var model = WithNotices(SampleModel() with
            {
                OtherViolations = offense, ViolationSection = section, IsIssued = false, MissingElements = ["Court"],
            });
            Assert.Single(new CitationTexasPdfDocument(model, size).GenerateImages());
        }
    }

    [Theory]
    [InlineData(CitationPrintSize.Letter)]
    [InlineData(CitationPrintSize.FourInch)]
    public void SectionTooLongForTheForm_AddsAContinuationPage(CitationPrintSize size)
    {
        var pages = new CitationTexasPdfDocument(SampleModel() with { ViolationSection = TooLongSection }, size).GenerateImages().Count();

        Assert.Equal(2, pages);
    }

    [Theory]
    [InlineData(CitationPrintSize.Letter)]
    [InlineData(CitationPrintSize.FourInch)]
    public void LongOffenseAndLongSection_ShareOneContinuationPage(CitationPrintSize size)
    {
        var model = SampleModel() with
        {
            OtherViolations = string.Join(" ", Enumerable.Repeat("failure to maintain a single marked lane and control of speed", 20)),
            ViolationSection = TooLongSection,
        };

        Assert.Equal(2, new CitationTexasPdfDocument(model, size).GenerateImages().Count());
    }

    /// <summary>The prefixes of <paramref name="all"/> that are the longest at each layout step before the next.</summary>
    private static IEnumerable<string> LongestAtEachStep(string all)
    {
        CitationTexasPdfDocument.SectionLayout? previous = null;
        for (var length = 1; length <= all.Length; length++)
        {
            var layout = CitationTexasPdfDocument.SectionLayout.For(all[..length]);
            if (previous is not null && (layout.Inline != previous.Inline || layout.FontSize != previous.FontSize || layout.NeedsContinuation))
                yield return previous.FullText;
            if (layout.NeedsContinuation)
                yield break;
            previous = layout;
        }
    }

    // ---- Notices to the defendant (CCP art. 14.06(b)(4) and (5)) ----

    private static CitationTexasPrintModel WithNotices(CitationTexasPrintModel model) => model with
    {
        FineAlternativesNotice = Modules.Records.Domain.Common.StateProfile.TexasCitationFineAlternativesNotice,
        FirearmAdmonishment = Modules.Records.Domain.Common.StateProfile.TexasCitationFirearmAdmonishment,
        // CCP art. 2B.0053(b)(4), each contact at its longest, so the fit below holds for any agency's values.
        ComplaintContacts = CitationTexasPrintModelBuilder.ComplaintContactsDisplay(new(
            null, null, false,
            new string('9', Modules.Records.Domain.Common.ConfigurationKeys.MaxCitationComplaintPhoneLength),
            string.Concat(Enumerable.Repeat("Office of Professional Standards, ", 5))[..Modules.Records.Domain.Common.ConfigurationKeys.MaxCitationComplaintMailingAddressLength],
            new string('c', Modules.Records.Domain.Common.ConfigurationKeys.MaxCitationComplaintEmailLength - 12) + "@example.org")),
    };

    [Theory]
    [InlineData(CitationPrintSize.Letter)]
    [InlineData(CitationPrintSize.FourInch)]
    public void Notices_PrintOnTheFormPage_EvenWithTheLongestOffenseThatFits(CitationPrintSize size)
    {
        const string words = "Open container of alcohol in a motor vehicle on a public highway, with the driver seated behind the wheel; ";
        var text = string.Concat(Enumerable.Repeat(words, 5))[..330];
        var model = WithNotices(SampleModel() with { OtherViolations = text, IsIssued = false, MissingElements = ["Court"] });

        Assert.True(model.HasNotices);
        Assert.Single(new CitationTexasPdfDocument(model, size).GenerateImages());
    }

    [Fact]
    public void Notices_AreLeftOutWhenTheStateHasNone()
    {
        Assert.False(SampleModel().HasNotices);
    }

    private static string PrintedText(CitationTexasPrintModel model, CitationPrintSize size)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(new CitationTexasPdfDocument(model, size).GeneratePdf());
        return string.Join("\n", document.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
    }

    [Theory]
    [InlineData(CitationPrintSize.Letter)]
    [InlineData(CitationPrintSize.FourInch)]
    public void ComplaintContacts_AloneStillPrintTheNoticesBox(CitationPrintSize size)
    {
        var model = SampleModel() with { ComplaintContacts = "Telephone 972-555-0100; e-mail complaints@example.org" };

        Assert.True(model.HasNotices);
        Assert.Single(new CitationTexasPdfDocument(model, size).GenerateImages());
        var text = PrintedText(model, size);
        Assert.Contains("NOTICE TO DEFENDANT", text);
        Assert.Contains("Compliments or complaints: Telephone 972-555-0100; e-mail complaints@example.org", text);
        Assert.DoesNotContain("Compliments or complaints", PrintedText(SampleModel(), size));
    }

    // Transportation Code 543.202(a): each category's printed form fits the RACE box whole beside a three-digit age, height
    // and weight; a value too long for its box would print cut short with an ellipsis.
    [Theory]
    [InlineData("Am Ind/AK", CitationPrintSize.Letter)]
    [InlineData("Am Ind/AK", CitationPrintSize.FourInch)]
    [InlineData("Asian/PI", CitationPrintSize.FourInch)]
    [InlineData("Hispanic", CitationPrintSize.FourInch)]
    [InlineData("Black", CitationPrintSize.FourInch)]
    [InlineData("White", CitationPrintSize.FourInch)]
    public void RaceBox_PrintsEachCategoryWhole(string race, CitationPrintSize size)
    {
        var text = PrintedText(SampleModel() with { Race = race, Age = "105", Height = "611", Weight = "999" }, size);

        Assert.Contains(race, text);
        Assert.Contains("105", text);
        Assert.Contains("611", text);
        Assert.Contains("999", text);
    }

    [Fact]
    public void GeneratePdf_WritesSamplesToTemp_ForVisualInspection()
    {
        // Emits a real PDF per size to the temp dir so the layout can be eyeballed during development.
        // Not an assertion of pixel layout — just that the files land on disk. Overlay the 4-inch
        // output against the left block of the Letter output to confirm spacing is identical.
        foreach (var (size, name) in new[]
        {
            (CitationPrintSize.Letter, "citation-texas-letter.pdf"),
            (CitationPrintSize.FourInch, "citation-texas-4in.pdf"),
            (CitationPrintSize.Letter, "citation-texas-letter-draft.pdf"),
            (CitationPrintSize.Letter, "citation-texas-letter-notices.pdf"),
            (CitationPrintSize.FourInch, "citation-texas-4in-notices.pdf"),
        })
        {
            var model = name.Contains("draft")
                ? SampleModel() with
                {
                    IsIssued = false,
                    MissingElements = ["Court", "Officer's name"],
                    OtherViolations = string.Join(" ", Enumerable.Repeat("Failure to maintain a single marked lane.", 12)),
                }
                : SampleModel();
            if (name.Contains("notices"))
                model = WithNotices(model) with { ViolationSection = SeveralStatutes };
            var pdf = new CitationTexasPdfDocument(model, size).GeneratePdf();
            var path = Path.Combine(Path.GetTempPath(), name);
            File.WriteAllBytes(path, pdf);

            Assert.True(File.Exists(path));
        }
    }
}
