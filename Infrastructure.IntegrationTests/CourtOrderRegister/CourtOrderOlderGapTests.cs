using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// Two gaps older than the first seal, closed before it (the owner's yes of 24 December 2026, and the last review round of 7b-1a). An arrest that lists a victim
/// shown by a pseudonym, in a role of their own, was a candidate of an ordinary order with the victim's name record on its row; and the search missed a report that
/// names the order's subject only in its crime data. The third, a hold on evidence that named such a report beside the order, is in the evidence tests.
/// </summary>
public sealed class CourtOrderOlderGapTests : CourtOrderSharedReportHarness
{
    private const string VictimName = "Odalys Harbinger";
    private const string Note = "The adviser spoke with the victim.";

    /// <summary>Works on orders and reads every record, and may not see the names behind pseudonyms.</summary>
    private void AsReader() => ActWith(Clerk.Except([Permissions.RecordsPseudonym]).ToHashSet());

    private void AsHolder() => ActWith(Clerk);

    private async Task<Guid> AboutAsync(string subject, string kind = CourtOrderKinds.TexasExpunction) =>
        (await Send(new LogCourtOrderCommand(
            kind, Court, CauseNumber, "Example", Today.AddDays(-40), Today.AddDays(-5), subject, null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Theft of property", new DateOnly(2025, 3, 9), null, null, null, null)]))).Id;

    private async Task<CourtOrderCandidatesDto> CandidatesAsync(Guid orderId) => (await Send(new GetCourtOrderCandidatesQuery(orderId)))!;

    private Task SetAsideAsync(Guid orderId, string type, Guid record) => Send(new SetAsideCourtOrderCandidatesCommand(
        orderId, null, [new CourtOrderCandidateRef(type, record)], CourtOrders.NotCoveredByOrder, Note));

    private Task<Guid> RemoveAsync(Guid orderId, Guid arrestId) => Send(new AddCourtOrderScopeLineCommand(
        orderId, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Remove, Note: Note, Instruction: "Adviser: remove it."));

    private static void TellsNothingOf(Guid record, object answer)
    {
        var json = JsonSerializer.Serialize(answer);
        Assert.DoesNotContain(record.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Note, json, StringComparison.Ordinal);
    }

    private static async Task NotFoundAsync(Func<Task> send) =>
        Assert.Equal("Record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(send)).Message);

    private static async Task KeptFromThemAsync(Func<Task> decide)
    {
        var refused = await Assert.ThrowsAsync<DomainException>(decide);
        Assert.Equal(CourtOrders.PseudonymCode, refused.Code);
        Assert.StartsWith("Something about this arrest is kept from you.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("victim", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pseudonym", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The shared report, with its victim put on the person's arrest in a role of their own: the arrest's list of people shows the pseudonym.</summary>
    private async Task<SharedReport> ArrestListingTheVictimAsync()
    {
        var r = await SharedReportAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, r.ArrestId, r.VictimId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        return r;
    }

    // ---- An arrest that lists the victim ----

    [Theory]
    [InlineData(VictimName)]
    // The one arrested, whom the arrest shows by name: an answer that told them apart from the victim would confirm a guess.
    [InlineData(SubjectName)]
    public async Task An_arrest_that_lists_the_victim_is_counted_and_not_shown_to_whoever_may_not_know_them(string subject)
    {
        var r = await ArrestListingTheVictimAsync();
        var orderId = await AboutAsync(subject);
        var before = await CandidatesAsync(orderId);
        var shown = Assert.Single(before.Candidates, c => c.RecordId == r.ArrestId);
        Assert.Contains(subject == VictimName ? r.VictimId : r.PersonId, shown.PersonNameIds!);

        AsReader();
        var found = await CandidatesAsync(orderId);
        TellsNothingOf(r.ArrestId, found);
        Assert.Equal(before.UndecidedCount, found.UndecidedCount);
        Assert.True(found.HiddenUndecidedCount >= 1);
        // Neither deciding it nor the refusal says why.
        await KeptFromThemAsync(() => SetAsideAsync(orderId, CourtOrders.ArrestRecord, r.ArrestId));
        await KeptFromThemAsync(() => RemoveAsync(orderId, r.ArrestId));

        // What somebody else decided on it is not theirs to read or to change.
        AsHolder();
        await SetAsideAsync(orderId, CourtOrders.ArrestRecord, r.ArrestId);
        var aside = Assert.Single((await GetAsync(orderId)).SetAsides, a => a.RecordId == r.ArrestId);
        Assert.True(aside.Readable);
        AsReader();
        TellsNothingOf(r.ArrestId, await CandidatesAsync(orderId));
        var page = await GetAsync(orderId);
        TellsNothingOf(r.ArrestId, page);
        Assert.Contains(page.SetAsides, a => a.Id == aside.Id && !a.Readable);
        await NotFoundAsync(() => Send(new RemoveCourtOrderSetAsideCommand(orderId, null, aside.Id)));

        AsHolder();
        await Send(new RemoveCourtOrderSetAsideCommand(orderId, null, aside.Id));
        var lineId = await RemoveAsync(orderId, r.ArrestId);
        Assert.True(Assert.Single((await GetAsync(orderId)).ScopeLines, l => l.Id == lineId).Readable);
        AsReader();
        page = await GetAsync(orderId);
        TellsNothingOf(r.ArrestId, page);
        var hidden = Assert.Single(page.ScopeLines, l => l.Id == lineId);
        Assert.Equal((false, null, null, null), (hidden.Readable, hidden.RecordType, hidden.RecordNumber, hidden.Disposition));
        await NotFoundAsync(() => Send(new RemoveCourtOrderScopeLineCommand(orderId, null, lineId)));
    }

    /// <summary>An order that is not for mistaken identity takes an arrest as it is: one that lists nobody kept from the reader tells of the one arrested alone.</summary>
    [Fact]
    public async Task An_arrest_that_lists_nobody_kept_from_the_reader_is_shown_as_before_whatever_report_it_is_on()
    {
        var r = await SharedReportAsync();
        // Somebody the report shows by name, listed on the arrest.
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, r.ArrestId, r.OtherId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        var orderId = await AboutAsync(SubjectName);

        AsReader();
        Assert.Single((await CandidatesAsync(orderId)).Candidates, c => c.RecordId == r.ArrestId);
        var lineId = await RemoveAsync(orderId, r.ArrestId);
        var line = Assert.Single((await GetAsync(orderId)).ScopeLines, l => l.Id == lineId);
        Assert.Equal((true, (Guid?)r.ArrestId), (line.Readable, line.RecordId));
    }

    [Fact]
    public async Task An_arrest_that_lists_the_victim_is_shown_to_whoever_sees_their_name_and_where_screens_show_true_names()
    {
        var r = await ArrestListingTheVictimAsync();
        var orderId = await AboutAsync(VictimName);
        await SetAsideAsync(orderId, CourtOrders.ArrestRecord, r.ArrestId);

        async Task ShownAsync()
        {
            var candidate = Assert.Single((await CandidatesAsync(orderId)).Candidates, c => c.RecordId == r.ArrestId);
            Assert.Equal((GetCourtOrderCandidatesHandler.SetAside, Note), (candidate.Decision, candidate.SetAsideNote));
            Assert.Contains((await GetAsync(orderId)).SetAsides, a => a.RecordId == r.ArrestId && a.Readable);
        }
        await ShownAsync();

        AsReader();
        TellsNothingOf(r.ArrestId, await GetAsync(orderId));
        AsHolder();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.Off));
        AsReader();
        await ShownAsync();
    }

    /// <summary>Once the victim is off the arrest's list, nothing of the arrest is kept from the reader, and the order shows it again.</summary>
    [Fact]
    public async Task An_arrest_the_victim_was_taken_off_is_shown_again()
    {
        var r = await ArrestListingTheVictimAsync();
        var orderId = await AboutAsync(SubjectName);
        AsReader();
        TellsNothingOf(r.ArrestId, await CandidatesAsync(orderId));

        await using (var db = CreateDb())
            await db.NameInvolvements.Where(x => x.OwnerType == InvolvementOwnerTypes.Arrest && x.OwnerId == r.ArrestId && x.NameId == r.VictimId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.UnlinkedAtUtc, DateTime.UtcNow));
        Assert.Single((await CandidatesAsync(orderId)).Candidates, c => c.RecordId == r.ArrestId);
    }

    // ---- What stands beside such an arrest ----

    /// <summary>A second report the arrest is on, which has nobody to protect, its case, and a stop that names nobody: the search finds each by the arrest alone.</summary>
    private async Task<(string Type, Guid Id)[]> BesideAsync(Guid arrestId)
    {
        var report = await CreateIncidentAsync();
        await Send(new LinkArrestToIncidentCommand(arrestId, report));
        var caseId = await OpenCaseAsync(report);
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, await CreateLocationAsync("Main " + Guid.NewGuid().ToString("N")[..6]), UserA,
            TestFieldContacts.Unidentified(30, 40, FieldContactPersonRole.Driver));
        var by = new UserModificationContext(UserA);
        contact.AcquireLock(by, TimeSpan.FromMinutes(10));
        contact.AddLink(InvolvementOwnerTypes.Arrest, arrestId, null, by);
        await using var db = CreateDb();
        db.FieldContacts.Add(contact);
        await db.SaveChangesAsync();
        return [(CourtOrders.IncidentRecord, report), (CourtOrders.CaseRecord, caseId), (CourtOrders.FieldContactRecord, contact.Id)];
    }

    /// <summary>
    /// A row that says "found by a link" beside an arrest that is only counted says which arrest that is, and its page, which names everybody else, then says who
    /// the order's subject is on it.
    /// </summary>
    [Theory]
    [InlineData(VictimName)]
    [InlineData(SubjectName)]
    public async Task What_is_linked_to_an_arrest_that_lists_the_victim_is_counted_with_it(string subject)
    {
        var r = await ArrestListingTheVictimAsync();
        var beside = await BesideAsync(r.ArrestId);
        var orderId = await AboutAsync(subject);
        var before = await CandidatesAsync(orderId);
        Assert.Equal([CourtOrders.MatchedLinked], Assert.Single(before.Candidates, c => c.RecordId == beside[0].Id).Reasons);
        Assert.Single(before.Candidates, c => c.RecordId == beside[1].Id);
        Assert.Empty(Assert.Single(before.OtherRecords, c => c.RecordId == beside[2].Id).PersonNameIds);

        AsReader();
        var found = await CandidatesAsync(orderId);
        Assert.Equal(before.UndecidedCount, found.UndecidedCount);
        foreach (var (type, id) in beside)
        {
            TellsNothingOf(id, found);
            // The arrest is theirs to open, and its page keeps somebody from them: the refusal says no more, and says it whoever the order is about.
            var refused = await Assert.ThrowsAsync<DomainException>(() => SetAsideAsync(orderId, type, id));
            Assert.Equal(CourtOrders.PseudonymCode, refused.Code);
            Assert.StartsWith("Something about an arrest that this record is linked to is kept from you.", refused.Message, StringComparison.Ordinal);
        }

        // Nor does the order's page say that somebody else decided on one, which only a record the search found can be.
        AsHolder();
        foreach (var (type, id) in beside)
            await SetAsideAsync(orderId, type, id);
        AsReader();
        var page = await GetAsync(orderId);
        foreach (var (_, id) in beside)
        {
            TellsNothingOf(id, page);
            TellsNothingOf(id, await CandidatesAsync(orderId));
        }
        Assert.Equal(beside.Length, page.SetAsides.Count(a => !a.Readable));
    }

    /// <summary>That a record beside an arrest they cannot open is kept back would tell them that the arrest is there.</summary>
    [Fact]
    public async Task What_is_linked_to_an_arrest_the_reader_cannot_open_is_shown_as_before()
    {
        var r = await ArrestListingTheVictimAsync();
        var beside = await BesideAsync(r.ArrestId);
        var orderId = await AboutAsync(SubjectName);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, r.ArrestId, RestrictionCategories.Sensitive, "Officer involved."));

        ActAs(UserB, AgencyA); // whoever wrote the arrest may open it
        ActWith(Clerk.Except([Permissions.RecordsPseudonym, Permissions.RestrictedSensitive]).ToHashSet());
        var found = await CandidatesAsync(orderId);
        TellsNothingOf(r.ArrestId, found);
        Assert.Single(found.Candidates, c => c.RecordId == beside[0].Id);
        Assert.Single(found.OtherRecords, c => c.RecordId == beside[2].Id);
        await SetAsideAsync(orderId, beside[0].Type, beside[0].Id);
    }

    // ---- A report that names the person only in its crime data ----

    [Theory]
    [InlineData("IncidentOffenders")]
    [InlineData("IncidentVictims")]
    public async Task A_report_that_names_the_person_only_in_its_crime_data_is_a_candidate(string segment)
    {
        var r = await ArrestAsync();
        var other = await CreateIncidentAsync();
        await PlantAsync(segment, [("IncidentId", other), ("SequenceNumber", 1), ("NameId", r.NameId), .. segment == "IncidentVictims"
            ? new (string, object?)[] { ("VictimType", "I") }
            : [("Age", "36"), ("Sex", "M"), ("Race", "W")]]);
        var caseId = await OpenCaseAsync(other);
        var orderId = await LogAsync(Today.AddDays(-5));

        var found = await CandidatesAsync(orderId);
        var report = Assert.Single(found.Candidates, c => c.RecordId == other);
        Assert.Equal((CourtOrders.IncidentRecord, GetCourtOrderCandidatesHandler.Undecided), (report.RecordType, report.Decision));
        Assert.Equal([CourtOrders.MatchedCrimeData], report.Reasons);
        Assert.Equal([r.NameId], report.PersonNameIds!);
        // Its case comes with it, as with any report proposed.
        Assert.Equal([r.NameId], Assert.Single(found.Candidates, c => c.RecordId == caseId).PersonNameIds!);

        // And it is decided like any other before the scope is declared.
        await RemoveAsync(orderId, r.ArrestId);
        foreach (var c in found.Candidates.Where(c => c.RecordId != other && c.RecordId != r.ArrestId))
            await SetAsideAsync(orderId, c.RecordType, c.RecordId);
        Assert.Equal(1, (await CandidatesAsync(orderId)).UndecidedCount);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)));
        Assert.Equal("court-order.candidates-undecided", refused.Code);
        await SetAsideAsync(orderId, CourtOrders.IncidentRecord, other);
        Assert.Equal(0, (await CandidatesAsync(orderId)).UndecidedCount);
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
    }

    /// <summary>Another offender whom only the crime data lists makes the report theirs too: it is not suggested for removal, nor removed without the adviser's word.</summary>
    [Fact]
    public async Task A_report_whose_crime_data_lists_another_offender_is_not_removed_whole_on_the_clerks_word()
    {
        var r = await ArrestAsync();
        var other = await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));
        var (alone, shared) = (await CreateIncidentAsync(), await CreateIncidentAsync());
        foreach (var report in new[] { alone, shared })
        {
            await PlantAsync("IncidentOffenders", ("IncidentId", report), ("SequenceNumber", 1), ("NameId", r.NameId), ("Age", "36"), ("Sex", "M"), ("Race", "W"));
            await PlantAsync("IncidentVictims", ("IncidentId", report), ("SequenceNumber", 1), ("VictimType", NibrsCodes.VictimSociety));
        }
        await PlantAsync("IncidentOffenders", ("IncidentId", shared), ("SequenceNumber", 2), ("NameId", other), ("Age", "47"), ("Sex", "M"), ("Race", "W"));
        var orderId = await LogAsync(Today.AddDays(-5));

        var found = await CandidatesAsync(orderId);
        var (theirs, both) = (Assert.Single(found.Candidates, c => c.RecordId == alone), Assert.Single(found.Candidates, c => c.RecordId == shared));
        Assert.Equal((false, CourtOrders.Remove), (theirs.ConcernsOthers, theirs.SuggestedDisposition));
        Assert.Equal((true, CourtOrders.Obliterate), (both.ConcernsOthers, both.SuggestedDisposition));

        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, alone, CourtOrders.Remove));
        var refused = await Assert.ThrowsAsync<DomainException>(
            () => Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, shared, CourtOrders.Remove)));
        Assert.Equal("court-order.instruction", refused.Code);
        // Taken out of it instead, though no entry of theirs is on it: the crime data alone makes them an offender there.
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, shared, CourtOrders.Obliterate, r.NameId, "The report is another's too."));
    }

    [Fact]
    public async Task Whom_the_crime_data_alone_lists_as_a_victim_is_taken_off_there_first_and_the_refusal_says_so()
    {
        var r = await ArrestAsync();
        var report = await CreateIncidentAsync();
        await PlantAsync("IncidentVictims", ("IncidentId", report), ("SequenceNumber", 1), ("NameId", r.NameId), ("VictimType", "I"));
        var orderId = await LogAsync(Today.AddDays(-5));

        var refused = await Assert.ThrowsAsync<DomainException>(() => TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, r.NameId));
        Assert.Equal((CourtOrders.InvolvementCode, "The report's crime data lists the person as a victim, and no entry of theirs does. Take them off there first."),
            (refused.Code, refused.Message));
    }

    [Fact]
    public async Task A_report_that_names_somebody_else_in_its_crime_data_is_not_proposed_for_it_and_one_the_person_is_on_says_both()
    {
        var r = await SharedReportAsync();
        var elsewhere = await CreateIncidentAsync();
        await PlantAsync("IncidentOffenders", ("IncidentId", elsewhere), ("SequenceNumber", 1), ("NameId", r.OtherId), ("Age", "47"), ("Sex", "M"), ("Race", "W"));
        var orderId = await LogAsync(Today.AddDays(-5));

        var found = await CandidatesAsync(orderId);
        Assert.DoesNotContain(found.Candidates, c => c.RecordId == elsewhere);
        var shared = Assert.Single(found.Candidates, c => c.RecordId == r.IncidentId);
        Assert.Contains(CourtOrders.MatchedPersonInvolved, shared.Reasons);
        Assert.Contains(CourtOrders.MatchedCrimeData, shared.Reasons);
    }

    /// <summary>The crime data's victim can be the one a pseudonym protects: found for the order, counted, and shown to nobody who may not know them.</summary>
    [Fact]
    public async Task A_report_found_by_its_crime_data_alone_is_counted_and_not_shown_where_it_hides_a_victim()
    {
        var r = await SharedReportAsync();
        // The victim's entry is gone from the list of people; the crime data and the pseudonym of the report stay.
        await using (var db = CreateDb())
            await db.NameInvolvements.Where(x => x.Id == r.VictimEntry)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.UnlinkedAtUtc, DateTime.UtcNow).SetProperty(x => x.IsDeleted, true));
        var plain = await CreateIncidentAsync();
        await PlantAsync("IncidentVictims", ("IncidentId", plain), ("SequenceNumber", 1), ("NameId", r.VictimId), ("VictimType", "I"));
        var orderId = await AboutAsync(VictimName);
        var all = (await CandidatesAsync(orderId)).Candidates;
        Assert.Single(all, c => c.RecordId == plain);
        Assert.Equal([CourtOrders.MatchedCrimeData], Assert.Single(all, c => c.RecordId == r.IncidentId).Reasons);

        AsReader();
        var found = await CandidatesAsync(orderId);
        // The report with nobody to protect is shown; the one that shows her by a pseudonym is counted.
        Assert.Single(found.Candidates, c => c.RecordId == plain);
        TellsNothingOf(r.IncidentId, found);
        Assert.True(found.HiddenCount >= 1);
    }
}
