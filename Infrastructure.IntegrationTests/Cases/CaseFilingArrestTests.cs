using System.Text.Json.Nodes;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Affidavits;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Cases.Commands.DiscardCaseFiling;
using Modules.Records.Application.Cases.Commands.DiscloseToProsecutor;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.ExportFilingPacketBundle;
using Modules.Records.Application.Cases.Commands.FileCase;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Commands.UpdateCaseFiling;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// What a filing packet carries of arrests (the owner's ruling of 26 December 2026: "Arrest info should obviously be there. This is Michael Morton law"):
/// the narratives and files of the arrest the filing names and of the others on the report. Somebody protected on another report of
/// the arrest is not told of; nothing goes of an arrest that a court closed; and the cover and the officer's statement say what is not in the packet.
/// </summary>
public sealed class CaseFilingArrestTests : FilingPacketHarness
{
    private const string Number = "AR-26-CFA1";

    /// <summary>Puts the suspect's arrest on a second report too, whose victim, Vera Hiddenvale unless they are called something else, has a pseudonym there.</summary>
    private async Task<(Guid IncidentId, Guid PseudonymId)> OnAnotherReportAsync(Setup s, bool withPseudonym = true, string last = "Hiddenvale")
    {
        var (incidentId, involvement) = await ReportWithVictimAsync(last);
        await using (var db = CreateDb())
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, s.ArrestId, UserA));
            await db.SaveChangesAsync();
        }
        return (incidentId, withPseudonym ? await PseudonymOnAsync(involvement) : involvement);
    }

    /// <summary>
    /// The defendant was once typed by mistake on the record of somebody protected on another report of the arrest (roadmap 1.29, D17), and their date of birth may still be there.
    /// The packet names the defendant as ever, and still not the other.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_defendant_who_was_typed_on_the_record_of_somebody_protected_elsewhere_keeps_their_name_and_the_other_does_not(bool isBornLeft)
    {
        var s = await CaseAsync();
        var (other, involvement) = await ReportWithVictimAsync("Hiddenvale");
        await using (var db = CreateDb())
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, other, s.ArrestId, UserA));
            await db.SaveChangesAsync();
        }
        Guid victim;
        await using (var db = CreateDb())
            victim = await db.NameInvolvements.Where(x => x.Id == involvement).Select(x => x.NameId).SingleAsync();
        await EditNameAsync(victim, c => c with { LastOrBusinessName = "Suspectson", FirstName = "Dale", DateOfBirth = new DateTime(1980, 6, 1) });
        await EditNameAsync(victim, c => c with { LastOrBusinessName = "Hiddenvale", FirstName = "Vera", DateOfBirth = isBornLeft ? c.DateOfBirth : null });
        await PseudonymOnAsync(involvement);
        await NarrativeAsync(s.ArrestId, "Probable cause", "Dale Suspectson hit Vera Hiddenvale twice. Suspectson ran.");
        var filingId = await DraftAsync(s);
        await FileAsync(filingId);

        var packet = await PacketAsync(filingId);

        Assert.Contains("Dale Suspectson hit [Withheld] twice. Suspectson ran.", packet.Serialize(), StringComparison.Ordinal);
        Assert.DoesNotContain("Hiddenvale", packet.Serialize(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SUSPECTSON", packet.Defendant.Name, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_arrests_narratives_and_files_go_with_the_filing_and_the_cover_and_the_statement_say_what_does_not()
    {
        var s = await CaseAsync();
        var narrative = await NarrativeAsync(s.ArrestId, "Probable cause", "Found Suspectson with the pry bar.");
        var onArrest = await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        var onReport = await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Front door", 5_000);

        var filingId = await DraftAsync(s);
        Assert.Equal((4, 0, 0), await ShownAsync()); // the report's narrative and file, and the arrest's
        async Task<(int, int, int)> ShownAsync()
        {
            var f = await FilingAsync(s, filingId);
            return (f.DisclosableCount, f.WithheldFileCount, f.NotSent.Count);
        }
        await FileAsync(filingId);
        _audit.Clear();
        var zip = await DownloadAsync(filingId);

        Assert.Equal([("Original report", null), ("Probable cause", Number)], zip.Packet.Narratives.Select(n => (n.Title, n.Record?.Number)));
        Assert.Equal("Found Suspectson with the pry bar.", zip.Packet.Narratives[1].Content);
        Assert.Equal([("INC-A1", null), ($"{Number} ARR-A1", Number)], zip.Packet.Attachments!.Select(a => (a.Reference, a.Record?.Number)));
        Assert.Equal(TestUploads.Jpeg(), zip.Files[$"{Number}-ARR-A1.jpg"]);
        Assert.Equal([Row(onReport), [$"{Number} ARR-A1", $"{Number}-ARR-A1.jpg", "Scene photograph", "Booking sheet", $"{onArrest.SizeBytes}", onArrest.Sha256!, ""]], zip.Manifest);

        Assert.Equal(OnEveryCover, Assert.Single(zip.Packet.Notices, n => n.StartsWith("Not in this packet", StringComparison.Ordinal)));
        Assert.EndsWith($"{Excepted}.", zip.Packet.Statement!.Text);
        Assert.Null(zip.Packet.LeftOut);

        // The row names each file and narrative that left, and the arrest once.
        var row = Exported();
        Assert.Equal(new Guid?[] { onReport.Id, onArrest.Id }.Order(), Ids(row, AuditSubjects.Attachment).Order());
        Assert.Equal([s.ArrestId], Ids(row, AuditSubjects.Arrest));
        Assert.Equal(2, row.Subjects.Count(x => x.RecordType == AuditSubjects.Narrative));

        // The prosecutor has them: nothing waits, until one is changed or added.
        var sent = await FilingAsync(s, filingId);
        Assert.Empty(sent.Undisclosed);
        Assert.Equal((4, 2), Assert.Single(sent.Disclosures.Select(d => (d.ItemCount, d.FileCount))));
        await EditAsync(narrative, "Probable cause", "Found Suspectson with the pry bar and a torch.");
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Property sheet", 6_000);
        await using var db = CreateDb();
        var number = await db.Narratives.Where(n => n.Id == narrative).Select(n => n.RecordNumber).SingleAsync();
        Assert.Equal([$"Arrest {Number}, file ARR-A2: Property sheet", $"Arrest {Number}, narrative #{number}: Probable cause"],
            (await FilingAsync(s, filingId)).Undisclosed.Select(u => u.Label).Order(StringComparer.Ordinal));
        await DiscloseAsync(filingId);

        var second = await PacketAsync(filingId, 2);
        Assert.Equal(("Probable cause", "Changed since disclosure 1"), Assert.Single(second.Narratives.Select(n => (n.Title, n.ChangeNote))));
        Assert.Equal(["Sent with disclosure 1", "Sent with disclosure 1", "New"], second.Attachments!.Select(a => a.Status));
        Assert.DoesNotContain("except", second.Statement!.Text);
        Assert.Contains(OnEveryCover, second.Notices);
    }

    /// <summary>
    /// The prosecutor gets an affidavit's statement as every narrative of the arrest, and is told whether anybody swore to it: also of one sworn to
    /// since it was sent, whose text is the same.
    /// </summary>
    [Fact]
    public async Task An_affidavit_in_the_packet_says_whether_it_was_sworn()
    {
        var s = await CaseAsync();
        await Send(new StartArrestAffidavitCommand(s.ArrestId, null));
        var filingId = await DraftAsync(s);
        Assert.Equal(("Not sworn", "Probable cause affidavit 1"), await SentAsync(null));
        await FileAsync(filingId);
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
        await using (var db = CreateDb())
        {
            await db.ArrestAffidavits.ExecuteUpdateAsync(a => a.SetProperty(x => x.SignedHow, AffidavitSignings.Paper)
                .SetProperty(x => x.SwornAtUtc, DateTime.UtcNow).SetProperty(x => x.SwornForm, AffidavitForms.Oath));
        }

        Assert.Contains("Probable cause affidavit 1", Assert.Single((await FilingAsync(s, filingId)).Undisclosed).Label);
        await DiscloseAsync(filingId);
        Assert.Equal(("Sworn", "Probable cause affidavit 1"), await SentAsync(2));
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);

        async Task<(string?, string)> SentAsync(int? disclosure)
        {
            var packet = await PacketAsync(filingId, disclosure);
            var narrative = Assert.Single(packet.Narratives, n => n.Record is not null);
            return (narrative.Kind, narrative.Title);
        }
    }

    /// <summary>
    /// Post-MVP item 12: a narrative's kind goes with the packet. One with no kind is as it was before kinds existed, so nothing
    /// sent before waits again; one given a kind, or another kind, since it was sent is told to the prosecutor with the next disclosure.
    /// </summary>
    [Fact]
    public async Task A_narratives_kind_goes_with_the_packet_and_a_kind_given_since_it_was_sent_is_disclosed()
    {
        var s = await CaseAsync();
        var kinds = (await Send(new GetPicklistItemsQuery(PicklistTypes.NarrativeKind))).ToDictionary(i => i.Value, i => i.Id);
        var narrative = await NarrativeAsync(s.ArrestId, "Probable cause", "Found Suspectson with the pry bar.");
        var filingId = await DraftAsync(s);
        await FileAsync(filingId);

        Assert.All((await PacketAsync(filingId)).Narratives, n => Assert.Null(n.Kind));
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
        Assert.Equal(
            CaseDisclosableItems.NarrativeFingerprint("Probable cause", "Found Suspectson with the pry bar."),
            CaseDisclosableItems.NarrativeFingerprint("Probable cause", "Found Suspectson with the pry bar.", null));

        long number;
        await using (var db = CreateDb())
        {
            var stored = await db.Narratives.Where(n => n.Id == narrative).Select(n => new { n.RecordNumber, n.ContentVersion }).SingleAsync();
            number = stored.RecordNumber;
            await Send(new UpdateNarrativeContentCommand(
                narrative, "Probable cause", "Found Suspectson with the pry bar.", stored.ContentVersion, kinds[NarrativeKinds.ArrestNarrative], ChangeKind: true));
        }

        Assert.Equal([$"Arrest {Number}, narrative #{number}: Probable cause"], (await FilingAsync(s, filingId)).Undisclosed.Select(u => u.Label));
        await DiscloseAsync(filingId);
        Assert.Equal(("Probable cause", "Arrest narrative"), Assert.Single((await PacketAsync(filingId, 2)).Narratives.Select(n => (n.Title, n.Kind))));
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
    }

    /// <summary>
    /// Post-MVP item 12: the same of a narrative that went with somebody's details replaced, whose text alone cannot tell that its kind is
    /// another. Where somebody was protected since it was sent it is not offered for its kind either: a second text that differs by one
    /// name would say whose it is.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_kind_given_since_is_disclosed_of_a_narrative_sent_with_details_replaced_but_not_beside_a_name_replaced_since(bool sentReplaced)
    {
        var s = await CaseAsync();
        var kinds = (await Send(new GetPicklistItemsQuery(PicklistTypes.NarrativeKind))).ToDictionary(i => i.Value, i => i.Id);
        var (_, involvement) = await OnAnotherReportAsync(s, withPseudonym: sentReplaced);
        var narrative = await NarrativeAsync(s.ArrestId, "Probable cause", "Suspectson followed Hiddenvale home.");
        var filingId = await FileAsync(s);
        var sent = (await PacketAsync(filingId)).Narratives.Single(n => n.Title == "Probable cause");
        Assert.Equal((sentReplaced ? "Suspectson followed [Withheld] home." : "Suspectson followed Hiddenvale home.", null), (sent.Content, sent.Kind));
        if (!sentReplaced)
            await PseudonymOnAsync(involvement);
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);

        await GiveKindAsync(NarrativeKinds.Statement);
        if (!sentReplaced)
        {
            Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
            await Assert.ThrowsAsync<InvalidOperationException>(() => DiscloseAsync(filingId));
            return;
        }

        Assert.Single((await FilingAsync(s, filingId)).Undisclosed);
        await DiscloseAsync(filingId);
        Assert.Equal(("Suspectson followed [Withheld] home.", "Statement", "Changed since disclosure 1"),
            Assert.Single((await PacketAsync(filingId, 2)).Narratives.Select(n => (n.Content, n.Kind, n.ChangeNote))));
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);

        // Another kind, and none, are told as the first one was.
        await GiveKindAsync(NarrativeKinds.Other);
        await DiscloseAsync(filingId);
        await GiveKindAsync(null);
        await DiscloseAsync(filingId);
        Assert.Null(Assert.Single((await PacketAsync(filingId, 4)).Narratives).Kind);
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);

        async Task GiveKindAsync(string? kind)
        {
            await using var db = CreateDb();
            await db.Narratives.Where(n => n.Id == narrative).ExecuteUpdateAsync(u => u.SetProperty(n => n.KindId, kind == null ? (Guid?)null : kinds[kind]));
        }
    }

    /// <summary>
    /// Post-MVP item 12: the same where no packet says what was sent, since a court order took it or it is from before packets said which narrative each is.
    /// One sent whole, with a kind or none, is not offered beside it for its kind alone; it is once its text says something else.
    /// </summary>
    [Theory]
    [InlineData(true, null)]
    [InlineData(true, NarrativeKinds.Report)]
    [InlineData(false, null)]
    [InlineData(false, NarrativeKinds.Report)]
    public async Task A_kind_given_since_does_not_give_away_a_name_replaced_since_where_the_packet_cannot_be_read(bool isTaken, string? sentAs)
    {
        var s = await CaseAsync();
        var kinds = (await Send(new GetPicklistItemsQuery(PicklistTypes.NarrativeKind))).ToDictionary(i => i.Value, i => i.Id);
        var (_, involvement) = await OnAnotherReportAsync(s, withPseudonym: false);
        var narrative = await NarrativeAsync(s.ArrestId, "Probable cause", "Suspectson followed Hiddenvale home.");
        await GiveKindAsync(sentAs);
        var filingId = await FileAsync(s);
        await PseudonymOnAsync(involvement);
        await using (var db = CreateDb())
        {
            if (isTaken)
                Assert.Equal(1, await db.CaseFilingPackets.ExecuteDeleteAsync());
            else
            {
                var packet = JsonNode.Parse(await db.CaseFilingPackets.Select(p => p.Content).SingleAsync())!.AsObject();
                foreach (var row in packet["Narratives"]!.AsArray().OfType<JsonObject>())
                    Assert.True(row.Remove("Id"));
                var stored = packet.ToJsonString();
                await db.CaseFilingPackets.ExecuteUpdateAsync(p => p.SetProperty(x => x.Content, stored));
            }
        }

        foreach (var kind in new[] { sentAs, NarrativeKinds.Statement, null })
        {
            await GiveKindAsync(kind);
            Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
            await Assert.ThrowsAsync<InvalidOperationException>(() => DiscloseAsync(filingId));
        }

        await EditAsync(narrative, "Probable cause", "Suspectson followed Hiddenvale home and waited.");
        Assert.Single((await FilingAsync(s, filingId)).Undisclosed);

        async Task GiveKindAsync(string? kind)
        {
            await using var db = CreateDb();
            await db.Narratives.Where(n => n.Id == narrative).ExecuteUpdateAsync(u => u.SetProperty(n => n.KindId, kind == null ? (Guid?)null : kinds[kind]));
        }
    }

    private async Task EditAsync(Guid narrative, string title, string content)
    {
        await using var db = CreateDb();
        var version = await db.Narratives.Where(n => n.Id == narrative).Select(n => n.ContentVersion).SingleAsync();
        await Send(new UpdateNarrativeContentCommand(narrative, title, content, version));
    }

    [Fact]
    public async Task A_filing_sends_all_of_the_arrests_on_the_report_the_defendants_first_and_says_whose_when_where_by_whom_and_for_what_each_is()
    {
        var s = await CaseAsync();
        var bystander = await CreateNameAsync("Bystander", "Lee", new DateTime(1991, 3, 4));
        var somebodyElses = await ArrestAsync(bystander, "AR-26-CFA0", s.IncidentId);
        var second = await ArrestAsync(s.SuspectId, "AR-26-CFA2", s.IncidentId);
        var bare = await ArrestAsync(bystander, "AR-26-CFA4", s.IncidentId); // with nothing of its own to send: the prosecutor is told of it
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        await AddAsync(AttachmentOwnerTypes.Arrest, second, "Property sheet", 5_000);
        await NarrativeAsync(second, "Second arrest", "Arrested again at the depot.");
        await AddAsync(AttachmentOwnerTypes.Arrest, somebodyElses, "Mug sheet", 7_000);
        await NarrativeAsync(somebodyElses, "Bystander's arrest", "Obstruction.");
        await using (var db = CreateDb())
        {
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, somebodyElses, s.ChargeId, UserA) );
            await db.SaveChangesAsync();
        }

        // Whether it names an arrest or not.
        foreach (var named in new[] { false, true })
        {
            var filingId = named ? await DraftAsync(s) : await DraftWithoutArrestAsync(s);
            await FileAsync(filingId);
            _audit.Clear();
            var zip = await DownloadAsync(filingId);
            Assert.Equal(["AR-26-CFA0-ARR-A1.jpg", $"{Number}-ARR-A1.jpg", "AR-26-CFA2-ARR-A1.jpg"], zip.Files.Keys.Order(StringComparer.Ordinal));
            Assert.Equal(["Original report", "Second arrest", "Bystander's arrest"], zip.Packet.Narratives.Select(n => n.Title));
            Assert.Equal(new Guid?[] { s.ArrestId, second, somebodyElses, bare }.Order(), Ids(Exported(), AuditSubjects.Arrest).Order());

            var others = zip.Packet.OtherRecords!;
            Assert.Equal(named ? ["AR-26-CFA2", "AR-26-CFA0", "AR-26-CFA4"] : [Number, "AR-26-CFA2", "AR-26-CFA0", "AR-26-CFA4"], others.Select(r => r.Number));
            var theirs = others.Single(r => r.Id == somebodyElses);
            Assert.Equal((FilingRecordKinds.Arrest, "Bystander, Lee"), (theirs.Kind, theirs.Person));
            Assert.Equal(["BURGLARY OF BUILDING, PC 30.02(c)(1)"], theirs.Charges);
            Assert.NotEmpty(theirs.Date);
            Assert.Contains(theirs.NameRecordNumber, Exported().Subjects.Where(x => x.RecordType == AuditSubjects.Name).Select(x => x.RecordNumber));
        }

        // The other person's filing on the same case sends all of them too, theirs first.
        var against = await DraftWithoutArrestAsync(s, bystander);
        await FileAsync(against);
        Assert.Equal(["AR-26-CFA0 ARR-A1", $"{Number} ARR-A1", "AR-26-CFA2 ARR-A1"], (await PacketAsync(against)).Attachments!.Select(a => a.Reference));
        Assert.Equal(["Original report", "Bystander's arrest", "Second arrest"], (await PacketAsync(against)).Narratives.Select(n => n.Title));
    }

    [Fact]
    public async Task An_arrest_off_the_report_goes_only_with_the_filing_that_names_it()
    {
        var s = await CaseAsync();
        await using var db = CreateDb();
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        var naming = await DraftAsync(s);
        var notNaming = await DraftWithoutArrestAsync(s);
        await db.IncidentArrestLinks.Where(l => l.ArrestId == s.ArrestId).ExecuteDeleteAsync();

        Assert.Equal([$"{Number} ARR-A1"], (await PacketAsync(naming, null)).Attachments!.Select(a => a.Reference));
        Assert.Empty((await PacketAsync(notNaming, null)).Attachments!);
    }

    [Fact]
    public async Task A_narrative_on_the_report_and_the_arrest_goes_once_as_the_reports_and_an_arrests_alone_is_no_report()
    {
        var s = await CaseAsync();
        await using var db = CreateDb();
        var original = await db.Narratives.Select(n => n.Id).SingleAsync();
        db.NarrativeLinks.Add(new NarrativeLink(JurisdictionId, original, NarrativeOwnerTypes.Arrest, s.ArrestId, UserA, 1));
        await db.SaveChangesAsync();
        var filingId = await DraftAsync(s);
        Assert.Null(Assert.Single((await PacketAsync(filingId, null)).Narratives).Record);

        await db.NarrativeLinks.Where(l => l.OwnerType == NarrativeOwnerTypes.Incident).ExecuteDeleteAsync();
        Assert.Equal(Number, Assert.Single((await PacketAsync(filingId, null)).Narratives).Record!.Number);
        Assert.Contains("narrative", (await Assert.ThrowsAsync<InvalidOperationException>(() => FileAsync(filingId))).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Somebody_protected_on_another_report_of_the_arrest_is_not_told_of_whoever_files(bool mayNotSeeNames)
    {
        var s = await CaseAsync();
        await PseudonymAsync(s); // this case's own victim is protected too, and the prosecutor is told who they are
        var (_, other) = await OnAnotherReportAsync(s);
        await NarrativeAsync(s.ArrestId, "Vera Hiddenvale and the pry bar", "Suspectson followed Vera Hiddenvale home, then Alma Pseudovictim.");
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Hiddenvale by the heron pond");
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet", 5_000);

        if (mayNotSeeNames)
            ActWith(NonHolder);
        var filingId = await DraftAsync(s);
        var draft = await FilingAsync(s, filingId);
        Assert.Equal([$"2 files of arrest {Number}", $"the details of arrest {Number} marked [Withheld]"], draft.NotSent);
        Assert.Equal(2, draft.DisclosableCount); // the two narratives
        await FileAsync(filingId);

        await using (var db = CreateDb())
        {
            var stored = await db.CaseFilingPackets.Select(p => p.Content).SingleAsync();
            Assert.DoesNotContain("Hiddenvale", stored);
            Assert.DoesNotContain("V.H.", stored);
            Assert.DoesNotContain("heron pond", stored);
        }
        ActWith(Holder);
        var packet = await PacketAsync(filingId);
        var narrative = packet.Narratives[1];
        Assert.Equal(("[Withheld] and the pry bar", "Suspectson followed [Withheld] home, then Alma Pseudovictim."), (narrative.Title, narrative.Content));
        Assert.Empty(packet.Attachments!);
        Assert.Equal((2, 0), Assert.Single(packet.LeftOut!.Select(a => (a.Files, a.Narratives))));
        Assert.Contains($"2 files of arrest {Number} are not in this packet. Ask the records office.", packet.Notices);
        Assert.Contains($"Some details of arrest {Number} are withheld and marked [Withheld]. Ask the records office.", packet.Notices);
        Assert.EndsWith($"{Excepted}; 2 files of arrest {Number}; the details of arrest {Number} marked [Withheld].", packet.Statement!.Text);

        // Nothing waits. Once the other report protects nobody, the whole narrative and the files are what the prosecutor has not received.
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
        await WithdrawAsync(other);
        var pending = (await FilingAsync(s, filingId)).Undisclosed;
        Assert.Equal((3, 1), (pending.Count, pending.Count(p => p.LastDisclosureNumber == 1)));
        await DiscloseAsync(filingId);
        var second = await PacketAsync(filingId, 2);
        Assert.Contains("followed Vera Hiddenvale home", Assert.Single(second.Narratives).Content);
        Assert.Equal(["New", "New"], second.Attachments!.Select(a => a.Status));
    }

    [Fact]
    public async Task The_defendant_who_is_a_protected_victim_on_another_report_keeps_their_name_in_the_packet_against_them()
    {
        var s = await CaseAsync();
        var other = await CreateIncidentAsync(number: NextIncidentNumber("26-CFB"));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, other, s.SuspectId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await using (var db = CreateDb())
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, other, s.ArrestId, UserA));
            await db.SaveChangesAsync();
        }
        await NarrativeAsync(s.ArrestId, "Probable cause", "Found Dale Suspectson with the pry bar.");
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        await PseudonymOnAsync(involvement);

        var packet = await PacketAsync(await FileAsync(s));
        Assert.Equal("Found Dale Suspectson with the pry bar.", packet.Narratives[1].Content);
        Assert.Equal(["Booking sheet"], packet.Attachments!.Select(a => a.Title));
        Assert.EndsWith($"{Excepted}.", packet.Statement!.Text);
    }

    [Fact]
    public async Task A_pseudonym_recorded_after_the_filing_offers_nothing_again_and_a_copy_keeps_the_name_from_who_may_not_see_it()
    {
        var s = await CaseAsync();
        var (_, involvement) = await OnAnotherReportAsync(s, withPseudonym: false);
        await NarrativeAsync(s.ArrestId, "Probable cause", "Suspectson followed Vera Hiddenvale home.");
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Hiddenvale by the heron pond");
        var filingId = await FileAsync(s);
        var pseudonym = await PseudonymOnAsync(involvement);

        // They were sent as they were: there is nothing to send again.
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DiscloseAsync(filingId));

        ActWith(NonHolder);
        var copy = await DownloadAsync(filingId);
        Assert.Empty(copy.Files);
        Assert.All(new[] { copy.Packet.Serialize(), Json(copy.Manifest) }, text => Assert.DoesNotContain("Hiddenvale", text));
        Assert.Equal("Suspectson followed [V.H.] home.", copy.Packet.Narratives[1].Content);
        Assert.Contains(FilingPacketRecords.ReplacedNotice, copy.Packet.Notices);
        Assert.Contains(FilingPacketFiles.WithheldNotice(1), copy.Packet.Notices);

        ActWith(Holder);
        _audit.Clear();
        var whole = await DownloadAsync(filingId);
        Assert.Contains(pseudonym, Ids(Exported(), AuditSubjects.VictimPseudonym).OfType<Guid>());
        Assert.Equal("Suspectson followed Vera Hiddenvale home.", whole.Packet.Narratives[1].Content);
        Assert.Equal([$"{Number}-ARR-A1.jpg"], whole.Files.Keys);
        Assert.DoesNotContain(FilingPacketRecords.ReplacedNotice, whole.Packet.Notices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whoever_the_packet_names_keeps_their_name_beside_somebody_protected_elsewhere_who_shares_a_word_of_it(bool recordedSince)
    {
        var s = await CaseAsync();
        // One shares the defendant's surname, the other that of this case's own victim, who is not on their report.
        var suspects = await OnAnotherReportAsync(s, withPseudonym: !recordedSince, "Suspectson");
        var victims = await OnAnotherReportAsync(s, withPseudonym: !recordedSince, "Pseudovictim");
        // A business of one word names nobody apart from them; one of two does.
        foreach (var business in new[] { "Vera", "Vera Hauling" })
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, s.IncidentId, await CreateNameAsync(business, null, nameType: NameTypes.Business),
                await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await NarrativeAsync(s.ArrestId, "Probable cause for Suspectson",
            "Alma Pseudovictim pointed out Dale Suspectson. Suspectson ran to Vera Suspectson, and Dale hid. Ms. Pseudovictim saw Suspectson, Vera leave. Vera called Vera Hauling.");
        var filingId = await FileAsync(s);
        if (recordedSince)
        {
            await PseudonymOnAsync(suspects.PseudonymId);
            await PseudonymOnAsync(victims.PseudonymId);
            ActWith(NonHolder);
        }

        // The defendant's surname and first name stay alone too; another's surname, alone, can be either person's.
        var narrative = (await PacketAsync(filingId)).Narratives[1];
        var theirs = recordedSince ? "[V.H.]" : "[Withheld]";
        Assert.Equal("Probable cause for Suspectson", narrative.Title);
        Assert.Equal($"Alma Pseudovictim pointed out Dale Suspectson. Suspectson ran to {theirs}, and Dale hid. Ms. [Withheld] saw {theirs} leave. [Withheld] called Vera Hauling.", narrative.Content);
    }

    [Fact]
    public async Task A_narrative_sent_with_details_replaced_is_not_offered_again_for_somebody_protected_since_but_is_once_it_says_more()
    {
        var s = await CaseAsync();
        var (_, first) = await OnAnotherReportAsync(s);
        var (_, involvement) = await OnAnotherReportAsync(s, withPseudonym: false, "Quietwater");
        var id = await NarrativeAsync(s.ArrestId, "Quietwater and the pry bar", "Suspectson followed Hiddenvale, then Quietwater.");
        var filingId = await FileAsync(s);
        await NothingWaitsAsync();

        // To offer it again would send a second text that differs by one name, and so say whose.
        await PseudonymOnAsync(involvement);
        await NothingWaitsAsync();

        await ChangeAsync("Suspectson followed Hiddenvale home, then Quietwater.");
        await DiscloseAsync(filingId);
        var changed = Assert.Single((await PacketAsync(filingId, 2)).Narratives);
        Assert.Equal(("[Withheld] and the pry bar", "Suspectson followed [Withheld] home, then [Withheld].", "Changed since disclosure 1"),
            (changed.Title, changed.Content, changed.ChangeNote));
        await NothingWaitsAsync();

        await WithdrawAsync(first);
        await DiscloseAsync(filingId);
        Assert.Equal("Suspectson followed Hiddenvale home, then [Withheld].", Assert.Single((await PacketAsync(filingId, 3)).Narratives).Content);

        async Task NothingWaitsAsync()
        {
            Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
            await Assert.ThrowsAsync<InvalidOperationException>(() => DiscloseAsync(filingId));
        }
        async Task ChangeAsync(string content)
        {
            await using var db = CreateDb();
            await db.Narratives.Where(n => n.Id == id).ExecuteUpdateAsync(u => u.SetProperty(n => n.Content, content));
        }
    }

    [Fact]
    public async Task Another_filings_defendant_changes_nothing_in_what_a_filing_sends()
    {
        var s = await CaseAsync();
        await OnAnotherReportAsync(s);
        var other = await CreateNameAsync("Hiddenvale", "Lee", null); // on this case by an arrest alone, and of unknown age: not named in its packets
        await ArrestAsync(other, "AR-26-CFA9", s.IncidentId);
        await NarrativeAsync(s.ArrestId, "Probable cause", "Suspectson was with Lee Hiddenvale.");
        var filingId = await FileAsync(s);
        Assert.Equal("Suspectson was with Lee [Withheld].", (await PacketAsync(filingId)).Narratives[1].Content);

        await DraftWithoutArrestAsync(s, other);

        // The case page reads the two together, and says what the filing by itself would.
        Assert.Empty((await FilingAsync(s, filingId)).Undisclosed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DiscloseAsync(filingId));
    }

    [Fact]
    public async Task A_later_disclosure_does_not_say_it_leaves_out_what_the_prosecutor_was_sent_before_somebody_was_protected()
    {
        var s = await CaseAsync();
        var (_, involvement) = await OnAnotherReportAsync(s, withPseudonym: false);
        await NarrativeAsync(s.ArrestId, "Probable cause", "Suspectson followed Vera Hiddenvale home.");
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        var filingId = await FileAsync(s);
        await PseudonymOnAsync(involvement);
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 5_000);

        Assert.Empty((await FilingAsync(s, filingId)).NotSent);
        await DiscloseAsync(filingId);
        Assert.Equal([OnEveryCover], (await PacketAsync(filingId, 2)).Notices.Where(n => n.Contains("not in this packet", StringComparison.OrdinalIgnoreCase) || n.Contains("[Withheld]", StringComparison.Ordinal)));

        // A file added since stays behind, and is told of though nothing waits to be disclosed; so is a narrative's new detail.
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Property sheet", 6_000);
        var since = await FilingAsync(s, filingId);
        Assert.Equal((0, $"1 file of arrest {Number}", 0), (since.Undisclosed.Count, Assert.Single(since.NotSent), since.WithheldFileCount));
        // The file that was sent before is left out of the copy of whoever may not see the name.
        ActWith(NonHolder);
        Assert.Equal(1, (await FilingAsync(s, filingId)).WithheldFileCount);
        Assert.Empty((await DownloadAsync(filingId)).Files);
        ActWith(Holder);
        await NarrativeAsync(s.ArrestId, "Second statement", "Vera Hiddenvale called.");
        Assert.Equal([$"1 file of arrest {Number}", $"the details of arrest {Number} marked [Withheld]"], (await FilingAsync(s, filingId)).NotSent);
    }

    [Theory]
    [InlineData("arrest.read")]
    [InlineData("restricted")]
    public async Task What_is_on_an_arrest_the_officer_cannot_read_is_excepted_without_saying_what_it_is_on(string why)
    {
        var s = await CaseAsync();
        await NarrativeAsync(s.ArrestId, "Probable cause", "Told by the informant.");
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        if (why == "restricted")
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, s.ArrestId, RestrictionCategories.Sensitive, "Informant."));
        // A supervisor who neither marked the arrest nor may see marked ones, and one who reads no arrests.
        string[] lacks = why == "restricted" ? [Permissions.RestrictedSensitive, Permissions.RecordRestrict] : [Permissions.ArrestRead];
        ActAs(UserB, AgencyA);
        ActWith(Without(lacks));

        var filingId = await DraftWithoutArrestAsync(s);
        var shown = await FilingAsync(s, filingId);
        Assert.Equal((1, "a record that I cannot read, with its narratives and files"), (shown.DisclosableCount, Assert.Single(shown.NotSent)));
        await FileAsync(filingId);

        var packet = await PacketAsync(filingId);
        Assert.EndsWith($"{Excepted}; a record that I cannot read, with its narratives and files.", packet.Statement!.Text);
        Assert.Contains("A record that the officer who made this packet cannot read is not in it, with its narratives and files. Ask the agency for it.", packet.Notices);
        Assert.DoesNotContain("AR-26-CFA1", packet.Serialize());
        Assert.DoesNotContain("informant", packet.Serialize());
        Assert.Contains("that you can read", (await Assert.ThrowsAsync<InvalidOperationException>(() => DiscloseAsync(filingId))).Message);

        // Whoever may not work cases certifies nothing, and is not told.
        ActWith(Without([.. lacks, Permissions.CaseWork]));
        Assert.Empty((await FilingAsync(s, filingId)).NotSent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_goes_of_an_arrest_a_court_closed_and_only_a_filing_that_names_it_says_so(bool isSealed)
    {
        var s = await CaseAsync();
        var second = await ArrestAsync(s.SuspectId, "AR-26-CFA2", s.IncidentId);
        await NarrativeAsync(second, "Second arrest", "Arrested again at the depot.");
        await AddAsync(AttachmentOwnerTypes.Arrest, second, "Property sheet", 5_000);
        var naming = await Send(new StartCaseFilingCommand(s.CaseId, s.SuspectId, second, s.OfficeId, CaseFilings.InCustody, [new FilingChargeInput(s.ChargeId, 1)], null));
        var notNaming = await DraftWithoutArrestAsync(s);
        Assert.Equal(5, (await FilingAsync(s, notNaming)).DisclosableCount); // the two arrests themselves among them

        if (isSealed)
            await SealAsync(RestrictableRecordTypes.Arrest, second);
        else
            await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, second);

        ActWith(NoCustodian);
        // Whoever may not open it is refused the filing that names it, as before; one that names a sealed arrest went with it (3.3 B15 g).
        Assert.Equal(isSealed ? "Filing not found." : CaseFilingSupport.HiddenArrest, (await Assert.ThrowsAsync<InvalidOperationException>(() => FileAsync(naming))).Message);
        await SaysNothingAsync();
        ActWith(Holder);
        await SaysNothingAsync(); // nor is a custodian told beside it
        await FileAsync(notNaming);
        var packet = await PacketAsync(notNaming);
        Assert.EndsWith($"{Excepted}.", packet.Statement!.Text);
        Assert.All(new[] { "AR-26-CFA2", "depot", "Property sheet" }, theirs => Assert.DoesNotContain(theirs, packet.Serialize()));

        // The filing that names it says what a custodian may know it does not send.
        Assert.Equal(["1 narrative and 1 file of arrest AR-26-CFA2"], (await FilingAsync(s, naming)).NotSent);
        await FileAsync(naming);
        var named = await PacketAsync(naming);
        Assert.Contains("1 narrative and 1 file of arrest AR-26-CFA2 are not in this packet. Ask the records office.", named.Notices);
        Assert.EndsWith($"{Excepted}; 1 narrative and 1 file of arrest AR-26-CFA2.", named.Statement!.Text);
        Assert.All(new[] { "depot", "Property sheet" }, theirs => Assert.DoesNotContain(theirs, named.Serialize()));

        // A narrative that goes with the defendant's other arrest is not among what is left out.
        await using (var db = CreateDb())
        {
            var shared = await db.NarrativeLinks.Where(l => l.OwnerId == second).Select(l => l.NarrativeId).SingleAsync();
            db.NarrativeLinks.Add(new NarrativeLink(JurisdictionId, shared, NarrativeOwnerTypes.Arrest, s.ArrestId, UserA, 1));
            await db.SaveChangesAsync();
        }
        Assert.Equal(["1 file of arrest AR-26-CFA2"], (await FilingAsync(s, naming)).NotSent);

        async Task SaysNothingAsync()
        {
            var told = await FilingAsync(s, notNaming);
            Assert.Equal((2, 0), (told.DisclosableCount, told.NotSent.Count)); // the report's narrative and the first arrest
        }
    }

    [Fact]
    public async Task A_copy_leaves_out_what_is_on_an_arrest_its_reader_may_not_open_and_says_so()
    {
        var s = await CaseAsync();
        await NarrativeAsync(s.ArrestId, "Probable cause", "Told by the informant.");
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 5_000);
        var filingId = await DraftWithoutArrestAsync(s);
        await FileAsync(filingId);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, s.ArrestId, RestrictionCategories.Sensitive, "Informant."));

        ActAs(UserB, AgencyA);
        ActWith(Without(Permissions.RestrictedSensitive, Permissions.RecordRestrict));
        _audit.Clear();
        var copy = await DownloadAsync(filingId);
        Assert.Equal(["CASE-A1.jpg"], copy.Files.Keys);
        Assert.Equal(["Original report"], copy.Packet.Narratives.Select(n => n.Title));
        Assert.Contains("1 narrative and 1 file on a record that whoever made this copy cannot open are left out of it. "
            + "Somebody who can must make the copy the prosecutor is given.", copy.Packet.Notices);
        Assert.All(new[] { Number, "informant", "Booking" }, theirs => Assert.DoesNotContain(theirs, copy.Packet.Serialize() + Json(copy.Manifest)));
        Assert.Empty(Ids(Exported(), AuditSubjects.Arrest));
        // Nor does the disclosure's count beside what they may read say how much there is of it.
        Assert.Equal((2, 1), Assert.Single((await FilingAsync(s, filingId)).Disclosures.Select(d => (d.ItemCount, d.FileCount))));

        ActAs(UserA, AgencyA);
        ActWith(Holder);
        Assert.Equal(2, (await DownloadAsync(filingId)).Files.Count);
        Assert.Equal((5, 2), Assert.Single((await FilingAsync(s, filingId)).Disclosures.Select(d => (d.ItemCount, d.FileCount)))); // the arrest itself is one
    }

    [Fact]
    public async Task A_copy_does_not_say_the_number_of_an_arrest_its_reader_may_not_open_that_it_only_says_something_of()
    {
        var s = await CaseAsync();
        await OnAnotherReportAsync(s); // so its file stays behind, and the name in its narrative is replaced
        await NarrativeAsync(s.ArrestId, "Probable cause", "Told by Vera Hiddenvale.");
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 5_000);
        // Of a second arrest, whose number begins as the first one's, everybody may read all.
        var (other, involvement) = await ReportWithVictimAsync("Quietwater");
        await PseudonymOnAsync(involvement);
        var second = await ArrestAsync(s.SuspectId, $"{Number}-B", s.IncidentId, other);
        await NarrativeAsync(second, "Second arrest", "Told by Vera Quietwater.");
        var filingId = await DraftWithoutArrestAsync(s);
        await FileAsync(filingId);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, s.ArrestId, RestrictionCategories.Sensitive, "Informant."));
        const string file = "1 file of arrest", details = "the details of arrests";

        var sent = await PacketAsync(filingId);
        Assert.Contains($"{file} {Number}; {details} {Number}, {Number}-B marked [Withheld].", sent.Statement!.Text);
        Assert.Equal(s.ArrestId, Assert.Single(sent.LeftOut!).Id);

        ActAs(UserB, AgencyA);
        ActWith(Without(Permissions.RestrictedSensitive, Permissions.RecordRestrict));
        _audit.Clear();
        var copy = (await DownloadAsync(filingId)).Packet;
        Assert.Contains($"{file} [not shown]; {details} [not shown], {Number}-B marked [Withheld].", copy.Statement!.Text);
        Assert.Contains($"{file} [not shown] is not in this packet. Ask the records office.", copy.Notices);
        Assert.Null(copy.LeftOut);
        Assert.Contains("1 narrative on a record that whoever made this copy cannot open is left out of it. "
            + "Somebody who can must make the copy the prosecutor is given.", copy.Notices);
        Assert.DoesNotContain(Number, copy.Serialize().Replace($"{Number}-B", "", StringComparison.Ordinal));
        Assert.DoesNotContain(s.ArrestId.ToString(), copy.Serialize());
        Assert.Equal([second], Ids(Exported(), AuditSubjects.Arrest));
    }

    [Fact]
    public async Task What_the_checklist_marks_to_follow_is_not_certified_as_given()
    {
        var s = await CaseAsync();
        await using var db = CreateDb();
        var item = await db.PicklistItems.Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.FilingChecklistItem).OrderBy(p => p.SortOrder).FirstAsync();
        var filingId = await DraftAsync(s);
        await Send(new UpdateCaseFilingCommand(filingId, s.SuspectId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId, 1)], [new FilingChecklistInput(item.Value, CaseFilings.ChecklistPending)]));
        Assert.Equal([$"what the checklist marks to follow: {item.Label}"], (await FilingAsync(s, filingId)).NotSent);

        await FileAsync(filingId);

        var packet = await PacketAsync(filingId);
        Assert.Contains($"To follow: {item.Label}.", packet.Notices);
        Assert.EndsWith($"{Excepted}; what the checklist marks to follow: {item.Label}.", packet.Statement!.Text);
        // What is disclosed next can be that very item.
        Assert.Empty((await FilingAsync(s, filingId)).NotSent);
    }

    [Fact]
    public async Task What_was_sent_of_a_deleted_arrest_is_counted_for_whoever_may_see_deleted_arrests()
    {
        var s = await CaseAsync();
        await NarrativeAsync(s.ArrestId, "Probable cause", "Found with the pry bar.");
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        var filingId = await DraftWithoutArrestAsync(s);
        await FileAsync(filingId);
        await using (var db = CreateDb())
        {
            (await db.Arrests.SingleAsync(a => a.Id == s.ArrestId)).SoftDelete(UserA);
            await db.SaveChangesAsync();
        }

        // The count beside the disclosure and the copy it leads to agree.
        Assert.Equal((4, 1), await SentAsync()); // the arrest itself is one
        Assert.Single((await DownloadAsync(filingId)).Files);
        ActWith(Without(Permissions.ArrestDelete));
        Assert.Equal((1, 0), await SentAsync());
        Assert.Empty((await PacketAsync(filingId)).Attachments!);

        async Task<(int, int)> SentAsync() => Assert.Single((await FilingAsync(s, filingId)).Disclosures.Select(d => (d.ItemCount, d.FileCount)));
    }

    [Fact]
    public async Task A_copy_with_everything_but_an_arrests_number_says_so()
    {
        var s = await CaseAsync();
        await OnAnotherReportAsync(s);
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        var filingId = await DraftWithoutArrestAsync(s);
        await FileAsync(filingId);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, s.ArrestId, RestrictionCategories.Sensitive, "Informant."));
        Assert.DoesNotContain(FilingPacketRecords.NotShownNotice, (await PacketAsync(filingId)).Notices);

        ActAs(UserB, AgencyA);
        ActWith(Without(Permissions.RestrictedSensitive, Permissions.RecordRestrict));
        var copy = await PacketAsync(filingId);
        Assert.Contains(FilingPacketRecords.NotShownNotice, copy.Notices);
        Assert.DoesNotContain(Number, copy.Serialize());
    }

    [Fact]
    public async Task An_arrest_with_nothing_on_it_that_the_officer_cannot_read_is_excepted_as_the_list_would_have_it()
    {
        var s = await CaseAsync();
        var second = await ArrestAsync(s.SuspectId, "AR-26-CFA2", s.IncidentId);
        ActAs(UserB, AgencyA);
        ActWith(Without(Permissions.RestrictedSensitive, Permissions.RecordRestrict));
        var filingId = await DraftWithoutArrestAsync(s);
        Assert.Empty((await FilingAsync(s, filingId)).NotSent);
        Assert.Equal([Number, "AR-26-CFA2"], (await PacketAsync(filingId, null)).OtherRecords!.Select(r => r.Number));

        ActAs(UserA, AgencyA);
        ActWith(Holder);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, second, RestrictionCategories.Sensitive, "Informant."));
        ActAs(UserB, AgencyA);
        ActWith(Without(Permissions.RestrictedSensitive, Permissions.RecordRestrict));
        Assert.Equal(["a record that I cannot read, with its narratives and files"], (await FilingAsync(s, filingId)).NotSent);
        Assert.Equal([Number], (await PacketAsync(filingId, null)).OtherRecords!.Select(r => r.Number));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_packet_with_records_of_an_arrest_that_a_court_closed_since_is_no_longer_held(bool isSealed)
    {
        var s = await CaseAsync();
        await NarrativeAsync(s.ArrestId, "Probable cause", "Found with the pry bar.");
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 5_000);
        var filingId = await DraftWithoutArrestAsync(s);
        await FileAsync(filingId);
        if (isSealed)
            await SealAsync(RestrictableRecordTypes.Arrest, s.ArrestId);
        else
            await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, s.ArrestId);

        ActWith(NoCustodian);
        foreach (var refused in new[]
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => PacketAsync(filingId)),
            await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ExportFilingPacketBundleCommand(filingId, 1))),
        })
            Assert.Equal("The packet for that disclosure is no longer held.", refused.Message);
        Assert.Equal((2, 1), Assert.Single((await FilingAsync(s, filingId)).Disclosures.Select(d => (d.ItemCount, d.FileCount))));

        // Whoever may open the arrest may print what was sent.
        ActWith(Holder);
        Assert.Equal(["Original report", "Probable cause"], (await PacketAsync(filingId)).Narratives.Select(n => n.Title));
    }

    /// <summary>
    /// A packet carries the report's narratives and people to the prosecutor. Of a report a court sealed none is made, for the custodian of
    /// records neither: not a new one, not the one that went, not its files (3.3 B9).
    /// </summary>
    [Fact]
    public async Task No_packet_is_made_of_a_case_whose_report_a_court_sealed()
    {
        var s = await CaseAsync();
        var filingId = await DraftAsync(s);
        await FileAsync(filingId);
        Assert.NotNull(await PacketAsync(filingId));
        await SealAsync(RestrictableRecordTypes.Incident, s.IncidentId);

        ActWith(Holder);
        foreach (var packet in new Func<Task>[]
                 {
                     () => PacketAsync(filingId),
                     () => PacketAsync(filingId, null),
                     () => Send(new ExportFilingPacketBundleCommand(filingId, 1)),
                 })
            Assert.Equal(SealedMarking.OutwardCode, (await Assert.ThrowsAsync<DomainException>(packet)).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nor_is_one_that_only_names_an_arrest_a_court_closed_since(bool isNamedByTheFiling)
    {
        var s = await CaseAsync();
        if (!isNamedByTheFiling)
        {
            await OnAnotherReportAsync(s); // so its file stays behind
            await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        }
        var filingId = isNamedByTheFiling ? await DraftAsync(s) : await DraftWithoutArrestAsync(s);
        await FileAsync(filingId);
        await SealAsync(RestrictableRecordTypes.Arrest, s.ArrestId);

        var packet = await PacketAsync(filingId);
        Assert.Contains(Number, isNamedByTheFiling ? packet.Arrest!.ArrestNumber : packet.Statement!.Text);
        ActWith(NoCustodian);
        // A filing that names the sealed arrest went with it (3.3 B15 g); of another the packet is not held, as before.
        Assert.Equal(isNamedByTheFiling ? "Filing not found." : "The packet for that disclosure is no longer held.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => PacketAsync(filingId))).Message);
    }

    [Fact]
    public async Task Arrests_whose_numbers_come_to_the_same_file_name_have_their_record_numbers_in_it()
    {
        var s = await CaseAsync();
        await using var db = CreateDb();
        await db.Arrests.Where(a => a.Id == s.ArrestId).ExecuteUpdateAsync(a => a.SetProperty(x => x.ArrestNum, "26/001"));
        var second = await ArrestAsync(s.SuspectId, "26:001", s.IncidentId);
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        await AddAsync(AttachmentOwnerTypes.Arrest, second, "Booking sheet", 5_000);

        var zip = await DownloadAsync(await FileAsync(s));
        var numbers = await db.Arrests.OrderBy(a => a.RecordNumber).Select(a => a.RecordNumber).ToListAsync();
        Assert.Equal(numbers.Select(n => $"26_001-{n}-ARR-A1.jpg"), zip.Manifest.Select(r => r[1]).Order(StringComparer.Ordinal));
        Assert.Equal(2, zip.Files.Count);
    }

    [Fact]
    public async Task A_child_when_the_earliest_offense_of_any_arrest_sent_was_committed_is_a_child_on_the_packet()
    {
        var s = await CaseAsync();
        // Twenty now, and fourteen when the offense of the arrest the filing does not name was committed.
        var today = DateTime.UtcNow.Date;
        await using var db = CreateDb();
        await db.Names.Where(n => n.Id == s.SuspectId).ExecuteUpdateAsync(n => n.SetProperty(x => x.DateOfBirth, today.AddYears(-20)));
        var filingId = await DraftAsync(s);
        Assert.False((await PacketAsync(filingId, null)).Defendant.IsJuvenile);

        var second = await ArrestAsync(s.SuspectId, "AR-26-CFA2", s.IncidentId);
        db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, second, s.ChargeId, UserA, offenseDate: DateOnly.FromDateTime(today.AddYears(-6))));
        await db.SaveChangesAsync();
        Assert.True((await PacketAsync(filingId, null)).Defendant.IsJuvenile);
    }

    [Fact]
    public async Task Without_records_read_a_filing_says_nothing_of_the_arrests_files()
    {
        var s = await CaseAsync();
        await OnAnotherReportAsync(s);
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        var filingId = await DraftWithoutArrestAsync(s);
        Assert.Equal([$"1 file of arrest {Number}"], (await FilingAsync(s, filingId)).NotSent);

        ActWith(Without(Permissions.RecordsRead));
        Assert.Empty((await FilingAsync(s, filingId)).NotSent);
        ActWith(Holder);
        await Send(new DiscardCaseFilingCommand(filingId));
    }
}
