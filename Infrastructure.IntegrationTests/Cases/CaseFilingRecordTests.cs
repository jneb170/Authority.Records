using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Cases.Commands.ExportFilingPacketBundle;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// What a filing packet carries of the report's other records (the owner's ruling of 26 December 2026, after the arrests of <see cref="CaseFilingArrestTests"/>):
/// the narratives and files of its citations, the files of its property, booking photos, and what is on other adults' arrests. A child's record stays out untold, one of
/// somebody whose age is not known stays out and is counted, and whoever is protected, or whatever a court closed, elsewhere keeps the rule it has.
/// </summary>
public sealed class CaseFilingRecordTests : FilingPacketHarness
{
    private const string Arrest = "AR-26-CFA1";
    private const string Cited = "C-26-55";

    private static readonly DateTime Adult = new(1991, 3, 4);

    private async Task<Guid> CitationAsync(Guid? nameId, string number, params Guid[] incidents)
    {
        await using var db = CreateDb();
        var recordNumbers = await db.Incidents.Where(i => incidents.Contains(i.Id)).Select(i => i.RecordNumber).ToListAsync();
        var citation = await Send(new CreateCitationCommand("Speeding", DateTime.UtcNow.Date.AddDays(-2).AddHours(10), recordNumbers, number, DefendantNameId: nameId));
        return await db.Citations.Where(c => c.RecordNumber == citation).Select(c => c.Id).SingleAsync();
    }

    private int _serials;

    private async Task<Guid> ItemAsync(params Guid[] incidents)
    {
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, SerialNumberState = PropertySerialStates.Known, SerialNumber = $"C02XK{++_serials:0000}",
        }))).Id;
        foreach (var incident in incidents)
            await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item, await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null));
        return item;
    }

    private static byte[] Png(byte last) => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, last];

    private Task<Guid> PhotoAsync(Guid arrestId, byte image = 1) =>
        Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, arrestId, "Hiddenvale front.png", "image/png", Png(image)));

    private static string Named(Guid photo) => $"PHOTO-{photo.ToString("N")[^6..].ToUpperInvariant()}";

    private async Task LinkPhotoAsync(Guid photo, Guid arrestId)
    {
        await using var db = CreateDb();
        db.MugshotLinks.Add(new MugshotLink(JurisdictionId, photo, MugshotOwnerTypes.Arrest, arrestId, UserA, isPrimary: false, displayOrder: 1));
        await db.SaveChangesAsync();
    }

    /// <summary>Puts a citation on another report too, whose victim has a pseudonym there.</summary>
    private async Task CitationAlsoOnAsync(Guid citationId, Guid incidentId)
    {
        await using var db = CreateDb();
        db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incidentId, citationId, UserA));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> OtherReportAsync()
    {
        var (incidentId, involvement) = await ReportWithVictimAsync("Hiddenvale");
        await PseudonymOnAsync(involvement);
        return incidentId;
    }

    [Fact]
    public async Task The_reports_citations_property_and_booking_photos_go_with_the_filing_and_people_places_and_vehicles_do_not()
    {
        var s = await CaseAsync();
        var driver = await CreateNameAsync("Bystander", "Lee", Adult);
        var citation = await CitationAsync(driver, Cited, s.IncidentId);
        await using var db = CreateDb();
        db.CitationChargeLinks.Add(new CitationChargeLink(JurisdictionId, citation, s.ChargeId, UserA));
        await db.SaveChangesAsync();
        var item = await ItemAsync(s.IncidentId);
        await NarrativeAsync(citation, "Stop", "Lee Bystander was driving the van.", NarrativeOwnerTypes.Citation);
        var onCitation = await AddAsync(AttachmentOwnerTypes.Citation, citation, "Dash photo");
        var onItem = await AddAsync(AttachmentOwnerTypes.Property, item, "The pry bar", 5_000);
        await AddAsync(AttachmentOwnerTypes.Name, s.SuspectId, "Tattoo", 6_000);
        await AddAsync(AttachmentOwnerTypes.Location, await CreateLocationAsync(), "The depot", 7_000);
        var photo = await PhotoAsync(s.ArrestId);
        await Send(new UploadMugshotCommand(MugshotOwnerTypes.Name, s.SuspectId, "older.png", "image/png", Png(9)));

        var filingId = await DraftAsync(s);
        Assert.Equal((6, 0), ((await FilingAsync(s, filingId)).DisclosableCount, (await FilingAsync(s, filingId)).NotSent.Count));
        await FileAsync(filingId);
        _audit.Clear();
        var zip = await DownloadAsync(filingId);

        Assert.Equal([("Original report", null), ("Stop", $"Citation {Cited}")],
            zip.Packet.Narratives.Select(n => (n.Title, n.Record is { } on ? FilingRecordKinds.Title(on.Kind, on.Number) : null)));
        var sha = Convert.ToHexStringLower(SHA256.HashData(Png(1)));
        Assert.Equal(
            [
                [$"{Cited} CIT-A1", $"{Cited}-CIT-A1.jpg", "Scene photograph", "Dash photo", $"{onCitation.SizeBytes}", onCitation.Sha256!, ""],
                ["Item 1 PROP-A1", "item-1-PROP-A1.jpg", "Scene photograph", "The pry bar", $"{onItem.SizeBytes}", onItem.Sha256!, ""],
                [$"{Arrest} {Named(photo)}", $"{Arrest}-{Named(photo)}.png", "Booking photo", zip.Manifest[2][3], "16", sha, ""],
            ], zip.Manifest);
        Assert.StartsWith("Taken ", zip.Manifest[2][3]);
        Assert.Equal(Png(1), zip.Files[$"{Arrest}-{Named(photo)}.png"]);
        Assert.DoesNotContain("Hiddenvale", zip.Packet.Serialize()); // the photo's file name can say anybody's

        var other = Assert.Single(zip.Packet.OtherRecords!); // the item is nobody's, and the arrest is the filing's own
        Assert.Equal((FilingRecordKinds.Citation, Cited, "Bystander, Lee", null), (other.Kind, other.Number, other.Person, other.Officer));
        Assert.Equal(["BURGLARY OF BUILDING, PC 30.02(c)(1)"], other.Charges);
        Assert.Equal(OnEveryCover, Assert.Single(zip.Packet.Notices, n => n.StartsWith("Not in this packet", StringComparison.Ordinal)));
        Assert.EndsWith($"{Excepted}.", zip.Packet.Statement!.Text);

        var row = Exported();
        Assert.Equal(new Guid?[] { onCitation.Id, onItem.Id }.Order(), Ids(row, AuditSubjects.Attachment).Order());
        Assert.Equal(([photo], [citation], [item], [s.ArrestId]),
            (Ids(row, AuditSubjects.Mugshot).ToArray(), Ids(row, AuditSubjects.Citation).ToArray(), Ids(row, AuditSubjects.PropertyItem).ToArray(), Ids(row, AuditSubjects.Arrest).ToArray()),
            new Each());

        // The prosecutor has them all: only what is added since is waiting.
        var sent = await FilingAsync(s, filingId);
        Assert.Empty(sent.Undisclosed);
        Assert.Equal((6, 3), Assert.Single(sent.Disclosures.Select(d => (d.ItemCount, d.FileCount))));
        var second = await PhotoAsync(s.ArrestId, 2);
        await AddAsync(AttachmentOwnerTypes.Property, item, "The van", 8_000);
        Assert.Equal([$"Arrest {Arrest}, booking photo {Named(second)}", "Item 1, file PROP-A2: The van"],
            (await FilingAsync(s, filingId)).Undisclosed.Select(u => u.Label).Order(StringComparer.Ordinal));
        await DiscloseAsync(filingId);
        Assert.Equal(["Sent with disclosure 1", "Sent with disclosure 1", "New", "Sent with disclosure 1", "New"],
            (await PacketAsync(filingId, 2)).Attachments!.Select(a => a.Status));
        Assert.Equal(2, (await DownloadAsync(filingId, 2)).Files.Count);
    }

    private sealed class Each : IEqualityComparer<(Guid?[], Guid?[], Guid?[], Guid?[])>
    {
        public bool Equals((Guid?[], Guid?[], Guid?[], Guid?[]) x, (Guid?[], Guid?[], Guid?[], Guid?[]) y) =>
            x.Item1.SequenceEqual(y.Item1) && x.Item2.SequenceEqual(y.Item2) && x.Item3.SequenceEqual(y.Item3) && x.Item4.SequenceEqual(y.Item4);

        public int GetHashCode((Guid?[], Guid?[], Guid?[], Guid?[]) obj) => obj.Item1.Length;
    }

    [Fact]
    public async Task A_childs_records_stay_out_untold_and_those_of_somebody_whose_age_is_not_known_are_counted_until_it_is()
    {
        var s = await CaseAsync();
        var today = DateTime.UtcNow.Date;
        var child = await CreateNameAsync("Littleton", "Kit", today.AddYears(-14));
        var ageless = await CreateNameAsync("Bystander", "Lee", null);
        foreach (var (person, arrest, citation, n) in new[] { (child, "AR-26-KID", "C-26-KID", (byte)1), (ageless, "AR-26-LEE", "C-26-LEE", (byte)2) })
        {
            var arrested = await ArrestAsync(person, arrest, s.IncidentId);
            await NarrativeAsync(arrested, $"{arrest} arrest", "At the depot.");
            await AddAsync(AttachmentOwnerTypes.Arrest, arrested, $"{arrest} sheet", 5_000 + n);
            await PhotoAsync(arrested, n);
            var cited = await CitationAsync(person, citation, s.IncidentId);
            await NarrativeAsync(cited, $"{citation} stop", "At the depot.", NarrativeOwnerTypes.Citation);
            await AddAsync(AttachmentOwnerTypes.Citation, cited, $"{citation} photo", 6_000 + n);
        }
        const string why = ", because the person's date of birth is not recorded";
        await ArrestAsync(ageless, "AR-26-LEE2", s.IncidentId); // with nothing on it: the list would have it
        string[] left = [$"1 narrative, 1 file and 1 booking photo of arrest AR-26-LEE{why}", $"arrest AR-26-LEE2{why}", $"1 narrative and 1 file of citation C-26-LEE{why}"];

        var filingId = await DraftAsync(s);
        Assert.Equal((1, left), ((await FilingAsync(s, filingId)).DisclosableCount, (await FilingAsync(s, filingId)).NotSent.ToArray()), new CountAndPhrases());
        await FileAsync(filingId);

        var packet = await PacketAsync(filingId);
        Assert.EndsWith($"{Excepted}; {string.Join("; ", left)}.", packet.Statement!.Text);
        Assert.Contains($"1 narrative, 1 file and 1 booking photo of arrest AR-26-LEE are not in this packet{why}. Ask the records office.", packet.Notices);
        Assert.Contains($"Arrest AR-26-LEE2 is not in this packet{why}. Ask the records office.", packet.Notices);
        Assert.Equal((0, null), (packet.Attachments!.Count, packet.OtherRecords));
        Assert.All(new[] { "KID", "Littleton", "Bystander", "At the depot" }, theirs => Assert.DoesNotContain(theirs, packet.Serialize()));

        // The child's own case is sent the child's, and not told of here either: it is the defendant's.
        var against = await DraftWithoutArrestAsync(s, child);
        Assert.Equal(["AR-26-KID ARR-A1", "C-26-KID CIT-A1"], (await PacketAsync(against, null)).Attachments!.Where(a => !a.IsPhoto).Select(a => a.Reference));

        // Once the date of birth is recorded they go: the person is an adult.
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == ageless).ExecuteUpdateAsync(n => n.SetProperty(x => x.DateOfBirth, Adult));
        var waiting = await FilingAsync(s, filingId);
        Assert.Equal((8, 0), (waiting.Undisclosed.Count, waiting.NotSent.Count));
        Assert.Equal(["Arrest AR-26-LEE", "Arrest AR-26-LEE2", "Citation C-26-LEE"],
            waiting.Undisclosed.Where(u => u.ItemType is CaseFilings.ArrestItem or CaseFilings.CitationItem).Select(u => u.Label).Order(StringComparer.Ordinal));
        await DiscloseAsync(filingId);
        Assert.Equal(["AR-26-LEE", "AR-26-LEE2", "C-26-LEE"], (await PacketAsync(filingId, 2)).OtherRecords!.Select(r => r.Number));
    }

    /// <summary>
    /// An arrest is arrest information with nothing on it too: one that comes on the report, or whose person's date of birth is recorded, after the case was filed is still owed
    /// to the prosecutor, and nothing else would bring it to them.
    /// </summary>
    [Fact]
    public async Task An_arrest_and_a_citation_with_nothing_on_them_that_come_on_the_report_after_the_filing_are_offered_and_listed_as_new()
    {
        var s = await CaseAsync();
        await ArrestAsync(s.SuspectId, "AR-26-CFA2", s.IncidentId);
        var ageless = await CreateNameAsync("Bystander", "Lee", null);
        await ArrestAsync(ageless, "AR-26-LEE", s.IncidentId);
        var filingId = await FileAsync(s);
        var first = await PacketAsync(filingId);
        Assert.Equal([("AR-26-CFA2", null)], first.OtherRecords!.Select(r => (r.Number, r.Note)));
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DiscloseAsync(filingId));

        var other = await CreateNameAsync("Passerby", "Robin", Adult);
        await ArrestAsync(other, "AR-26-NEW", s.IncidentId);
        await CitationAsync(other, "C-26-NEW", s.IncidentId);
        Assert.Equal([("Arrest AR-26-NEW", false), ("Citation C-26-NEW", false)],
            (await FilingAsync(s, filingId)).Undisclosed.Select(u => (u.Label, u.IsChanged)).Order());
        await DiscloseAsync(filingId);
        var second = await PacketAsync(filingId, 2);
        const string isNew = "Not in an earlier disclosure";
        Assert.Equal([("AR-26-CFA2", null), ("AR-26-NEW", isNew), ("C-26-NEW", isNew)], second.OtherRecords!.Select(r => (r.Number, r.Note)));
        // Made two days before the case was filed, so nobody certifies that they are from after it.
        Assert.Contains("discovered, acquired or changed by Agency A after", second.Statement!.Text.Replace(second.AgencyName, "Agency A", StringComparison.Ordinal));
        Assert.Equal((2, 0), (await FilingAsync(s, filingId)).Disclosures.Where(d => d.Number == 2).Select(d => (d.ItemCount, d.FileCount)).Single());

        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == ageless).ExecuteUpdateAsync(n => n.SetProperty(x => x.DateOfBirth, Adult));
        Assert.Equal(["Arrest AR-26-LEE"], (await FilingAsync(s, filingId)).Undisclosed.Select(u => u.Label));
        await DiscloseAsync(filingId);
        Assert.Equal([("AR-26-LEE", isNew)], (await PacketAsync(filingId, 3)).OtherRecords!.Where(r => r.Note is not null).Select(r => (r.Number, r.Note)));
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
    }

    /// <summary>One entered and made since the case was filed is certified as that. The clock of the filing is moved back: no arrest can be in the future.</summary>
    [Fact]
    public async Task An_arrest_made_and_entered_after_the_filing_is_certified_as_acquired_since()
    {
        var s = await CaseAsync();
        var filingId = await FileAsync(s);
        var filed = DateTime.UtcNow.AddDays(-20);
        await using (var db = CreateDb())
            await db.CaseFilings.Where(f => f.Id == filingId).ExecuteUpdateAsync(f => f.SetProperty(x => x.FiledAtUtc, filed));
        await ArrestAsync(await CreateNameAsync("Passerby", "Robin", Adult), "AR-26-NEW", s.IncidentId);

        await DiscloseAsync(filingId);

        Assert.Contains("were discovered or acquired by ", (await PacketAsync(filingId, 2)).Statement!.Text);
    }

    [Fact]
    public async Task A_citation_with_nobody_on_it_is_left_out_and_not_for_want_of_a_date_of_birth()
    {
        var s = await CaseAsync();
        await CitationAsync(null, Cited, s.IncidentId);

        var packet = await PacketAsync(await FileAsync(s));

        Assert.Contains($"Citation {Cited} is not in this packet, because no person is recorded on it. Ask the records office.", packet.Notices);
        Assert.EndsWith($"{Excepted}; citation {Cited}, because no person is recorded on it.", packet.Statement!.Text);
    }

    private sealed class CountAndPhrases : IEqualityComparer<(int, string[])>
    {
        public bool Equals((int, string[]) x, (int, string[]) y) => x.Item1 == y.Item1 && x.Item2.SequenceEqual(y.Item2);

        public int GetHashCode((int, string[]) obj) => obj.Item1;
    }

    [Fact]
    public async Task Somebody_protected_on_another_report_of_a_citation_or_an_item_is_not_told_of_and_its_files_stay_behind()
    {
        var s = await CaseAsync();
        var elsewhere = await OtherReportAsync();
        var citation = await CitationAsync(await CreateNameAsync("Bystander", "Lee", Adult), Cited, s.IncidentId);
        await CitationAlsoOnAsync(citation, elsewhere);
        await NarrativeAsync(citation, "Stop", "Vera Hiddenvale was the passenger.", NarrativeOwnerTypes.Citation);
        await AddAsync(AttachmentOwnerTypes.Citation, citation, "Hiddenvale in the van");
        await AddAsync(AttachmentOwnerTypes.Property, await ItemAsync(s.IncidentId, elsewhere), "Hiddenvale's phone", 5_000);
        await AddAsync(AttachmentOwnerTypes.Property, await ItemAsync(s.IncidentId), "The pry bar", 6_000);
        var filingId = await DraftAsync(s);
        Assert.Equal([$"1 file of citation {Cited}", "1 file of item 1", $"the details of citation {Cited} marked [Withheld]"], (await FilingAsync(s, filingId)).NotSent);

        await FileAsync(filingId);

        var packet = await PacketAsync(filingId);
        Assert.Equal("[Withheld] was the passenger.", packet.Narratives[1].Content);
        Assert.Equal(["Item 2 PROP-A1"], packet.Attachments!.Select(a => a.Reference));
        Assert.EndsWith($"{Excepted}; 1 file of citation {Cited}; 1 file of item 1; the details of citation {Cited} marked [Withheld].", packet.Statement!.Text);
        Assert.Contains("1 file of item 1 is not in this packet. Ask the records office.", packet.Notices);
        Assert.Equal("Bystander, Lee", Assert.Single(packet.OtherRecords!).Person);
        await using var db = CreateDb();
        Assert.DoesNotContain("Hiddenvale", await db.CaseFilingPackets.Select(p => p.Content).SingleAsync());
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
    }

    [Fact]
    public async Task A_booking_photo_stays_behind_only_where_it_is_of_somebody_protected_on_another_report_and_the_packet_does_not_say_whose_the_arrest_is()
    {
        var s = await CaseAsync();
        var elsewhere = await OtherReportAsync();
        await using var db = CreateDb();
        // One arrest of the victim, and one of somebody else, both on the report that protects the victim too.
        var victim = await db.Names.Where(n => n.LastOrBusinessName == "Hiddenvale").Select(n => n.Id).SingleAsync();
        var hers = await ArrestAsync(victim, "AR-26-VERA", s.IncidentId, elsewhere);
        await NarrativeAsync(hers, "Second arrest", "Taken in at the depot.");
        await PhotoAsync(hers, 3);
        var his = await ArrestAsync(await CreateNameAsync("Bystander", "Lee", Adult), "AR-26-LEE", s.IncidentId, elsewhere);
        var goes = await PhotoAsync(his, 4);
        await AddAsync(AttachmentOwnerTypes.Arrest, his, "Property sheet");

        var filingId = await FileAsync(s);

        var packet = await PacketAsync(filingId);
        Assert.Equal([$"AR-26-LEE {Named(goes)}"], packet.Attachments!.Select(a => a.Reference));
        Assert.Equal([("AR-26-LEE", "Bystander, Lee"), ("AR-26-VERA", "[Withheld]")], packet.OtherRecords!.Select(r => (r.Number, r.Person)));
        Assert.Null(packet.OtherRecords![1].NameRecordNumber);
        Assert.Equal(["1 file of arrest AR-26-LEE", "1 booking photo of arrest AR-26-VERA", "the details of arrest AR-26-VERA marked [Withheld]"], (await FilingAsync(s, filingId)).NotSent);
        Assert.DoesNotContain("Hiddenvale", packet.Serialize());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_goes_of_a_citation_a_court_closed_nor_of_an_item_or_a_photo_that_is_on_a_closed_record_too_and_nothing_is_said(bool isSealed)
    {
        var s = await CaseAsync();
        var citation = await CitationAsync(await CreateNameAsync("Bystander", "Lee", Adult), Cited, s.IncidentId);
        await NarrativeAsync(citation, "Stop", "Lee Bystander was driving.", NarrativeOwnerTypes.Citation);
        await AddAsync(AttachmentOwnerTypes.Citation, citation, "Dash photo");
        var elsewhere = await CreateIncidentAsync(number: NextIncidentNumber("26-CFB"));
        await AddAsync(AttachmentOwnerTypes.Property, await ItemAsync(s.IncidentId, elsewhere), "The phone", 5_000);
        var closedArrest = await ArrestAsync(s.SuspectId, "AR-25-OLD", elsewhere);
        var photo = await PhotoAsync(s.ArrestId);
        await LinkPhotoAsync(photo, closedArrest);
        foreach (var (type, id) in new[]
                 {
                     (RestrictableRecordTypes.Citation, citation), (RestrictableRecordTypes.Incident, elsewhere), (RestrictableRecordTypes.Arrest, closedArrest),
                 })
            await (isSealed ? SealAsync(type, id) : HoldForCourtOrderAsync(type, id));

        foreach (var who in new[] { Holder, NoCustodian })
        {
            ActWith(who);
            var filingId = await DraftAsync(s);
            Assert.Empty((await FilingAsync(s, filingId)).NotSent);
            await FileAsync(filingId);
            var packet = await PacketAsync(filingId);
            Assert.Equal((1, 0, null, null), (packet.Narratives.Count, packet.Attachments!.Count, packet.OtherRecords, packet.LeftOut));
            Assert.EndsWith($"{Excepted}.", packet.Statement!.Text);
            Assert.All(new[] { Cited, "Bystander", "AR-25-OLD", "The phone" }, closed => Assert.DoesNotContain(closed, packet.Serialize()));
        }
    }

    [Theory]
    [InlineData(Permissions.CitationRead)]
    [InlineData(Permissions.PropertyRead)]
    [InlineData(Permissions.RestrictedSensitive)]
    public async Task What_is_on_a_citation_or_an_item_the_officer_cannot_read_is_excepted_without_saying_what_it_is_on(string lacks)
    {
        var s = await CaseAsync();
        var citation = await CitationAsync(await CreateNameAsync("Bystander", "Lee", Adult), Cited, s.IncidentId);
        if (lacks == Permissions.PropertyRead)
            await AddAsync(AttachmentOwnerTypes.Property, await ItemAsync(s.IncidentId), "The pry bar");
        else
            await NarrativeAsync(citation, "Stop", "Told by the informant.", NarrativeOwnerTypes.Citation);
        if (lacks == Permissions.RestrictedSensitive)
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Citation, citation, RestrictionCategories.Sensitive, "Informant."));
        ActAs(UserB, AgencyA);
        ActWith(Without(lacks, Permissions.RecordRestrict));

        var filingId = await DraftAsync(s);
        await FileAsync(filingId);

        var packet = await PacketAsync(filingId);
        Assert.EndsWith($"{Excepted}; a record that I cannot read, with its narratives and files.", packet.Statement!.Text);
        Assert.All(new[] { "informant", "pry bar" }, theirs => Assert.DoesNotContain(theirs, packet.Serialize()));
        // The citation has nothing on it where the item is the question, and is listed.
        Assert.Equal(lacks == Permissions.PropertyRead, packet.Serialize().Contains(Cited, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_copy_leaves_out_what_is_on_a_citation_or_an_item_its_reader_may_not_open_and_says_so()
    {
        var s = await CaseAsync();
        var citation = await CitationAsync(await CreateNameAsync("Bystander", "Lee", Adult), Cited, s.IncidentId);
        await NarrativeAsync(citation, "Stop", "Lee Bystander was driving.", NarrativeOwnerTypes.Citation);
        await AddAsync(AttachmentOwnerTypes.Citation, citation, "Dash photo");
        await AddAsync(AttachmentOwnerTypes.Property, await ItemAsync(s.IncidentId), "The pry bar", 5_000);
        await PhotoAsync(s.ArrestId);
        var filingId = await FileAsync(s);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Citation, citation, RestrictionCategories.Sensitive, "Informant."));

        ActAs(UserB, AgencyA);
        ActWith(Without(Permissions.RestrictedSensitive, Permissions.RecordRestrict, Permissions.PropertyRead));
        _audit.Clear();
        var copy = await DownloadAsync(filingId);

        Assert.True(Assert.Single(copy.Packet.Attachments!).IsPhoto);
        Assert.Single(copy.Files);
        Assert.Null(copy.Packet.OtherRecords);
        Assert.Contains("1 narrative and 2 files on a record that whoever made this copy cannot open are left out of it. "
            + "Somebody who can must make the copy the prosecutor is given.", copy.Packet.Notices);
        Assert.All(new[] { Cited, "Bystander", "Dash photo", "pry bar" }, theirs => Assert.DoesNotContain(theirs, copy.Packet.Serialize()));
        Assert.Empty(Ids(Exported(), AuditSubjects.Citation).Concat(Ids(Exported(), AuditSubjects.PropertyItem)));
        // Five went: the report's narrative, the citation's, its file, the item's and the photo.
        Assert.Equal((2, 1), Assert.Single((await FilingAsync(s, filingId)).Disclosures.Select(d => (d.ItemCount, d.FileCount))));

        // Nor is the packet held any longer for somebody who may not open the citation once a court closes it.
        ActWith(Holder);
        await SealAsync(RestrictableRecordTypes.Citation, citation);
        Assert.Equal(3, (await DownloadAsync(filingId)).Files.Count);
        ActWith(NoCustodian);
        Assert.Contains("no longer held", (await Assert.ThrowsAsync<InvalidOperationException>(() => PacketAsync(filingId))).Message);
    }

    [Fact]
    public async Task A_photo_of_a_protected_victim_is_left_out_of_the_copy_of_whoever_may_not_see_their_name()
    {
        var s = await CaseAsync();
        await using var db = CreateDb();
        var victim = await db.Names.Where(n => n.LastOrBusinessName == "Pseudovictim").Select(n => n.Id).SingleAsync();
        var theirs = await ArrestAsync(victim, "AR-26-ALMA", s.IncidentId);
        var photo = await PhotoAsync(theirs, 2);
        var goes = await PhotoAsync(s.ArrestId);
        await PseudonymAsync(s); // on this case's own report: the prosecutor is told who they are, and sent the photo
        ActWith(NonHolder);
        var filingId = await DraftAsync(s);
        Assert.Equal(1, (await FilingAsync(s, filingId)).WithheldFileCount);
        await FileAsync(filingId);

        var copy = await DownloadAsync(filingId);
        Assert.Equal([$"{Arrest}-{Named(goes)}.png"], copy.Files.Keys);
        Assert.Equal("Not in this download. Somebody who may see protected victims' names must download the packet to include it.",
            copy.Manifest.Single(m => m[0] == $"AR-26-ALMA {Named(photo)}")[6]);
        Assert.Contains(FilingPacketFiles.WithheldNotice(1), copy.Packet.Notices);

        ActWith(Holder);
        Assert.Equal(2, (await DownloadAsync(filingId)).Files.Count);
    }

    [Fact]
    public async Task A_photo_whose_image_is_missing_is_not_disclosed_and_the_packet_says_so_until_it_is_there()
    {
        var s = await CaseAsync();
        var photo = await PhotoAsync(s.ArrestId);
        var (path, image) = Assert.Single(StoredFiles.Files);
        StoredFiles.Files.Clear();

        // The forms say it before the officer certifies.
        var filingId = await DraftAsync(s);
        Assert.Equal((1, $"1 booking photo of arrest {Arrest}, because the image is missing"),
            ((await FilingAsync(s, filingId)).DisclosableCount, Assert.Single((await FilingAsync(s, filingId)).NotSent)));
        await FileAsync(filingId);
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);

        var packet = await PacketAsync(filingId);
        Assert.Empty(packet.Attachments!);
        Assert.EndsWith($"{Excepted}; 1 booking photo of arrest {Arrest}, because the image is missing.", packet.Statement!.Text);
        await using var db = CreateDb();
        Assert.DoesNotContain(await db.CaseFilings.SelectMany(f => f.DisclosedItems).Select(i => i.ItemId).ToListAsync(), id => id == photo);

        StoredFiles.Files.Add(path, image);
        Assert.Equal([$"Arrest {Arrest}, booking photo {Named(photo)}"], (await FilingAsync(s, filingId)).Undisclosed.Select(u => u.Label));
        await DiscloseAsync(filingId);
        Assert.Single((await DownloadAsync(filingId, 2)).Files);
    }

    [Fact]
    public async Task A_photo_taken_off_its_arrest_since_is_listed_and_not_in_the_zip_and_one_altered_since_refuses_it_with_the_alarm()
    {
        var s = await CaseAsync();
        var (gone, altered) = (await PhotoAsync(s.ArrestId), await PhotoAsync(s.ArrestId, 2));
        var filingId = await FileAsync(s);
        await Send(new UnlinkMugshotFromOwnerCommand(gone, MugshotOwnerTypes.Arrest, s.ArrestId));

        var zip = await DownloadAsync(filingId);
        Assert.Equal([$"{Arrest}-{Named(altered)}.png"], zip.Files.Keys);
        Assert.Equal("Not in this download. Removed from the record since it was sent.", zip.Manifest.Single(m => m[0] == $"{Arrest} {Named(gone)}")[6]);
        Assert.Contains($"1 file is listed and not in this download: {ExportFilingPacketBundleHandler.ManifestName} says why.", zip.Packet.Notices);

        StoredFiles.Files[Assert.Single(StoredFiles.Files).Key] = Png(3);
        _audit.Clear();
        await Assert.ThrowsAsync<AttachmentIntegrityException>(() => DownloadAsync(filingId));
        var alarm = Assert.Single(_audit.Entries, e => e.Category == AuditCategories.Integrity);
        Assert.Equal([altered], Ids(alarm, AuditSubjects.Mugshot));
        // By the photo alone: the arrest's number would stay in the log and the chain when a court order takes the arrest.
        Assert.StartsWith($"Booking photo {Named(altered)}: its stored file does not match the SHA-256 recorded in the packet", alarm.Message);
    }

    /// <summary>The place of an arrest, a citation or the filing's own arrest is not given where it is the address of somebody protected on another report of it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Where_an_arrest_or_a_citation_was_is_not_said_when_it_is_a_protected_persons_address(bool isRecordedFirst)
    {
        var s = await CaseAsync();
        var (elsewhere, involvement) = await ReportWithVictimAsync("Hiddenvale");
        if (isRecordedFirst)
            await PseudonymOnAsync(involvement);
        await using var db = CreateDb();
        var (theirs, other) = (await CreateLocationAsync("Larkspur Ln"), await CreateLocationAsync("Birchwood Ln"));
        await db.Names.Where(n => n.LastOrBusinessName == "Hiddenvale").ExecuteUpdateAsync(n => n.SetProperty(x => x.PrimaryLocationId, theirs));
        var arrest = await ArrestAsync(await CreateNameAsync("Bystander", "Lee", Adult), "AR-26-LEE", s.IncidentId, elsewhere);
        var citation = await CitationAsync(await CreateNameAsync("Driver", "Kim", Adult), Cited, s.IncidentId);
        await CitationAlsoOnAsync(citation, elsewhere);
        var away = await ArrestAsync(await CreateNameAsync("Farley", "Jo", Adult), "AR-26-JO", s.IncidentId, elsewhere);
        await NarrativeAsync(arrest, "Arrest", "Found asleep in the van.");
        await NarrativeAsync(citation, "Stop", "Drove off.", NarrativeOwnerTypes.Citation);
        await NarrativeAsync(away, "Arrest", "Found at the depot.");
        // The filing's own arrest is there too, and has nothing on it.
        db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, elsewhere, s.ArrestId, UserA));
        await db.SaveChangesAsync();
        await db.Arrests.Where(a => a.Id == arrest || a.Id == s.ArrestId).ExecuteUpdateAsync(a => a.SetProperty(x => x.LocationId, theirs));
        await db.Arrests.Where(a => a.Id == away).ExecuteUpdateAsync(a => a.SetProperty(x => x.LocationId, other));
        await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(c => c.SetProperty(x => x.LocationId, theirs));

        var filingId = await FileAsync(s);
        if (!isRecordedFirst)
        {
            Assert.All((await PacketAsync(filingId)).OtherRecords!, r => Assert.Contains(r.Number == "AR-26-JO" ? "100 Birchwood" : "100 Larkspur", r.Place));
            await PseudonymOnAsync(involvement);
            ActWith(Without(Permissions.RecordsPseudonym));
        }

        var packet = await PacketAsync(filingId);
        // A citation's own screens show it as recorded, so a copy made later does too (the owner's ruling of 6 December 2026).
        var cited = isRecordedFirst ? "[Withheld]" : "100 Larkspur Ln, Austin";
        Assert.Equal([("AR-26-JO", "100 Birchwood Ln, Austin"), ("AR-26-LEE", "[Withheld]"), (Cited, cited)], packet.OtherRecords!.Select(r => (r.Number, r.Place)));
        Assert.Equal("[Withheld]", packet.Arrest!.Location);
        Assert.Equal(["Farley, Jo", "Bystander, Lee", "Driver, Kim"], packet.OtherRecords!.Select(r => r.Person));
        if (isRecordedFirst)
        {
            Assert.EndsWith($"{Excepted}; the details of arrests {Arrest}, AR-26-LEE and citation {Cited} marked [Withheld].", packet.Statement!.Text);
            Assert.DoesNotContain("Larkspur", packet.Serialize());
        }
        else
        {
            Assert.Contains(FilingPacketRecords.ReplacedNotice, packet.Notices);
            ActWith(Holder);
            Assert.Contains("100 Larkspur", (await PacketAsync(filingId)).Arrest!.Location);
        }
    }

    /// <summary>A mark in a later packet where the first one had a name or an address would say that this very person is protected.</summary>
    [Fact]
    public async Task A_later_packet_says_whose_an_arrest_is_and_where_it_was_as_the_first_did_when_they_are_protected_since()
    {
        var s = await CaseAsync();
        var (elsewhere, involvement) = await ReportWithVictimAsync("Hiddenvale");
        await using var db = CreateDb();
        var (victim, theirs) = (await db.Names.Where(n => n.LastOrBusinessName == "Hiddenvale").Select(n => n.Id).SingleAsync(), await CreateLocationAsync("Larkspur Ln"));
        await db.Names.Where(n => n.Id == victim).ExecuteUpdateAsync(n => n.SetProperty(x => x.PrimaryLocationId, theirs));
        var arrest = await ArrestAsync(victim, "AR-26-VERA", s.IncidentId, elsewhere);
        db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, elsewhere, s.ArrestId, UserA));
        await db.SaveChangesAsync();
        await db.Arrests.Where(a => a.Id == arrest || a.Id == s.ArrestId).ExecuteUpdateAsync(a => a.SetProperty(x => x.LocationId, theirs));
        await NarrativeAsync(arrest, "Arrest", "Found asleep in the van.");
        await PhotoAsync(arrest);
        await AddAsync(AttachmentOwnerTypes.Arrest, arrest, "Booking sheet");
        var filingId = await FileAsync(s);
        await PseudonymOnAsync(involvement);
        // Their name was changed since, and the record merged into another: the prosecutor is not told the new one either.
        var kept = await CreateNameAsync("Newlyname", "Vera", new DateTime(1995, 8, 9));
        await Send(new MergeNamesCommand(kept, victim, [], "Same person"));
        Assert.Equal(kept, await db.Arrests.Where(a => a.Id == arrest).Select(a => a.NameId).SingleAsync());
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 5_000);
        Assert.Empty((await FilingAsync(s, filingId)).NotSent);
        await DiscloseAsync(filingId);

        var (first, second) = (await PacketAsync(filingId), await PacketAsync(filingId, 2));
        var (told, again) = (Assert.Single(first.OtherRecords!), Assert.Single(second.OtherRecords!));
        Assert.Equal("Hiddenvale, Vera", told.Person);
        Assert.Contains("100 Larkspur", told.Place);
        Assert.Equal((told.Person, told.NameRecordNumber, told.Place), (again.Person, again.NameRecordNumber, again.Place));
        Assert.Equal(first.Arrest!.Location, second.Arrest!.Location);
        Assert.DoesNotContain("[Withheld]", second.Serialize());
        Assert.DoesNotContain("Newlyname", second.Serialize());

        // Whoever may not see the name has neither packet with it, and nothing of theirs: the first held a photo and a file.
        ActWith(NonHolder);
        Assert.Equal(2, (await FilingAsync(s, filingId)).WithheldFileCount);
        foreach (var disclosure in new[] { 1, 2 })
        {
            var copy = await PacketAsync(filingId, disclosure);
            var line = Assert.Single(copy.OtherRecords!);
            Assert.Equal((null, "[Withheld]"), (line.NameRecordNumber, line.Place));
            Assert.All(new[] { "Hiddenvale", "Larkspur" }, theirOwn => Assert.DoesNotContain(theirOwn, copy.Serialize()));
        }
        ActWith(Holder);

        // An arrest corrected to somebody they were not told of is another matter.
        var other = await ArrestAsync(await CreateNameAsync("Bystander", "Lee", Adult), "AR-26-LEE", s.IncidentId, elsewhere);
        await NarrativeAsync(other, "Arrest", "Found at the depot.");
        await DiscloseAsync(filingId);
        await db.Arrests.Where(a => a.Id == other).ExecuteUpdateAsync(a => a.SetProperty(x => x.NameId, kept));
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "More notes", 6_000);
        await DiscloseAsync(filingId);
        Assert.Equal(["Bystander, Lee", "[Withheld]"], new[] { await PacketAsync(filingId, 3), await PacketAsync(filingId, 4) }
            .Select(p => p.OtherRecords!.Single(r => r.Number == "AR-26-LEE").Person));
    }

    [Fact]
    public async Task A_copy_without_the_line_of_a_citation_its_reader_may_not_open_says_so_though_it_has_every_item()
    {
        var s = await CaseAsync();
        var citation = await CitationAsync(await CreateNameAsync("Bystander", "Lee", Adult), Cited, s.IncidentId);
        await NarrativeAsync(citation, "Stop", "Drove off.", NarrativeOwnerTypes.Citation);
        var filingId = await FileAsync(s);
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 5_000);
        await DiscloseAsync(filingId);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Citation, citation, RestrictionCategories.Sensitive, "Informant."));
        Assert.Equal(Cited, Assert.Single((await PacketAsync(filingId, 2)).OtherRecords!).Number);

        ActAs(UserB, AgencyA);
        ActWith(Without(Permissions.RestrictedSensitive, Permissions.RecordRestrict));
        var copy = await PacketAsync(filingId, 2);

        Assert.Null(copy.OtherRecords);
        Assert.Equal([FilingPacketRecords.NotShownNotice], copy.Notices.Where(n => n.Contains("whoever made this copy", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_booking_photo_of_a_protected_victim_that_is_handed_out_names_their_pseudonym_in_the_audit_log()
    {
        var s = await CaseAsync();
        await using var db = CreateDb();
        var victim = await db.Names.Where(n => n.LastOrBusinessName == "Pseudovictim").Select(n => n.Id).SingleAsync();
        var theirs = await ArrestAsync(victim, "AR-26-ALMA", s.IncidentId);
        var filingId = await FileAsync(s);
        await PhotoAsync(theirs, 2);
        await DiscloseAsync(filingId);
        var pseudonym = await PseudonymAsync(s);

        _audit.Clear();
        await DownloadAsync(filingId, 2);
        Assert.Equal([pseudonym], Ids(Exported(), AuditSubjects.VictimPseudonym));
        ActWith(NonHolder);
        _audit.Clear();
        await DownloadAsync(filingId, 2);
        Assert.Empty(Ids(Exported(), AuditSubjects.VictimPseudonym));
    }

    /// <summary>The officer certifies "discovered or acquired after" of a photo only where the agency did not have it when it filed.</summary>
    [Theory]
    [InlineData("added again")]
    [InlineData("a file before")]
    [InlineData("new")]
    public async Task A_photo_the_agency_had_when_it_filed_is_not_certified_as_acquired_since(string what)
    {
        var s = await CaseAsync();
        var first = await PhotoAsync(s.ArrestId);
        if (what == "a file before")
            await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Arrest, s.ArrestId, await _uploads.BufferAsync(Png(2), "front.png"), Photo, "Front"));
        var filingId = await FileAsync(s);
        if (what == "added again")
            await Send(new UnlinkMugshotFromOwnerCommand(first, MugshotOwnerTypes.Arrest, s.ArrestId));
        await PhotoAsync(s.ArrestId, (byte)(what == "added again" ? 1 : 2));
        await DiscloseAsync(filingId);

        var statement = (await PacketAsync(filingId, 2)).Statement!.Text;
        Assert.Equal(what != "new", statement.Contains("or were not in an earlier disclosure", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_the_packet_says_of_whose_an_arrest_is_changing_while_the_ZIP_is_put_together_refuses_it()
    {
        var s = await CaseAsync();
        var (elsewhere, involvement) = await ReportWithVictimAsync("Hiddenvale");
        await using var db = CreateDb();
        var victim = await db.Names.Where(n => n.LastOrBusinessName == "Hiddenvale").Select(n => n.Id).SingleAsync();
        // Nothing but the list of the arrests says whose this one is.
        await NarrativeAsync(await ArrestAsync(victim, "AR-26-VERA", s.IncidentId, elsewhere), "Arrest", "Taken in at the depot.");
        await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Front door");
        var filingId = await FileAsync(s);
        _store.BeforeOpen = async _ => // the packet is made by now
        {
            _store.BeforeOpen = null;
            ActWith(Holder);
            await PseudonymOnAsync(involvement);
            ActWith(Without(Permissions.RecordsPseudonym));
        };
        ActWith(Without(Permissions.RecordsPseudonym));

        Assert.Equal("The files changed while they were being put together. Download them again.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ExportFilingPacketBundleCommand(filingId, 1)))).Message);

        Assert.Equal("[V.H.]", Assert.Single((await DownloadAsync(filingId)).Packet.OtherRecords!).Person);
    }

    [Fact]
    public async Task A_copy_leaves_out_the_files_of_an_item_that_is_on_a_report_a_court_closed_since()
    {
        var s = await CaseAsync();
        var elsewhere = await CreateIncidentAsync(number: "26-CFB9");
        await AddAsync(AttachmentOwnerTypes.Property, await ItemAsync(s.IncidentId, elsewhere), "The pry bar", 6_000);
        await AddAsync(AttachmentOwnerTypes.Property, await ItemAsync(s.IncidentId), "The till", 5_000);
        var filingId = await FileAsync(s);
        await SealAsync(RestrictableRecordTypes.Incident, elsewhere);
        ActWith(NoCustodian);

        var zip = await DownloadAsync(filingId);

        Assert.Equal(["item-2-PROP-A1.jpg"], zip.Files.Keys);
        Assert.DoesNotContain("pry bar", zip.Packet.Serialize());
        Assert.Equal([null, "The till"], zip.Packet.Attachments!.Select(a => a.Sha256 is null ? null : a.Title));
    }

    [Fact]
    public async Task A_packet_stored_when_arrests_alone_went_is_read_as_one_of_now()
    {
        var s = await CaseAsync();
        await NarrativeAsync(s.ArrestId, "Probable cause", "Found him with the pry bar.");
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        var filingId = await DraftWithoutArrestAsync(s);
        await FileAsync(filingId);
        var now = await PacketAsync(filingId);
        await using var db = CreateDb();
        // As #1011 stored it.
        var packet = JsonNode.Parse(await db.CaseFilingPackets.Select(p => p.Content).SingleAsync())!.AsObject();
        foreach (var row in packet["Narratives"]!.AsArray().Concat(packet["Attachments"]!.AsArray()).OfType<JsonObject>().Where(r => r["Record"] is not null))
        {
            row["Arrest"] = new JsonObject { ["Id"] = row["Record"]!["Id"]!.DeepClone(), ["Number"] = row["Record"]!["Number"]!.DeepClone() };
            row.Remove("Record");
            row.Remove("IsPhoto");
        }
        packet.Remove("OtherRecords");
        packet["ArrestFiles"] = new JsonArray(new JsonObject { ["ArrestId"] = s.ArrestId.ToString(), ["ArrestNumber"] = Arrest, ["Count"] = 2, ["Narratives"] = 1 });
        var stored = packet.ToJsonString();
        await db.CaseFilingPackets.ExecuteUpdateAsync(p => p.SetProperty(x => x.Content, stored));

        var read = await PacketAsync(filingId);
        Assert.Equal(now.Narratives, read.Narratives);
        Assert.Equal(now.Attachments, read.Attachments);
        Assert.Equal(new FilingPacketRecordLeftOut(s.ArrestId, FilingRecordKinds.Arrest, Arrest, 2, 1), Assert.Single(read.LeftOut!));
        Assert.Null(read.OtherRecords);

        // So who may not open the arrest gets nothing of it, as before.
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, s.ArrestId, RestrictionCategories.Sensitive, "Informant."));
        ActAs(UserB, AgencyA);
        ActWith(Without(Permissions.RestrictedSensitive, Permissions.RecordRestrict));
        var copy = await PacketAsync(filingId);
        Assert.Equal((1, 0, null), (copy.Narratives.Count, copy.Attachments!.Count, copy.LeftOut));
        Assert.DoesNotContain(Arrest, copy.Serialize());
    }
}
