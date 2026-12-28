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

    /// <summary>Post-MVP item 12: a narrative is headed by its kind, where it has one; a packet stored before kinds existed has none.</summary>
    [Fact]
    public void A_narrative_is_headed_by_its_kind_and_one_with_none_as_it_was()
    {
        var packet = Packet(preview: false);
        var bare = Text(FilingPacket.Deserialize(packet.Serialize()));
        Assert.Contains("Initial report (narrative #30000)", bare);
        Assert.DoesNotContain(": Initial report", bare);

        var headed = packet with { Narratives = [packet.Narratives[0] with { Kind = "Witness statement" }] };
        Assert.Contains("Witness statement: Initial report (narrative #30000)", Text(FilingPacket.Deserialize(headed.Serialize())));
    }

    private static string Text(FilingPacket packet)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(new FilingPacketPdfDocument(packet).GeneratePdf());
        return string.Join("\n", document.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
    }

    private static FilingPacketAttachment File(string reference, string title, string status, bool isSent, string? type = "Consent form") => new(
        Guid.NewGuid(), AttachmentOwnerTypes.Incident, reference, type, title, "PDF document", "1.2 MB", 1_234_567, new string('a', 60) + reference[..3].ToLowerInvariant() + "1",
        "Dana Whitfield", "11/18/2026 10:00", status, isSent, $"{reference}.pdf");

    [Fact]
    public void The_files_are_listed_with_their_hashes_and_a_withheld_one_only_by_its_reference()
    {
        var withheld = File("INC-A2", "Statement of the heron man", "New", isSent: true).Without("Withheld: may name a protected victim");
        var packet = Packet(preview: false, supplemental: true) with
        {
            Attachments = [File("INC-A1", "Consent to search", "Sent with disclosure 1", isSent: false), withheld, File("CASE-A1", "Lab report", "Changed since disclosure 1", isSent: true)],
        };

        var text = Text(FilingPacket.Deserialize(packet.Serialize()));

        Assert.Contains("3. Files", text);
        Assert.Contains("4. ", text);
        // Word by word: a cell wraps, and the text of a page is read across its columns.
        foreach (var word in "INC-A1.pdf Consent search Sent with disclosure CASE-A1.pdf Lab report Changed since INC-A2 Withheld: may name protected victim".Split(' '))
            Assert.Contains(word, text);
        Assert.DoesNotContain("heron", text);
        Assert.Contains(new string('a', 20), text); // the hash of the ones shown
        Assert.Equal((null, null, null), (withheld.Sha256, withheld.SizeBytes, withheld.FileName));
    }

    [Fact]
    public void A_packet_with_no_files_says_so_and_one_from_before_files_reads_as_it_did()
    {
        Assert.Contains("3. Files", Text(Packet(preview: false) with { Attachments = [] }));

        var old = Packet(preview: false);
        Assert.DoesNotContain("attachments", old.Serialize());
        var text = Text(FilingPacket.Deserialize(old.Serialize()));
        Assert.DoesNotContain("Files", text);
        Assert.Contains("3. ", text);
    }

    [Fact]
    public void An_arrests_narratives_and_files_stand_under_its_number_and_a_packet_without_any_reads_as_it_did()
    {
        var packet = Packet(preview: false) with { Attachments = [File("INC-A1", "Consent to search", "New", isSent: true)] };
        var first = new FilingPacketRecordRef(Guid.NewGuid(), FilingRecordKinds.Arrest, "AR-2026-000001");
        var second = new FilingPacketRecordRef(Guid.NewGuid(), FilingRecordKinds.Arrest, new string('7', 100)); // the longest an agency can type
        FilingPacketNarrative Of(FilingPacketRecordRef arrest, long number, string title) =>
            new(number, title, "Demo Admin", "11/17/2026 12:18", null, "Read the warning at the scene.", null, arrest, Guid.NewGuid());
        var withArrests = packet with
        {
            Narratives = [.. packet.Narratives, Of(first, 30001, "Probable cause"), Of(first, 30002, "Transport"), Of(second, 30003, "Arrested again")],
            Attachments =
            [
                .. packet.Attachments, File("AR-2026-000001 ARR-A1", "Booking sheet", "New", isSent: true) with { OwnerType = AttachmentOwnerTypes.Arrest, Record = first },
                File($"{second.Number} ARR-A1", "Property sheet", "New", isSent: true) with { OwnerType = AttachmentOwnerTypes.Arrest, Record = second },
            ],
        };

        var stored = FilingPacket.Deserialize(withArrests.Serialize());
        Assert.Equal(withArrests.Narratives, stored.Narratives);
        Assert.Equal(withArrests.Attachments, stored.Attachments);
        var text = Text(stored);
        Assert.Contains("2. Report, supplements and arrest narratives (4)", text);
        Assert.Contains("3. Files (3 in this disclosure, 3 in all)", text);
        Assert.Contains("on the report's arrests (ARR, and PHOTO for a booking photo)", text);
        // Once over its two narratives, and once on the cover, which names the filing's arrest.
        int Named(string on) => on.Split("Arrest AR-2026-000001").Length - 1;
        Assert.Equal(Named(Text(packet)) + 1, Named(text));
        foreach (var word in new[] { "Probable", "Transport", "Booking", "Property", "ARR-A1" })
            Assert.Contains(word, text);

        var without = Text(packet);
        Assert.Contains("2. Report and supplements (1)", without);
        Assert.Contains("3. Files (1 in this disclosure, 1 on the case)", without);
        Assert.Contains("Files on the report (INC) and on the case (CASE), listed", without);
        Assert.Contains("\"Record\":{\"Id\":", withArrests.Serialize());
        Assert.DoesNotContain("\"Arrest\":{\"Id\":", packet.Serialize());
    }

    [Fact]
    public void Each_other_arrest_and_citation_says_whose_when_where_by_whom_and_for_what_and_a_photo_is_told_from_a_file()
    {
        var arrest = new FilingPacketRecordRef(Guid.NewGuid(), FilingRecordKinds.Arrest, "AR-2026-000002");
        var citation = new FilingPacketRecordRef(Guid.NewGuid(), FilingRecordKinds.Citation, "C-2026-000055");
        var packet = Packet(preview: false);
        packet = packet with
        {
            Narratives = [.. packet.Narratives, new(30001, "Traffic stop", "Demo Admin", "11/17/2026 12:18", null, "Stopped on Larkspur.", null, citation, Guid.NewGuid())],
            Attachments =
            [
                File("AR-2026-000002 PHOTO-3F9A21", "Taken 11/17/2026 13:00", "New", isSent: true, type: "Booking photo") with { OwnerType = AttachmentOwnerTypes.Arrest, Record = arrest, IsPhoto = true },
                File("PROP-A1", "The pry bar", "New", isSent: true) with { OwnerType = AttachmentOwnerTypes.Property, Record = new(Guid.NewGuid(), FilingRecordKinds.Property, "1") },
            ],
            OtherRecords =
            [
                new(arrest.Id, arrest.Kind, arrest.Number, "LEE, Morgan", 10007, "11/17/2026 12:40", "400 Birchwood Ln", "Riley Ashgrove", ["Theft, PC 31.03, 2 counts", "Trespass, PC 30.05"]),
                new(citation.Id, citation.Kind, citation.Number, "[Withheld]", null, "11/17/2026 12:05", null, null, [], "Unlisted before"),
            ],
        };

        var stored = FilingPacket.Deserialize(packet.Serialize());
        Assert.Equal(packet.OtherRecords.Select(r => (r.Id, string.Join('|', r.Charges))), stored.OtherRecords!.Select(r => (r.Id, string.Join('|', r.Charges))));
        var text = Text(stored);
        Assert.Contains($"{(packet.Arrest is null ? "Arrests" : "Other arrests")} and citations on the report", text);
        // Word by word: a cell wraps, and the text of a page is read across its columns.
        foreach (var word in "LEE, Morgan 12:40 Birchwood Ashgrove Theft, 31.03, Trespass, 30.05 Citation [Withheld] 12:05 Unlisted Booking pry".Split(' '))
            Assert.Contains(word, text);
        Assert.Contains("2. Report, supplements and citation narratives (2)", text);
        Assert.Contains("a booking photo's when this packet was made", text);

        Assert.DoesNotContain("in this packet", Text(Packet(preview: false)));
        Assert.DoesNotContain("OtherRecords", Packet(preview: false).Serialize());
    }

    [Fact]
    public void An_arrest_in_the_list_is_on_one_page_under_the_headings()
    {
        var packet = Packet(preview: false) with
        {
            OtherRecords = [.. Enumerable.Range(100, 24).Select(n => new FilingPacketRecord(
                Guid.NewGuid(), FilingRecordKinds.Arrest, $"AR-{n}", $"PERSON-{n}", 10000 + n, "11/17/2026 12:40", "400 Birchwood Ln", "Riley Ashgrove",
                [.. Enumerable.Range(1, n % 5 + 1).Select(c => $"CHARGE-{n}-{c}")], $"NOTE-{n}"))],
        };

        using var document = UglyToad.PdfPig.PdfDocument.Open(new FilingPacketPdfDocument(packet).GeneratePdf());
        var pages = document.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))).ToList();

        var with = pages.Where(p => p.Contains("PERSON-")).ToList();
        Assert.True(with.Count > 1);
        Assert.All(with, p => Assert.Contains("Record Person Date Place Officer Charges", p));
        Assert.All(packet.OtherRecords, r =>
        {
            var page = Assert.Single(with, p => p.Contains(r.Person));
            Assert.All([r.Number, r.Note!, .. r.Charges], text => Assert.Contains(text, page));
        });
    }

    /// <summary>One whose charges are longer than a page breaks: a packet that cannot be made cannot be sent.</summary>
    [Fact]
    public void An_arrest_with_more_charges_than_a_page_holds_is_printed()
    {
        var text = Text(Packet(preview: false) with
        {
            OtherRecords = [new(Guid.NewGuid(), FilingRecordKinds.Arrest, "AR-1", "LEE, Morgan", 10007, "11/17/2026 12:40", null, null, [.. Enumerable.Range(1, 200).Select(c => $"CHARGE-{c}.")])],
        });

        Assert.All(Enumerable.Range(1, 200), c => Assert.Contains($"CHARGE-{c}.", text));
    }

    [Theory]
    [InlineData("26-000123", "26-000123-filing-1-disclosure-1")]
    [InlineData("../..\\x:\n26 é", "x__26-filing-1-disclosure-1")]
    [InlineData("..", "case-filing-1-disclosure-1")]
    public void A_typed_case_number_is_no_path_in_the_name_of_what_is_downloaded(string caseNumber, string expected)
    {
        // The PDF's name is a path inside the ZIP with the files (roadmap 1.8, D26).
        var packet = Packet(preview: false) with { CaseNumber = caseNumber };
        Assert.Equal(expected, packet.FileNameStem());
        Assert.Equal($"{expected}.pdf", FilingPacketPdfDocument.FileNameOf(packet));
        Assert.True((packet with { CaseNumber = new string('9', 450) }).FileNameStem().Length < 140);
    }

    [Fact]
    public void An_empty_packet_still_renders()
    {
        var packet = Packet(preview: true) with { Persons = [], Narratives = [], Activities = [], Checklist = [], Notices = [], Arrest = null };

        Assert.NotEmpty(new FilingPacketPdfDocument(packet).GeneratePdf());
    }
}
