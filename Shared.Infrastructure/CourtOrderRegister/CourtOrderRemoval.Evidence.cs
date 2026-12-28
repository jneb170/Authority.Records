using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Entities.Evidence;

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

    private const string HoldInForce =
        "A hold placed on its evidence is in force. Lift it first, as the order directs.";

    private const string HoldPlacedSince =
        "A hold was placed on its evidence since the backup was restored, and is in force. Lift it, as the order directs.";

    private const string EvidenceStays =
        "Evidence was taken on it. The system cannot take a person out of a chain of custody yet.";

    private const string HoldStays =
        "A hold on its evidence is on file. The system cannot take a person out of one yet.";

    /// <summary>
    /// A request to dispose of evidence names no report: it goes whole, with its terms and everything recorded on it, when every item on it
    /// goes. One that also has an item of a report that stays keeps its row and its terms, and loses what it holds of the items that go.
    /// </summary>
    private async Task TakeEvidenceRequestsAsync(CancellationToken cancellationToken)
    {
        const string Places = "EvidenceDispositionItems";
        var going = _taken.Ids(Places);
        if (going.Count == 0)
            return;
        var table = _tables[Places];
        var request = table.Column("EvidenceDispositionRequestId");
        var of = (await _tables.SelectAsync(table, table.KeyColumns[0], going, [request], cancellationToken))
            .Select(row => (Place: CourtOrderTables.ToGuid(row[0]), Request: CourtOrderTables.ToGuid(row[^1]))).ToList();
        var keeps = (await _tables.SelectAsync(table, request, of.Select(x => x.Request).Distinct().ToList(), [request], cancellationToken))
            .Where(row => !_taken.Has(Places, CourtOrderTables.ToGuid(row[0])))
            .Select(row => CourtOrderTables.ToGuid(row[^1])).ToHashSet();
        await _walk.FollowAsync(_taken,
            of.Where(x => !keeps.Contains(x.Request)).GroupBy(x => x.Request)
                .Select(g => ("EvidenceDispositionRequests", g.Key, _taken.LineOf(Places, g.First().Place))).ToList(),
            null, Follows, cancellationToken);
    }

    /// <summary>
    /// No record of an item goes while the item is in the agency's custody (1.11, D28): it would be in the property room with nothing to say what
    /// it is. Asked of every item the plan takes, by whatever way the walk came to it. A removal repeated after a restore does not ask it of an
    /// item the journal names: that one was out of custody when the order was carried out, whatever the backup says of it.
    /// </summary>
    private async Task CheckEvidenceCustodyAsync(CancellationToken cancellationToken)
    {
        var items = _taken.Ids("EvidenceItems");
        if (items.Count == 0)
            return;
        var journaled = order.Again
            ? _lines.SelectMany(l => l.Journaled?.Rows ?? []).Where(r => r.Table == "EvidenceItems" && r.Column is null).Select(r => r.Id).ToHashSet()
            : [];
        foreach (var chunk in items.Where(id => !journaled.Contains(id)).Chunk(500))
            foreach (var id in await db.EvidenceItems.IgnoreQueryFilters().AsNoTracking()
                         .Where(i => chunk.Contains(i.Id) && i.Status != EvidenceStatus.Disposed).Select(i => i.Id).ToListAsync(cancellationToken))
                Refuse(_taken.LineOf("EvidenceItems", id), order.Again ? EvidenceTakenSince : EvidenceInCustody);
    }

    /// <summary>
    /// A hold that somebody placed on the report itself, and nobody lifted, says that its evidence is to be kept: the order does not end it
    /// without a word. Whoever placed it, or a custodian, lifts it first, and then it goes with its release. So a hold saved just before the
    /// report goes still stops the order (<c>EvidenceReportLock</c>). A hold on one item is not asked: the item answers for it, since one under
    /// a hold is not disposed of. A removal repeated after a restore does not ask it of a hold the journal names.
    /// </summary>
    private async Task CheckEvidenceHoldsAsync(CancellationToken cancellationToken)
    {
        var holds = _taken.Ids("EvidenceHolds");
        if (holds.Count == 0)
            return;
        var journaled = order.Again
            ? _lines.SelectMany(l => l.Journaled?.Rows ?? []).Where(r => r.Table == "EvidenceHolds" && r.Column is null).Select(r => r.Id).ToHashSet()
            : [];
        foreach (var chunk in holds.Where(id => !journaled.Contains(id)).Chunk(500))
            foreach (var id in await db.EvidenceHolds.IgnoreQueryFilters().AsNoTracking()
                         .Where(h => chunk.Contains(h.Id) && h.EvidenceItemId == null
                                     && !db.EvidenceHoldReleases.Any(release => release.EvidenceHoldId == h.Id))
                         .Select(h => h.Id).ToListAsync(cancellationToken))
                Refuse(_taken.LineOf("EvidenceHolds", id), order.Again ? HoldPlacedSince : HoldInForce);
    }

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
