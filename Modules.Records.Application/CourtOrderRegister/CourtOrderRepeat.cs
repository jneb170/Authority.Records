using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>A record an order removes, or takes a person out of, by the scope line that names it.</summary>
/// <param name="TakenOut">
/// For a report or a case that stays: the name records of the person taken out of it. Null for a record that is removed.
/// </param>
public sealed record CourtOrderRemovedRecord(Guid LineId, string RecordType, Guid RecordId, IReadOnlyList<Guid>? TakenOut = null)
{
    /// <summary>The records of the lines that take something away, as the order has them.</summary>
    public static List<CourtOrderRemovedRecord> Of(IEnumerable<CourtOrderScopeLine> lines) =>
        lines.Where(l => CourtOrders.TakesAway(l.Disposition))
            .Select(l => new CourtOrderRemovedRecord(l.Id, l.RecordType, l.RecordId,
                l.Disposition != CourtOrders.Obliterate ? null : l.PersonNameId is { } person ? [person] : [])).ToList();
}

/// <summary>
/// What removing an order's records asks of this layer when no user sends it (roadmap 1.20 PR 4c, D29): a restored backup brought
/// them back, and the check after a restore removes them again. The command shares what is the same.
/// </summary>
public sealed class CourtOrderRepeat
{
    private readonly CourtOrder _order;
    private readonly IReadOnlyCollection<Guid> _removedLines;
    private readonly IReadOnlyList<CourtOrderCopy> _copies;

    private CourtOrderRepeat(CourtOrder order, IReadOnlyCollection<Guid> removedLines, IReadOnlyList<CourtOrderCopy> copies) =>
        (_order, _removedLines, _copies) = (order, removedLines, copies);

    /// <summary>
    /// The order, when the backup holds it as it was just before it was carried out, with the list of the copies that left (D30),
    /// which is read before the records it is read from are removed again. Null for an order the backup does not hold, or holds as
    /// it was at another moment: what is true of it now is then a person's to say.
    /// </summary>
    /// <param name="access">Every record of the order's agency: the check works for nobody in particular.</param>
    /// <param name="removedLines">Every line that took something away and what it did (its disposition), those included that something stands in the way of now.</param>
    public static async Task<CourtOrderRepeat?> FindAsync(
        IApplicationDbContext db, RecordAccess access, Guid orderId, IReadOnlyDictionary<Guid, string> removedLines, TimeZoneInfo zone,
        CancellationToken cancellationToken)
    {
        var order = await db.CourtOrders.FirstOrDefaultAsync(o => o.Id == orderId && o.AgencyId == access.AgencyId, cancellationToken);
        if (order is null || !order.WasCarriedOutAs(removedLines))
            return null;
        return new CourtOrderRepeat(order, removedLines.Keys.ToList(), await CourtOrderCopies.ReadAsync(db, access, order.ScopeLines, zone, cancellationToken));
    }

    /// <summary>
    /// Writes on the order what carrying it out wrote on it the first time, for all of its lines or for those that nothing stands in
    /// the way of. What an earlier part wrote stays and is added to: the records it was read from are gone. The caller saves.
    /// </summary>
    /// <param name="restricted">The removed lines whose record not everyone could open, read before anything was deleted.</param>
    /// <param name="gone">
    /// The removed lines whose record was not there. One that no earlier part took went with another order: whether everyone could open
    /// it can no longer be asked, so it counts as restricted.
    /// </param>
    /// <param name="carriedOutAtUtc">When the journal says it was carried out.</param>
    public async Task CompleteAsync(
        IApplicationDbContext db, CourtOrderRemovalResult done, IReadOnlySet<Guid> restricted, IReadOnlySet<Guid> gone, DateTime carriedOutAtUtc,
        CancellationToken cancellationToken)
    {
        // A line that went with an earlier part was counted then: the journal names its rows each time, whether or not they are there.
        var counted = _order.ScopeLines.Where(l => l.JournalEntryId is not null).Select(l => l.Id).ToHashSet();
        db.CourtOrderStoreCounts.AddRange(done.Counts.Where(c => !counted.Contains(c.LineId)));
        await StoreCopiesAsync(db, cancellationToken);
        _order.CarryOutAgain(_removedLines, done.Lines, restricted.Union(gone.Except(counted)).ToHashSet(), carriedOutAtUtc);
        // The backup has what was decided about the texts as well, and the finished order is done with it (PR 5a).
        if (IsFinished)
            db.CourtOrderTextReviews.RemoveRange(await db.CourtOrderTextReviews.Where(r => r.OrderId == _order.Id).ToListAsync(cancellationToken));
    }

    /// <summary>
    /// Whom the order's own line takes out of its record; none for another line, or for one that an earlier part did: whoever is on the record since
    /// was put there since.
    /// </summary>
    public IReadOnlyList<Guid> StillToTakeOut(Guid lineId) =>
        CourtOrderRemovedRecord.Of(_order.ScopeLines.Where(l => l.JournalEntryId is null)).FirstOrDefault(l => l.LineId == lineId)?.TakenOut ?? [];

    /// <summary>Whether the order is carried out: nothing of it is left to do.</summary>
    public bool IsFinished => _order.CarriedOutAtUtc is not null;

    /// <summary>
    /// Leaves the order to the system until the rest of it, or all, can be removed again, with the copies that left as they are
    /// known now: another order can take a record before this one does. False when that was done before. The caller saves.
    /// </summary>
    public async Task<bool> AwaitAsync(IApplicationDbContext db, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (_order.RemovalAwaitedSinceUtc is not null)
            return false;
        await StoreCopiesAsync(db, cancellationToken);
        _order.AwaitRemovalAgain(_removedLines, nowUtc);
        return true;
    }

    private async Task StoreCopiesAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        var stored = await db.CourtOrderCopiesLeft.AsNoTracking().Where(c => c.OrderId == _order.Id).ToListAsync(cancellationToken);
        var left = CourtOrderCopies.NotStored(_copies, stored);
        // The latest first, as in the list: what left since stands before what was stored.
        db.CourtOrderCopiesLeft.AddRange(CopiesLeft(_order.Id, left, from: stored.Count == 0 ? 0 : stored.Min(c => c.Position) - left.Count));
    }

    internal static IEnumerable<CourtOrderCopyLeft> CopiesLeft(Guid orderId, IReadOnlyList<CourtOrderCopy> copies, int from = 0) =>
        copies.Select((c, i) => new CourtOrderCopyLeft(
            orderId, from + i, c.Kind, c.Recipient, c.On, c.Format, c.Reference, c.ByUserId, c.LineIds, c.IsOfIncident, c.OfIncidentId));

    /// <summary>
    /// Keeps a rebuild of the read models from starting while records are removed, which would write back what it had read of them;
    /// null when one is running now.
    /// </summary>
    public static IDisposable? TryHoldRebuilds(Guid jurisdictionId)
    {
        try
        {
            return RebuildReadModelsHandler.Begin(jurisdictionId);
        }
        catch (DomainException ex) when (ex.Code == RebuildReadModelsHandler.AlreadyRunningCode)
        {
            return null;
        }
    }

    /// <summary>Writes again the copies of the records that stay, in the transaction that removed the others.</summary>
    public static Task ResyncAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, CourtOrderSurvivors survivors, CancellationToken cancellationToken) =>
        CourtOrderResync.RunAsync(db, jurisdictionId, agencyId, survivors, cancellationToken);

    /// <summary>
    /// For each arrest and citation removed, by its line, its person's name record and every record merged into it; and for a report a
    /// person is taken out of, every name record that stands for them.
    /// </summary>
    public static async Task<ILookup<Guid, Guid>> PersonNamesAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<CourtOrderRemovedRecord> removed, CancellationToken cancellationToken)
    {
        List<Guid> Of(string type) => removed.Where(l => l.TakenOut is null && l.RecordType == type).Select(l => l.RecordId).ToList();
        var arrests = Of(CourtOrders.ArrestRecord);
        var citations = Of(CourtOrders.CitationRecord);
        var people = (await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => arrests.Contains(a.Id) && a.NameId != null)
                .Select(a => new { a.Id, NameId = a.NameId!.Value }).ToListAsync(cancellationToken))
            .Concat(await db.Citations.AsNoTracking().ReadToDecide(access).Where(c => citations.Contains(c.Id) && c.DefendantNameId != null)
                .Select(c => new { c.Id, NameId = c.DefendantNameId!.Value }).ToListAsync(cancellationToken)).ToList();
        var takenOut = removed.Where(l => l.TakenOut is { Count: > 0 }).SelectMany(l => l.TakenOut!.Select(name => (l.LineId, Named: name))).ToList();
        if (people.Count + takenOut.Count == 0)
            return Array.Empty<(Guid, Guid)>().ToLookup(x => x.Item1, x => x.Item2);
        var persons = await CourtOrderInvolvements.PeopleAsync(db, access, takenOut.Select(t => t.Named).Distinct().ToList(), cancellationToken);
        var standing = (await CourtOrderCandidateSearch.NamesStandingForAsync(db, access, people.Select(p => p.NameId).Distinct().ToList(), cancellationToken))
            .ToLookup(s => s.Value, s => s.Key);
        return people.SelectMany(p => standing[p.NameId].Append(p.NameId).Distinct()
                .Select(name => (Line: removed.First(l => l.RecordId == p.Id).LineId, Name: name)))
            .Concat(takenOut.SelectMany(t => persons[t.Named].Select(name => (Line: t.LineId, Name: name)))).Distinct()
            .ToLookup(x => x.Line, x => x.Name);
    }
}
