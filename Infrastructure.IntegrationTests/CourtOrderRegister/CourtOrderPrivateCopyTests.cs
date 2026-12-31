using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Warrants;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The copy of a sealed record for a person who is not a criminal justice agency (roadmap 1.20 PR 7c-2; decision D19 and amendment B12 (2) of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>): who may be named on it, what is withheld in its texts, and a custodian's review of every text.
/// </summary>
public sealed class CourtOrderPrivateCopyTests : CourtOrderSealHarness
{
    private const string Inspector = "Calloway Thistlewood, petitioner";

    /// <summary>The person whose record it is was fifteen.</summary>
    private static readonly DateTime Born = new(DateTime.UtcNow.Year - 15, 1, 4);

    private static DateTime Occurred => DateTime.UtcNow.Date.AddDays(-31).AddHours(18);

    public CourtOrderPrivateCopyTests() => AsCustodian();

    // ---- The scene ----

    /// <summary>A juvenile arrested on a report of the offense, whose texts say nothing of anybody.</summary>
    private async Task<Record> SceneAsync(string offense = "220")
    {
        var r = await ArrestAsync(born: Born);
        await OfAsync(r.IncidentId, offense);
        return r;
    }

    private async Task OfAsync(Guid incidentId, string offense, string description = "Entry through the back window.")
    {
        await PlantAsync("IncidentOffenses", ("IncidentId", incidentId), ("OffenseCode", offense));
        await using var db = CreateDb();
        await db.Incidents.Where(i => i.Id == incidentId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.OccurredOn, Occurred).SetProperty(i => i.Description, description));
    }

    private Task<long> TellArrestAsync(Guid arrestId, string content, string title = "Custody") =>
        Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, title, content));

    // ---- The order ----

    private async Task<Guid> OrderAsync(CourtOrderInspectionInput inspection, params (string Type, Guid Id)[] records)
    {
        var orderId = (await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasJuvenileInspection, Court, "JV-2026-0091", "Example", Today.AddDays(-10), null, SubjectName, null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail, Inspection: inspection))).Id;
        foreach (var (type, id) in records)
        {
            await SealAsync(type == CourtOrders.CaseRecord ? CourtOrders.IncidentRecord : type, type == CourtOrders.CaseRecord ? await ReportOfAsync(id) : id);
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Inspect));
        }
        return orderId;
    }

    private new Task<Guid> OrderAsync(params (string Type, Guid Id)[] records) =>
        OrderAsync(new CourtOrderInspectionInput(CourtOrderKinds.TexasNamedPerson, Inspector, "Personal review", Today.AddDays(30)), records);

    private async Task<Guid> ReportOfAsync(Guid caseId)
    {
        await using var db = CreateDb();
        return await db.Cases.IgnoreQueryFilters().Where(c => c.Id == caseId).Select(c => c.IncidentId).SingleAsync();
    }

    private Task<InspectionCopyReviewDto> ReviewAsync(Guid orderId) => Send(new GetInspectionCopyReviewQuery(orderId));

    private async Task SayAsync(Guid orderId, Guid nameId)
    {
        foreach (var line in (await ReviewAsync(orderId)).Lines)
            await Send(new NameInspectionLinePersonCommand(orderId, null, line.LineId, nameId));
    }

    /// <summary>An order on these records, all of them said to be this person's.</summary>
    private async Task<Guid> SaidAsync(Guid nameId, params (string Type, Guid Id)[] records)
    {
        var orderId = await OrderAsync(records);
        await SayAsync(orderId, nameId);
        return orderId;
    }

    private static DecideInspectionCopyTextCommand Answer(
        Guid orderId, InspectionCopyReviewDto review, InspectionCopyTextDto text, string decision, params CourtOrderTextSpan[] marks) =>
        new(orderId, review.ScopeVersion, review.PersonNameId!.Value, text.ItemId, text.Digest, text.DecisionVersion, decision, marks);

    /// <summary>Answers that every text which waits is printed whole, and gives the copy's texts as it prints them.</summary>
    private async Task<IReadOnlyList<InspectionCopyTextDto>> AllWholeAsync(Guid orderId)
    {
        var review = await ReviewAsync(orderId);
        Assert.Equal((null, null), (review.RefusalCode, review.Refusal));
        foreach (var text in review.Texts.Where(t => t.Decision is null))
            await Send(Answer(orderId, review, text, CourtOrderTexts.PrintWhole));
        return (await ReviewAsync(orderId)).Texts;
    }

    /// <summary>What the copy of the arrest prints of the one narrative on it, answered as printed whole.</summary>
    private async Task<string> PrintedAsync(Record r) =>
        (await AllWholeAsync(await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId)))).Single(t => t.Field == "Content").AsPrinted!;

    private static async Task<string> CodeAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    /// <summary>What the second half of the copy is made of, as the paper will read it.</summary>
    private async Task<CourtOrderPrivateCopy> CopyAsync(Guid orderId)
    {
        await using var db = CreateDb();
        var order = await CourtOrderRules.FindAsync(db, orderId, CancellationToken.None);
        var records = await CourtOrderPrivateCopyRecords.ReadAsync(db, db.Access, CourtOrderPrivateCopyPeople.LinesOf(order), TimeZoneInfo.Utc, CancellationToken.None);
        return await CourtOrderPrivateCopy.ReadAsync(db, order, records, await CourtOrderSettings.ReadAsync(db, AgencyA, CancellationToken.None), CancellationToken.None);
    }

    private async Task<IReadOnlyList<PrivateCopyPerson>> PeopleAsync(Record r) =>
        (await CopyAsync(await SaidAsync(r.NameId, (CourtOrders.IncidentRecord, r.IncidentId)))).People.On(r.IncidentId);

    private Task<Guid> AdultAsync(string last, string first, string? phone = null) => CreateNameAsync(last, first, new DateTime(1979, 9, 1), phone: phone);

    private Task<Guid> ChildAsync(string last, string first, string? phone = null) => CreateNameAsync(last, first, Born.AddDays(90), phone: phone);

    // ---- Whose record it is ----

    [Fact]
    public async Task Nothing_is_read_until_it_is_said_whose_record_it_is_and_only_somebody_on_it_can_be_said()
    {
        var r = await SceneAsync();
        var witness = await AdultAsync("Vexley", "Orson");
        await PutOnReportAsync(r.IncidentId, witness, "Witness");
        await TellArrestAsync(r.ArrestId, "Transported without incident.");
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));

        var before = await ReviewAsync(orderId);
        Assert.Equal((CourtOrders.InspectionPersonCode, null, 0), (before.RefusalCode, before.PersonNameId, before.Texts.Count));
        Assert.All(before.Lines, l => Assert.Equal((null, null), (l.PersonNameId, l.TextsWaiting)));
        // An arrest is of whoever was arrested, and a report can be of anybody on it.
        Assert.Equal([r.NameId], before.Lines[0].Choices.Select(p => p.NameId));
        Assert.Equal(new[] { r.NameId, witness }.Order(), before.Lines[1].Choices.Select(p => p.NameId).Order());
        Assert.All((await GetAsync(orderId)).Inspection!.CopyLines, l => Assert.Equal((false, null, false), (l.IsPersonSaid, l.TextsWaiting, l.IsReady)));

        Assert.Equal(CourtOrders.InspectionPersonCode,
            await CodeAsync(() => Send(new NameInspectionLinePersonCommand(orderId, null, before.Lines[0].LineId, witness))));

        // Two lines of two people: what is the one's own is another juvenile's to the other.
        await Send(new NameInspectionLinePersonCommand(orderId, before.Version, before.Lines[0].LineId, r.NameId));
        await Send(new NameInspectionLinePersonCommand(orderId, null, before.Lines[1].LineId, witness));
        var two = await ReviewAsync(orderId);
        Assert.Equal((CourtOrders.InspectionPersonCode, 0), (two.RefusalCode, two.Texts.Count));
        Assert.Contains("different people", two.Refusal, StringComparison.Ordinal);

        await Send(new NameInspectionLinePersonCommand(orderId, null, before.Lines[1].LineId, r.NameId));
        var said = await ReviewAsync(orderId);
        Assert.Equal((null, (Guid?)r.NameId), (said.RefusalCode, said.PersonNameId));
        Assert.Equal([2, 1], said.Lines.Select(l => l.TextsWaiting ?? -1));
        Assert.Equal([(true, 2, false), (true, 1, false)], (await GetAsync(orderId)).Inspection!.CopyLines.Select(l => (l.IsPersonSaid, l.TextsWaiting ?? -1, l.IsReady)));
        await AllWholeAsync(orderId);
        Assert.All((await GetAsync(orderId)).Inspection!.CopyLines, l => Assert.True(l.IsReady));
    }

    [Fact]
    public async Task The_paper_itself_is_refused_until_the_system_makes_it_though_everything_is_answered()
    {
        var r = await SceneAsync();
        var orderId = await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        await AllWholeAsync(orderId);
        await Send(new OpenCourtOrderInspectionCommand(orderId, Guid.Parse((await GetAsync(orderId)).ScopeVersion)));

        var line = (await GetAsync(orderId)).ScopeLines.Single().Id;
        Assert.Equal(PrintSealedRecordForInspectionHandler.PrivateCopyCode, await CodeAsync(() => Send(new PrintSealedRecordForInspectionCommand(orderId, line))));
    }

    [Fact]
    public async Task An_order_whose_copy_goes_to_a_criminal_justice_agency_or_that_is_closed_has_nothing_to_review()
    {
        var r = await SceneAsync();
        var orderId = await OrderAsync(
            new CourtOrderInspectionInput(CourtOrderKinds.TexasProsecutor, "Example County District Attorney", "Review", Today.AddDays(30)), (CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Equal(CourtOrders.InspectionCode, await CodeAsync(() => ReviewAsync(orderId)));
        Assert.Empty((await GetAsync(orderId)).Inspection!.CopyLines);

        // The court released the records to the petitioner later.
        await Send(new SetCourtOrderInspectionCommand(orderId, null,
            new CourtOrderInspectionInput(CourtOrderKinds.TexasProsecutor, "Example County District Attorney", "Review", Today.AddDays(30), Inspector)));
        await SayAsync(orderId, r.NameId);
        Assert.Equal(r.NameId, (await ReviewAsync(orderId)).PersonNameId);

        await Send(new CloseCourtOrderInspectionCommand(orderId, null, "The court took it back."));
        Assert.Equal("court-order.status", await CodeAsync(() => ReviewAsync(orderId)));
        Assert.Empty((await GetAsync(orderId)).Inspection!.CopyLines);
    }

    // ---- The texts of each kind of record ----

    [Fact]
    public async Task Each_kind_of_record_has_its_typed_texts_and_one_on_two_records_is_read_once()
    {
        var r = await SceneAsync();
        var place = await CreateLocationAsync("Juniper", "Austin");
        var citationId = await CitationAsync(r.NameId, "CT-26-7C2", r.IncidentNumber);
        await PlantAsync("CitationOffenseDetails", ("CitationId", citationId), ("OccurredAtText", "900 Larkspur Ln, Austin"), ("NarrativeOtherViolations", "No light on the bicycle."));
        var caseId = await OpenCaseAsync(r.IncidentId);
        await using (var db = CreateDb())
        {
            await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LocationId, place));
            await db.Incidents.Where(i => i.Id == r.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, place));
            await db.Cases.Where(c => c.Id == caseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.DispositionReason, "Nothing was left to do."));
        }
        await TellArrestAsync(r.ArrestId, "Transported without incident.");
        await TellAsync(r.IncidentId, "First report", "The window was open.");

        var orderId = await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citationId),
            (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));

        var texts = await AllWholeAsync(orderId);
        Assert.Equal(
            [
                ("Locations", "Address", "1 3", "100 Juniper, Austin"), ("Narratives", "Title", "1", "Custody"), ("Narratives", "Content", "1", "Transported without incident."),
                ("CitationOffenseDetails", "OccurredAtText", "2", "900 Larkspur Ln, Austin"),
                ("CitationOffenseDetails", "NarrativeOtherViolations", "2", "No light on the bicycle."), ("Citations", "Description", "2", "Speeding on Larkspur"),
                ("Incidents", "Description", "3 4", "Entry through the back window."), ("Narratives", "Title", "3", "First report"), ("Narratives", "Content", "3", "The window was open."),
                ("Cases", "DispositionReason", "4", "Nothing was left to do."),
            ],
            texts.Select(t => (t.Store, t.Field, string.Join(' ', t.Lines), t.AsPrinted!)));
        Assert.All(texts, t => Assert.Empty(t.Withheld));
    }

    // ---- Who is named, and who is not ----

    [Theory]
    [InlineData("Suspect")]
    [InlineData("Victim")]
    [InlineData("Witness")]
    [InlineData("ReportingParty")]
    [InlineData("Arrestee")]
    [InlineData("Involved")]
    public async Task Any_other_juvenile_is_left_out_whatever_they_are_on_the_report(string role)
    {
        var r = await SceneAsync();
        var child = await ChildAsync("Hollowbrook", "Wrenna", "5125550147");
        await Send(new SaveNameAliasCommand(child, null, null, "Tamsworth", "Birdie", null));
        await PutOnReportAsync(r.IncidentId, child, role);
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        await TellArrestAsync(r.ArrestId, $"Marlowe Quillfeather ran with Wrenna Hollowbrook, called Birdie Tamsworth (born {Born.AddDays(90):MM/dd/yyyy}, 512-555-0147).");

        var printed = await PrintedAsync(r);

        Assert.StartsWith("Marlowe Quillfeather ran with ", printed, StringComparison.Ordinal);
        Assert.All(new[] { "Wrenna", "Hollowbrook", "Birdie", "Tamsworth", $"{Born.AddDays(90):MM/dd/yyyy}", "0147", CourtOrderPrivateCopyPeople.VictimLabel },
            word => Assert.DoesNotContain(word, printed, StringComparison.Ordinal));
        Assert.Contains(CourtOrderTexts.Mark, printed, StringComparison.Ordinal);
        Assert.Equal([new PrivateCopyPerson("Suspect", "Quillfeather, Marlowe")], await PeopleAsync(r));
    }

    [Fact]
    public async Task Somebody_whose_age_nobody_recorded_is_left_out_and_an_adult_is_there_by_role_and_name_alone()
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, await CreateNameAsync("Ambervale", "Linnet"), "Witness");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson", "5125550162"), "Witness");
        await TellArrestAsync(r.ArrestId, "Linnet Ambervale called Orson Vexley, born 09/01/1979, at 512-555-0162.");

        Assert.Equal($"{CourtOrderTexts.Mark} called Orson Vexley, born {CourtOrderTexts.Mark}, at {CourtOrderTexts.Mark}.", await PrintedAsync(r));
        Assert.Equal([new PrivateCopyPerson("Witness", "Vexley, Orson")], await PeopleAsync(r));
    }

    [Fact]
    public async Task Somebody_known_only_from_the_linked_report_by_another_arrest_or_after_a_merge_is_withheld_too()
    {
        var r = await SceneAsync();
        var child = await ChildAsync("Hollowbrook", "Wrenna");
        await Send(new CreateArrestCommand(child, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-OTHER"));
        var retired = await ChildAsync("Fenwhistle", "Tobias");
        await PutOnReportAsync(r.IncidentId, retired, "Witness");
        await MergeAsync(await ChildAsync("Dunmorrow", "Toby"), retired);
        await TellArrestAsync(r.ArrestId, "Wrenna Hollowbrook and Tobias Fenwhistle, now Toby Dunmorrow, were let go. See AR-26-OTHER.");

        var printed = await PrintedAsync(r);

        Assert.All(new[] { "Wrenna", "Hollowbrook", "Tobias", "Fenwhistle", "Dunmorrow", "AR-26-OTHER" }, word => Assert.DoesNotContain(word, printed, StringComparison.Ordinal));
        Assert.EndsWith($"were let go. See {CourtOrderTexts.Mark}.", printed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Whoever_leads_to_a_child_is_left_out_with_them()
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, await ChildAsync("Hollowbrook", "Wrenna", "5125550147"), "Witness");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Hollowbrook", "Petra"), "Witness");          // the child's last name
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Larchmont", "Silas", "5125550147"), "Witness"); // the child's telephone number
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Larchmont", "Ottoline"), "Witness");         // whoever has that person's last name
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Ravensmoor", "Ines"), "ParentGuardian");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Witness");

        Assert.Equal([new PrivateCopyPerson("Witness", "Vexley, Orson")], await PeopleAsync(r));
    }

    [Fact]
    public async Task A_relative_only_named_on_the_custody_record_is_withheld_in_a_text()
    {
        var r = await SceneAsync();
        await PlantAsync("ArrestCustodies", ("ArrestId", r.ArrestId), ("ParentName", "Ravensmoor, Ines"), ("ReleasedToName", "Percival Dunmorrow"));
        await TellArrestAsync(r.ArrestId, "Ines Ravensmoor was told, and Percival Dunmorrow came for them.");

        Assert.Equal($"{CourtOrderTexts.Mark} was told, and {CourtOrderTexts.Mark} came for them.", await PrintedAsync(r));
    }

    [Theory]
    [InlineData("11A", "[Victim]")]     // rape
    [InlineData("64A", "[Victim]")]     // trafficking
    [InlineData("13C", "[Victim]")]     // intimidation, which stalking is reported under
    [InlineData("90C", "[Victim]")]     // disorderly conduct, which indecent exposure is reported under
    [InlineData("90Z", "[Victim]")]     // all other offenses
    [InlineData("13B", "[Victim]")]     // an assault that nobody said is no family violence
    [InlineData("220", "Odalys Harbinger")]
    [InlineData("23H", "Odalys Harbinger")]
    public async Task A_victim_of_an_offense_whose_victims_the_law_protects_is_a_victim_and_no_name(string offense, string shown)
    {
        var r = await SceneAsync(offense);
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Odalys"), "Victim");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Witness");
        await TellArrestAsync(r.ArrestId, "Odalys Harbinger spoke to Orson Vexley.");

        Assert.Equal($"{shown} spoke to Orson Vexley.", await PrintedAsync(r));
        var named = shown == "[Victim]" ? null : "Harbinger, Odalys";
        Assert.Equal([named], (await PeopleAsync(r)).Where(p => p.Role == "Victim").Select(p => p.Name));
    }

    [Fact]
    public async Task A_last_name_shared_with_a_victim_stays_only_in_the_name_of_somebody_whom_a_copy_lists()
    {
        var r = await SceneAsync("13B");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Odalys"), "Victim");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Petra"), "Suspect");
        await TellArrestAsync(r.ArrestId, "Petra Harbinger struck Odalys Harbinger there.");

        Assert.Equal($"Petra {CourtOrderTexts.Mark} struck [Victim] there.", await PrintedAsync(r));

        var both = await AllWholeAsync(await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId)));
        Assert.Equal("Petra Harbinger struck [Victim] there.", both.Single(t => t.Field == "Content").AsPrinted);
    }

    [Fact]
    public async Task An_assault_is_family_violence_until_somebody_says_it_is_not()
    {
        var r = await SceneAsync("13A");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Odalys"), "Victim");
        await TellArrestAsync(r.ArrestId, "Odalys Harbinger was struck.");
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == r.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.FamilyViolenceAnswer, FamilyViolenceAnswers.No));

        Assert.Equal("Odalys Harbinger was struck.", await PrintedAsync(r));
    }

    [Fact]
    public async Task A_pseudonym_stands_for_the_true_name_whatever_the_custodian_sees()
    {
        var r = await SceneAsync("11A");
        var entry = await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Odalys"), "Victim");
        await Send(new RecordVictimPseudonymCommand(entry, "Jordan Pine", VictimPseudonyms.SexOffense, null, Today.AddDays(-20)));
        await TellArrestAsync(r.ArrestId, "Odalys Harbinger spoke first.");

        Assert.Equal("[Jordan Pine] spoke first.", await PrintedAsync(r));
        Assert.Equal(["Jordan Pine"], (await PeopleAsync(r)).Where(p => p.Role == "Victim").Select(p => p.Name));

        // Whoever is kept from the true name reads nothing for the copy, and is not told why.
        var orderId = (await Send(new GetCourtOrdersQuery())).Items[0].Id;
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsPseudonym])));
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => ReviewAsync(orderId));
        Assert.DoesNotContain("pseudonym", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task No_copy_is_made_in_the_name_of_somebody_who_has_a_pseudonym_themselves()
    {
        var r = await SceneAsync("11A");
        var entry = await PutOnReportAsync(r.IncidentId, r.NameId, "Victim");
        await Send(new RecordVictimPseudonymCommand(entry, "Jordan Pine", VictimPseudonyms.SexOffense, null, Today.AddDays(-20)));
        var orderId = await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));

        var review = await ReviewAsync(orderId);
        Assert.Equal((CourtOrders.InspectionProtectedCode, 0), (review.RefusalCode, review.Texts.Count));
        Assert.Equal([(true, null)], (await GetAsync(orderId)).Inspection!.CopyLines.Select(l => (l.IsPersonSaid, l.TextsWaiting)));
    }

    public enum Closed
    {
        SealedArrest,
        HeldArrest,
        NondisclosedReport,
        SealedElsewhere,
    }

    [Theory]
    [InlineData(Closed.SealedArrest)]
    [InlineData(Closed.HeldArrest)]
    [InlineData(Closed.NondisclosedReport)]
    [InlineData(Closed.SealedElsewhere)]
    public async Task Whoever_another_order_hides_is_left_out(Closed closed)
    {
        var r = await SceneAsync();
        var other = await AdultAsync("Vexley", "Orson");
        await PutOnReportAsync(r.IncidentId, other, "Suspect");
        await Send(new CreateArrestCommand(other, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-OTHER"));
        await TellArrestAsync(r.ArrestId, "Orson Vexley was there.");
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.NameId == other).Select(a => a.Id).SingleAsync();
        switch (closed)
        {
            case Closed.SealedArrest: await SealAsync(CourtOrders.ArrestRecord, arrestId); break;
            case Closed.HeldArrest: await HoldForCourtOrderAsync(CourtOrders.ArrestRecord, arrestId); break;
            case Closed.NondisclosedReport: await RestrictFromPublicAsync(CourtOrders.IncidentRecord, r.IncidentId, other); break;
            case Closed.SealedElsewhere: // the last record that named them was sealed, and is gone
                await using (var db = CreateDb())
                {
                    db.Add(RestrictedRecord.NameStillClosed(other, JurisdictionId, AgencyA, RecordRestrictions.Sealed, DateTime.UtcNow));
                    await db.SaveChangesAsync();
                }
                break;
        }

        Assert.Equal($"{CourtOrderTexts.Mark} was there.", await PrintedAsync(r));
        Assert.Empty(await PeopleAsync(r));
    }

    [Fact]
    public async Task A_report_under_an_order_of_nondisclosure_that_no_longer_says_of_whom_has_no_copy()
    {
        var r = await SceneAsync();
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, r.IncidentId, r.NameId);
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync($"UPDATE \"CourtOrderScopeLines\" SET \"PersonNameId\" = NULL WHERE \"RecordId\" = {r.IncidentId}");

        var review = await ReviewAsync(await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId)));
        Assert.Equal((CourtOrders.InspectionProtectedCode, 0), (review.RefusalCode, review.Texts.Count));
    }

    // ---- Whom nothing but one of the records names, or names as they were ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_estimate_of_age_counts_from_the_day_it_was_made(bool seenEarlier)
    {
        var r = await SceneAsync();
        var witness = await CreateNameAsync("Ambervale", "Linnet");
        await PutOnReportAsync(r.IncidentId, witness, "Witness");
        await using (var db = CreateDb())
            await db.NameInvolvements.Where(x => x.NameId == witness)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.EstimatedAgeLow, 19).SetProperty(x => x.EstimatedAgeHigh, 25));
        if (seenEarlier)
        {
            // They looked nineteen at the least this year, so nobody knows that they were of age four years ago.
            var citation = await CitationAsync(witness, "CT-22-7C2", r.IncidentNumber);
            await using var db = CreateDb();
            await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(s => s.SetProperty(c => c.IssueDate, DateTime.UtcNow.Date.AddYears(-4)));
        }
        await TellArrestAsync(r.ArrestId, "Linnet Ambervale saw it.");

        Assert.Equal(seenEarlier ? $"{CourtOrderTexts.Mark} saw it." : "Linnet Ambervale saw it.", await PrintedAsync(r));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Whoever_an_entry_was_made_of_is_withheld_after_it_was_moved_to_the_person_themselves(bool sourceIsKnown)
    {
        var r = await SceneAsync();
        var child = await ChildAsync("Hollowbrook", "Wrenna", "5125550147");
        await PutOnReportAsync(r.IncidentId, child, "Suspect");
        await using (var db = CreateDb())
        {
            await db.NameInvolvements.Where(x => x.NameId == child).ExecuteUpdateAsync(s => s.SetProperty(x => x.NameId, r.NameId));
            if (!sourceIsKnown)
                await db.Database.ExecuteSqlAsync($"UPDATE \"NameInvolvements\" SET \"Snapshot_SourceNameRecordNumber\" = 0");
        }
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Hollowbrook", "Petra"), "Witness"); // leads to them
        await TellArrestAsync(r.ArrestId, $"Marlowe Quillfeather ran with Wrenna Hollowbrook, 512-555-0147, and Petra Hollowbrook too.");

        Assert.Equal($"Marlowe Quillfeather ran with {CourtOrderTexts.Mark}, {CourtOrderTexts.Mark}, and {CourtOrderTexts.Mark} too.", await PrintedAsync(r));
        Assert.Equal([new PrivateCopyPerson("Suspect", "Quillfeather, Marlowe")], await PeopleAsync(r));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Somebody_whom_a_citation_names_without_a_name_record_is_withheld_and_so_is_whoever_leads_to_them(bool adultAndSealed)
    {
        var r = await SceneAsync();
        var typed = adultAndSealed ? await AdultAsync("Hollowbrook", "Wrenna") : await ChildAsync("Hollowbrook", "Wrenna");
        var citation = await CitationAsync(typed, "CT-26-7C2", r.IncidentNumber);
        await using (var db = CreateDb())
        {
            await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(s => s.SetProperty(c => c.DefendantNameId, (Guid?)null));
            await db.CitationNameSnapshots.Where(c => c.CitationId == citation).ExecuteUpdateAsync(s => s.SetProperty(c => c.SourceNameId, (Guid?)null));
        }
        if (adultAndSealed)
            await SealAsync(CourtOrders.CitationRecord, citation);
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Hollowbrook", "Petra"), "Witness");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Witness");
        await TellArrestAsync(r.ArrestId, "Wrenna Hollowbrook was cited; Petra Hollowbrook and Orson Vexley saw it.");

        Assert.Equal($"{CourtOrderTexts.Mark} was cited; {CourtOrderTexts.Mark} and Orson Vexley saw it.", await PrintedAsync(r));
        Assert.Equal([new PrivateCopyPerson("Witness", "Vexley, Orson")], await PeopleAsync(r));
    }

    [Theory]
    [InlineData("DriverNameId")]
    [InlineData("OwnerNameId")]
    public async Task A_juvenile_who_is_on_the_report_only_as_a_vehicles_driver_or_owner_is_withheld(string by)
    {
        var r = await SceneAsync();
        await PlantAsync("VehicleInvolvements", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), (by, await ChildAsync("Hollowbrook", "Wrenna")));
        await PlantAsync("VehicleInvolvements", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), (by, await AdultAsync("Vexley", "Orson")));
        await TellArrestAsync(r.ArrestId, "Wrenna Hollowbrook was at the wheel, and Orson Vexley came for the car.");

        Assert.Equal($"{CourtOrderTexts.Mark} was at the wheel, and Orson Vexley came for the car.", await PrintedAsync(r));
        Assert.Empty(await PeopleAsync(r));
    }

    [Fact]
    public async Task Whom_a_protection_order_or_a_warrant_of_these_records_names_is_withheld_with_where_they_can_be_found()
    {
        var r = await SceneAsync();
        var order = await PlantAsync("ProtectionOrders", ("RecordNumber", 90417L), ("CourtCaseNumber", "MAG-2026-0177"), ("ArrestId", r.ArrestId));
        var child = await PlantAsync("ProtectionOrderParties", ("ProtectionOrderId", order), ("Role", ProtectionOrderPartyRole.Protected),
            ("NameId", await ChildAsync("Hollowbrook", "Wrenna")));
        await PlantAsync("ProtectionOrderProtectedContacts", ("ProtectionOrderId", order), ("PartyId", child), ("Street", "417 Larkspur Ln"), ("Phone", "5125550147"),
            ("ChildCareOrSchool", "Thornbury Day School"));
        // An adult whom the order protects is a victim, whatever the report has them as.
        var adult = await AdultAsync("Harbinger", "Odalys");
        await PlantAsync("ProtectionOrderParties", ("ProtectionOrderId", order), ("Role", ProtectionOrderPartyRole.Protected), ("NameId", adult));
        await PutOnReportAsync(r.IncidentId, adult, "Witness");
        // Of age by their name record, and a juvenile by the warrant.
        var wanted = await AdultAsync("Dunmorrow", "Percival");
        await PutOnReportAsync(r.IncidentId, wanted, "Witness");
        await PlantAsync("Warrants", ("RecordNumber", 90418L), ("WarrantNumber", "MC-771204"), ("IncidentId", r.IncidentId), ("SubjectNameId", wanted),
            ("SubjectNameAsOnWarrant", "DUNMORROW, PERCY"), ("SubjectIsJuvenile", true));
        await TellArrestAsync(r.ArrestId, "Wrenna Hollowbrook of 417 Larkspur Ln, 512-555-0147, was at Thornbury Day School then; Odalys Harbinger has order MAG-2026-0177; "
            + "Percy Dunmorrow is wanted on MC-771204 too.");

        const string mark = CourtOrderTexts.Mark;
        Assert.Equal($"{mark} of {mark}, {mark}, was at {mark} then; [Victim] has order {mark}; {mark} is wanted on {mark} too.", await PrintedAsync(r));
        Assert.Empty(await PeopleAsync(r));
    }

    [Fact]
    public async Task A_warrant_that_an_arrest_served_is_withheld_though_it_names_none_of_these_records()
    {
        var r = await SceneAsync();
        var warrant = await PlantAsync("Warrants", ("RecordNumber", 90501L), ("WarrantNumber", "MC-880331"), ("CourtCaseNumber", "MAG-2026-0512"), ("SubjectNameId", r.NameId));
        await PlantAsync("WarrantServices", ("WarrantId", warrant), ("Method", WarrantServiceMethod.Arrested), ("ArrestId", r.ArrestId));
        await TellArrestAsync(r.ArrestId, "Held on warrant MC-880331, cause MAG-2026-0512, record 90501.");

        const string mark = CourtOrderTexts.Mark;
        Assert.Equal($"Held on warrant {mark}, cause {mark}, record {mark}.", await PrintedAsync(r));
    }

    [Theory]
    [InlineData("Ines Ravensmoor Jr.")]
    [InlineData("Ravensmoor Sr, Ines")]
    [InlineData("Ines Ravensmoor Lopez")]
    [InlineData("Ines Ravensmoor (mother)")]
    [InlineData("Grandma (Ines Ravensmoor)")]
    public async Task The_family_of_a_relative_is_left_out_whatever_is_typed_beside_their_last_name(string typed)
    {
        var r = await SceneAsync();
        await PlantAsync("ArrestCustodies", ("ArrestId", r.ArrestId), ("ParentName", typed));
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Ravensmoor", "Odalys"), "Witness");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Witness");

        Assert.Equal([new PrivateCopyPerson("Witness", "Vexley, Orson")], await PeopleAsync(r));
    }

    [Theory]
    [InlineData("11A", "[Victim]")]
    [InlineData("220", "Odalys Harbinger")]
    public async Task Where_nobody_at_all_is_recorded_as_the_victim_anybody_but_a_suspect_can_be_the_victim(string offense, string shown)
    {
        var r = await SceneAsync(offense);
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Odalys"), "ReportingParty");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Suspect");
        await TellArrestAsync(r.ArrestId, "Odalys Harbinger spoke of Orson Vexley.");

        Assert.Equal($"{shown} spoke of Orson Vexley.", await PrintedAsync(r));
    }

    [Theory]
    [InlineData("11A", "[Victim]")]
    [InlineData("220", "Odalys Harbinger")]
    public async Task Where_the_crime_report_has_a_victim_whom_it_ties_to_nobody_anybody_but_a_suspect_can_be_the_victim(string offense, string shown)
    {
        var r = await SceneAsync(offense);
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Odalys"), "Witness");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Suspect");
        await PlantAsync("IncidentVictims", ("IncidentId", r.IncidentId), ("SequenceNumber", 1), ("VictimType", "I"));
        await TellArrestAsync(r.ArrestId, "Odalys Harbinger spoke of Orson Vexley.");

        Assert.Equal($"{shown} spoke of Orson Vexley.", await PrintedAsync(r));
    }

    /// <summary>Another arrest on the report, of an adult by every date of birth there is.</summary>
    private async Task<(Guid ArrestId, Guid NameId)> AlsoArrestedAsync(Record r, string last, string first)
    {
        var name = await AdultAsync(last, first);
        var number = await Send(new CreateArrestCommand(name, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-OTHER"));
        await using var db = CreateDb();
        return (await db.Arrests.Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync(), name);
    }

    [Theory]
    [InlineData("15", CourtOrderTexts.Mark)]
    [InlineData("19", "Wrenna Hollowbrook")]
    public async Task The_age_entered_for_the_crime_report_of_another_arrest_or_a_citation_makes_a_juvenile(string age, string shown)
    {
        var r = await SceneAsync();
        var (other, _) = await AlsoArrestedAsync(r, "Hollowbrook", "Wrenna");
        var cited = await CitationAsync(await AdultAsync("Dunmorrow", "Percival"), "CT-26-7C2", r.IncidentNumber);
        await using (var db = CreateDb())
        {
            await db.Arrests.Where(a => a.Id == other).ExecuteUpdateAsync(s => s.SetProperty(a => a.NibrsAge, age));
            await db.Citations.Where(c => c.Id == cited).ExecuteUpdateAsync(s => s.SetProperty(c => c.NibrsAge, age));
        }
        await TellArrestAsync(r.ArrestId, "Wrenna Hollowbrook ran, and Percival Dunmorrow stayed.");

        Assert.Equal(shown == CourtOrderTexts.Mark ? $"{shown} ran, and {shown} stayed." : $"{shown} ran, and Percival Dunmorrow stayed.", await PrintedAsync(r));
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Driver")]
    [InlineData("Arrest")]
    [InlineData("Contact")]
    [InlineData("Evidence")]
    public async Task An_unnamed_victim_can_be_whoever_a_record_beside_the_report_names_and_no_suspect_of_it(string by)
    {
        var r = await SceneAsync("11A");
        await PlantAsync("IncidentVictims", ("IncidentId", r.IncidentId), ("SequenceNumber", 1), ("VictimType", "I"));
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Suspect");
        await AlsoArrestedAsync(r, "Dunmorrow", "Percival");
        await NameBesideAsync(r, by, await AdultAsync("Harbinger", "Odalys"));
        await TellArrestAsync(r.ArrestId, "Odalys Harbinger spoke of Orson Vexley and Percival Dunmorrow.");

        Assert.Equal("[Victim] spoke of Orson Vexley and Percival Dunmorrow.", await PrintedAsync(r));
    }

    private async Task NameBesideAsync(Record r, string by, Guid nameId)
    {
        const string incident = InvolvementOwnerTypes.Incident;
        switch (by)
        {
            case "Owner":
                await PlantAsync("PropertyInvolvements", ("OwnerType", incident), ("OwnerId", r.IncidentId), ("OwnerNameId", nameId));
                break;
            case "Driver":
                await PlantAsync("VehicleInvolvements", ("OwnerType", incident), ("OwnerId", r.IncidentId), ("DriverNameId", nameId));
                break;
            case "Arrest":
                await Send(new LinkNameInvolvementCommand(
                    InvolvementOwnerTypes.Arrest, r.ArrestId, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
                break;
            case "Contact":
                var contact = await PlantAsync("FieldContacts", ("RecordNumber", 70417L), ("ContactedAtUtc", Occurred));
                await PlantAsync("FieldContactLinks", ("FieldContactId", contact), ("RecordType", InvolvementOwnerTypes.Arrest), ("RecordId", r.ArrestId));
                await PlantAsync("FieldContactPersons", ("FieldContactId", contact), ("NameId", nameId));
                break;
            default:
                await ReturnAsync(r, nameId, "E-26-551", 90771);
                break;
        }
    }

    /// <summary>A piece of evidence of the report that is to go back to somebody.</summary>
    private async Task<Guid> ReturnAsync(Record r, Guid nameId, string tag, long request)
    {
        var item = await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), ("TagNumber", tag));
        var planted = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", request), ("RecipientNameId", nameId));
        await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", planted), ("EvidenceItemId", item));
        await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", planted), ("Version", 1), ("RecipientNameId", nameId), ("OrderNumber", "CV-2026-3301"));
        return item;
    }

    [Theory]
    [InlineData("Involved")]
    [InlineData("Society")]
    public async Task Somebody_who_is_not_said_to_be_the_victim_does_not_stand_in_for_one_whom_nobody_recorded(string recorded)
    {
        var r = await SceneAsync("11A");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Odalys"), "ReportingParty");
        if (recorded == "Society")
            await PlantAsync("IncidentVictims", ("IncidentId", r.IncidentId), ("SequenceNumber", 1), ("VictimType", "S"));
        else
            await PutOnReportAsync(r.IncidentId, await AdultAsync("Dunmorrow", "Percival"), recorded);
        await TellArrestAsync(r.ArrestId, "Odalys Harbinger called.");

        Assert.Equal("[Victim] called.", await PrintedAsync(r));
    }

    [Theory]
    [InlineData("EntryTakenOff")]
    [InlineData("ArrestDeleted")]
    [InlineData("LinkRemoved")]
    [InlineData("FilingDiscarded")]
    public async Task Only_what_stands_now_makes_somebody_a_suspect_and_so_no_victim(string mistake)
    {
        var r = await SceneAsync("11A");
        await PlantAsync("IncidentVictims", ("IncidentId", r.IncidentId), ("SequenceNumber", 1), ("VictimType", "I"));
        var name = await AdultAsync("Harbinger", "Odalys");
        await NameBesideAsync(r, "Owner", name);
        switch (mistake)
        {
            case "EntryTakenOff":
                var entry = await PutOnReportAsync(r.IncidentId, name, "Suspect");
                await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, entry));
                break;
            case "ArrestDeleted":
                await PlantAsync("Arrests", ("NameId", name), ("PrimaryIncidentId", r.IncidentId), ("ArrestedAt", Occurred), ("IsDeleted", true));
                break;
            case "LinkRemoved":
                var arrest = await PlantAsync("Arrests", ("NameId", name), ("PrimaryIncidentId", r.IncidentId), ("ArrestedAt", Occurred));
                await PlantAsync("IncidentArrestLinks", ("IncidentId", r.IncidentId), ("ArrestId", arrest), ("IsDeleted", true));
                break;
            default:
                await PlantAsync("CaseFilings", ("IncidentId", r.IncidentId), ("DefendantNameId", name), ("DiscardedAtUtc", Occurred));
                break;
        }
        await TellArrestAsync(r.ArrestId, "Odalys Harbinger spoke.");

        Assert.Equal("[Victim] spoke.", await PrintedAsync(r));
    }

    [Fact]
    public async Task The_victim_of_an_arrest_on_no_report_is_anybody_on_it_where_none_is_recorded()
    {
        var r = await SceneAsync();
        var number = await Send(new CreateArrestCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-20).AddHours(11), [], "AR-26-SOLO"));
        Guid alone;
        await using (var db = CreateDb())
            alone = await db.Arrests.Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, alone, await AdultAsync("Harbinger", "Odalys"),
            await RoleAsync(PicklistTypes.NameInvolvementRole, "ReportingParty")));
        await TellArrestAsync(alone, "Odalys Harbinger called.");

        Assert.Equal("[Victim] called.",
            (await AllWholeAsync(await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, alone)))).Single(t => t.Field == "Content").AsPrinted);
    }

    [Theory]
    [InlineData("13B", "[Victim]")]         // an assault that nobody said is no family violence
    [InlineData("90Z", "Odalys Harbinger")] // says nothing, as a traffic offense without a code
    [InlineData("", "Odalys Harbinger")]
    public async Task A_citation_whose_charge_says_so_by_itself_protects_the_victim_of_its_report(string offense, string shown)
    {
        var r = await SceneAsync("35A");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Odalys"), "Victim");
        var citation = await CitationAsync(r.NameId, "CT-26-7C2", r.IncidentNumber);
        await PlantAsync("CitationChargeLinks", ("CitationId", citation), ("ChargeId", await PlantAsync("Charges", ("UcrCode", offense))));
        await TellArrestAsync(r.ArrestId, "Odalys Harbinger called.");

        Assert.Equal($"{shown} called.", await PrintedAsync(r));
    }

    [Fact]
    public async Task The_offense_entered_for_the_crime_report_of_an_arrest_counts_as_one_it_was_for()
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Odalys"), "Victim");
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.NibrsArrestOffenseCode, "11A"));
        await TellArrestAsync(r.ArrestId, "Odalys Harbinger called.");

        Assert.Equal("[Victim] called.", await PrintedAsync(r));
    }

    [Fact]
    public async Task Whom_evidence_went_back_to_and_who_took_it_for_them_is_judged_like_anybody_on_the_report()
    {
        var r = await SceneAsync();
        var item = await ReturnAsync(r, await ChildAsync("Hollowbrook", "Wrenna"), "E-26-551", 90771);
        await ReturnAsync(r, await AdultAsync("Vexley", "Orson"), "E-26-552", 90772);
        await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("ReceivedByName", "Ines Ravensmoor (aunt)"), ("ExternalReference", "LAB-26-0093"));
        await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), ("OrderNumber", "CR-2026-8812"));
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Ravensmoor", "Odalys"), "Witness"); // leads to whoever took it
        await TellArrestAsync(r.ArrestId, "Bicycle E-26-551 went back to Wrenna Hollowbrook, by Ines Ravensmoor, her aunt; the phone to Orson Vexley. "
            + "Request 90771, order CV-2026-3301, lab LAB-26-0093, held in CR-2026-8812.");

        const string mark = CourtOrderTexts.Mark;
        Assert.Equal($"Bicycle {mark} went back to {mark}, by {mark}, her aunt; the phone to Orson Vexley. Request {mark}, order {mark}, lab {mark}, held in {mark}.",
            await PrintedAsync(r));
        Assert.Empty(await PeopleAsync(r));
    }

    [Fact]
    public async Task Whose_a_vehicle_is_said_to_be_because_of_the_report_and_whom_a_warrant_was_entered_on_first_are_judged_too()
    {
        var r = await SceneAsync();
        var vehicle = await PlantAsync("Vehicles", ("RecordNumber", 50417L));
        foreach (var owner in new[] { await ChildAsync("Hollowbrook", "Wrenna"), await AdultAsync("Vexley", "Orson") })
            await PlantAsync("VehiclePersonLinks", ("VehicleId", vehicle), ("NameId", owner), ("SourceOwnerType", InvolvementOwnerTypes.Incident), ("SourceOwnerId", r.IncidentId));
        var warrant = await PlantAsync("Warrants", ("RecordNumber", 90501L), ("WarrantNumber", "MC-880331"), ("IncidentId", r.IncidentId), ("SubjectNameId", r.NameId));
        await PlantAsync("WarrantSubjectRelinks", ("WarrantId", warrant), ("FromNameId", await AdultAsync("Dunmorrow", "Percival")), ("ToNameId", r.NameId));
        await TellArrestAsync(r.ArrestId, "The car is Wrenna Hollowbrook's and Orson Vexley's. The warrant named Percival Dunmorrow first.");

        Assert.Equal($"The car is {CourtOrderTexts.Mark}'s and Orson Vexley's. The warrant named {CourtOrderTexts.Mark} first.", await PrintedAsync(r));
    }

    [Theory]
    [InlineData("Đặng", "Linh Dang")]
    [InlineData("Dang", "Linh Đặng")]
    [InlineData("Sørensen", "Linh Sorensen")]
    [InlineData("O'Hollow", "Linh OHollow")]
    [InlineData("O'Hollow", "Linh O Hollow")]
    [InlineData("McHollow", "Linh Mc Hollow")]
    [InlineData("Mc Hollow", "Linh McHollow")]
    [InlineData("De La Holl", "Linh Delaholl")]
    [InlineData("Lee Garza", "Linh Lee")]
    [InlineData("DeHollow", "Linh De Hollow")]
    [InlineData("VanHollow", "Linh Van Hollow")]
    [InlineData("Delaholl", "Linh De La Holl")]
    [InlineData("Machollow", "Linh Mac Hollow")]
    [InlineData("HollowTree", "Linh Hollow-Tree")]
    [InlineData("OHollow", "Linh O'Hollow")]
    public async Task A_last_name_is_found_however_it_is_joined_or_struck(string last, string written)
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, await ChildAsync(last, "Linh"), "Witness");
        await TellArrestAsync(r.ArrestId, $"{written} saw it.");

        Assert.Equal($"{CourtOrderTexts.Mark} saw it.", await PrintedAsync(r));
    }

    [Fact]
    public async Task A_last_name_typed_apart_is_found_by_itself_and_no_part_of_it_is()
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, await ChildAsync("DeHollow", "Linh"), "Witness");
        await TellArrestAsync(r.ArrestId, "De Hollow and De-Hollow ran from de Ville to Hollow Road.");

        const string mark = CourtOrderTexts.Mark;
        Assert.Equal($"{mark} and {mark} ran from de Ville to Hollow Road.", await PrintedAsync(r));
    }

    [Theory]
    [InlineData("Ines Parent")]
    [InlineData("Parent, Ines")]
    public async Task A_surname_that_is_also_a_word_for_a_relative_is_the_familys(string typed)
    {
        var r = await SceneAsync();
        await PlantAsync("ArrestCustodies", ("ArrestId", r.ArrestId), ("ParentName", typed));
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Parent", "Odalys"), "Witness");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Witness");

        Assert.Equal([new PrivateCopyPerson("Witness", "Vexley, Orson")], await PeopleAsync(r));
    }

    [Fact]
    public async Task The_jails_booking_number_a_seal_and_a_recordings_id_are_withheld()
    {
        var r = await SceneAsync();
        await PlantAsync("InterfaceOutsideReferences", ("RecordType", RestrictableRecordTypes.Arrest), ("RecordId", r.ArrestId),
            ("Kind", InterfaceReferenceKind.BookingNumber), ("Value", "JL-88231"));
        var item = await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), ("TagNumber", "E-26-551"), ("SealNumber", "SL-40087"));
        await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("OldSealNumber", "SL-39001"));
        await PlantAsync("DigitalEvidenceReferences", ("IncidentId", r.IncidentId), ("ExternalId", "BWC-90442"));
        await TellArrestAsync(r.ArrestId, "Booked JL-88231, seal SL-40087 over SL-39001, video BWC-90442.");

        const string mark = CourtOrderTexts.Mark;
        Assert.Equal($"Booked {mark}, seal {mark} over {mark}, video {mark}.", await PrintedAsync(r));
    }

    [Fact]
    public async Task Words_typed_where_a_number_goes_stay_in_a_text()
    {
        var r = await SceneAsync();
        var warrant = await PlantAsync("Warrants", ("RecordNumber", 90501L), ("SubjectNameId", r.NameId), ("IncidentId", r.IncidentId));
        await PlantAsync("WarrantLocates", ("WarrantId", warrant), ("HoldingReference", "None"));
        var citation = await CitationAsync(r.NameId, "CT-26-7C2", r.IncidentNumber);
        await PlantAsync("CitationTexasDetails", ("CitationId", citation), ("DocketNumber", "Pending"));
        await PlantAsync("CitationOffenseDetails", ("CitationId", citation), ("ReceiptNumber", "Cash"));
        await TellArrestAsync(r.ArrestId, "None of the cash is pending.");

        Assert.Equal("None of the cash is pending.", await PrintedAsync(r));
    }

    [Theory]
    [InlineData("O'Hollow", "OHollow")]
    [InlineData("McHollow", "Mc Hollow")]
    [InlineData("Delaholl", "De La Holl")]
    [InlineData("Đặng", "Dang")]
    public async Task A_family_is_one_however_its_name_is_joined_or_struck(string child, string adult)
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, await ChildAsync(child, "Wrenna"), "Witness");
        await PutOnReportAsync(r.IncidentId, await AdultAsync(adult, "Petra"), "Witness");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("De La Vexley", "Orson"), "Witness"); // no family by "De La"

        Assert.Equal([new PrivateCopyPerson("Witness", "De La Vexley, Orson")], await PeopleAsync(r));
    }

    [Fact]
    public async Task Words_that_name_nobody_stay_in_a_text()
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, await CreateNameAsync("Unknown", "Suspect"), "Suspect");
        await PutOnReportAsync(r.IncidentId, await CreateNameAsync("Child", "Julia"), "Witness"); // somebody, of unknown age
        await PlantAsync("ArrestCustodies", ("ArrestId", r.ArrestId), ("ParentName", "Ines Ravensmoor (mother)"));
        await TellArrestAsync(r.ArrestId, "The suspect ran, his age is unknown. The mother, Ms. Ravensmoor, met Julia Child.");

        Assert.Equal($"The suspect ran, his age is unknown. The mother, Ms. {CourtOrderTexts.Mark}, met {CourtOrderTexts.Mark}", await PrintedAsync(r));
    }

    [Fact]
    public async Task What_an_entry_gave_of_somebody_on_file_is_theirs_before_anybody_accepts_it()
    {
        var r = await SceneAsync();
        var other = await AdultAsync("Hollowbrook", "Wrenna");
        await PutOnReportAsync(r.IncidentId, other, "Witness");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Witness");
        await using (var db = CreateDb())
        {
            db.NameProposedUpdates.Add(NameProposedUpdate.FromAutoLink(JurisdictionId, r.NameId, AgencyA, UserA, ["Driver's license"],
                new NameProposedValues { DriversLicenseNumber = "40718826" }, DateTime.UtcNow));
            db.NameProposedUpdates.Add(NameProposedUpdate.FromAutoLink(JurisdictionId, other, AgencyA, UserA, ["Date of birth"],
                new NameProposedValues { DateOfBirth = Born }, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        await TellArrestAsync(r.ArrestId, "Marlowe Quillfeather showed licence 40718826. Wrenna Hollowbrook and Orson Vexley saw it.");

        Assert.Equal($"Marlowe Quillfeather showed licence {CourtOrderTexts.Mark}. {CourtOrderTexts.Mark} and Orson Vexley saw it.", await PrintedAsync(r));
    }

    [Theory]
    [InlineData("Núñez", "Begoña", "Begona Nunez")]
    [InlineData("Nunez", "Begona", "Begoña Núñez")]
    [InlineData("Núñez", "Begoña", "BEGOÑA NUÑEZ")]
    public async Task A_name_is_found_with_and_without_its_accents(string last, string first, string written)
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, await ChildAsync(last, first), "Witness");
        await PutOnReportAsync(r.IncidentId, await AdultAsync(last == "Nunez" ? "Núñez" : "Nunez", "Petra"), "Witness"); // leads to them
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Ibáñez", "Tomás"), "Witness");
        await TellArrestAsync(r.ArrestId, $"{written} saw Tomas Ibanez and Tomás Ibáñez.");

        Assert.Equal($"{CourtOrderTexts.Mark} saw Tomas Ibanez and Tomás Ibáñez.", await PrintedAsync(r));
        Assert.Equal([new PrivateCopyPerson("Witness", "Ibáñez, Tomás")], await PeopleAsync(r));
    }

    [Fact]
    public async Task Whoever_is_on_a_record_the_custodian_cannot_open_is_no_choice_and_the_texts_of_its_report_are_not_theirs_to_read()
    {
        var r = await ArrestAsync();
        await OfAsync(r.IncidentId, "220");
        var other = await AdultAsync("Vexley", "Orson");
        var arrested = await Send(new CreateArrestCommand(other, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-OTHER"));
        var caseId = await OpenCaseAsync(r.IncidentId);
        Guid arrestId;
        await using (var db = CreateDb())
        {
            arrestId = await db.Arrests.Where(a => a.RecordNumber == arrested).Select(a => a.Id).SingleAsync();
            db.Add(new RestrictedRecord(arrestId, JurisdictionId, AgencyA, CourtOrders.ArrestRecord, RecordRestrictions.Juvenile, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        var orderId = await OrderAsync((CourtOrders.CaseRecord, caseId));
        Assert.Equal(["Quillfeather, Marlowe", "Vexley, Orson"], (await ReviewAsync(orderId)).Lines.Single().Choices.Select(c => c.Name));

        // Another custodian, whom the arrest was not recorded by.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedJuvenile])));
        Assert.Equal("court-order.scope.unreadable", await CodeAsync(() => ReviewAsync(orderId)));

        // A sealed one beside a listed report is left out of the paper, so it stops nobody. Nor does it say whose it is.
        await SealAsync(CourtOrders.ArrestRecord, arrestId);
        var report = await OrderAsync((CourtOrders.IncidentRecord, r.IncidentId));
        Assert.Equal(["Quillfeather, Marlowe"], (await ReviewAsync(report)).Lines.Single().Choices.Select(c => c.Name));
    }

    // ---- What else a text says ----

    [Fact]
    public async Task The_number_of_a_linked_record_is_withheld_unless_the_order_lists_it()
    {
        var r = await SceneAsync();
        string report;
        await using (var db = CreateDb())
            report = await db.Incidents.Where(i => i.Id == r.IncidentId).Select(i => i.IncidentNum).SingleAsync();
        await CitationAsync(r.NameId, "CT-26-7C2", r.IncidentNumber);
        await TellArrestAsync(r.ArrestId, $"Arrest AR-26-CO1 on report {report}, with citation CT-26-7C2.");

        Assert.Equal($"Arrest AR-26-CO1 on report {CourtOrderTexts.Mark}, with citation {CourtOrderTexts.Mark}.", await PrintedAsync(r));

        var both = await AllWholeAsync(await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId)));
        Assert.Equal($"Arrest AR-26-CO1 on report {report}, with citation {CourtOrderTexts.Mark}.", both.Single(t => t.Field == "Content").AsPrinted);
    }

    [Fact]
    public async Task The_other_numbers_of_a_linked_record_and_of_another_order_are_withheld_too()
    {
        var r = await SceneAsync();
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync($"UPDATE \"Incidents\" SET \"PreviousIncidentNum\" = '26-00777' WHERE \"Id\" = {r.IncidentId}");
        var citation = await CitationAsync(await AdultAsync("Vexley", "Orson"), "CT-26-7C2", r.IncidentNumber);
        await PlantAsync("CitationTexasDetails", ("CitationId", citation), ("DocketNumber", "MC-55123-J"));
        await PlantAsync("CitationOffenseDetails", ("CitationId", citation), ("ReceiptNumber", "BR-771902"));
        var warrant = await PlantAsync("Warrants", ("RecordNumber", 90501L), ("WarrantNumber", "MC-880331"), ("SubjectNameId", r.NameId), ("IncidentId", r.IncidentId));
        await PlantAsync("WarrantCharges", ("WarrantId", warrant), ("OriginalCaseNumber", "DPD-26-4471"));
        // The inspection order's own cause number, typed on a warrant too.
        await PlantAsync("WarrantCharges", ("WarrantId", warrant), ("OriginalCaseNumber", "JV-2026-0091"));
        await PlantAsync("WarrantStateFileEntries", ("WarrantId", warrant), ("Number", "W412345678"));
        await PlantAsync("WarrantLocates", ("WarrantId", warrant), ("HoldingReference", "HCSO-90331"));
        var (other, _) = await AlsoArrestedAsync(r, "Dunmorrow", "Percival");
        await SealedAsync((CourtOrders.ArrestRecord, other));
        await TellArrestAsync(r.ArrestId, "Report 26-00777, docket MC-55123-J, receipt BR-771902, original case DPD-26-4471, NIC W412345678, hold HCSO-90331, "
            + $"sealed in cause {CauseNumber}.");

        const string mark = CourtOrderTexts.Mark;
        Assert.Equal($"Report {mark}, docket {mark}, receipt {mark}, original case {mark}, NIC {mark}, hold {mark}, sealed in cause {mark}.", await PrintedAsync(r));

        // The report's own earlier number, where the order lists the report, and the cause of the inspection order itself.
        await TellReportAsync(r, "Once 26-00777. Shown under JV-2026-0091.");
        var listed = await AllWholeAsync(await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId)));
        Assert.Equal("Once 26-00777. Shown under JV-2026-0091.", listed.Single(t => t.Text.StartsWith("Once", StringComparison.Ordinal)).AsPrinted);
    }

    private Task TellReportAsync(Record r, string content) =>
        Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Supplement", content));

    [Fact]
    public async Task A_number_that_a_linked_record_has_too_is_withheld_though_the_order_lists_one_with_it()
    {
        var r = await SceneAsync();
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == r.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocalNum, "AR-26-CO1"));
        await TellArrestAsync(r.ArrestId, "See AR-26-CO1.");

        Assert.Equal($"See {CourtOrderTexts.Mark}.", await PrintedAsync(r));
    }

    [Fact]
    public async Task The_persons_own_name_and_birth_stay_and_their_numbers_do_not()
    {
        var r = await SceneAsync();
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == r.NameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.DriversLicenseNumber, "44120986"));
        await TellArrestAsync(r.ArrestId, $"Marlowe Quillfeather, born {Born:MM/dd/yyyy}, license 44120986, SSN 512-44-8890, wrote to m.quill@example.org.");

        Assert.Equal(
            $"Marlowe Quillfeather, born {Born:MM/dd/yyyy}, license {CourtOrderTexts.Mark}, SSN {CourtOrderTexts.Mark}, wrote to {CourtOrderTexts.Mark}.", await PrintedAsync(r));
    }

    [Fact]
    public async Task A_place_where_somebody_left_out_lives_is_its_city_alone()
    {
        var r = await SceneAsync();
        var home = await CreateLocationAsync("Juniper", "Austin");
        var child = await ChildAsync("Hollowbrook", "Wrenna");
        await PutOnReportAsync(r.IncidentId, child, "Witness");
        await PlantAsync("NameAddresses", ("NameId", child), ("LocationId", home));
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == r.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, home));
        await TellArrestAsync(r.ArrestId, "Found at 100 Juniper in the yard.");

        var texts = await AllWholeAsync(await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId)));

        var place = texts.Single(t => t.Store == "Locations");
        Assert.Equal((true, "Austin", "Austin"), (place.IsCityOnly, place.Text, place.AsPrinted));
        Assert.Equal($"Found at {CourtOrderTexts.Mark} in the yard.", texts.Single(t => t.Lines.Contains(1) && t.Field == "Content").AsPrinted);
    }

    // ---- The answers ----

    [Fact]
    public async Task A_text_is_printed_whole_without_what_is_marked_or_not_at_all_and_the_record_never_changes()
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, await ChildAsync("Hollowbrook", "Wrenna"), "Witness");
        const string content = "Wrenna Hollowbrook, the tall one from the corner house, saw it.";
        await TellArrestAsync(r.ArrestId, content);
        var orderId = await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));

        var review = await ReviewAsync(orderId);
        var text = review.Texts.Single(t => t.Field == "Content");
        Assert.Equal((content, null, null), (text.Text, text.Decision, text.AsPrinted));
        Assert.Equal([(0, "Wrenna Hollowbrook".Length, null)], text.Withheld.Select(w => (w.Start, w.Length, w.Shown)));

        await Send(Answer(orderId, review, text, CourtOrderTexts.PrintMarked, PlacesOf(content, "the tall one from the corner house").Single()));
        var marked = (await ReviewAsync(orderId)).Texts.Single(t => t.Field == "Content");
        Assert.Equal((CourtOrderTexts.PrintMarked, $"{CourtOrderTexts.Mark}, {CourtOrderTexts.Mark}, saw it.", (Guid?)UserA), (marked.Decision, marked.AsPrinted, marked.ReviewedByUserId));

        await Send(Answer(orderId, review, marked, CourtOrderTexts.PrintNone));
        var none = (await ReviewAsync(orderId)).Texts.Single(t => t.Field == "Content");
        Assert.Equal((CourtOrderTexts.PrintNone, null, 0), (none.Decision, none.AsPrinted, none.Marked.Count));

        await using var db = CreateDb();
        Assert.Equal(content, await db.Narratives.Select(n => n.Content).SingleAsync());
    }

    [Fact]
    public async Task An_answer_holds_for_the_text_that_was_read_and_for_whom_it_was_read()
    {
        var r = await SceneAsync();
        var witness = await AdultAsync("Vexley", "Orson");
        await PutOnReportAsync(r.IncidentId, witness, "Witness");
        await TellAsync(r.IncidentId, "First report", "The window was open.");
        var orderId = await SaidAsync(r.NameId, (CourtOrders.IncidentRecord, r.IncidentId));
        var before = await ReviewAsync(orderId);
        var text = before.Texts.Single(t => t.Field == "Content");
        await AllWholeAsync(orderId);

        // It changed: it waits again, and an answer about what it was is refused. So is one that nobody saw.
        await using (var db = CreateDb())
            await db.Narratives.ExecuteUpdateAsync(s => s.SetProperty(n => n.Content, "The door was open."));
        var changed = await ReviewAsync(orderId);
        Assert.Equal(1, changed.Lines.Single().TextsWaiting);
        Assert.Equal([(true, 1, false)], (await GetAsync(orderId)).Inspection!.CopyLines.Select(l => (l.IsPersonSaid, l.TextsWaiting ?? -1, l.IsReady)));
        var now = changed.Texts.Single(t => t.Field == "Content");
        Assert.Equal((null, null), (now.Decision, now.AsPrinted));
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(Answer(orderId, before, text with { DecisionVersion = now.DecisionVersion }, CourtOrderTexts.PrintWhole))));
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(Answer(orderId, before, now with { DecisionVersion = null }, CourtOrderTexts.PrintWhole))));
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(Answer(orderId, before, now with { ItemId = Guid.NewGuid() }, CourtOrderTexts.PrintWhole))));

        // One that was added since waits too.
        await AllWholeAsync(orderId);
        await TellAsync(r.IncidentId, "Second report", "Nothing else was found.");
        Assert.Equal(2, (await ReviewAsync(orderId)).Lines.Single().TextsWaiting);

        // Corrected to somebody else, every answer is gone, and one made while the first was meant is refused.
        await AllWholeAsync(orderId);
        await SayAsync(orderId, witness);
        var corrected = await ReviewAsync(orderId);
        Assert.Equal((witness, 5), (corrected.PersonNameId, corrected.Lines.Single().TextsWaiting));
        var first = corrected.Texts[0];
        Assert.Null(first.DecisionVersion);
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(Answer(orderId, before, first, CourtOrderTexts.PrintWhole))));
        // Said again, it is the same: nothing is asked for again.
        await AllWholeAsync(orderId);
        await SayAsync(orderId, witness);
        Assert.Equal(0, (await ReviewAsync(orderId)).Lines.Single().TextsWaiting);
    }

    [Fact]
    public async Task A_child_put_on_the_report_after_the_answer_is_withheld_and_the_text_is_asked_for_again()
    {
        var r = await SceneAsync();
        await TellArrestAsync(r.ArrestId, "Wrenna Hollowbrook saw it.");
        var orderId = await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Equal("Wrenna Hollowbrook saw it.", (await AllWholeAsync(orderId)).Single(t => t.Field == "Content").AsPrinted);

        await PutOnReportAsync(r.IncidentId, await ChildAsync("Hollowbrook", "Wrenna"), "Witness");

        var text = (await ReviewAsync(orderId)).Texts.Single(t => t.Field == "Content");
        Assert.Equal((null, null), (text.Decision, text.AsPrinted));
        Assert.Equal([(0, "Wrenna Hollowbrook".Length)], text.Withheld.Select(w => (w.Start, w.Length)));
        Assert.Equal($"{CourtOrderTexts.Mark} saw it.", (await AllWholeAsync(orderId)).Single(t => t.Field == "Content").AsPrinted);
    }

    [Fact]
    public async Task A_name_that_was_withheld_when_a_text_was_answered_is_not_printed_on_that_answer_once_nothing_says_whose_it_is()
    {
        var r = await SceneAsync();
        var child = await ChildAsync("Hollowbrook", "Wrenna");
        await Send(new SaveNameAliasCommand(child, null, null, "Tamsworth", "Birdie", null));
        await PutOnReportAsync(r.IncidentId, child, "Witness");
        await TellArrestAsync(r.ArrestId, "Birdie Tamsworth saw it.");
        var orderId = await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        var answered = await ReviewAsync(orderId);
        Assert.Equal($"{CourtOrderTexts.Mark} saw it.", (await AllWholeAsync(orderId)).Single(t => t.Field == "Content").AsPrinted);

        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync($"DELETE FROM \"NameAliases\" WHERE \"NameId\" = {child}");

        var text = (await ReviewAsync(orderId)).Texts.Single(t => t.Field == "Content");
        Assert.Equal((null, null, 0), (text.Decision, text.AsPrinted, text.Withheld.Count));
        var copy = await CopyAsync(orderId);
        Assert.Equal(CourtOrders.InspectionTextsCode, Assert.Throws<DomainException>(() => copy.Printed(copy.Texts.Single(t => t.Field == "Content"))).Code);
        // Nor on one that is given now by somebody who read it while it was withheld.
        var before = answered.Texts.Single(t => t.Field == "Content") with { DecisionVersion = text.DecisionVersion };
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(Answer(orderId, answered, before, CourtOrderTexts.PrintWhole))));
    }

    [Fact]
    public async Task A_merge_of_the_person_into_another_name_record_asks_for_every_text_again()
    {
        var r = await SceneAsync();
        await TellArrestAsync(r.ArrestId, "Transported without incident.");
        var orderId = await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        await AllWholeAsync(orderId);

        var survivor = await CreateNameAsync("Quillfeather", "Marlowe", Born);
        await MergeAsync(survivor, r.NameId);

        var review = await ReviewAsync(orderId);
        Assert.Equal((survivor, true), (review.PersonNameId, review.Texts.All(t => t.Decision is null)));
    }

    [Fact]
    public async Task A_text_left_as_it_is_beside_another_seal_says_so_in_the_review()
    {
        var r = await SceneAsync();
        await TellAsync(r.IncidentId, "First report", "The window was open.");
        var other = await AdultAsync("Vexley", "Orson");
        var arrested = await Send(new CreateArrestCommand(other, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-OTHER"));
        Guid otherArrest;
        await using (var db = CreateDb())
            otherArrest = await db.Arrests.Where(a => a.RecordNumber == arrested).Select(a => a.Id).SingleAsync();
        await SealedAsync((CourtOrders.ArrestRecord, otherArrest)); // answers for the report's texts that they are left as they are

        var review = await ReviewAsync(await SaidAsync(r.NameId, (CourtOrders.IncidentRecord, r.IncidentId)));
        Assert.True(review.Texts.Single(t => t.Field == "Content").LeftByAnotherOrder);
        Assert.False((await ReviewAsync(await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId)))).Texts.Any(t => t.LeftByAnotherOrder));
    }

    // ---- Who reads it, and what the trail says ----

    [Fact]
    public async Task Nobody_but_a_custodian_learns_of_the_order_from_the_review()
    {
        var r = await SceneAsync();
        await TellArrestAsync(r.ArrestId, "Transported without incident.");
        var orderId = await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        var review = await ReviewAsync(orderId);
        var text = review.Texts[0];

        AsClerk();
        async Task SameAsync(Func<Guid, Task> ask)
        {
            var (there, nowhere) = (await Assert.ThrowsAnyAsync<Exception>(() => ask(orderId)), await Assert.ThrowsAnyAsync<Exception>(() => ask(Guid.NewGuid())));
            Assert.Equal((nowhere.GetType(), nowhere.Message), (there.GetType(), there.Message));
        }
        await SameAsync(id => ReviewAsync(id));
        await SameAsync(id => Send(Answer(id, review, text, CourtOrderTexts.PrintWhole)));
        await SameAsync(id => Send(new NameInspectionLinePersonCommand(id, null, review.Lines[0].LineId, r.NameId)));

        // A custodian who lacks one of the reads of the whole record reads it for nobody.
        ActAs(UserA, AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.LocationRead])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ReviewAsync(orderId));
    }

    [Fact]
    public async Task The_trail_names_the_order_alone_and_the_record_on_a_row_of_its_own()
    {
        var r = await SceneAsync();
        await TellArrestAsync(r.ArrestId, "Transported without incident.");
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));
        DateTime before;
        await using (var read = CreateDb())
            before = await read.AuditLogReadModels.IgnoreQueryFilters().MaxAsync(a => a.OccurredOnUtc);

        await SayAsync(orderId, r.NameId);
        var review = await ReviewAsync(orderId);
        await Send(Answer(orderId, review, review.Texts.Single(t => t.Field == "Content"), CourtOrderTexts.PrintMarked, new CourtOrderTextSpan(0, 11)));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Include(a => a.Subjects).Where(a => a.OccurredOnUtc > before).ToListAsync();
        // Saying whose record it is changed the order, and has the order's own row of what changed.
        string[] requests = [nameof(GetInspectionCopyReviewQuery), nameof(DecideInspectionCopyTextCommand)];
        Assert.All(requests, name => Assert.Contains(rows, a => a.RequestName == name && a.Outcome == AuditOutcomes.Succeeded));
        Assert.Contains(rows, a => a.AggregateId == orderId && (a.Message + a.Payload).Contains("whose record a line is about was said", StringComparison.Ordinal));
        Assert.All(rows.Where(a => requests.Contains(a.RequestName)), a => Assert.Equal([orderId], Named(a)));
        Assert.All(rows.Where(a => requests.Contains(a.RequestName) || a.AggregateId == orderId), a =>
        {
            Assert.All(new[] { r.ArrestId.ToString(), r.NameId.ToString(), review.Texts[0].ItemId.ToString(), review.Lines[0].LineId.ToString(), "Quillfeather", "Transported", "PrintMarked" },
                word => Assert.DoesNotContain(word, a.Message + a.Payload, StringComparison.OrdinalIgnoreCase));
        });
        Assert.Contains(rows, a => Named(a).Contains(r.ArrestId) && !requests.Contains(a.RequestName));
    }
}
