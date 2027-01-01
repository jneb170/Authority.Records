using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Persistence.Migrations;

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
            ("Status", status), ("TagNumber", $"E-{_planted}"), ("RetentionClass", EvidenceRetentionClasses.General));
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

        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        await NoEvidenceIsLeftAsync();
        var rows = await RowsAsync();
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

        await NoEvidenceIsLeftAsync();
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

        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        await using var db = CreateDb();
        Assert.Equal(staying.Item, (await db.EvidenceItems.IgnoreQueryFilters().SingleAsync()).Id);
        Assert.Equal(staying.Request, (await db.EvidenceDispositionRequests.IgnoreQueryFilters().SingleAsync()).Id);
        var rows = await RowsAsync();
        Assert.Equal((1, 1, 1, 1, 1, 1),
            (rows["EvidenceDispositionTerms"], rows["EvidenceDispositionItems"], rows["EvidenceSignOffs"], rows["EvidenceDispositionDecisions"],
                rows["EvidenceDispositionOutcomes"], rows["EvidenceCustodyEvents"]));
    }

    /// <summary>
    /// A report that stays lists the item that was taken in on the arrest, and a hold is in force on that report: it covers the item (1.11, D11),
    /// though the item is out of custody. The order waits until the hold is lifted, and leaves it and the property record where they are.
    /// </summary>
    protected async Task AHoldOnAnotherReportThatListsTheItemStopsTheOrderAsync()
    {
        var r = await WithoutTextArrestAsync();
        var other = await CreateIncidentAsync();
        var chain = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        await PlantAsync("PropertyInvolvements", ("PropertyItemId", chain.Property), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", other));
        var hold = await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", other));
        // One on a report that does not list the item is no hold on it.
        await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        var refused = await RefusedAsync(orderId);

        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.Contains("Line 1: A hold is in force on another report that lists its evidence.", refused.Message, StringComparison.Ordinal);

        await PlantAsync("EvidenceHoldReleases", ("EvidenceHoldId", hold));
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        var rows = await RowsAsync();
        Assert.Equal((0, 2, 1), (rows["EvidenceItems"], rows["EvidenceHolds"], rows["EvidenceHoldReleases"]));
        await using var db = CreateDb();
        Assert.Equal(chain.Property, await db.PropertyItems.IgnoreQueryFilters().Select(p => p.Id).SingleAsync());
    }

    /// <summary>What else there is of the evidence whose days count from the arrest that goes.</summary>
    public enum KeptBy
    {
        /// <summary>Nothing: the day would come sooner, and the order waits.</summary>
        Nothing,
        HoldOnItem,
        HoldOnReport,
        AnotherProsecution,

        /// <summary>The report closed after the prosecution ended, so the days count from that.</summary>
        ReportClosedLater,

        /// <summary>The days have run: it can be looked at for disposal with the arrest as without it.</summary>
        DayCome,
    }

    /// <summary>
    /// Evidence of a closed incident is kept for ninety days from the end of the prosecution of an arrest that the order takes away (1.11, D12). Without the
    /// arrest those days would count from the incident's close, long ago. So the order waits until somebody places a hold on that evidence, and goes
    /// through at once where the day would not come sooner, or something that stays keeps the item.
    /// </summary>
    protected async Task ADayThatCountsFromTheArrestIsNotBroughtForwardAsync(KeptBy keptBy)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var concludedOn = today.AddDays(keptBy == KeptBy.DayCome ? -120 : -30);
        var r = await WithoutTextArrestAsync();
        async Task ConcludedAsync(Guid arrest) => await PlantAsync("EvidenceHoldReleases", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", arrest),
            ("Kind", EvidenceHoldReleaseKind.ProsecutionConcluded), ("ProsecutionConcludedOn", concludedOn), ("RecordedAtUtc", DateTime.UtcNow),
            ("CoversFilingsUntilUtc", DateTime.UtcNow));
        await ConcludedAsync(r.ArrestId);
        if (keptBy == KeptBy.AnotherProsecution)
            await Send(new CreateArrestCommand(await CreateNameAsync("Underhill", "Tamsin", new DateTime(1988, 2, 3)),
                DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-OTHER"));
        var closed = DateTime.UtcNow.AddDays(keptBy == KeptBy.ReportClosedLater ? -10 : -400);
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == r.IncidentId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, RecordStatus.Closed).SetProperty(i => i.ClosedAtUtc, closed));
        var chain = await EvidenceAsync(InvolvementOwnerTypes.Incident, r.IncidentId, EvidenceStatus.InStorage);
        await PlantAsync("PropertyInvolvements", ("PropertyItemId", chain.Property), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId));
        if (keptBy == KeptBy.HoldOnItem)
            await PlantAsync("EvidenceHolds", ("EvidenceItemId", chain.Item));
        if (keptBy == KeptBy.HoldOnReport)
            await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        if (keptBy == KeptBy.Nothing)
        {
            var refused = await RefusedAsync(orderId);

            Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
            Assert.Contains("Line 1: Evidence on another report is kept for a time that counts from this record", refused.Message, StringComparison.Ordinal);
            await using (var db = CreateDb())
                Assert.True(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));

            await PlantAsync("EvidenceHolds", ("EvidenceItemId", chain.Item));
        }
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        await using var after = CreateDb();
        Assert.False(await after.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));
        Assert.Equal(chain.Item, await after.EvidenceItems.IgnoreQueryFilters().Select(i => i.Id).SingleAsync());
    }

    /// <summary>
    /// An arrest whose place nobody takes stays, and its filings go: none is without a defendant. Its incident reaches the end of its prosecution through the filing alone
    /// where the arrest was taken off it since, so without the filing the days of the incident's evidence would count from the incident's close, long ago.
    /// </summary>
    protected async Task ADayThatCountsThroughAFilingThatGoesIsNotBroughtForwardAsync()
    {
        var r = await WithoutTextArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var filing = await DraftFilingAsync(caseId, r.NameId, r.ArrestId);
        await Send(new UnlinkArrestFromIncidentCommand(r.ArrestId, r.IncidentId));
        await PlantAsync("EvidenceHoldReleases", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId), ("Kind", EvidenceHoldReleaseKind.ProsecutionConcluded),
            ("ProsecutionConcludedOn", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30)), ("RecordedAtUtc", DateTime.UtcNow), ("CoversFilingsUntilUtc", DateTime.UtcNow));
        var closed = DateTime.UtcNow.AddDays(-400);
        await using (var db = CreateDb())
        {
            await db.CaseFilings.IgnoreQueryFilters().Where(f => f.Id == filing)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Status, CaseFilings.Filed).SetProperty(f => f.FiledAtUtc, closed));
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == r.IncidentId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, RecordStatus.Closed).SetProperty(i => i.ClosedAtUtc, closed));
            await db.Cases.IgnoreQueryFilters().Where(c => c.Id == caseId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaseStatus.Closed).SetProperty(c => c.ClosedAtUtc, closed));
        }
        var chain = await EvidenceAsync(InvolvementOwnerTypes.Incident, r.IncidentId, EvidenceStatus.InStorage);
        await PlantAsync("PropertyInvolvements", ("PropertyItemId", chain.Property), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");

        Assert.Contains("Line 1: Evidence on another report is kept for a time that counts from this record", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);

        await PlantAsync("EvidenceHolds", ("EvidenceItemId", chain.Item));
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);
        await using var after = CreateDb();
        Assert.False(await after.CaseFilings.IgnoreQueryFilters().AnyAsync(f => f.Id == filing));
        Assert.Null((await after.Arrests.IgnoreQueryFilters().SingleAsync(a => a.Id == r.ArrestId)).NameId);
    }

    /// <summary>
    /// The item is put on another report, and that report under a hold, between the look and the commit: the report was not there to be held when the
    /// order looked. It is found before the commit, nothing goes, and the next try says why.
    /// </summary>
    protected async Task AHoldOnAReportTheItemWasPutOnMeanwhileStopsTheOrderAsync()
    {
        var r = await WithoutTextArrestAsync();
        var other = await CreateIncidentAsync();
        var chain = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Executor.BeforeDelete = async _ =>
        {
            await PlantAsync("PropertyInvolvements", ("PropertyItemId", chain.Property), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", other));
            await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", other));
        };

        Assert.Equal("court-order.busy", (await Assert.ThrowsAsync<DomainException>(() => CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected))).Code);

        Executor.BeforeDelete = null;
        await using (var db = CreateDb())
        {
            Assert.Equal(chain.Item, await db.EvidenceItems.IgnoreQueryFilters().Select(i => i.Id).SingleAsync());
            Assert.Single(await db.Arrests.IgnoreQueryFilters().ToListAsync());
        }
        if (OtherWritesStay)
            Assert.Contains("A hold is in force on another report", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);
    }

    /// <summary>Whether what a test writes while an order is carried out is another transaction's, and stays when the order's is rolled back: not on SQLite, with its one connection.</summary>
    protected virtual bool OtherWritesStay => false;

    /// <summary>An incident goes whole with the evidence that was taken in on it, as an arrest does.</summary>
    protected async Task AnIncidentTakesItsEvidenceWithItAsync()
    {
        var incidentId = await CreateIncidentAsync();
        await WithoutTextAsync(incidentId);
        await EvidenceAsync(InvolvementOwnerTypes.Incident, incidentId);
        await PlantAsync("EvidenceHoldReleases", ("EvidenceHoldId",
            await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", incidentId))));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.IncidentRecord, incidentId)), CourtOrders.EvidenceNotDirected);

        await NoEvidenceIsLeftAsync();
        await using var db = CreateDb();
        Assert.Empty(await db.Incidents.IgnoreQueryFilters().ToListAsync());
    }

    /// <summary>
    /// A restored backup brought the arrest and its evidence back as they were before the item was disposed of and the hold on the arrest was lifted.
    /// The journal names both, so the arrest goes again whatever the backup says of them. Not once somebody has placed a hold on the item, or recorded a
    /// hand-off of it, since: the journal knows nothing of either, and the arrest waits, hidden, until both are dealt with.
    /// </summary>
    protected async Task WhatWasRecordedOfTheEvidenceSinceTheRestoreIsAskedAsync(bool heldSince, bool handledSince)
    {
        var r = await WithoutTextArrestAsync();
        var chain = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId, EvidenceStatus.InStorage);
        var onArrest = await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await SetStatusAsync(chain.Item, EvidenceStatus.Disposed);
        await PlantAsync("EvidenceHoldReleases", ("EvidenceHoldId", onArrest));
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);
        await RestoreAsync();
        await DrainRefusalChecksAsync();

        if (heldSince || handledSince)
        {
            var hold = heldSince ? await PlantAsync("EvidenceHolds", ("EvidenceItemId", chain.Item)) : (Guid?)null;
            if (handledSince)
                await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", chain.Item), ("Sequence", 2));
            var before = await RowsAsync();
            Assert.Equal(new CourtOrderRestoreReport(1, 0, Unresolved: 1, Held: 1, 0), await CheckAsync());
            await DrainRefusalChecksAsync();
            Assert.Equal(before, await RowsAsync());
            if (hold is { } placed)
                await PlantAsync("EvidenceHoldReleases", ("EvidenceHoldId", placed));
            if (handledSince)
                await SetStatusAsync(chain.Item, EvidenceStatus.Disposed);
        }

        Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 1, 0, 0, 0), await CheckAsync());
        await NoEvidenceIsLeftAsync();
        await using var db = CreateDb();
        Assert.Empty(await db.Arrests.IgnoreQueryFilters().ToListAsync());
    }

    /// <summary>
    /// A request that the order took whole is back with the backup, and an item of a report that stays was put on it since. The arrest goes again with its
    /// evidence, and the request stays with its terms, its print in the log and what it holds of the other item: it is not taken for something that came back, and the look that
    /// follows leaves it.
    /// </summary>
    protected async Task ARestoredRequestWithAnItemThatStaysIsKeptAsync()
    {
        var r = await WithoutTextArrestAsync();
        var other = await CreateIncidentAsync();
        var going = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var print = await PlantAsync("RecordOutputs", ("SubjectId", going.Request), ("SubjectRecordType", "EvidenceDispositionRequest"), ("Year", 2026), ("Number", 1L));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);
        await NoEvidenceIsLeftAsync();
        Assert.Equal(0, (await RowsAsync())["RecordOutputs"]);
        await RestoreAsync();
        var staying = await EvidenceAsync(InvolvementOwnerTypes.Incident, other, EvidenceStatus.InStorage);
        await PlaceAsync(going.Request, staying.Item, staying.Event, EvidenceDispositionItemState.Removed);

        Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 1, 0, 0, 0), await CheckAsync());

        async Task IsAsItShouldBeAsync()
        {
            var rows = await RowsAsync();
            Assert.Equal((1, 1, 2, 2, 2), (rows["EvidenceItems"], rows["EvidenceCustodyEvents"], rows["EvidenceDispositionRequests"], rows["EvidenceDispositionTerms"],
                rows["EvidenceDispositionItems"]));
            await using var db = CreateDb();
            Assert.All(await db.EvidenceDispositionItems.IgnoreQueryFilters().ToListAsync(), place => Assert.Equal(staying.Item, place.EvidenceItemId));
            Assert.Contains(going.Request, await db.EvidenceDispositionRequests.IgnoreQueryFilters().Select(q => q.Id).ToListAsync());
            Assert.Equal(print, await db.Set<Modules.Records.Domain.Entities.RecordOutput>().IgnoreQueryFilters().Select(o => o.Id).SingleAsync());
        }

        await IsAsItShouldBeAsync();
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc,
                DateTime.UtcNow - CourtOrderAfterCommit.SweepAgainAfter - TimeSpan.FromMinutes(1)));
        await AfterCommit.RunAsync(null, CancellationToken.None);
        await IsAsItShouldBeAsync();
    }

    /// <summary>
    /// Two records of one order shared a request, which went when both did. After the restore one of them waits for an item taken in on it since: the other
    /// goes again, the request stays with what it holds of the one that waits, and goes with it in the end.
    /// </summary>
    protected async Task ARequestThatTwoRecordsShareWaitsForTheLastOfThemAsync()
    {
        var r = await WithoutTextArrestAsync();
        var citationId = await CitationAsync(r.NameId, "CT-26-7");
        await using (var db = CreateDb())
            await db.Citations.IgnoreQueryFilters().Where(c => c.Id == citationId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Description, string.Empty));
        var ofArrest = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var ofCitation = await EvidenceAsync(InvolvementOwnerTypes.Citation, citationId);
        await PlaceAsync(ofArrest.Request, ofCitation.Item, ofCitation.Event, EvidenceDispositionItemState.Removed);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citationId));
        BackUp();
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);
        await NoEvidenceIsLeftAsync();
        await RestoreAsync();
        var since = await EvidenceAsync(InvolvementOwnerTypes.Citation, citationId, EvidenceStatus.InStorage);

        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 1, Unresolved: 1, Held: 1, 0), await CheckAsync());
        await DrainRefusalChecksAsync();

        await using (var db = CreateDb())
        {
            Assert.Empty(await db.Arrests.IgnoreQueryFilters().ToListAsync());
            Assert.Equal(new[] { ofCitation.Item, since.Item }.Order(), (await db.EvidenceItems.IgnoreQueryFilters().Select(i => i.Id).ToListAsync()).Order());
            Assert.Equal(ofCitation.Item, await db.EvidenceDispositionItems.IgnoreQueryFilters()
                .Where(p => p.EvidenceDispositionRequestId == ofArrest.Request).Select(p => p.EvidenceItemId).SingleAsync());
            Assert.True(await db.EvidenceDispositionRequests.IgnoreQueryFilters().AnyAsync(q => q.Id == ofArrest.Request));
        }

        await SetStatusAsync(since.Item, EvidenceStatus.Disposed);
        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 2, 0, 0, 0), await CheckAsync()); // the order is done again as one
        await NoEvidenceIsLeftAsync();
    }

    /// <summary>
    /// A request that gave evidence back names whom it went to by their name record, on its own row and on its terms (1.11, D17). It stays, for its
    /// item is of a report that stays. While it is open the name record waits, in words that say what to do. Once it is closed nobody can point it at
    /// anybody else, so the order empties the pointer on both rows, and what the request and the entry of the return say of the person in typed
    /// words is read first. The rest of the item's chain is none of the order's.
    /// </summary>
    protected async Task AClosedReturnStopsNamingARemovedNameRecordAsync()
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var property = await PlantAsync("PropertyItems", ("RecordNumber", ++_planted), ("Status", RecordStatus.Open));
        var item = await PlantAsync("EvidenceItems", ("PropertyItemId", property), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", await CreateIncidentAsync()),
            ("Status", EvidenceStatus.Disposed), ("TagNumber", $"E-{_planted}"), ("RetentionClass", EvidenceRetentionClasses.General));
        var request = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", ++_planted), ("Kind", EvidenceDispositionKind.ReturnToOwner),
            ("Status", EvidenceDispositionStatus.Approved), ("RecipientNameId", name));
        var terms = await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", request), ("Version", 1), ("RecipientNameId", name),
            ("RecipientName", "Quillfeather, Marlowe"), ("Reason", "The case is closed."));
        var returned = await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Sequence", 1), ("DispositionRequestId", request),
            ("RecipientName", "Marlowe Quillfeather"));
        await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Sequence", 2), ("Reason", "Quillfeather asked about the vault."));
        await PlaceAsync(request, item, returned);
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));

        var refused = await RefusedAsync(orderId);
        Assert.Contains("Line 1: A request to return evidence to them is still open. Finish it or cancel it first.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("still refers to it", refused.Message, StringComparison.Ordinal);

        await using (var db = CreateDb())
            await db.EvidenceDispositionRequests.IgnoreQueryFilters().Where(r => r.Id == request)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, EvidenceDispositionStatus.Completed));
        // The request's words and the entry that says the item went back; not the entry of another day.
        Assert.Equal(
            [("EvidenceCustodyEvents", "RecipientName"), ("EvidenceDispositionTerms", "Reason"), ("EvidenceDispositionTerms", "RecipientName")],
            (await TextsAsync(orderId)).Texts.Select(t => (t.Store, t.Field)).Order());
        await ReadTextsAsync(orderId, "Quillfeather", "Marlowe");
        BackUp();
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        await NamesNobodyAsync();
        // The journal says which pointers were emptied, so that a restored backup's copy is emptied again (D29), with the words that were taken out.
        var journal = string.Concat(Directory.GetFiles(Executor.JournalFolder).Select(File.ReadAllText));
        Assert.All(new[] { request, terms }, id => Assert.Contains(id.ToString("D"), journal, StringComparison.Ordinal));
        await RestoreAsync();
        await using (var db = CreateDb())
            Assert.Equal(name, await db.EvidenceDispositionRequests.IgnoreQueryFilters().Where(r => r.Id == request).Select(r => r.RecipientNameId).SingleAsync());
        Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 1, 0, 0, 0), await CheckAsync());
        await DrainRefusalChecksAsync();
        await NamesNobodyAsync();

        async Task NamesNobodyAsync()
        {
            Assert.Empty(await TracesAsync([name], [.. MayNameIt, "CourtOrderSetAsides"]));
            await using var after = CreateDb();
            var kept = await after.EvidenceDispositionRequests.IgnoreQueryFilters().Include(r => r.TermsVersions).SingleAsync(r => r.Id == request);
            Assert.Null(kept.RecipientNameId);
            var version = Assert.Single(kept.TermsVersions);
            Assert.Equal((terms, null, "[redacted], [redacted]", "The case is closed."), (version.Id, version.RecipientNameId, version.RecipientName, version.Reason));
            Assert.Equal([("[redacted] [redacted]", null), (null, "Quillfeather asked about the vault.")],
                (await after.EvidenceCustodyEvents.IgnoreQueryFilters().Where(e => e.EvidenceItemId == item).OrderBy(e => e.Sequence)
                    .Select(e => new { e.RecipientName, e.Reason }).ToListAsync()).Select(e => (e.RecipientName, e.Reason)));
            // The chain says that the item went back, with what is left of whom to: nobody is there any more to be out of a reader's sight.
            var returnedTo = (await Send(new GetEvidenceChainQuery(item)))!.Events[0];
            Assert.Equal(("[redacted] [redacted]", false, false), (returnedTo.RecipientName, returnedTo.RecipientNotShown, returnedTo.WordsWithheld));
        }
    }

    /// <summary>
    /// The request's row was linked to somebody else since, and only an earlier version of its terms still points at the name record: that pointer is
    /// emptied, and the request's own, which is another person's, stays.
    /// </summary>
    protected async Task EarlierTermsAloneStopNamingARemovedNameRecordAsync()
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var other = await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));
        var request = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", ++_planted), ("Kind", EvidenceDispositionKind.ReturnToOwner),
            ("Status", EvidenceDispositionStatus.Denied), ("RecipientNameId", other), ("TermsVersion", 2));
        var before = await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", request), ("Version", 1), ("RecipientNameId", name));
        var now = await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", request), ("Version", 2), ("RecipientNameId", other));
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));

        await ReadTextsAsync(orderId, "Quillfeather");
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        Assert.Empty(await TracesAsync([name], [.. MayNameIt, "CourtOrderSetAsides"]));
        await using var db = CreateDb();
        Assert.Equal(other, await db.EvidenceDispositionRequests.IgnoreQueryFilters().Where(r => r.Id == request).Select(r => r.RecipientNameId).SingleAsync());
        Assert.Equal(new Dictionary<Guid, Guid?> { [before] = null, [now] = other },
            await db.Set<EvidenceDispositionTermsVersion>().IgnoreQueryFilters().Where(t => t.EvidenceDispositionRequestId == request)
                .ToDictionaryAsync(t => t.Id, t => t.RecipientNameId));
    }

    /// <summary>
    /// The report stays, and so does the evidence taken on it. What the rows of its chain say of the person in typed words, in every column that a
    /// person types, is read as any text of a record that stays, and what somebody marks is taken out, though nothing else ever changes those rows. After a
    /// restore has brought the words back they are taken out again.
    /// </summary>
    protected async Task APersonIsTakenOutOfWhatTheChainSaysAsync()
    {
        const string said = "Of Quillfeather";
        var r = await SharedReportAsync();
        var property = await PlantAsync("PropertyItems", ("RecordNumber", ++_planted), ("Status", RecordStatus.Open));
        var item = await PlantAsync("EvidenceItems", ("PropertyItemId", property), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId),
            ("Status", EvidenceStatus.Disposed), ("TagNumber", $"E-{_planted}"), ("RetentionClass", EvidenceRetentionClasses.General), ("IntakeCopy_Description", said));
        var request = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", ++_planted), ("Status", EvidenceDispositionStatus.Cancelled), ("CancelReason", said));
        await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item));

        // A row of each insert-only table that has typed words, with the person in every one of them.
        var rows = new Dictionary<string, Guid>(StringComparer.Ordinal) { ["EvidenceItems"] = item, ["EvidenceDispositionRequests"] = request };
        async Task SayAsync(string table, params (string Column, object? Value)[] set) =>
            rows[table] = await PlantAsync(table, [.. set, .. EvidenceCourtOrderRedaction.Texts[table].Select(column => (column, (object?)said))]);
        await SayAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Sequence", 1));
        await SayAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId));
        await SayAsync("EvidenceHoldReleases", ("EvidenceHoldId", rows["EvidenceHolds"]));
        await SayAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", request), ("Version", 1));
        await SayAsync("EvidenceSignOffs", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item));
        await SayAsync("EvidenceDispositionDecisions", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item));
        var neutral = await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), ("Note", "Asked for by the court, not by anybody named"));
        var places = EvidenceCourtOrderRedaction.Texts.Concat(EvidenceCourtOrderRedaction.RedactedWithoutATrigger)
            .SelectMany(t => t.Value.Select(column => (Table: t.Key, Column: column))).Order().ToList();
        Assert.Equal(rows.Keys.Order(), places.Select(p => p.Table).Distinct().Order());
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        // Each is listed and can be marked, the words of the request among them, though it names no report.
        var listed = (await TextsAsync(orderId)).Texts.Where(t => t.Text == said).ToList();
        Assert.Equal(places, listed.Select(t => (t.Store, t.Field)).Order());
        Assert.All(listed, t => Assert.True(t.CanRedact, $"{t.Store}.{t.Field}"));
        Assert.Equal(CourtOrderTexts.UnreviewedCode, (await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected)).Code);

        // A row written once keeps all else it has, the version of a hold and of a release among it: past that the database lets nothing change.
        var asWritten = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var table in EvidenceCourtOrderRedaction.Texts.Keys)
            asWritten[table] = await RestOfAsync(table, rows[table]);

        await ReadTextsAsync(orderId, "Quillfeather");
        BackUp();
        await CarryOutAsync(orderId);
        await SaysNothingOfThemAsync();
        await RestoreAsync();
        Assert.Equal(said, await TextOfAsync("EvidenceCustodyEvents", "Reason", rows["EvidenceCustodyEvents"]));
        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 2, 0, 0, 0), await CheckAsync());
        await DrainRefusalChecksAsync();
        await SaysNothingOfThemAsync();

        async Task SaysNothingOfThemAsync()
        {
            Assert.Empty(await PlacesOfPersonAsync(r));
            foreach (var (table, column) in places)
                Assert.Equal($"{table}.{column}: Of {CourtOrderTexts.Mark}", $"{table}.{column}: {await TextOfAsync(table, column, rows[table])}");
            foreach (var (table, rest) in asWritten)
                Assert.Equal(rest, await RestOfAsync(table, rows[table]));
            // What said nothing of them is as it was.
            Assert.Equal("Asked for by the court, not by anybody named", await TextOfAsync("EvidenceHolds", "Note", neutral));
        }
    }

    /// <summary>Every column of a row but its typed words, as one text.</summary>
    private async Task<string> RestOfAsync(string table, Guid id)
    {
        await using var db = CreateDb();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"SELECT * FROM \"{table}\"";
        await using var row = await command.ExecuteReaderAsync();
        while (await row.ReadAsync())
            if (string.Equals(row["Id"].ToString(), id.ToString(), StringComparison.OrdinalIgnoreCase))
                return string.Join("; ", Enumerable.Range(0, row.FieldCount).Where(i => EvidenceCourtOrderRedaction.Texts.GetValueOrDefault(table)?.Contains(row.GetName(i)) != true)
                    .Select(i => $"{row.GetName(i)}={(row[i] is byte[] bytes ? Convert.ToHexString(bytes) : row[i])}"));
        throw new InvalidOperationException($"{table} has no such row.");
    }

    protected async Task<string?> TextOfAsync(string table, string column, Guid id)
    {
        await using var db = CreateDb();
        return (await db.Database.SqlQueryRaw<string?>($"SELECT \"{column}\" AS \"Value\" FROM \"{table}\" WHERE \"Id\" = {{0}}", id).ToListAsync()).Single();
    }

    /// <summary>
    /// The commonest order of all while its evidence is still in custody: the arrest goes, and the person is taken out of a report that is somebody else's too. The
    /// report keeps its evidence, with the chain, the place it is in and every hold that a record that stays gives it. An item that the order itself
    /// says to destroy, on a request that says so, is destroyed first. After a restore the same is done again, with the item in custody as before.
    /// </summary>
    protected async Task AnOrderOnOnePersonGoesAheadWhileEvidenceIsInCustodyAsync()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var kept = await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId);
        var said = await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", kept.Item), ("Sequence", 2), ("Reason", "Of Quillfeather"));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId, "Quillfeather");

        // The arrest goes, and holds the evidence for its prosecution: the way on is to say that it has ended, not to dispose of evidence that stays.
        Assert.Contains("Line 1: A prosecution that nobody has recorded as ended holds evidence of another report", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);

        // Nobody has said what the order says of evidence. Once they have, a request that says that it directs an item is waited for whatever they said.
        var unanswered = await RefusedAsync(orderId);
        Assert.Equal((CarryOutCourtOrderHandler.EvidenceUnansweredCode, NobodyAnswered), (unanswered.Code, unanswered.Message));
        Assert.EndsWith(NotDoneYet + " Line 2.", (await RefusedAsync(orderId, CourtOrders.EvidenceToDo)).Message, StringComparison.Ordinal);
        var directed = await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId, orderId, orderDirects: true);
        var refused = await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected);
        Assert.Equal((CarryOutCourtOrderHandler.CannotFinishCode, "The order was not carried out, and nothing was deleted. "
            + "Line 2: A request to dispose of evidence says that this order directs it, and is still open. It has to be carried out first."), (refused.Code, refused.Message));

        await SetStatusAsync(directed.Item, EvidenceStatus.Disposed);
        var before = await CustodyAsync(kept);
        Assert.Contains(nameof(EvidenceHoldReason.ProsecutionPending), before.Holds); // of the other who was arrested
        BackUp();
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        await IsAsItWasAsync();
        await RestoreAsync();
        Assert.Equal("Of Quillfeather", await TextOfAsync("EvidenceCustodyEvents", "Reason", said));
        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 2, 0, 0, 0), await CheckAsync());
        await DrainRefusalChecksAsync();
        await IsAsItWasAsync();

        async Task IsAsItWasAsync()
        {
            Assert.Empty(await PlacesOfPersonAsync(r));
            Assert.Equal($"Of {CourtOrderTexts.Mark}", await TextOfAsync("EvidenceCustodyEvents", "Reason", said));
            var after = await CustodyAsync(kept);
            Assert.Equal((before.Item, before.Chain), (after.Item, after.Chain));
            Assert.Equal(before.Holds, after.Holds); // the order's own among them, until the order is closed
        }
    }

    /// <summary>The same for every order, whatever is in custody and wherever: it names no line.</summary>
    protected const string NobodyAnswered =
        "The order was not carried out, and nothing was deleted. Nobody has answered what this order says of evidence. Read it, and say whether it says to keep an item, "
        + "or to return, destroy or hand one over, and whether that is done.";

    protected const string NotDoneYet =
        "The answer on this order is that it says what becomes of evidence, and that this is not done yet. Deal with that evidence as the order directs, then answer that it is done. "
        + "An item that another order covers as well can go once somebody has answered for that order too and left the item to this one.";

    /// <summary>Where the evidence is that an order on an arrest leaves in custody.</summary>
    public enum LeftOn
    {
        /// <summary>On the report the arrest is linked to, which an order to destroy the arrest does not name.</summary>
        LinkedReport,

        /// <summary>On that report, which the order names and keeps.</summary>
        KeptReport,

        /// <summary>On that report, and the arrest stays and is given to somebody else.</summary>
        ReportOfAMistakenArrest,
    }

    /// <summary>
    /// The order directs evidence on a report it does not take the person out of, where it holds nothing, so that no request can name it. While the answer is that it is not done, the order
    /// waits. Once somebody says that it is done, whoever carries it out is shown that an item is still there, and goes ahead having seen it: the system cannot know whether it is the one.
    /// </summary>
    protected async Task EvidenceTheOrderHoldsNothingOnIsShownBeforeItGoesAheadAsync(LeftOn on)
    {
        var r = await WithoutTextArrestAsync();
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId);
        Guid orderId;
        if (on == LeftOn.ReportOfAMistakenArrest)
        {
            orderId = await MistakenAsync();
            await LineAsync(orderId, r.ArrestId, r.NameId, await RealAsync());
        }
        else
        {
            orderId = await LogAsync(Today.AddDays(-5));
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
            if (on == LeftOn.KeptReport)
                await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Retain, Note: "Somebody else's report.", RetainClosed: false));
        }
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        Assert.DoesNotContain((await Send(new GetEvidenceHoldsQuery(chain.Item)))!.Holds, h => h.CourtOrderId == orderId);

        var waits = await RefusedAsync(orderId, CourtOrders.EvidenceToDo);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, waits.Code);
        Assert.EndsWith(NotDoneYet, waits.Message, StringComparison.Ordinal);

        var line = on == LeftOn.KeptReport ? 2 : 1;
        var told = await RefusedAsync(orderId, CourtOrders.EvidenceDone);
        Assert.Equal(CarryOutCourtOrderHandler.EvidenceStillHeldCode, told.Code);
        Assert.Contains("evidence is still in custody on its records or on a report linked to them.", told.Message, StringComparison.Ordinal);
        Assert.EndsWith($" Line {line}.", told.Message, StringComparison.Ordinal);
        var order = await GetAsync(orderId);
        var left = Assert.Single(order.EvidenceAnswer!.StillHeld!);
        Assert.Equal((chain.Item, order.ScopeLines[line - 1].Id), (left.ItemId, left.LineId));

        var before = await CustodyAsync(chain);
        await Send(await CarryOutCommandAsync(orderId, [left.ItemId]));

        order = await GetAsync(orderId);
        Assert.Equal((CourtOrders.CarriedOut, CourtOrders.EvidenceDone, UserA, null),
            (order.Status, order.EvidenceAnswer!.Answer, order.EvidenceAnswer.Answered!.ByUserId, order.EvidenceAnswer.StillHeld));
        var after = await CustodyAsync(chain);
        Assert.Equal((before.Item, before.Chain), (after.Item, after.Chain));
        await using var db = CreateDb();
        Assert.Equal(on == LeftOn.ReportOfAMistakenArrest, await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));
    }

    /// <summary>What there is besides the filing that goes with the person.</summary>
    public enum HeldBesides
    {
        /// <summary>Nothing: once the prosecution is recorded as ended, its hold ends by that, on the record.</summary>
        Nothing,

        /// <summary>Nothing, and the item is dealt with instead.</summary>
        NothingAndDisposed,

        /// <summary>A filing against somebody else on the same report, whose prosecution holds the same evidence.</summary>
        AnotherFiling,

        /// <summary>The same, which was concluded.</summary>
        AnotherFilingConcluded,
    }

    /// <summary>
    /// The person was never arrested, and the case was filed on them: the filing goes with them, and the evidence of the report is held for that prosecution through
    /// nothing else. The hold would end with no release and no trace, so the order waits until somebody records what became of the prosecution or of the item.
    /// </summary>
    protected async Task AFilingThatGoesDoesNotQuietlyEndAHoldAsync(HeldBesides besides)
    {
        var (incidentId, person, other) = await SuspectedAsync();
        var caseId = await OpenCaseAsync(incidentId);
        if (besides is HeldBesides.AnotherFiling or HeldBesides.AnotherFilingConcluded)
            await FileAsync(caseId, other, arrestId: null);
        if (besides == HeldBesides.AnotherFilingConcluded)
            await ConcludedAsync(InvolvementOwnerTypes.Incident, incidentId);
        var filing = await FileAsync(caseId, person, arrestId: null);
        // The packets that name both are not what this is about.
        await using (var db = CreateDb())
            await db.CaseFilingPackets.IgnoreQueryFilters().ExecuteDeleteAsync();
        await DeliverOutboxAsync();
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, incidentId);
        var orderId = await OutOfReportAndCaseAsync(incidentId, caseId, person);
        const string waits = "Line 2: A filing goes with it, and without that filing nothing holds evidence for a prosecution any more. Record on the report of its case that the prosecution has ended";

        if (besides != HeldBesides.AnotherFiling)
        {
            var refused = await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected);
            Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
            Assert.Contains(waits, refused.Message, StringComparison.Ordinal);
            // It is said whether or not somebody has answered for the evidence.
            Assert.Contains(waits, (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);
            if (besides == HeldBesides.NothingAndDisposed)
                await SetStatusAsync(chain.Item, EvidenceStatus.Disposed);
            else
                await ConcludedAsync(InvolvementOwnerTypes.Incident, incidentId);
        }
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        var (_, _, holds) = await CustodyAsync(chain);
        Assert.Equal(besides == HeldBesides.AnotherFiling, holds.Contains(nameof(EvidenceHoldReason.ProsecutionPending)));
        await using var after = CreateDb();
        Assert.False(await after.CaseFilings.IgnoreQueryFilters().AnyAsync(f => f.Id == filing));
        Assert.True(await after.EvidenceItems.IgnoreQueryFilters().AnyAsync(i => i.Id == chain.Item));
    }

    /// <summary>A report with two suspects, neither of whom was arrested.</summary>
    protected async Task<(Guid IncidentId, Guid Person, Guid Other)> SuspectedAsync()
    {
        var incidentId = await CreateIncidentAsync();
        await WithoutTextAsync(incidentId);
        await TellAsync(incidentId, "Report", "Taken from the till.");
        var person = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var other = await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));
        await PutOnReportAsync(incidentId, person, "Suspect");
        await PutOnReportAsync(incidentId, other, "Suspect");
        return (incidentId, person, other);
    }

    /// <summary>A final order, confirmed and read, that takes the person out of the report, on line 1, and of its case, on line 2.</summary>
    protected async Task<Guid> OutOfReportAndCaseAsync(Guid incidentId, Guid caseId, Guid person)
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, person);
        await TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        return orderId;
    }

    /// <summary>An item in custody that the record lists, on a request to dispose of it.</summary>
    /// <param name="orderId">The order that the request rests on, if it rests on one.</param>
    protected async Task<Chain> ListedAsync(string ownerType, Guid ownerId, Guid? orderId = null, bool orderDirects = false, params (string Type, Guid Id)[] listedOn)
    {
        var property = await PlantAsync("PropertyItems", ("RecordNumber", ++_planted), ("Status", RecordStatus.Open));
        foreach (var (type, id) in listedOn.Length > 0 ? listedOn : [(ownerType, ownerId)])
            await PlantAsync("PropertyInvolvements", ("PropertyItemId", property), ("OwnerType", type), ("OwnerId", id));
        var item = await PlantAsync("EvidenceItems", ("PropertyItemId", property), ("OwnerType", ownerType), ("OwnerId", ownerId),
            ("Status", EvidenceStatus.InStorage), ("TagNumber", $"E-{_planted}"), ("RetentionClass", EvidenceRetentionClasses.General));
        var custody = await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Sequence", 1));
        var request = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", ++_planted), ("TermsVersion", 1));
        var terms = await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", request), ("Version", 1),
            ("CourtOrderId", orderId), ("OrderDirectsDisposition", orderDirects));
        await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item), ("State", EvidenceDispositionItemState.Open));
        return new Chain(item, custody, Guid.Empty, request, terms, property);
    }

    /// <summary>Somebody recorded that the prosecution of the record has ended.</summary>
    protected async Task ConcludedAsync(string ownerType, Guid ownerId) =>
        await PlantAsync("EvidenceHoldReleases", ("OwnerType", ownerType), ("OwnerId", ownerId), ("Kind", EvidenceHoldReleaseKind.ProsecutionConcluded),
            ("ProsecutionConcludedOn", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2)), ("RecordedAtUtc", DateTime.UtcNow), ("CoversFilingsUntilUtc", DateTime.UtcNow));

    /// <summary>
    /// The item as its row has it but for its version, which changes when a word of its chain is taken out so that nobody saves over it, each entry of its chain but the typed
    /// words, and what holds it.
    /// </summary>
    protected async Task<(string Item, string Chain, IReadOnlyList<string> Holds)> CustodyAsync(Chain chain)
    {
        List<Guid> events;
        await using (var db = CreateDb())
            events = await db.EvidenceCustodyEvents.IgnoreQueryFilters().Where(e => e.EvidenceItemId == chain.Item).OrderBy(e => e.Sequence).Select(e => e.Id).ToListAsync();
        var entries = new List<string>();
        foreach (var entry in events)
            entries.Add(await RestOfAsync("EvidenceCustodyEvents", entry));
        var holds = (await Send(new GetEvidenceHoldsQuery(chain.Item)))!.Holds;
        var item = string.Join("; ", (await RestOfAsync("EvidenceItems", chain.Item)).Split("; ").Where(c => c.Split('=')[0] is not ("Version" or "RowVersion")));
        return (item, string.Join('\n', entries), holds.Select(h => h.Reason.ToString()).Order(StringComparer.Ordinal).ToList());
    }

    /// <summary>Another agency's request that names the name record is that agency's: it stays as it is, and the name record with it.</summary>
    protected async Task AnotherAgencysReturnKeepsTheNameRecordAsync()
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var request = await PlantAsync("EvidenceDispositionRequests", ("JurisdictionId", JurisdictionId), ("AgencyId", AgencyB), ("RecordNumber", ++_planted),
            ("Kind", EvidenceDispositionKind.ReturnToOwner), ("Status", EvidenceDispositionStatus.Completed), ("RecipientNameId", name));
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));

        Assert.Contains("Line 1: Something that stays still refers to it.", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);
        await using var db = CreateDb();
        Assert.Equal(name, await db.EvidenceDispositionRequests.IgnoreQueryFilters().Where(r => r.Id == request).Select(r => r.RecipientNameId).SingleAsync());
    }

    protected async Task NoEvidenceIsLeftAsync()
    {
        var rows = await RowsAsync();
        Assert.All(CourtOrderStoreCatalog.GoesOnceItsReportIsGone, table => Assert.True(rows[table] == 0, $"{table} still has {rows[table]} rows"));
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
/// physical item comes first. A person taken out of a record that stays leaves its evidence where it is (<see cref="CourtOrderEvidenceRedactionTests"/>). The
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

    [Fact]
    public Task A_hold_on_another_report_that_lists_the_item_stops_the_order_until_it_is_lifted() => AHoldOnAnotherReportThatListsTheItemStopsTheOrderAsync();

    [Fact]
    public Task A_hold_on_a_report_the_item_was_put_on_while_the_order_ran_stops_it() => AHoldOnAReportTheItemWasPutOnMeanwhileStopsTheOrderAsync();

    [Fact]
    public Task An_incident_takes_its_evidence_with_it() => AnIncidentTakesItsEvidenceWithItAsync();

    [Fact]
    public Task A_closed_return_stops_naming_a_removed_name_record_and_an_open_one_refuses() => AClosedReturnStopsNamingARemovedNameRecordAsync();

    [Fact]
    public Task Earlier_terms_that_alone_name_a_removed_name_record_stop_naming_it() => EarlierTermsAloneStopNamingARemovedNameRecordAsync();

    [Fact]
    public Task Another_agencys_return_keeps_the_name_record() => AnotherAgencysReturnKeepsTheNameRecordAsync();

    /// <summary>A case closed after its report counts as an arrest's prosecution does, and it can be the only line of an order.</summary>
    [Fact]
    public async Task A_day_that_counts_from_a_case_is_not_brought_forward()
    {
        var incidentId = await CreateIncidentAsync();
        await WithoutTextAsync(incidentId);
        var caseId = await OpenCaseAsync(incidentId);
        await using (var db = CreateDb())
        {
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, RecordStatus.Closed).SetProperty(i => i.ClosedAtUtc, DateTime.UtcNow.AddDays(-400)));
            await db.Cases.IgnoreQueryFilters().Where(c => c.Id == caseId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaseStatus.Closed).SetProperty(c => c.ClosedAtUtc, DateTime.UtcNow.AddDays(-30)));
        }
        var chain = await EvidenceAsync(InvolvementOwnerTypes.Incident, incidentId, EvidenceStatus.InStorage);
        await PlantAsync("PropertyInvolvements", ("PropertyItemId", chain.Property), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", incidentId));
        var orderId = await ConfirmedAsync((CourtOrders.CaseRecord, caseId));

        Assert.Contains("Line 1: Evidence on another report is kept for a time that counts from this record", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);

        await PlantAsync("EvidenceHolds", ("EvidenceItemId", chain.Item));
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);
        await using var after = CreateDb();
        Assert.False(await after.Cases.IgnoreQueryFilters().AnyAsync(c => c.Id == caseId));
    }

    [Theory]
    [InlineData(KeptBy.Nothing)]
    [InlineData(KeptBy.HoldOnItem)]
    [InlineData(KeptBy.HoldOnReport)]
    [InlineData(KeptBy.AnotherProsecution)]
    [InlineData(KeptBy.ReportClosedLater)]
    [InlineData(KeptBy.DayCome)]
    public Task A_day_that_counts_from_the_arrest_is_not_brought_forward(KeptBy keptBy) => ADayThatCountsFromTheArrestIsNotBroughtForwardAsync(keptBy);

    [Fact]
    public Task A_day_that_counts_through_a_filing_that_goes_is_not_brought_forward() => ADayThatCountsThroughAFilingThatGoesIsNotBroughtForwardAsync();

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task After_a_restore_what_the_journal_names_goes_again_and_what_was_recorded_since_is_asked(bool heldSince, bool handledSince) =>
        WhatWasRecordedOfTheEvidenceSinceTheRestoreIsAskedAsync(heldSince, handledSince);

    [Fact]
    public Task A_restored_request_that_was_given_an_item_that_stays_is_kept() => ARestoredRequestWithAnItemThatStaysIsKeptAsync();

    [Fact]
    public Task A_request_that_two_records_share_waits_for_the_last_of_them() => ARequestThatTwoRecordsShareWaitsForTheLastOfThemAsync();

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
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        var rows = await RowsAsync();
        Assert.Equal((0, 0), (rows["EvidenceHolds"], rows["EvidenceHoldReleases"]));
        await using var after = CreateDb();
        Assert.Empty(await after.Arrests.IgnoreQueryFilters().ToListAsync());
    }
}
