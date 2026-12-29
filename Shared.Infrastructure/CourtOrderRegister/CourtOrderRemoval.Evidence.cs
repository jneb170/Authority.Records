using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// The evidence a removed report takes with it (roadmap 1.20 PR 4d; 1.11, D6 and D28): the items taken in on it, each with its chain of
/// custody, the holds and releases that name the report or one of those items, their lines on a count, and their place on requests to
/// dispose of evidence. The catalog's keys say so and the walk follows them; here is what the keys cannot say. The physical item comes first:
/// one still in custody refuses the order. Nothing here writes: the rows go with the others the plan lists, and the database lets them go
/// only in a transaction that says it carries out an order, once their report is gone (<c>EvidenceCourtOrderExemption</c>). A person taken
/// out of a record that stays leaves its evidence where it is: what its rows say of them in typed words is read as any text of a record that
/// stays, and taken out under the same word to the database (<c>EvidenceCourtOrderRedaction</c>).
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

    private const string ReturnStillOpen =
        "A request to return evidence to them is still open. Finish it or cancel it first.";

    private const string RecipientTerms = "EvidenceDispositionTerms";

    private const string RecipientPointer = "RecipientNameId";

    /// <summary>What was recorded when a request that stops naming a removed name record was carried out: read with the request's words.</summary>
    private readonly List<(string Table, Guid Id, Guid Line)> _returnedTo = [];

    /// <summary>The rows of open requests that name a name record that would go, which were refused in their own words.</summary>
    private readonly HashSet<(string Table, Guid Id)> _returnsOpen = [];

    /// <summary>
    /// A request to return evidence names whom the items go back to by their name record (roadmap 1.11, D17), on its own row and on each
    /// version of its terms. One that stays, because an item on it is of a report that stays, would keep that name record from ever going: a
    /// closed request (denied, cancelled or completed) takes no change, so nobody could point it at anybody else. So a closed request of this
    /// agency stops naming a name record that goes (roadmap 1.20 PR 4d-2): the pointer is emptied on the request and on its terms, which the
    /// database admits of the terms only for a court order (<c>EvidenceCourtOrderRedaction</c>). What it says of the person in typed words
    /// stays until somebody has read it: the request, and the entries in the chains of custody that were recorded when it was carried out,
    /// are among the texts of the review. An open request refuses the order, as an item in custody does: it is finished or cancelled first.
    /// Another agency's request is left alone, and stops the order as anything of another agency does (<see cref="CheckNamesAsync"/>).
    /// </summary>
    /// <returns>The requests that were changed, as rows that stay and lost a pointer.</returns>
    private async Task<List<(string Table, CourtOrderRow Row)>> ForgetRecipientsAsync(CancellationToken cancellationToken)
    {
        var changed = new List<(string, CourtOrderRow)>();
        var names = _taken.Ids("Names");
        if (names.Count == 0)
            return changed;
        var requests = _tables[CourtOrderGather.EvidenceRequests];
        var terms = _tables[RecipientTerms];
        var onRequest = (await _tables.SelectAsync(requests, requests.Column(RecipientPointer), names, [requests.Column(RecipientPointer)], cancellationToken))
            .Select(row => (Id: CourtOrderTables.ToGuid(row[0]), Name: CourtOrderTables.ToGuid(row[^1])))
            .Where(r => !_taken.Has(requests.Name, r.Id)).ToDictionary(r => r.Id, r => r.Name);
        var onTerms = (await _tables.SelectAsync(terms, terms.Column(RecipientPointer), names,
                [terms.Column("EvidenceDispositionRequestId"), terms.Column(RecipientPointer)], cancellationToken))
            .Select(row => (Id: CourtOrderTables.ToGuid(row[0]), Request: CourtOrderTables.ToGuid(row[^2]), Name: CourtOrderTables.ToGuid(row[^1])))
            .Where(t => !_taken.Has(terms.Name, t.Id)).ToList();
        var asked = onRequest.Keys.Concat(onTerms.Select(t => t.Request)).Distinct().ToList();
        if (asked.Count == 0)
            return changed;

        // Held until the end: a request that is closed stays closed, and one that is open is not closed under the order's feet.
        var closed = new HashSet<Guid>();
        var open = new HashSet<Guid>();
        foreach (var row in await _tables.SelectAsync(requests, requests.KeyColumns[0], asked,
                     [requests.Column(nameof(EvidenceDispositionRequest.AgencyId)), requests.Column(nameof(EvidenceDispositionRequest.Status))],
                     cancellationToken, forUpdate: !order.OnlyLook))
            if (CourtOrderTables.ToGuid(row[^2]) == order.AgencyId)
                (ClosedStatuses.Contains(Convert.ToString(row[^1], System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty) ? closed : open)
                    .Add(CourtOrderTables.ToGuid(row[0]));

        foreach (var (id, name) in onRequest.Where(r => open.Contains(r.Key)))
        {
            Refuse(_taken.LineOf("Names", name), ReturnStillOpen);
            _returnsOpen.Add((requests.Name, id));
        }
        foreach (var version in onTerms.Where(t => open.Contains(t.Request)))
        {
            Refuse(_taken.LineOf("Names", version.Name), ReturnStillOpen);
            _returnsOpen.Add((terms.Name, version.Id));
        }

        var lineOf = new Dictionary<Guid, Guid>();
        foreach (var (id, name) in onRequest.Where(r => closed.Contains(r.Key)))
        {
            var line = _taken.LineOf("Names", name);
            var set = new Dictionary<string, object?>(StringComparer.Ordinal) { [requests.Column(RecipientPointer)] = null };
            // Whoever has the request open reads it again before anything else is done from that page.
            if (requests.Columns("RowVersion").Count > 0)
                set[requests.Column("RowVersion")] = Guid.NewGuid().ToByteArray();
            _edits.Add(new CourtOrderEdit(requests.Name, id, line, [requests.Column(RecipientPointer)], set));
            lineOf.TryAdd(id, line);
        }
        foreach (var version in onTerms.Where(t => closed.Contains(t.Request)))
        {
            var line = _taken.LineOf("Names", version.Name);
            _edits.Add(new CourtOrderEdit(terms.Name, version.Id, line, [terms.Column(RecipientPointer)],
                new Dictionary<string, object?>(StringComparer.Ordinal) { [terms.Column(RecipientPointer)] = null }));
            lineOf.TryAdd(version.Request, line);
        }
        if (lineOf.Count == 0)
            return changed;

        changed.AddRange(lineOf.Select(r => (requests.Name, new CourtOrderRow(r.Value, r.Key, requests.KeyColumns[0], r.Key))));
        // The entry of a chain of custody that says an item went back names whom it went to, in typed words.
        var outcomes = _tables["EvidenceDispositionOutcomes"];
        var ofRequest = outcomes.Column("EvidenceDispositionRequestId");
        foreach (var row in await _tables.SelectAsync(outcomes, ofRequest, lineOf.Keys, [ofRequest, outcomes.Column("EvidenceCustodyEventId")], cancellationToken))
            if (row[^1] is not null && CourtOrderTables.ToGuid(row[^1]) is var entry && !_taken.Has("EvidenceCustodyEvents", entry))
                _returnedTo.Add(("EvidenceCustodyEvents", entry, lineOf[CourtOrderTables.ToGuid(row[^2])]));
        return changed;
    }

    private static readonly HashSet<string> ClosedStatuses =
    [
        nameof(EvidenceDispositionStatus.Denied), nameof(EvidenceDispositionStatus.Cancelled), nameof(EvidenceDispositionStatus.Completed),
    ];

    /// <summary>
    /// Whether an edit writes a row whose changes the database refuses but for a court order: a typed word of a chain of custody, a hold, a
    /// release or a request's terms redacted, or a request's terms no longer pointing at a name record that goes (roadmap 1.20 PR 4d-2;
    /// <c>EvidenceCourtOrderRedaction</c>).
    /// </summary>
    private bool WritesEvidence => _edits.Exists(e => EvidenceCourtOrderRedaction.IsWatched(e.Table));

    /// <summary>Whether the plan takes a row the database lets go only for a court order.</summary>
    private bool TakesEvidence => _taken.Tables.Any(CourtOrderStoreCatalog.GoesOnceItsReportIsGone.Contains);
}
