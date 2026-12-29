using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.CourtOrderRegister;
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

        await CarryOutAsync(orderId);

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

        await CarryOutAsync(orderId);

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
        await CarryOutAsync(orderId);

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
        await CarryOutAsync(orderId);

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
        await CarryOutAsync(orderId);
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

        Assert.Equal("court-order.busy", (await Assert.ThrowsAsync<DomainException>(() => CarryOutAsync(orderId))).Code);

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

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.IncidentRecord, incidentId)));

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
        await CarryOutAsync(orderId);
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
        await CarryOutAsync(orderId);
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
        await CarryOutAsync(orderId);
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
        await CarryOutAsync(orderId);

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
        await CarryOutAsync(orderId);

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
        Assert.Equal(CourtOrderTexts.UnreviewedCode, (await RefusedAsync(orderId)).Code);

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
                return string.Join("; ", Enumerable.Range(0, row.FieldCount).Where(i => !EvidenceCourtOrderRedaction.Texts[table].Contains(row.GetName(i)))
                    .Select(i => $"{row.GetName(i)}={(row[i] is byte[] bytes ? Convert.ToHexString(bytes) : row[i])}"));
        throw new InvalidOperationException($"{table} has no such row.");
    }

    protected async Task<string?> TextOfAsync(string table, string column, Guid id)
    {
        await using var db = CreateDb();
        return (await db.Database.SqlQueryRaw<string?>($"SELECT \"{column}\" AS \"Value\" FROM \"{table}\" WHERE \"Id\" = {{0}}", id).ToListAsync()).Single();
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
        await CarryOutAsync(orderId);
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
        await CarryOutAsync(orderId);

        var rows = await RowsAsync();
        Assert.Equal((0, 0), (rows["EvidenceHolds"], rows["EvidenceHoldReleases"]));
        await using var after = CreateDb();
        Assert.Empty(await after.Arrests.IgnoreQueryFilters().ToListAsync());
    }
}
