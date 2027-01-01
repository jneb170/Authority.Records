using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;
using Npgsql;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The audit trail of what an order removed (roadmap 1.20 PR 9): emptied with it, again for what was written meanwhile, and again after a
/// restore. That nothing in it names the record is asked by every other test of the executor (<see cref="CourtOrderExecutorHarness.TracesAsync"/>).
/// </summary>
public sealed class CourtOrderTrailTests : CourtOrderEvidenceHarness
{
    private Exception? _fails;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<AuditEpochService>();
        services.AddSingleton<AuditBreakReporter>();
        services.AddSingleton<AuditChainSealer>();
        services.AddSingleton<AuditChainVerifier>();
        services.RemoveAll<IAuditTombstones>();
        services.AddSingleton<IAuditTombstones>(sp => new Failing(ActivatorUtilities.CreateInstance<AuditTombstoner>(sp), this));
    }

    private sealed class Failing(IAuditTombstones inner, CourtOrderTrailTests test) : IAuditTombstones
    {
        public Task<IReadOnlyList<AuditTombstoneCount>> ReplaceAsync(IApplicationDbContext db, AuditTombstoneRequest request, CancellationToken cancellationToken) =>
            test._fails is { } fails ? throw fails : inner.ReplaceAsync(db, request, cancellationToken);
    }

    /// <summary>
    /// A case set aside on a report the person was taken out of is no part of what the order emptied, and only the register says so. It says it once the order
    /// has forgotten the person as well, or the next check after a restore would take the case for one that lost something.
    /// </summary>
    [Fact]
    public async Task A_case_the_order_left_is_still_known_as_left_once_the_order_forgot_the_person()
    {
        var r = await SharedReportAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        Assert.Contains((await GetAsync(orderId)).SetAsides, a => (a.RecordType, a.RecordId) == (CourtOrders.CaseRecord, caseId));
        await CarryOutAsync(orderId);
        foreach (var kind in (await GetAsync(orderId)).LettersOwed)
            await Send(new RecordCourtOrderLetterCommand(orderId, await VersionAsync(), kind, Today.AddDays(-1), CourtOrders.CertifiedMail));
        await Send(new VerifyCourtOrderCommand(orderId, await VersionAsync()));

        // The internal id stays on the order, with nothing that was said of it, and no page tells it.
        var reduced = await GetAsync(orderId);
        Assert.True(reduced.IsReduced);
        Assert.Empty(reduced.SetAsides);
        await using (var db = CreateDb())
        {
            var left = Assert.Single(await db.CourtOrders.Where(o => o.Id == orderId).SelectMany(o => o.SetAsides).AsNoTracking().ToListAsync());
            Assert.Equal((CourtOrders.CaseRecord, caseId, null, null), (left.RecordType, left.RecordId, left.RecordNumber, left.Note));
        }

        await using var look = CreateDb();
        await using var transaction = await look.Database.BeginTransactionAsync();
        var line = Assert.Single(await look.CourtOrders.Where(o => o.Id == orderId).SelectMany(o => o.ScopeLines).AsNoTracking().ToListAsync(),
            l => l.RecordType == CourtOrders.IncidentRecord);
        var changed = await CourtOrderTrail.ChangedAsync(look, new CourtOrderWalk(new CourtOrderTables(look)), orderId,
            [new(line.Id, line.Disposition, new CourtOrderJournalContent(line.RecordType, line.RecordId, new Dictionary<string, IReadOnlyList<string>>(), [], []))],
            CancellationToken.None);
        Assert.Equal((true, false), (changed.ContainsKey(r.IncidentId), changed.ContainsKey(caseId)));

        async Task<Guid> VersionAsync() => Guid.Parse((await GetAsync(orderId)).Version);
    }

    /// <summary>
    /// An order can be verified before the second look at what a running request wrote, and the register has forgotten by then whom it took out of a record that
    /// stays. The entry that has the two together loses the person all the same.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_running_request_writes_of_the_person_goes_though_the_order_forgot_them_before_the_second_look(bool isMistakenArrest)
    {
        var r = await SharedReportAsync();
        Guid orderId;
        if (isMistakenArrest)
        {
            orderId = await MistakenAsync();
            await LineAsync(orderId, r.ArrestId, r.PersonId, r.VictimId);
            await ConfirmAsync(orderId);
        }
        else
            orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await CarryOutAsync(orderId);
        foreach (var kind in (await GetAsync(orderId)).LettersOwed)
            await Send(new RecordCourtOrderLetterCommand(orderId, await VersionAsync(), kind, Today.AddDays(-1), CourtOrders.CertifiedMail));
        await Send(new VerifyCourtOrderCommand(orderId, await VersionAsync()));
        Assert.True((await GetAsync(orderId)).IsReduced);

        var ago = CourtOrderAfterCommit.SweepAgainAfter + TimeSpan.FromMinutes(1);
        var record = isMistakenArrest ? r.ArrestId : r.IncidentId;
        var meanwhile = await AccessedAsync(DateTime.UtcNow - ago - TimeSpan.FromMinutes(1), "Viewed 3 records (GetPeopleOnReport).", "{}",
            AuditSubject.ById(isMistakenArrest ? AuditSubjects.Arrest : AuditSubjects.Incident, record), AuditSubject.ById(AuditSubjects.Name, r.PersonId),
            AuditSubject.ById(AuditSubjects.Name, r.VictimId));
        await CompletedAsync(ago);
        await AfterCommit.RunAsync(null, CancellationToken.None);

        await using var db = CreateDb();
        Assert.Equal([record, null, r.VictimId],
            await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(s => s.AuditEntryId == meanwhile).OrderBy(s => s.Ordinal).Select(s => s.RecordId).ToListAsync());

        async Task<Guid> VersionAsync() => Guid.Parse((await GetAsync(orderId)).Version);
    }

    /// <summary>
    /// What is kept of the person in memory for the second look goes with it, or after a day: files that came back alone have no such look, and a month being
    /// prepared for the state can put one off for as long.
    /// </summary>
    [Fact]
    public async Task Nothing_of_the_person_is_kept_in_memory_for_longer_than_a_day()
    {
        var (recent, old) = (Guid.NewGuid(), Guid.NewGuid());
        var now = DateTime.UtcNow;
        AfterCommit.Knows(recent, new Dictionary<(string, long), Guid>(), [], now);
        AfterCommit.Knows(old, new Dictionary<(string, long), Guid>(), [], now - CourtOrderAfterCommit.SweepAgainWithin - TimeSpan.FromMinutes(1));

        await AfterCommit.RunAsync(null, CancellationToken.None);

        Assert.Equal((true, false), (AfterCommit.StillKnows(recent), AfterCommit.StillKnows(old)));
    }

    /// <summary>An entry as a request writes one, once it ends.</summary>
    private async Task<Guid> AccessedAsync(DateTime at, string message, string payload, params AuditSubject[] subjects)
    {
        await using var db = CreateDb();
        var row = AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Of(AuditKind.View), ActionType = "View", EventType = "GetArrestByIdQuery", RequestName = "GetArrestByIdQuery",
            Outcome = AuditOutcomes.Succeeded, Severity = "Information", OccurredOnUtc = at, JurisdictionId = JurisdictionId, AgencyId = AgencyA, UserId = UserA,
            Source = AuditSources.Web, CorrelationId = Guid.NewGuid(), Subjects = subjects, Message = message, Payload = payload,
        }, "Officer Tester");
        db.AuditLogReadModels.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private async Task<AuditLogReadModel> EntryOfTrailAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == id);
    }

    private async Task AssertEmptiedAsync(params Guid[] ids)
    {
        foreach (var id in ids)
        {
            var entry = await EntryOfTrailAsync(id);
            Assert.Equal((Guid.Empty, null, AuditTombstone.Message, AuditTombstone.Payload), (entry.AggregateId, entry.RecordNumber, entry.Message, entry.Payload));
        }
    }

    private async Task<long> NumberOfAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrestId).Select(a => a.RecordNumber).SingleAsync();
    }

    private async Task SealAndVerifyAsync()
    {
        while (await Provider.GetRequiredService<AuditChainSealer>().SealBatchAsync(CancellationToken.None) > 0)
        {
        }
        Assert.Equal(0, (await Provider.GetRequiredService<AuditChainVerifier>().VerifyAsync(true, CancellationToken.None)).Breaks);
    }

    private async Task CompletedAsync(TimeSpan ago)
    {
        await using var accounts = CreateAccountsDb();
        await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc, DateTime.UtcNow - ago));
    }

    [Fact]
    public async Task Who_did_what_and_when_stays_of_every_entry_and_the_chains_still_verify()
    {
        await Provider.GetRequiredService<AuditEpochService>().EnsureAsync(recordsDatabaseEmpty: true, CancellationToken.None);
        var r = await ArrestWithEverythingAsync();
        var viewed = await AccessedAsync(DateTime.UtcNow, $"Viewed arrest {await NumberOfAsync(r.ArrestId)}.", $$"""{"Id":"{{r.ArrestId}}"}""",
            new AuditSubject(AuditSubjects.Arrest, r.ArrestId, await NumberOfAsync(r.ArrestId)));
        // Somebody typed the name of the person arrested, and found the arrest and another.
        var searched = await AccessedAsync(DateTime.UtcNow, "Searched (SearchAll): 2 results.", """{"Term":"Marlowe Quillfeather"}""",
            AuditSubject.ById(AuditSubjects.Arrest, r.ArrestId), new AuditSubject(AuditSubjects.Arrest, Guid.NewGuid(), 990016));
        await SealAndVerifyAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        // What an entry says of who, what kind of thing and when.
        async Task<List<string>> ActsAsync()
        {
            await using var db = CreateDb();
            return (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.Category != AuditCategories.Integrity).ToListAsync())
                .Select(a => $"{a.Id} {a.OccurredOnUtc:O} {a.UserId} {a.UserDisplayName} {a.AgencyId} {a.Category} {a.EventType} {a.ActionType} {a.Outcome} {a.RecordType} {a.AggregateVersion} {a.RowMac} {a.ContentDigest}")
                .Order(StringComparer.Ordinal).ToList();
        }
        var before = await ActsAsync();

        await CarryOutAsync(orderId);

        Assert.Empty(before.Except(await ActsAsync()));
        await AssertEmptiedAsync(viewed);
        Assert.Equal(("Searched (SearchAll): 2 results.", AuditTombstone.Payload), ((await EntryOfTrailAsync(searched)).Message, (await EntryOfTrailAsync(searched)).Payload));
        await SealAndVerifyAsync();
        // What backs a replacement names no record, no order and nobody, and nothing leads from it to who carried the order out.
        await using var db = CreateDb();
        var backing = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.ActionType == IntegrityActions.Redaction).ToListAsync();
        Assert.NotEmpty(backing);
        Assert.All(backing, b => Assert.Equal((AuditSubjects.AuditEntry, null, null, null, "The content of an audit entry was removed."),
            (b.RecordType, b.RecordNumber, b.UserId, b.CorrelationId, b.Message)));
        Assert.Empty(await TracesAsync([r.ArrestId], MayNameIt));
        Assert.DoesNotContain(backing, b => $"{b.AggregateId} {b.Message} {b.Payload}".Contains(orderId.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Nothing_goes_when_the_trail_cannot_be_emptied()
    {
        var r = await ArrestWithEverythingAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceNotDirected);
        var before = await ContentAsync();
        _fails = new InvalidOperationException("The audit trail cannot be written.");

        await Assert.ThrowsAsync<InvalidOperationException>(() => CarryOutAsync(orderId));

        Assert.Equal(before, await ContentAsync());
        _fails = null;
        await CarryOutAsync(orderId);
        Assert.Empty(await TracesAsync([r.ArrestId], MayNameIt));
    }

    /// <summary>The sealer and retention write to the trail as well, and the database ends one of two that wait for each other.</summary>
    [Fact]
    public async Task An_order_that_the_database_ended_to_let_another_go_on_is_one_to_try_again()
    {
        var r = await ArrestWithEverythingAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceNotDirected);
        var before = await ContentAsync();
        _fails = new PostgresException("deadlock detected", "ERROR", "ERROR", PostgresErrorCodes.DeadlockDetected);

        Assert.Equal("court-order.busy", (await RefusedAsync(orderId)).Code);

        Assert.Equal(before, await ContentAsync());
    }

    /// <summary>A request that began before the commit writes its entry when it ends, by the record's number alone in one case.</summary>
    [Fact]
    public async Task What_a_running_request_writes_of_the_record_is_emptied_on_the_second_look_and_no_other_entry()
    {
        var r = await ArrestWithEverythingAsync();
        var number = await NumberOfAsync(r.ArrestId);
        var began = DateTime.UtcNow;
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);
        var byId = await AccessedAsync(began, "Viewed an arrest.", "{}", AuditSubject.ById(AuditSubjects.Arrest, r.ArrestId));
        var byNumber = await AccessedAsync(began, $"Viewed arrest {number}.", $$"""{"Number":{{number}}}""", AuditSubject.ByNumber(AuditSubjects.Arrest, number));
        var other = await AccessedAsync(began, "Viewed arrest 990017.", """{"Number":990017}""", AuditSubject.ByNumber(AuditSubjects.Arrest, 990017));
        await AfterCommit.RunAsync(null, CancellationToken.None);
        Assert.Equal(r.ArrestId, (await EntryOfTrailAsync(byId)).AggregateId); // too soon: such a request could be running still
        // Nor does the check after a restore, which a restart runs too, take it for something that came back.
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        Assert.Empty(await AlertsAsync());
        Assert.Equal(r.ArrestId, (await EntryOfTrailAsync(byId)).AggregateId);

        await CompletedAsync(CourtOrderAfterCommit.SweepAgainAfter + TimeSpan.FromMinutes(1));
        await AfterCommit.RunAsync(null, CancellationToken.None);

        await AssertEmptiedAsync(byId, byNumber);
        Assert.Equal("Viewed arrest 990017.", (await EntryOfTrailAsync(other)).Message);
        Assert.Contains(Executor.Said.Lines, l => l.Message.StartsWith("Emptied 2 audit entries", StringComparison.Ordinal));
    }

    /// <summary>The audit tables restored by themselves, or an order carried out before the trail could be emptied (D27): its count said so.</summary>
    [Fact]
    public async Task A_trail_that_says_it_still_or_again_is_emptied_by_the_journal_and_the_order_counts_it()
    {
        var (r, orderId, ids) = await RemovedAsync();
        var gone = await EntryAsync();
        var row = Guid.Parse(System.Text.Json.Nodes.JsonNode.Parse(gone.Content)!["rows"]!["ChargeLinks"]?.AsArray()[0]?.ToString() ?? r.ArrestId.ToString());
        var back = await AccessedAsync(gone.WrittenAtUtc.AddDays(-3), "Viewed arrest 990018.", "{}", new AuditSubject(AuditSubjects.Arrest, r.ArrestId, 990018));
        var byNumber = await AccessedAsync(gone.WrittenAtUtc.AddDays(-2), "Viewed arrest 990018.", """{"Number":990018}""", AuditSubject.ByNumber(AuditSubjects.Arrest, 990018));
        var ofRow = await AccessedAsync(gone.WrittenAtUtc.AddDays(-1), "Viewed a charge.", $$"""{"ChargeLinkId":"{{row}}"}""");
        await using (var db = CreateDb())
            await db.CourtOrderStoreCounts.Where(c => c.OrderId == orderId && c.Store == "AuditTrailEntries").ExecuteUpdateAsync(s => s.SetProperty(c => c.Cleared, 0));

        var look = await Check.LookAsync(CancellationToken.None);
        Assert.Equal((1, 0, 1, 0), (look.Entries, look.RemovedAgain, look.Unresolved, look.Held));
        Assert.Equal(r.ArrestId, (await EntryOfTrailAsync(back)).AggregateId);

        _fails = new InvalidOperationException("The audit trail cannot be written.");
        Assert.Equal(new CourtOrderRestoreReport(1, 0, Unresolved: 1, 0, 0), await CheckAsync());
        _fails = null;
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());

        await AssertEmptiedAsync(back, byNumber, ofRow);
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        await using var after = CreateDb();
        var count = await after.CourtOrderStoreCounts.SingleAsync(c => c.OrderId == orderId && c.Store == "AuditTrailEntries");
        Assert.Equal((3, 3), (count.Found, count.Cleared));
        // Somebody is told, once, by the order and by numbers alone: nothing else says that the system emptied what no request asked it to.
        var told = Assert.Single(await RowsOfTheCheckAsync());
        Assert.Equal((AuditCategories.Integrity, IntegrityActions.RestoredEntriesEmptied, orderId, "Critical"), (told.Category, told.ActionType, told.AggregateId, told.Severity));
        Assert.Equal("""{"entries":3,"listed":0,"peopleKnown":true}""", told.Payload);
        Assert.Single(await AlertsAsync());
        // Somebody who asks for the record by an old link says nothing new, and the check does not go on about it.
        var asked = await AccessedAsync(DateTime.UtcNow, "Not found: view.", "{}", AuditSubject.ById(AuditSubjects.Arrest, r.ArrestId));
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        Assert.Equal(r.ArrestId, (await EntryOfTrailAsync(asked)).AggregateId);
    }

    [Fact]
    public async Task A_report_the_person_is_out_of_keeps_what_was_done_to_it_since_and_loses_what_an_old_entry_says_again()
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await CarryOutAsync(orderId);
        await using var accounts = CreateAccountsDb();
        var carriedOut = await accounts.CourtOrderJournalEntries.MaxAsync(e => e.WrittenAtUtc);
        async Task<Guid> ChangedAsync(DateTime at, string said)
        {
            await using var db = CreateDb();
            var row = AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), "IncidentDetailsUpdated", "Information", at, JurisdictionId, r.IncidentId, 9,
                AuditSubjects.Incident, "Updated", UserA, "Incident updated.", $$"""{"Details":"{{said}}"}""", userDisplayName: "Officer Tester", agencyId: AgencyA);
            db.AuditLogReadModels.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        }
        var since = await ChangedAsync(DateTime.UtcNow, "The door was open.");
        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());

        // A row of the arrest is back: its line is repeated, and the report's with it, of which nothing is.
        await PlantAsync("ArrestReadModels", ("Id", r.ArrestId));
        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 2, 0, 0, 0), await CheckAsync());
        Assert.Equal("""{"Details":"The door was open."}""", (await EntryOfTrailAsync(since)).Payload);

        var old = await ChangedAsync(carriedOut.AddDays(-1), "Marlowe Quillfeather hid.");
        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());
        var emptied = await EntryOfTrailAsync(old);
        Assert.Equal((r.IncidentId, "Incident updated.", AuditTombstone.Payload), (emptied.AggregateId, emptied.Message, emptied.Payload));
        Assert.Equal("""{"Details":"The door was open."}""", (await EntryOfTrailAsync(since)).Payload);
    }

    /// <summary>What the trail holds of a custody event: the payload has the digest its chain is checked by (1.11, D21).</summary>
    private async Task<Guid> CustodyEntryAsync(Guid item, DateTime at)
    {
        await using var db = CreateDb();
        var row = AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), "EvidenceCustodyRecorded", "Information", at, JurisdictionId, item, 1,
            AuditSubjects.EvidenceItem, "Updated", UserA, "Evidence custody recorded.", CustodyDigest, userDisplayName: "Officer Tester", agencyId: AgencyA);
        db.AuditLogReadModels.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private const string CustodyDigest = """{"Digest":"5F1C"}""";

    [Fact]
    public async Task The_entries_of_a_chain_of_custody_go_with_a_removed_record_and_no_others_do()
    {
        var r = await WithoutTextArrestAsync();
        var removed = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var staying = await EvidenceAsync(InvolvementOwnerTypes.Incident, r.IncidentId, EvidenceStatus.InStorage);
        var (gone, kept) = (await CustodyEntryAsync(removed.Item, DateTime.UtcNow), await CustodyEntryAsync(staying.Item, DateTime.UtcNow));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)), CourtOrders.EvidenceNotDirected);

        await AssertEmptiedAsync(gone);
        var entry = await EntryOfTrailAsync(kept);
        Assert.Equal((staying.Item, "Evidence custody recorded.", CustodyDigest), (entry.AggregateId, entry.Message, entry.Payload));
    }

    /// <summary>
    /// A person is taken out of a report again, after a restore, and the report has evidence by then: it stays with the report, and so does every digest its
    /// chain of custody is checked by.
    /// </summary>
    [Fact]
    public async Task The_custody_entries_of_a_report_that_stays_are_whole_after_the_person_is_taken_out_of_it_again()
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        var chain = await EvidenceAsync(InvolvementOwnerTypes.Incident, r.IncidentId, EvidenceStatus.InStorage);
        var entry = await CustodyEntryAsync(chain.Item, DateTime.UtcNow.AddDays(-1));

        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 2, 0, 0, 0), await CheckAsync());
        await CompletedAsync(CourtOrderAfterCommit.SweepAgainAfter + TimeSpan.FromMinutes(1));
        await AfterCommit.RunAsync(null, CancellationToken.None);

        var after = await EntryOfTrailAsync(entry);
        Assert.Equal((chain.Item, "Evidence custody recorded.", CustodyDigest), (after.AggregateId, after.Message, after.Payload));
        Assert.All(await RowsAsync(), table => Assert.True(table.Key.StartsWith("RecordOutput", StringComparison.Ordinal) || table.Value > 0, $"{table.Key} is empty"));
    }

    /// <summary>The files are restored by themselves: the report is as it was left and edited since, and only the file goes again.</summary>
    [Fact]
    public async Task What_was_done_to_the_report_since_stays_when_no_more_than_a_file_of_it_came_back()
    {
        var r = await SharedReportAsync();
        var theirs = await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId);
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await DecideFilesAsync(orderId, theirs);
        BackUp();
        await CarryOutAsync(orderId);
        Guid since;
        await using (var db = CreateDb())
        {
            var row = AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), "IncidentDetailsUpdated", "Information", DateTime.UtcNow, JurisdictionId, r.IncidentId, 9,
                AuditSubjects.Incident, "Updated", UserA, "Incident updated.", """{"Details":"The door was open."}""", userDisplayName: "Officer Tester", agencyId: AgencyA);
            db.AuditLogReadModels.Add(row);
            await db.SaveChangesAsync();
            since = row.Id;
        }
        await RestoreFilesAsync();

        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 2, 0, 0, 0), await CheckAsync());

        Assert.Equal("""{"Details":"The door was open."}""", (await EntryOfTrailAsync(since)).Payload);
        // Nor does the second look that follows a removal repeated.
        await CompletedAsync(CourtOrderAfterCommit.SweepAgainAfter + TimeSpan.FromMinutes(1));
        await AfterCommit.RunAsync(null, CancellationToken.None);
        Assert.Equal("""{"Details":"The door was open."}""", (await EntryOfTrailAsync(since)).Payload);
    }

    /// <summary>A narrative is no part of the report by any key. Its text can have named them once and not now, so that nothing of it is redacted.</summary>
    [Fact]
    public async Task An_earlier_title_of_a_narrative_that_named_them_goes_from_the_trail_and_the_outbox_though_no_text_was_redacted()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Statement", "Orson Vexley ran.");
        Guid narrative;
        await using (var db = CreateDb())
            narrative = await db.Narratives.Select(n => n.Id).SingleAsync();
        async Task RetitleAsync(string title)
        {
            await using var db = CreateDb();
            var version = await db.Narratives.Select(n => n.ContentVersion).SingleAsync();
            await Send(new UpdateNarrativeContentCommand(narrative, title, "Orson Vexley ran.", version));
        }
        await RetitleAsync("Statement of Marlowe Quillfeather");
        await RetitleAsync("Statement");
        Assert.Contains("AuditTrailEntries: NarrativeContentUpdated", await PlacesOfPersonAsync(r));
        Assert.Contains("OutboxMessages.Content", await TracesAsync(["Statement of Marlowe Quillfeather"]));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync(["Statement of Marlowe Quillfeather"]));
        await using (var db = CreateDb())
            Assert.Equal("Statement", await db.Set<NarrativeReadModel>().IgnoreQueryFilters().Where(n => n.Id == narrative).Select(n => n.Title).SingleAsync());

        await using var accounts = CreateAccountsDb();
        var carriedOut = await accounts.CourtOrderJournalEntries.MaxAsync(e => e.WrittenAtUtc);
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.Add(AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), "NarrativeContentUpdated", "Information", carriedOut.AddDays(-1), JurisdictionId,
                narrative, 3, AuditSubjects.Narrative, "Updated", UserA, "Narrative updated.", $$"""{"NarrativeId":"{{narrative}}","Title":"Statement of Marlowe Quillfeather"}""",
                userDisplayName: "Officer Tester", agencyId: AgencyA));
            await db.SaveChangesAsync();
        }
        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());
        Assert.Empty(await TracesAsync(["Statement of Marlowe Quillfeather"]));
    }

    /// <summary>
    /// An entry that has the person and the report together says that they were on it; one that has the person and an arrest that is somebody else's now, that
    /// they were arrested. The journal does not say who was, and the register does: also for a request that was running, and for an entry that came back.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)] // as the export of a case lists the people on it
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task An_entry_that_names_the_person_with_the_record_loses_the_person_whenever_it_is_found(bool byNumber, bool isMistakenArrest)
    {
        var r = await SharedReportAsync();
        long number;
        await using (var db = CreateDb())
            number = await db.Names.Where(n => n.Id == r.PersonId).Select(n => n.RecordNumber).SingleAsync();
        Task<Guid> OpenedTogetherAsync(DateTime at) => AccessedAsync(at, "Viewed incident and 1 more (GetPeopleOnReport).", "{}",
            isMistakenArrest ? AuditSubject.ById(AuditSubjects.Arrest, r.ArrestId) : AuditSubject.ById(AuditSubjects.Incident, r.IncidentId),
            byNumber ? AuditSubject.ByNumber(AuditSubjects.Name, number) : AuditSubject.ById(AuditSubjects.Name, r.PersonId), AuditSubject.ById(AuditSubjects.Name, r.VictimId));
        async Task<List<(Guid?, long?)>> ListedAsync(Guid entry)
        {
            await using var db = CreateDb();
            return (await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(s => s.AuditEntryId == entry).OrderBy(s => s.Ordinal).ToListAsync())
                .Select(s => (s.RecordId, s.RecordNumber)).ToList();
        }
        (Guid?, long?)[] left = [(isMistakenArrest ? r.ArrestId : r.IncidentId, null), (null, null), (r.VictimId, null)];
        var before = await OpenedTogetherAsync(DateTime.UtcNow.AddMinutes(-1));
        Guid orderId;
        if (isMistakenArrest)
        {
            orderId = await MistakenAsync();
            await LineAsync(orderId, r.ArrestId, r.PersonId, r.VictimId);
            await ConfirmAsync(orderId);
        }
        else
            orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await CarryOutAsync(orderId);
        Assert.Equal(left, await ListedAsync(before));

        // A request that began before the order was carried out, which here was eleven minutes ago.
        var ago = CourtOrderAfterCommit.SweepAgainAfter + TimeSpan.FromMinutes(1);
        var meanwhile = await OpenedTogetherAsync(DateTime.UtcNow - ago - TimeSpan.FromMinutes(1));
        await CompletedAsync(ago);
        await AfterCommit.RunAsync(null, CancellationToken.None);
        Assert.Equal(left, await ListedAsync(meanwhile));

        await using var accounts = CreateAccountsDb();
        var carriedOut = await accounts.CourtOrderJournalEntries.MaxAsync(e => e.WrittenAtUtc);
        var restored = await OpenedTogetherAsync(carriedOut.AddDays(-2));
        Assert.Equal(new CourtOrderRestoreReport(isMistakenArrest ? 1 : 2, 0, 0, 0, 0), await CheckAsync());
        Assert.Equal(left, await ListedAsync(restored));
        // The person's own record stays, and so does what was done with it alone.
        var alone = await AccessedAsync(carriedOut.AddDays(-2), "Viewed name (GetName).", "{}", AuditSubject.ById(AuditSubjects.Name, r.PersonId));
        await CheckAsync();
        Assert.Equal(r.PersonId, (await EntryOfTrailAsync(alone)).AggregateId);
    }
}
