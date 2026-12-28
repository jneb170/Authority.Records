using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The rows and the scenarios of <see cref="CourtOrderEvidenceRemovalTests"/>, run on SQLite there and on PostgreSQL, with its triggers, by
/// <c>PostgresCourtOrderEvidenceTests</c>.
/// </summary>
public abstract class CourtOrderEvidenceHarness : CourtOrderRestoreHarness
{
    private long _planted = 8000;

    /// <summary>The rows of one item taken in on a record, each by the table it is in.</summary>
    protected sealed record Chain(Guid Item, Guid Event, Guid Count, Guid Request, Guid Terms, Guid Property);

    /// <summary>An item taken in on the record and out of custody since, with a row in every table of its chain, and a request of its own.</summary>
    protected async Task<Chain> EvidenceAsync(string ownerType, Guid ownerId, EvidenceStatus status = EvidenceStatus.Disposed)
    {
        var property = await PlantAsync("PropertyItems", ("RecordNumber", ++_planted), ("Status", RecordStatus.Open));
        var item = await PlantAsync("EvidenceItems", ("PropertyItemId", property), ("OwnerType", ownerType), ("OwnerId", ownerId),
            ("Status", status), ("TagNumber", $"E-{_planted}"));
        var custody = await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Sequence", 1));
        var onItem = await PlantAsync("EvidenceHolds", ("EvidenceItemId", item));
        await PlantAsync("EvidenceHoldReleases", ("EvidenceHoldId", onItem));
        var count = await PlantAsync("EvidenceInventories", ("RecordNumber", ++_planted));
        await PlantAsync("EvidenceInventoryLines", ("EvidenceInventoryId", count), ("EvidenceItemId", item), ("Sequence", 1));
        var request = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", ++_planted));
        var terms = await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", request), ("Version", 1));
        await PlaceAsync(request, item, custody);
        return new Chain(item, custody, count, request, terms, property);
    }

    /// <summary>
    /// The item's place on a request, with a sign-off and a decision, and the outcome recorded for it there unless it was taken off the request: a
    /// custody event is the outcome of one place only.
    /// </summary>
    protected async Task PlaceAsync(Guid request, Guid item, Guid custodyEvent, EvidenceDispositionItemState state = EvidenceDispositionItemState.Open)
    {
        await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item), ("State", state));
        await PlantAsync("EvidenceSignOffs", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item));
        await PlantAsync("EvidenceDispositionDecisions", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item));
        if (state == EvidenceDispositionItemState.Open)
            await PlantAsync("EvidenceDispositionOutcomes", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item), ("EvidenceCustodyEventId", custodyEvent));
    }

    protected async Task<Record> WithoutTextArrestAsync()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        return r;
    }

    /// <summary>How many rows each table of the chain of custody has.</summary>
    protected async Task<Dictionary<string, int>> RowsAsync()
    {
        await using var db = CreateDb();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var table in CourtOrderStoreCatalog.GoesOnceItsReportIsGone.Concat(["EvidenceInventories", "RecordOutputs", "RecordOutputSubjects"]))
            counts[table] = await db.Database.SqlQueryRaw<int>($"SELECT CAST(COUNT(*) AS integer) AS \"Value\" FROM \"{table}\"").SingleAsync();
        return counts;
    }

    /// <summary>An arrest goes whole, with a disposed item taken in on it and a row in every table of the item's chain.</summary>
    protected async Task TheWholeChainGoesWithTheArrestAsync()
    {
        var r = await WithoutTextArrestAsync();
        var chain = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        // A hold on the arrest itself, lifted, and what was recorded of its prosecution: both name it and no item.
        var onArrest = await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId));
        await PlantAsync("EvidenceHoldReleases", ("EvidenceHoldId", onArrest));
        await PlantAsync("EvidenceHoldReleases", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId));
        // A print of the one item, and a print of several that covers it and its hand-off.
        await PlantAsync("RecordOutputs", ("SubjectId", chain.Item), ("SubjectRecordType", "EvidenceItem"), ("Year", 2026), ("Number", 1L));
        var several = await PlantAsync("RecordOutputs", ("Year", 2026), ("Number", 2L));
        await PlantAsync("RecordOutputSubjects", ("RecordOutputId", several), ("RecordId", chain.Item));
        await PlantAsync("RecordOutputSubjects", ("RecordOutputId", several), ("RecordId", chain.Event));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        await CarryOutAsync(orderId);

        var rows = await RowsAsync();
        Assert.All(CourtOrderStoreCatalog.GoesOnceItsReportIsGone, table => Assert.True(rows[table] == 0, $"{table} still has {rows[table]} rows"));
        // The count stays, with the number it expected; so does the print of several, with nothing that names the item.
        Assert.Equal((1, 1, 0), (rows["EvidenceInventories"], rows["RecordOutputs"], rows["RecordOutputSubjects"]));
        await using var db = CreateDb();
        Assert.Equal(several, (await db.Set<Modules.Records.Domain.Entities.RecordOutput>().IgnoreQueryFilters().SingleAsync()).Id);
        Assert.Equal(chain.Count, (await db.EvidenceInventories.IgnoreQueryFilters().SingleAsync()).Id);
        Assert.Empty(await db.Arrests.IgnoreQueryFilters().ToListAsync());
        // The journal names what went, so that a restored backup's copy of it goes again (D29).
        var journal = string.Concat(Directory.GetFiles(Executor.JournalFolder).Select(File.ReadAllText));
        Assert.All(new[] { chain.Item, chain.Event, chain.Request, chain.Terms, onArrest },
            id => Assert.Contains(id.ToString("D"), journal, StringComparison.Ordinal));
    }

    /// <summary>
    /// A restored backup brought a removed arrest back, and evidence was taken in on it before the check hid it: the journal knows nothing of that
    /// item. While it is in custody the arrest waits, hidden; once it is dealt with, the next check removes the arrest again, and the item's
    /// records with it.
    /// </summary>
    protected async Task EvidenceTakenOnARestoredRecordGoesOnceItIsDealtWithAsync()
    {
        var (r, orderId, ids) = await RemovedAsync();
        await RestoreAsync();
        var chain = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId, EvidenceStatus.InStorage);

        Assert.Equal(new CourtOrderRestoreReport(1, 0, Unresolved: 1, Held: 1, 0), await CheckAsync());
        await DrainRefusalChecksAsync(); // the refused look at it waits there for a moment
        await using (var db = CreateDb())
            Assert.Equal(chain.Item, (await db.EvidenceItems.IgnoreQueryFilters().SingleAsync()).Id);

        await SetStatusAsync(chain.Item, EvidenceStatus.Disposed);
        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, 0), await CheckAsync());

        var rows = await RowsAsync();
        Assert.All(CourtOrderStoreCatalog.GoesOnceItsReportIsGone, table => Assert.True(rows[table] == 0, $"{table} still has {rows[table]} rows"));
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>A request that also has an item of a report that stays keeps its row and its terms, and loses only what it holds of the item that goes.</summary>
    protected async Task ARequestWithAnItemThatStaysKeepsItsRowAsync()
    {
        var r = await WithoutTextArrestAsync();
        var other = await CreateIncidentAsync();
        var going = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var staying = await EvidenceAsync(InvolvementOwnerTypes.Incident, other);
        // The item that goes was on the other item's request as well, and taken off it.
        await PlaceAsync(staying.Request, going.Item, going.Event, EvidenceDispositionItemState.Removed);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal(staying.Item, (await db.EvidenceItems.IgnoreQueryFilters().SingleAsync()).Id);
        Assert.Equal(staying.Request, (await db.EvidenceDispositionRequests.IgnoreQueryFilters().SingleAsync()).Id);
        var rows = await RowsAsync();
        Assert.Equal((1, 1, 1, 1, 1, 1),
            (rows["EvidenceDispositionTerms"], rows["EvidenceDispositionItems"], rows["EvidenceSignOffs"], rows["EvidenceDispositionDecisions"],
                rows["EvidenceDispositionOutcomes"], rows["EvidenceCustodyEvents"]));
    }

    /// <summary>The item's custody, as a disposal records it: written past the save's guard, which lets it move only with an event.</summary>
    protected async Task SetStatusAsync(Guid item, EvidenceStatus status)
    {
        await using var db = CreateDb();
        await db.EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == item).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, status));
    }
}

/// <summary>
/// A record that goes whole takes its evidence records with it (roadmap 1.20 PR 4d; 1.11, D6 and D28): the items taken in on it, their chain
/// of custody, the holds and releases that name it or them, their lines on a count and their place on requests to dispose of evidence. The
/// physical item comes first. A person taken out of a record that stays leaves its evidence where it is (<see cref="CourtOrderObliterateTests"/>). The
/// database's own part, the triggers, is tested on PostgreSQL (<c>PostgresCourtOrderEvidenceTests</c>).
/// </summary>
public sealed class CourtOrderEvidenceRemovalTests : CourtOrderEvidenceHarness
{
    [Fact]
    public Task A_removed_arrest_takes_its_evidence_and_the_whole_chain_with_it() => TheWholeChainGoesWithTheArrestAsync();

    [Fact]
    public Task Evidence_taken_on_a_restored_record_goes_with_it_once_the_item_is_dealt_with() => EvidenceTakenOnARestoredRecordGoesOnceItIsDealtWithAsync();

    [Fact]
    public Task A_request_that_also_has_an_item_of_a_report_that_stays_keeps_its_row_and_its_terms() => ARequestWithAnItemThatStaysKeepsItsRowAsync();

    [Theory]
    [InlineData(EvidenceStatus.Submitted)]
    [InlineData(EvidenceStatus.InStorage)]
    [InlineData(EvidenceStatus.CheckedOut)]
    [InlineData(EvidenceStatus.Missing)]
    public async Task An_item_still_in_custody_refuses_the_order_and_nothing_changes(EvidenceStatus status)
    {
        var r = await WithoutTextArrestAsync();
        await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId, status);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var before = await RowsAsync();

        var refused = await RefusedAsync(orderId);

        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.Contains("Line 1: Evidence taken on it is still in custody.", refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, await RowsAsync());
        await using var db = CreateDb();
        Assert.Single(await db.Arrests.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_hold_placed_on_the_report_refuses_the_order_until_it_is_lifted()
    {
        var r = await WithoutTextArrestAsync();
        var hold = await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        var refused = await RefusedAsync(orderId);

        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.Contains("Line 1: A hold placed on its evidence is in force.", refused.Message, StringComparison.Ordinal);
        await using (var db = CreateDb())
            Assert.Single(await db.Arrests.IgnoreQueryFilters().ToListAsync());

        await PlantAsync("EvidenceHoldReleases", ("EvidenceHoldId", hold));
        await CarryOutAsync(orderId);

        var rows = await RowsAsync();
        Assert.Equal((0, 0), (rows["EvidenceHolds"], rows["EvidenceHoldReleases"]));
        await using var after = CreateDb();
        Assert.Empty(await after.Arrests.IgnoreQueryFilters().ToListAsync());
    }
}
