using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A person taken out of a record that has evidence (roadmap 1.20 PR 4d, second part): the evidence stays with its record, and what its rows say of the
/// person in typed words is read and marked as any text of a record that stays. The database's own part, the triggers, is tested on PostgreSQL
/// (<c>PostgresCourtOrderEvidenceTests</c>).
/// </summary>
public sealed class CourtOrderEvidenceRedactionTests : CourtOrderEvidenceHarness
{
    private readonly TestCustodyKeys _custodyKeys = new();

    // The rings the check of a chain reads, and the interceptor that vouches for each entry of the trail with them.
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        _custodyKeys.AddTo(services);
    }

    public override void Dispose()
    {
        base.Dispose();
        _custodyKeys.Dispose();
    }

    [Fact]
    public Task A_person_is_taken_out_of_what_the_chain_says_and_again_after_a_restore() => APersonIsTakenOutOfWhatTheChainSaysAsync();

    /// <summary>
    /// The backup is from while the item was out, and the person had it. Who holds an item now is changed by checking it in alone, so the repeated removal leaves
    /// that and all the rest goes. It is not found back at every check from then on, with an entry and an alert each time that say that records were removed again.
    /// </summary>
    [Fact]
    public async Task What_a_backup_says_of_whoever_holds_an_item_is_left_once_and_not_reported_at_every_check()
    {
        var r = await SharedReportAsync();
        var item = await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), ("Status", EvidenceStatus.Disposed));
        var handed = await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Sequence", 1), ("ToPartyPersonName", "Marlowe Quillfeather"), ("Reason", "Quillfeather asked"));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId, "Quillfeather", "Marlowe");
        BackUp();
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);
        await RestoreAsync();
        await DrainRefusalChecksAsync();
        await using (var db = CreateDb())
            await db.EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == item)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, EvidenceStatus.CheckedOut).SetProperty(i => i.HolderPartyPersonName, "Marlowe Quillfeather"));

        Assert.Equal(2, (await CheckAsync()).RemovedAgain);
        Assert.Equal(("Marlowe Quillfeather", "[redacted] asked"), (await SaysAsync("ToPartyPersonName"), await SaysAsync("Reason")));
        var rows = (await RowsOfTheCheckAsync()).Count;
        var alerts = (await AlertsAsync()).Select(a => (a.Id, a.Count)).ToList();

        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());
        Assert.Equal(rows, (await RowsOfTheCheckAsync()).Count);
        Assert.Equal(alerts, (await AlertsAsync()).Select(a => (a.Id, a.Count)));

        // Checked in: what the chain says of them is taken out as the order said.
        await using (var db = CreateDb())
            await db.EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == item)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, EvidenceStatus.InStorage).SetProperty(i => i.HolderPartyPersonName, (string?)null));
        await CheckAsync();
        Assert.Equal("[redacted] [redacted]", await SaysAsync("ToPartyPersonName"));

        Task<string?> SaysAsync(string column) => TextOfAsync("EvidenceCustodyEvents", column, handed);
    }

    /// <summary>
    /// The backup is from while the item was out, and the item comes back only after the restore: the act that takes it back copies the person's name from the
    /// one that gave it, and no journal knows of that act. Both are marked once nobody holds the item, and the chain goes on reading as one.
    /// </summary>
    [Fact]
    public async Task A_name_copied_into_the_chain_after_a_restore_goes_with_the_one_it_was_copied_from()
    {
        var r = await SharedReportAsync();
        await Send(new SeedEvidenceDefaultsCommand());
        var locations = await LocationsAsync();
        var item = await TakenInAsync(r.IncidentId, locations["MAIN-DROP"]);
        // Whoever submitted it does not accept it.
        var submitter = Acting;
        ActAs(Supervisor, AgencyA);
        await ActAsync(new RecordCustodyEventsCommand(EvidenceCustodyKind.Accepted, ItemIds: [item]) { LocationId = locations["MAIN-GEN"], SealIntact = true });
        await ActAsync(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, ItemIds: [item])
        {
            Party = new EvidenceOutsidePartyInput("CrimeLaboratory", "Marlowe Quillfeather", "L-55"), PurposeCode = "LaboratoryAnalysis", DueOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
        });
        ActAs(submitter.UserId, submitter.AgencyId);
        BackUp();
        await ActAsync(new RecordCustodyEventsCommand(EvidenceCustodyKind.ReturnedFromParty, ItemIds: [item]));
        await SetStatusAsync(item, EvidenceStatus.Disposed);
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId, "Quillfeather", "Marlowe");
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);
        await RestoreAsync();
        await DrainRefusalChecksAsync();

        await CheckAsync();
        Assert.Equal(["Marlowe Quillfeather"], await NamesAsync());
        await ActAsync(new RecordCustodyEventsCommand(EvidenceCustodyKind.ReturnedFromParty, ItemIds: [item]));
        Assert.Equal(["Marlowe Quillfeather", "Marlowe Quillfeather"], await NamesAsync());

        await CheckAsync();

        Assert.Equal(["[redacted] [redacted]", "[redacted] [redacted]"], await NamesAsync());
        await ActAsync(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedIn, ItemIds: [item]) { LocationId = locations["MAIN-GEN"], SealIntact = true });
        await using (var db = CreateDb())
        {
            var replay = EvidenceChainReplay.Replay(await ChainAsync(db));
            Assert.True(replay.Succeeded, $"{replay.Code} at {replay.FailedSequence}: {replay.Message}");
            Assert.Equal((await db.EvidenceItems.SingleAsync(i => i.Id == item)).State, replay.State);
        }
        var rows = (await RowsOfTheCheckAsync()).Count;
        await CheckAsync();
        Assert.Equal(rows, (await RowsOfTheCheckAsync()).Count);

        Task<List<EvidenceCustodyEvent>> ChainAsync(Shared.Infrastructure.Persistence.AppDbContext db) =>
            db.EvidenceCustodyEvents.Where(e => e.EvidenceItemId == item).OrderBy(e => e.Sequence).ToListAsync();

        async Task<List<string>> NamesAsync()
        {
            await using var db = CreateDb();
            return (await ChainAsync(db)).SelectMany(e => new[] { e.FromPartyPersonName, e.ToPartyPersonName }).OfType<string>().ToList();
        }

        async Task ActAsync(RecordCustodyEventsCommand command)
        {
            await Send(command);
            await DeliverOutboxAsync();
        }
    }

    /// <summary>
    /// The person is taken out of the report while an item of it is at the laboratory. The item stays checked out to whoever has it, comes back afterwards as any other does, and its
    /// chain still reads as one and prints.
    /// </summary>
    [Fact]
    public async Task An_item_at_the_laboratory_comes_back_after_the_person_was_taken_out_of_its_report()
    {
        var r = await SharedReportAsync();
        await Send(new SeedEvidenceDefaultsCommand());
        var locations = await LocationsAsync();
        var item = await TakenInAsync(r.IncidentId, locations["MAIN-DROP"]);
        var submitter = Acting;
        ActAs(Supervisor, AgencyA); // whoever submitted it does not accept it
        await ActAsync(new RecordCustodyEventsCommand(EvidenceCustodyKind.Accepted, ItemIds: [item]) { LocationId = locations["MAIN-GEN"], SealIntact = true });
        await ActAsync(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, ItemIds: [item])
        {
            Party = new EvidenceOutsidePartyInput("CrimeLaboratory", "Dana Whitlock", "L-55"), PurposeCode = "LaboratoryAnalysis", DueOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
        });
        ActAs(submitter.UserId, submitter.AgencyId);
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId, "Quillfeather");

        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        await using (var db = CreateDb())
        {
            var there = await db.EvidenceItems.SingleAsync(i => i.Id == item);
            Assert.Equal((EvidenceStatus.CheckedOut, "Dana Whitlock", "[redacted]'s phone"), (there.Status, there.HolderPartyPersonName, there.IntakeCopy.Description));
        }
        await ActAsync(new RecordCustodyEventsCommand(EvidenceCustodyKind.ReturnedFromParty, ItemIds: [item]));
        await ActAsync(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedIn, ItemIds: [item]) { LocationId = locations["MAIN-GEN"], SealIntact = true });

        await using (var db = CreateDb())
        {
            var there = await db.EvidenceItems.SingleAsync(i => i.Id == item);
            var chain = await db.EvidenceCustodyEvents.Where(e => e.EvidenceItemId == item).OrderBy(e => e.Sequence).ToListAsync();
            var replay = EvidenceChainReplay.Replay(chain);
            Assert.True(replay.Succeeded, $"{replay.Code} at {replay.FailedSequence}: {replay.Message}");
            Assert.Equal((there.State, EvidenceStatus.InStorage), (replay.State, there.Status));
            var check = await _custodyKeys.Verification().CheckAsync(db, there, chain, CancellationToken.None);
            Assert.All(check.Events.Values, e => Assert.True(e is EvidenceEventCheck.Verified or EvidenceEventCheck.NotChecked, e.ToString()));
            Assert.Empty(check.EntriesWithoutEvent);
        }
        var print = JsonSerializer.Serialize((await Send(new PrintEvidenceChainCommand(item))).Sections.SelectMany(s => s.Blocks).Select(b => (object)b));
        Assert.Contains("Dana Whitlock", print, StringComparison.Ordinal);
        Assert.DoesNotContain("Quillfeather", print, StringComparison.OrdinalIgnoreCase);

        async Task ActAsync(RecordCustodyEventsCommand command)
        {
            await Send(command);
            await DeliverOutboxAsync();
        }
    }

    private async Task<Dictionary<string, Guid>> LocationsAsync()
    {
        await using var db = CreateDb();
        return await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA).ToDictionaryAsync(l => l.Code, l => l.Id);
    }

    private async Task<Guid> TakenInAsync(Guid incidentId, Guid drop)
    {
        var property = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, SerialNumberState = PropertySerialStates.Known, SerialNumber = "HLD000001", Description = "Quillfeather's phone",
        }))).Id;
        var entry = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, property,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossSeized), null));
        var item = (await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, incidentId, entry, EvidenceCustodyReason.Evidence,
            EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1, "PaperBag", "S-1"), DropOffLocationId: drop))).Id;
        await DeliverOutboxAsync();
        return item;
    }

    /// <summary>
    /// The exemption names its columns by hand and is frozen once merged. A typed column added to one of these tables is read in the review like any other, so it
    /// needs a new exemption and a migration, or the redaction somebody marks would be refused by the database.
    /// </summary>
    [Fact]
    public void Every_typed_word_the_review_reads_of_an_insert_only_row_is_one_the_database_lets_a_court_order_redact()
    {
        using var db = CreateDb();
        var tables = new CourtOrderTables(db);
        IEnumerable<string> ReadOf(string table) => CourtOrderStoreCatalog.Find(table)!.FreeText.SelectMany(tables[table].Columns).Distinct().Order(StringComparer.Ordinal);

        foreach (var table in EvidenceCourtOrderExemption.InsertOnlyTables)
            Assert.Equal(ReadOf(table), EvidenceCourtOrderRedaction.Texts.GetValueOrDefault(table, []).Order(StringComparer.Ordinal));
        // Of the tables no trigger watches, the one text that only an act can change is who holds the item now.
        foreach (var table in new[] { "EvidenceItems", "EvidenceDispositionRequests", "EvidenceDispositionItems" })
            Assert.Equal(table == "EvidenceItems" ? ["HolderPartyPersonName"] : [], ReadOf(table).Where(tables[table].Fixed.Contains));
    }

    /// <summary>
    /// An item of a report that stays, whose words somebody read for the order and found to name nobody: the evidence is another case's, and its chain is checked
    /// as before, by the entries of its acts. What was typed in its notes and reworded since is not in the trail any more, as of any text that was read.
    /// </summary>
    [Fact]
    public async Task A_chain_whose_words_were_read_and_left_is_checked_as_before()
    {
        var r = await WithoutTextArrestAsync();
        await Send(new SeedEvidenceDefaultsCommand());
        var locations = await LocationsAsync();
        var item = await TakenInAsync(r.IncidentId, locations["MAIN-DROP"]);
        var submitter = Acting;
        ActAs(Supervisor, AgencyA); // whoever submitted it does not accept it
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Accepted, ItemIds: [item]) { LocationId = locations["MAIN-GEN"], SealIntact = true });
        await DeliverOutboxAsync();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, ItemIds: [item])
        {
            Party = new EvidenceOutsidePartyInput("CrimeLaboratory", "Dana Whitlock", "L-55"), PurposeCode = "LaboratoryAnalysis", DueOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
        });
        await DeliverOutboxAsync();
        ActAs(submitter.UserId, submitter.AgencyId);
        foreach (var notes in new[] { "Wexcombe's", "The suspect's" })
            await Send(new UpdateEvidenceNotesCommand(item, notes, await VersionAsync()));
        await SetStatusAsync(item, EvidenceStatus.Disposed);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "Nobody of this name");

        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        await using var db = CreateDb();
        var check = await _custodyKeys.Verification().CheckAsync(db, await db.EvidenceItems.SingleAsync(i => i.Id == item),
            await db.EvidenceCustodyEvents.Where(e => e.EvidenceItemId == item).OrderBy(e => e.Sequence).ToListAsync(), CancellationToken.None);
        Assert.Equal(3, check.Events.Count);
        Assert.All(check.Events.Values, e => Assert.Equal(EvidenceEventCheck.Verified, e));
        Assert.DoesNotContain(await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.AggregateId == item).Select(a => a.Payload).ToListAsync(),
            p => p.Contains("Wexcombe", StringComparison.Ordinal));

        async Task<long> VersionAsync()
        {
            await using var read = CreateDb();
            return (await read.EvidenceItems.SingleAsync(i => i.Id == item)).Version;
        }
    }

    /// <summary>
    /// What an entry of the chain said at the time is vouched for by the audit trail, and a redaction changes the entry and empties what the trail kept of it. So
    /// the check that a chain of custody for court prints says of the entry that it could not be checked, and never that somebody altered it.
    /// </summary>
    [Fact]
    public async Task A_chain_that_was_redacted_could_not_be_checked_and_did_not_fail()
    {
        var r = await WithoutTextArrestAsync();
        await Send(new SeedEvidenceDefaultsCommand());
        var item = await TakenInAsync(r.IncidentId, (await LocationsAsync())["MAIN-DROP"]);
        Assert.All((await CheckChainAsync()).Events.Values, e => Assert.Equal(EvidenceEventCheck.Verified, e));

        // The item was dealt with, and the person's arrest goes. The report stays, with an item that says whose it was.
        await SetStatusAsync(item, EvidenceStatus.Disposed);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "Quillfeather");
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        await using (var db = CreateDb())
            Assert.Equal("[redacted]'s phone", (await db.EvidenceItems.SingleAsync(i => i.Id == item)).IntakeCopy.Description);
        var check = await CheckChainAsync();
        Assert.NotEmpty(check.Events);
        Assert.All(check.Events.Values, e => Assert.Equal(EvidenceEventCheck.NotChecked, e));
        Assert.Empty(check.EntriesWithoutEvent);

        async Task<EvidenceChainCheck> CheckChainAsync()
        {
            await using var db = CreateDb();
            return await _custodyKeys.Verification().CheckAsync(db, await db.EvidenceItems.SingleAsync(i => i.Id == item),
                await db.EvidenceCustodyEvents.Where(e => e.EvidenceItemId == item).OrderBy(e => e.Sequence).ToListAsync(), CancellationToken.None);
        }
    }
}
