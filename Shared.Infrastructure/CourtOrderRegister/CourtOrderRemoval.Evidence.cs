using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// The evidence a removed report takes with it (roadmap 1.20 PR 4d; 1.11, D6 and D28): the items taken in on it, each with its chain of
/// custody, the holds and releases that name the report or one of those items, their lines on a count, and their place on requests to
/// dispose of evidence. The catalog's keys say so and the walk follows them; here is what the keys cannot say. The physical item comes first:
/// one still in custody refuses the order. Nothing here writes: the rows go with the others the plan lists, and the database lets them go
/// only in a transaction that says it carries out an order, once their report is gone (<c>EvidenceCourtOrderExemption</c>).
/// </summary>
internal sealed partial class CourtOrderRemoval
{
    private const string EvidenceInCustody =
        "Evidence taken on it is still in custody. The item has to be dealt with first, as the order directs.";

    private const string EvidenceTakenSince =
        "Evidence was taken in on it since the backup was restored, and is still in custody. Deal with the item as the order directs.";

    private const string EvidenceHandledSince =
        "Something was recorded of its evidence since the backup was restored, and the item is still in custody. Deal with the item as the order directs.";

    private const string HoldInForce =
        "A hold placed on its evidence is in force. Lift it first, as the order directs.";

    private const string HoldPlacedSince =
        "A hold was placed on its evidence since the backup was restored, and is in force. Lift it, as the order directs.";

    private const string HoldOnAnotherReport =
        "A hold is in force on another report that lists its evidence. Lift it first, as the order directs.";

    private const string EvidenceStays =
        "Evidence was taken on it. The system cannot take a person out of a chain of custody yet.";

    private const string HoldStays =
        "A hold on its evidence is on file. The system cannot take a person out of one yet.";

    /// <summary>
    /// A request to dispose of evidence names no report: it goes whole, with its terms and everything recorded on it, when every item on it
    /// goes. One that also has an item of a report that stays keeps its row and its terms, and loses what it holds of the items that go. So does one
    /// that the journal names, when the removal is repeated.
    /// </summary>
    private async Task TakeEvidenceRequestsAsync(CancellationToken cancellationToken)
    {
        var lineOf = new Dictionary<Guid, Guid>();
        foreach (var line in _lines)
            foreach (var row in (line.Journaled?.Rows ?? []).Where(r => r.Table == CourtOrderGather.EvidenceRequests))
                lineOf.TryAdd(row.Id, line.Id);
        var table = _tables[CourtOrderGather.EvidenceRequestItems];
        foreach (var row in await _tables.SelectAsync(table, table.KeyColumns[0], _taken.Ids(table.Name), [table.Column("EvidenceDispositionRequestId")], cancellationToken))
            lineOf.TryAdd(CourtOrderTables.ToGuid(row[^1]), _taken.LineOf(table.Name, CourtOrderTables.ToGuid(row[0])));
        var kept = await CourtOrderGather.RequestsKeptAsync(_tables, _taken, lineOf.Keys, cancellationToken);
        await _walk.FollowAsync(_taken, lineOf.Where(r => !kept.Contains(r.Key)).Select(r => (CourtOrderGather.EvidenceRequests, r.Key, r.Value)).ToList(),
            null, Follows, cancellationToken);
    }

    /// <summary>The rows of <paramref name="table"/> that the journal says went, for a removal repeated after a restore; none otherwise.</summary>
    private HashSet<Guid> JournaledOf(string table) => order.Again
        ? _lines.SelectMany(l => l.Journaled?.Rows ?? []).Where(r => r.Table == table && r.Column is null).Select(r => r.Id).ToHashSet()
        : [];

    /// <summary>
    /// No record of an item goes while the item is in the agency's custody (1.11, D28): it would be in the property room with nothing to say what
    /// it is. Asked of every item the plan takes, by whatever way the walk came to it. A removal repeated after a restore does not ask it of an
    /// item the journal names: that one was out of custody when the order was carried out, whatever the backup says of it. Unless somebody has
    /// recorded something of it since, which the journal does not name either: then the item is there after all, or was thought to be.
    /// </summary>
    private async Task CheckEvidenceCustodyAsync(CancellationToken cancellationToken)
    {
        var journaled = JournaledOf("EvidenceItems");
        var handled = new HashSet<Guid>();
        if (journaled.Count > 0)
            foreach (var chunk in _taken.Ids("EvidenceCustodyEvents").Except(JournaledOf("EvidenceCustodyEvents")).Chunk(500))
                handled.UnionWith(await db.EvidenceCustodyEvents.IgnoreQueryFilters().AsNoTracking()
                    .Where(e => chunk.Contains(e.Id)).Select(e => e.EvidenceItemId).ToListAsync(cancellationToken));
        foreach (var chunk in _taken.Ids("EvidenceItems").Where(id => !journaled.Contains(id) || handled.Contains(id)).Chunk(500))
            foreach (var id in await db.EvidenceItems.IgnoreQueryFilters().AsNoTracking()
                         .Where(i => chunk.Contains(i.Id) && i.Status != EvidenceStatus.Disposed).Select(i => i.Id).ToListAsync(cancellationToken))
                Refuse(_taken.LineOf("EvidenceItems", id),
                    !order.Again ? EvidenceInCustody : journaled.Contains(id) ? EvidenceHandledSince : EvidenceTakenSince);
    }

    /// <summary>
    /// A hold that somebody placed on the report itself, and nobody lifted, says that its evidence is to be kept: the order does not end it
    /// without a word. Whoever placed it, or a custodian, lifts it first, and then it goes with its release. So a hold saved just before the
    /// report goes still stops the order (<c>EvidenceReportLock</c>). A hold on one item is not asked: the item answers for it, since one under
    /// a hold is not disposed of. A removal repeated after a restore does not ask it of a hold the journal names, and asks it of any other, one on
    /// an item too: of an item the journal names nothing else asks.
    /// </summary>
    private async Task CheckEvidenceHoldsAsync(CancellationToken cancellationToken)
    {
        var journaled = JournaledOf("EvidenceHolds");
        var onItems = order.Again;
        foreach (var chunk in _taken.Ids("EvidenceHolds").Where(id => !journaled.Contains(id)).Chunk(500))
            foreach (var id in await InForce(db.EvidenceHolds.Where(h => chunk.Contains(h.Id) && (onItems || h.EvidenceItemId == null)))
                         .Select(h => h.Id).ToListAsync(cancellationToken))
                Refuse(_taken.LineOf("EvidenceHolds", id), order.Again ? HoldPlacedSince : HoldInForce);
        await CheckHoldsOnOtherReportsAsync(cancellationToken);
    }

    /// <summary>The property record of each item that goes, with the item's line: kept, because the items are gone when the reports are asked again.</summary>
    private readonly Dictionary<Guid, Guid> _propertyOfItems = [];

    /// <summary>
    /// A hold on a report covers every item of the agency on that report, in any role (1.11, D11). So one on a report that stays is a hold on the
    /// records of an item it lists, though the item was taken in on the removed report, and though it is out of custody: a hold can be placed on a
    /// report after its evidence was disposed of, when what the chain of custody says is all there is to keep. Those reports are held until the end,
    /// so that one being placed waits for the order, or the order for it; one on a report that an item was put on since is looked for again before the
    /// commit (<see cref="CheckNothingLeftAsync"/>).
    /// </summary>
    private async Task CheckHoldsOnOtherReportsAsync(CancellationToken cancellationToken)
    {
        foreach (var chunk in _taken.Ids("EvidenceItems").Chunk(500))
            foreach (var item in await db.EvidenceItems.IgnoreQueryFilters().AsNoTracking().Where(i => chunk.Contains(i.Id))
                         .Select(i => new { i.Id, i.PropertyItemId }).ToListAsync(cancellationToken))
                _propertyOfItems.TryAdd(item.PropertyItemId, _taken.LineOf("EvidenceItems", item.Id));
        var reports = await OtherReportsAsync(cancellationToken);
        if (!order.OnlyLook)
            foreach (var type in reports.Keys.GroupBy(r => r.OwnerType, r => r.OwnerId).OrderBy(g => g.Key, StringComparer.Ordinal))
                await _tables.SelectAsync(_tables[ReportRowLock.TableOf(type.Key)], "Id", type.ToList(), [], cancellationToken, forUpdate: true);
        foreach (var held in await HeldReportsAsync(reports, cancellationToken))
            Refuse(reports[held], HoldOnAnotherReport, held);
    }

    /// <summary>The reports that stay and list an item that goes, as they do now, each with the line of one such item.</summary>
    private async Task<Dictionary<(string OwnerType, Guid OwnerId), Guid>> OtherReportsAsync(CancellationToken cancellationToken)
    {
        var lineOf = new Dictionary<(string OwnerType, Guid OwnerId), Guid>();
        foreach (var chunk in _propertyOfItems.Keys.Chunk(500))
            foreach (var on in await db.PropertyInvolvements.IgnoreQueryFilters().AsNoTracking()
                         .Where(p => !p.IsDeleted && p.AgencyId == order.AgencyId && chunk.Contains(p.PropertyItemId))
                         .Select(p => new { p.PropertyItemId, p.OwnerType, p.OwnerId }).ToListAsync(cancellationToken))
                if (InvolvementOwnerTypes.IsSupported(on.OwnerType) && !_taken.Has(ReportRowLock.TableOf(on.OwnerType), on.OwnerId))
                    lineOf.TryAdd((on.OwnerType, on.OwnerId), _propertyOfItems[on.PropertyItemId]);
        return lineOf;
    }

    /// <summary>Those of <paramref name="reports"/> that a hold somebody placed is in force on.</summary>
    private async Task<List<(string OwnerType, Guid OwnerId)>> HeldReportsAsync(
        Dictionary<(string OwnerType, Guid OwnerId), Guid> reports, CancellationToken cancellationToken)
    {
        var held = new HashSet<Guid>();
        foreach (var chunk in reports.Keys.Select(r => r.OwnerId).Chunk(500))
            held.UnionWith(await InForce(db.EvidenceHolds.Where(h => h.OwnerId != null && chunk.Contains(h.OwnerId.Value)))
                .Select(h => h.OwnerId!.Value).ToListAsync(cancellationToken));
        return reports.Keys.Where(r => held.Contains(r.OwnerId)).ToList();
    }

    /// <summary>Those of <paramref name="holds"/> that nobody lifted.</summary>
    private IQueryable<EvidenceHold> InForce(IQueryable<EvidenceHold> holds) =>
        holds.IgnoreQueryFilters().AsNoTracking().Where(h => !db.EvidenceHoldReleases.Any(release => release.EvidenceHoldId == h.Id));

    /// <summary>
    /// A person is taken out of a record that stays, or off one that named them by mistake: its evidence stays with it, and what a chain of
    /// custody says of somebody is fixed (<c>EvidenceAppendOnlyGuard.IsFixed</c>). Until a later part can change that, such a line is refused
    /// while evidence was taken on the record, or a hold or a release names it.
    /// </summary>
    private async Task RefuseEvidenceOnAsync(Guid line, string table, Guid record, CancellationToken cancellationToken)
    {
        foreach (var (store, key) in CourtOrderWalk.Naming(table, CourtOrderKeyRule.GoesWith)
                     .Where(x => CourtOrderStoreCatalog.GoesOnceItsReportIsGone.Contains(x.Store.Table)))
            if ((await _tables.SelectAsync(_tables[store.Table], _tables[store.Table].Column(key.Column), [record], [], cancellationToken)).Count > 0)
                Refuse(line, store.Table == "EvidenceItems" ? EvidenceStays : HoldStays);
    }

    /// <summary>Whether the plan takes a row the database lets go only for a court order.</summary>
    private bool TakesEvidence => _taken.Tables.Any(CourtOrderStoreCatalog.GoesOnceItsReportIsGone.Contains);
}
