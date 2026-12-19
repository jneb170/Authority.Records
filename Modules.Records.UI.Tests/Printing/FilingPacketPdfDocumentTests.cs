using Modules.Records.Application.Cases.Filing;
using Modules.Records.UI.Printing;
using Modules.Records.Domain.Common;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Modules.Records.UI.Tests.Printing;

public class FilingPacketPdfDocumentTests
{
    static FilingPacketPdfDocumentTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.EnableDebugging = true;
    }

    private static FilingPacket Packet(bool preview, bool supplemental = false) => new(
        FilingPacket.CurrentSchemaVersion,
        preview ? "Filing 1 – draft preview" : supplemental ? "Filing 1 – supplemental disclosure 2" : "Filing 1",
        "Demo Police Department",
        "26-004512",
        10000,
        1,
        preview ? null : supplemental ? 2 : 1,
        preview,
        supplemental,
        "11/22/2026 09:15",
        "Central Time (America/Chicago)",
        "District Attorney",
        "CR-26-0412",
        preview ? null : "11/21/2026 16:40",
        preview ? null : "Dana Whitfield",
        preview ? null : "Prosecutor's intake portal",
        null,
        new FilingPacketPerson("Defendant", "Carter, Marcus James", "03/12/1994", "Male", "Black", "5'11\"", "185 lb", "41872256 Texas", "MNI 10000", "1045 15th Pl #208, Plano, TX 75074", "972-555-0142", false, false),
        "In custody",
        new FilingPacketArrest("AR-2026-000001", "11/17/2026 12:18", "1045 15th Pl #208, Plano, TX", "Demo Admin"),
        [new FilingPacketCharge(1, "As filed", "BURGLARY OF BUILDING", "PC 30.02(c)(1)", "State jail felony", "22990001", 2)],
        new FilingPacketOffense("11/16/2026 02:47", "2300 E Park Blvd, Plano, TX 75074", "Burglary of a business: rear door forced overnight.",
            "11/16/2026 02:58", "11/16/2026 06:40"),
        [new FilingPacketOfficer("Reporting officer", "Demo Admin"), new FilingPacketOfficer("Investigator", "Dana Whitfield")],
        [new FilingPacketPerson("Victim 1", "Alvarez, Sofia", "07/01/2010", null, null, null, null, null, null, "Plano, TX", "972-555-0100", true, true)],
        [new FilingPacketNarrative(30000, "Initial report", "Demo Admin", "11/16/2026 12:18", null, string.Join("\n\n", Enumerable.Repeat("Long narrative paragraph. ", 200)), supplemental ? "Changed since disclosure 1" : null)],
        [new FilingPacketActivity("11/18/2026 09:00", "Victim contact", "Dana Whitfield", "Met the store manager.", "Struck 11/19/2026 by Dana Whitfield: wrong case", null)],
        [new FilingPacketChecklistItem("Lab submissions and results", "Pending, to follow", "DNA at DPS")],
        preview ? null : new FilingPacketStatement("I, Dana Whitfield, ... have been disclosed.", "Dana Whitfield", "11/21/2026 16:40", StateProfile.TexasFilingStatementAuthority),
        ["Victim contact details are given to the prosecutor and are not for release."]);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Renders_a_multi_page_pdf(bool preview, bool supplemental)
    {
        var pdf = new FilingPacketPdfDocument(Packet(preview, supplemental)).GeneratePdf();

        Assert.True(pdf.Length > 5_000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public void A_stored_packet_round_trips_through_its_serialized_form()
    {
        var packet = Packet(preview: false);

        var copy = FilingPacket.Deserialize(packet.Serialize());

        Assert.Equal(packet.Defendant, copy.Defendant);
        Assert.Equal(packet.Charges, copy.Charges);
        Assert.Equal(packet.Offense, copy.Offense); // post-MVP item 2: the end and the report time are kept
        Assert.Equal(packet.Statement, copy.Statement);
        Assert.Equal(packet.Narratives[0].Content, copy.Narratives[0].Content);
    }

    [Fact]
    public void The_offense_gives_the_span_and_the_report_time_and_an_older_packet_reads_as_before()
    {
        // Post-MVP item 2. A disclosure is rendered again from its stored packet at each download, so one stored before
        // the two fields existed must not gain a row that reads as "no report time recorded".
        static string Text(FilingPacket packet)
        {
            using var document = UglyToad.PdfPig.PdfDocument.Open(new FilingPacketPdfDocument(packet).GeneratePdf());
            return string.Join("\n", document.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
        }
        var packet = Packet(preview: false);
        // Stored as a packet from before the fields existed is: with no key for either (nulls are not written).
        var olderJson = (packet with { Offense = packet.Offense with { OccurredTo = null, ReportedOn = null } }).Serialize();
        Assert.DoesNotContain("reportedon", olderJson.ToLowerInvariant());
        Assert.DoesNotContain("occurredto", olderJson.ToLowerInvariant());

        var text = Text(packet);
        var old = Text(FilingPacket.Deserialize(olderJson));

        Assert.Contains("11/16/2026 02:47 to 11/16/2026 02:58", text);
        Assert.Contains("Reported on", text);
        Assert.Contains("11/16/2026 06:40", text);
        Assert.Contains("11/16/2026 02:47", old);
        Assert.DoesNotContain("02:58", old);
        Assert.DoesNotContain("Reported on", old);
    }

    [Fact]
    public void An_empty_packet_still_renders()
    {
        var packet = Packet(preview: true) with { Persons = [], Narratives = [], Activities = [], Checklist = [], Notices = [], Arrest = null };

        Assert.NotEmpty(new FilingPacketPdfDocument(packet).GeneratePdf());
    }
}
