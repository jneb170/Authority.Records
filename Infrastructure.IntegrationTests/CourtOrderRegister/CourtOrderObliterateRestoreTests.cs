using System.Text.Json.Nodes;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A restored backup brings a person back onto a report that an order took them out of (roadmap 1.20 PR 5b, D29): the check takes them out
/// again, or hides the report until it can, and shows it again then, since the report itself stays.
/// </summary>
public sealed class CourtOrderObliterateRestoreTests : CourtOrderRestoreHarness
{
    private readonly TestFieldKeys _keys = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IFieldProtector>(_ => _keys.Protector);
    }

    public override void Dispose()
    {
        base.Dispose();
        _keys.Dispose();
    }

    /// <summary>The person taken out of the report by an order, and a backup from just before.</summary>
    private async Task<(SharedReport Report, Guid OrderId)> TakenOutAsync(Func<SharedReport, Guid[]> entries, Func<SharedReport, Task>? before = null)
    {
        var r = await SharedReportAsync();
        if (before is not null)
            await before(r);
        var orderId = await OrderedAsync(r, entries(r));
        await ReadTextsAsync(orderId, "Marlowe Quillfeather, the heron man,");
        BackUp();
        await CarryOutAsync(orderId);
        return (r, orderId);
    }

    private async Task<CourtOrderJournalEntry> EntryOfReportAsync()
    {
        await using var accounts = CreateAccountsDb();
        return await accounts.CourtOrderJournalEntries.AsNoTracking().SingleAsync(e => e.Disposition == CourtOrders.Obliterate);
    }

    [Fact]
    public async Task A_person_who_is_back_on_the_report_is_taken_out_of_it_again()
    {
        var (r, orderId) = await TakenOutAsync(r => [r.Suspect, r.Witness], r => TellAsync(r.IncidentId, "Shed", "Marlowe Quillfeather, the heron man, hid. Orson Vexley ran."));
        Assert.Empty(await PlacesOfPersonAsync(r, r.ArrestId));
        await RestoreAsync();
        Assert.NotEmpty(await PlacesOfPersonAsync(r, r.ArrestId));

        Assert.Equal(new CourtOrderRestoreReport(Entries: 2, RemovedAgain: 2, Unresolved: 0, Held: 0, Damaged: 0), await CheckAsync());

        Assert.Empty(await PlacesOfPersonAsync(r, r.ArrestId));
        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId);
        Assert.Equal(r.OtherId, Assert.Single(incident.Offenders).NameId);
        Assert.Equal((r.VictimId, "02ST"), (incident.Victims.Single().NameId!.Value, string.Join('|', incident.Victims.Single().Details.Relationships)));
        Assert.Equal("[redacted] hid. Orson Vexley ran.", await db.Narratives.Select(n => n.Content).SingleAsync());
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(r.IncidentId));
        // There is nothing left to do, and the report that stays is not taken for something that came back.
        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());
    }

    /// <summary>The backup holds the digest of the request the report was saved from (4.13 entry by type, E22), made with the person in it.</summary>
    [Fact]
    public async Task The_digest_a_backup_brings_back_goes_again_with_the_person()
    {
        var key = Guid.Empty;
        var (r, _) = await TakenOutAsync(r => [r.Suspect, r.Witness], async r => key = await SavedByOneRequestAsync(r.IncidentId));
        Assert.Equal((key, null), await StartOfAsync(r.IncidentId));
        await RestoreAsync();
        Assert.NotNull((await StartOfAsync(r.IncidentId)).Digest);

        Assert.Equal(new CourtOrderRestoreReport(2, 2, 0, 0, 0), await CheckAsync());

        Assert.Equal((key, null), await StartOfAsync(r.IncidentId));
    }

    /// <summary>The list of what the entry page filled in says what the victim was to the person too: a backup brings that back, and it goes again.</summary>
    [Fact]
    public async Task A_listed_relationship_a_backup_brings_back_goes_again_with_the_person()
    {
        async Task<string> ListedAsync(Guid incident)
        {
            await using var db = CreateDb();
            return Assert.Single((await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident)).FilledAnswers).Value;
        }

        var (r, _) = await TakenOutAsync(r => [r.Suspect, r.Witness], r => FilledInAsync(r.IncidentId, "01AQ,02ST", ("35", "01AQ,02ST")));
        Assert.Equal("02ST", await ListedAsync(r.IncidentId));
        await RestoreAsync();
        Assert.Equal("01AQ,02ST", await ListedAsync(r.IncidentId));

        Assert.Equal(new CourtOrderRestoreReport(2, 2, 0, 0, 0), await CheckAsync());

        Assert.Equal("02ST", await ListedAsync(r.IncidentId));
    }

    /// <summary>The journal has no entry of theirs to go by: the arrest that is back says who they were.</summary>
    [Fact]
    public async Task A_person_whom_only_their_arrest_put_on_the_report_is_taken_out_of_it_again()
    {
        var (r, _) = await TakenOutAsync(_ => [], WithoutEntriesAsync);
        await RestoreAsync();
        Assert.NotEmpty(await PlacesOfPersonAsync(r, r.ArrestId));

        Assert.Equal(new CourtOrderRestoreReport(2, 2, 0, 0, 0), await CheckAsync());

        Assert.Empty(await PlacesOfPersonAsync(r, r.ArrestId));
        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());
    }

    /// <summary>
    /// The arrests that are back are of two people, and only one of them was taken out of the report: nobody is taken for the other. The report
    /// waits with the arrests, which are all that says who was on it.
    /// </summary>
    [Fact]
    public async Task Where_the_arrests_of_two_people_are_back_nobody_is_taken_off_the_report_on_a_guess()
    {
        var r = await SharedReportAsync();
        await WithoutEntriesAsync(r);
        BackUp(); // before the order was entered, which says whom it was about
        await CarryOutAsync(await OfTwoPeopleAsync(r));
        await RestoreAsync();

        for (var time = 0; time < 2; time++)
        {
            var report = await CheckAsync();
            Assert.Equal((0, 3, 3), (report.RemovedAgain, report.Unresolved, report.Held));
            await using var db = CreateDb();
            Assert.True(await db.Incidents.IgnoreQueryFilters().AnyAsync(i => i.Id == r.IncidentId && i.Offenders.Any(o => o.NameId == r.OtherId)));
            Assert.Equal(2, await db.Arrests.IgnoreQueryFilters().CountAsync());
            Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
        }
    }

    /// <summary>An order that removes the arrests of two people, and takes one of them out of the report.</summary>
    private async Task<Guid> OfTwoPeopleAsync(SharedReport r)
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        foreach (var arrest in new[] { r.ArrestId, r.OtherArrestId })
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId);
        await ConfirmAsync(orderId);
        return orderId;
    }

    /// <summary>The backup has the order as it was confirmed: its line says whom it takes out of the report.</summary>
    [Fact]
    public async Task Of_two_people_whose_arrests_are_back_the_order_in_the_backup_says_who_was_taken_out()
    {
        var r = await SharedReportAsync();
        await WithoutEntriesAsync(r);
        var orderId = await OfTwoPeopleAsync(r);
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(3, RemovedAgain: 3, 0, 0, 0), await CheckAsync());

        Assert.Empty(await PlacesOfPersonAsync(r, r.ArrestId));
        await using var db = CreateDb();
        Assert.True(await db.Incidents.AnyAsync(i => i.Id == r.IncidentId && i.Offenders.Any(o => o.NameId == r.OtherId)));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>
    /// Their offender row was taken off the report after the backup and entered again, as another row: the journal names that one, and the backup has
    /// the first. The order's line says whose it is, and without the order the vehicle whose driver was taken off with them; without either nobody can tell,
    /// and somebody is told so.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task An_offender_row_the_journal_does_not_name_is_theirs_by_the_order_in_the_backup_or_by_what_they_drove(bool hasOrder, bool drove)
    {
        var r = await SharedReportAsync();
        await using (var db = CreateDb())
        {
            var entries = await db.NameInvolvements.Where(x => x.OwnerId == r.IncidentId && x.NameId == r.PersonId).Select(x => x.Id).ToListAsync();
            await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => entries.Contains(a.AggregateId)).ExecuteDeleteAsync();
            await db.InvolvementReadModels.Where(x => x.OwnerId == r.IncidentId && x.IndexEntryId == r.PersonId).ExecuteDeleteAsync();
            await db.NameInvolvements.Where(x => x.OwnerId == r.IncidentId && x.NameId == r.PersonId).ExecuteDeleteAsync();
        }
        if (!drove)
            await WithoutTheirVehicleAsync(r);
        if (!hasOrder)
            BackUp();
        var orderId = await OrderedAsync(r);
        if (hasOrder)
            BackUp();
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync($"DELETE FROM \"IncidentOffenders\" WHERE \"NameId\" = {r.PersonId}");
        await PlantAsync("IncidentOffenders", ("IncidentId", r.IncidentId), ("SequenceNumber", 1), ("NameId", r.PersonId), ("Age", "36"), ("Sex", "M"), ("Race", "W"));
        await CarryOutAsync(orderId);
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 2, 0, 0, 0), await CheckAsync());

        await using var after = CreateDb();
        Assert.Equal(!drove, await after.Incidents.AnyAsync(i => i.Id == r.IncidentId && i.Offenders.Any(o => o.NameId == r.PersonId)));
        Assert.Equal(!drove, Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredRecordsRemoved).Message
            .Contains("somebody has to read it", StringComparison.Ordinal));
        if (drove)
            Assert.Empty(await PlacesOfPersonAsync(r, r.ArrestId));
    }

    /// <summary>The same of their row as a victim, whose entry as one went too: with a journal that names another row, the one that is back is theirs by name.</summary>
    [Fact]
    public async Task A_victim_row_the_journal_does_not_name_goes_again_with_their_entry_as_one()
    {
        var r = await SharedReportAsync();
        var entry = await PutOnReportAsync(r.IncidentId, r.PersonId, "Victim");
        (string, object?)[] row = [("IncidentId", r.IncidentId), ("SequenceNumber", 2), ("NameId", r.PersonId), ("VictimType", "I"), ("Relationships", "02ST")];
        await PlantAsync("IncidentVictims", row);
        await PlantAsync("IncidentTexasSexOffenses", ("IncidentId", r.IncidentId), ("VictimSequenceNumber", 2), ("OffenderSequenceNumber", 2), ("HasExtended", true),
            ("VictimAge", "36"), ("OffenderAge", "47"), ("OffenderSex", "M"), ("OffenderRace", "W"), ("Relationship", "ST"));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness, entry);
        BackUp();
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync($"DELETE FROM \"IncidentVictims\" WHERE \"NameId\" = {r.PersonId}");
        await PlantAsync("IncidentVictims", row);
        await CarryOutAsync(orderId);
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 2, 0, 0, 0), await CheckAsync());

        Assert.Empty(await PlacesOfPersonAsync(r, r.ArrestId, entry));
        await using var after = CreateDb();
        var incident = await after.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId);
        Assert.Equal(r.VictimId, Assert.Single(incident.Victims).NameId);
        Assert.Equal([1, 1], incident.TexasSexOffenses.Select(l => l.VictimSequenceNumber));
    }

    /// <summary>The arrest says who the person was, and something stands in its way: the report is not done without it.</summary>
    [Fact]
    public async Task A_report_waits_with_the_arrest_that_says_who_was_on_it()
    {
        var (r, orderId) = await TakenOutAsync(_ => [], WithoutEntriesAsync);
        await RestoreAsync();
        await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId),
            ("PropertyItemId", await PlantAsync("PropertyItems", ("RecordNumber", 7002L), ("Status", RecordStatus.Open))),
            ("Status", EvidenceStatus.InStorage), ("TagNumber", "E-7002"));

        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 0, Unresolved: 2, Held: 2, 0), await CheckAsync());
        Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(RecordRestrictions.HeldForCourtOrder));

        await using (var db = CreateDb())
            await db.EvidenceItems.IgnoreQueryFilters().ExecuteDeleteAsync();
        Assert.Equal(new CourtOrderRestoreReport(2, 2, 0, 0, 0), await CheckAsync());
        Assert.Empty(await PlacesOfPersonAsync(r, r.ArrestId));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(r.IncidentId));
    }

    /// <summary>With one home of the journal unread, an entry only that one has may be what the report is hidden for.</summary>
    [Fact]
    public async Task Nothing_is_shown_again_while_a_home_of_the_journal_cannot_be_read()
    {
        var (r, _) = await TakenOutAsync(r => [r.Suspect, r.Witness]);
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(r.IncidentId, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident,
                RecordRestrictions.HeldForCourtOrder, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        Executor.JournalUnreadable = new UnauthorizedAccessException("The volume is somebody else's.");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CheckAsync());
        Assert.Equal(RecordRestrictions.HeldForCourtOrder, await MarksOfAsync(r.IncidentId));

        Executor.JournalUnreadable = null;
        await CheckAsync();
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(r.IncidentId));
    }

    [Fact]
    public async Task A_witness_the_order_left_on_the_report_is_left_on_it_again()
    {
        var (r, _) = await TakenOutAsync(r => [r.Suspect]);
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(2, 2, 0, 0, 0), await CheckAsync());

        await using var db = CreateDb();
        Assert.Equal([r.Witness], await EntriesOf(db, r.IncidentId, r.PersonId).ToListAsync());
        Assert.False(await db.Incidents.AnyAsync(i => i.Offenders.Any(o => o.NameId == r.PersonId)));
        Assert.True(await db.Incidents.AnyAsync(i => i.Victims.Any(v => v.NameId == r.VictimId)));
        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());
    }

    /// <summary>The report was hidden while the person could not be taken out of it: once they are out, everybody works on it again.</summary>
    [Fact]
    public async Task A_report_that_was_hidden_until_the_person_is_out_of_it_again_is_shown_again()
    {
        var (r, orderId) = await TakenOutAsync(r => [r.Suspect, r.Witness]);
        await RestoreAsync();
        var month = await PlantAsync("NibrsSubmissions", ("Status", NibrsSubmissionStatus.Preparing), ("ReportingYear", 2026));

        var report = await CheckAsync();

        Assert.Equal((0, 2, 2), (report.RemovedAgain, report.Unresolved, report.Held));
        Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderCarryOut])));
        Assert.Null(await Send(new GetIncidentByIdQuery(r.IncidentId)));

        await using (var db = CreateDb())
            await db.NibrsSubmissions.Where(s => s.Id == month).ExecuteDeleteAsync();
        report = await CheckAsync();

        Assert.Equal((2, 0, 0), (report.RemovedAgain, report.Unresolved, report.Held));
        Assert.Empty(await PlacesOfPersonAsync(r, r.ArrestId));
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(r.IncidentId));
        Assert.NotNull(await Send(new GetIncidentByIdQuery(r.IncidentId)));
        var shown = Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredRecordsShown);
        Assert.Equal((Guid?)orderId, shown.AggregateId);
        Assert.DoesNotContain(r.IncidentId.ToString(), $"{shown.Message}{shown.Payload}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A restriction somebody put on the report is theirs: only the mark of the check goes.</summary>
    [Fact]
    public async Task A_restriction_of_the_report_stays_when_it_is_shown_again()
    {
        var (r, _) = await TakenOutAsync(r => [r.Suspect, r.Witness]);
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(r.IncidentId, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident,
                RecordRestrictions.Sensitive | RecordRestrictions.HeldForCourtOrder, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());

        Assert.Equal(RecordRestrictions.Sensitive, await MarksOfAsync(r.IncidentId));
    }

    /// <summary>
    /// The journal's word about a report that stays is not that the report goes: an entry that says so was not written by this system.
    /// </summary>
    [Theory]
    [InlineData("Incidents")]
    [InlineData("Names")]
    public async Task An_entry_that_would_take_a_whole_record_hides_the_report_and_deletes_nothing(string table)
    {
        var (r, _) = await TakenOutAsync(r => [r.Suspect, r.Witness]);
        await RewriteAsync(json => json["rows"]![table] = new JsonArray((table == "Names" ? r.PersonId : r.IncidentId).ToString("D")), of: await EntryOfReportAsync());
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal(0, report.RemovedAgain);
        await using var db = CreateDb();
        Assert.True(await db.Incidents.IgnoreQueryFilters().AnyAsync(i => i.Id == r.IncidentId));
        Assert.True(await db.Names.IgnoreQueryFilters().AnyAsync(n => n.Id == r.PersonId));
        Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
        // And it stays hidden however often it is asked, with nobody the wiser about what the entry said.
        await CheckAsync();
        Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
    }

    /// <summary>The backup has the line as it was before somebody decided to take the person out rather than remove the report.</summary>
    [Fact]
    public async Task An_order_the_backup_holds_with_another_decision_on_the_line_is_not_marked_as_carried_out()
    {
        var (r, orderId) = await TakenOutAsync(r => [r.Suspect, r.Witness]);
        await RestoreAsync();
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync("UPDATE \"CourtOrderScopeLines\" SET \"Disposition\" = 'Remove' WHERE \"Disposition\" = 'Obliterate'");

        Assert.Equal(new CourtOrderRestoreReport(2, 2, 0, 0, 0), await CheckAsync());

        Assert.Empty(await PlacesOfPersonAsync(r, r.ArrestId));
        await using (var db = CreateDb())
            Assert.True(await db.Incidents.AnyAsync(i => i.Id == r.IncidentId)); // the journal says what was done, and that is done again
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);
        Assert.Contains("The order itself is not in the register as carried out",
            Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredRecordsRemoved).Message, StringComparison.Ordinal);
    }
}
