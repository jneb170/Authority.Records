using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// What becomes of the agency's other orders when one removes records they name (roadmap 1.20 PR 10b; 3.3 amendment B11 (4)): each line about such a record ends
/// and forgets it, with what stands beside the line. Without it an order that sealed or restricted the record would go on naming the person, and what the agency
/// was told to destroy, for good (<see cref="CourtOrder.RecordsRemovedElsewhere"/>).
/// </summary>
public static class CourtOrderRecordsRemoved
{
    /// <summary>
    /// Ends the lines of every order of <paramref name="agencyId"/> but <paramref name="removedBy"/> that name one of <paramref name="gone"/>, and takes the id of a
    /// name record that went off the lines about a record that stays. Called in system
    /// mode, in the transaction that removed the records and after they are deleted: whoever else worked on one of those orders held its record until then, so
    /// what is read here is what they left. The caller saves, with the removal.
    /// </summary>
    /// <param name="byUserId">Who carried the other order out; null for the check after a restore.</param>
    /// <param name="keptCourtReference">
    /// For the check after a restore, by order: whether the court and the cause number stayed when it was reduced, as the journal says. Of any other order the
    /// agency's setting says so, which after a restore is as old as the backup.
    /// </param>
    /// <returns>The orders that changed.</returns>
    public static async Task<IReadOnlyList<CourtOrder>> EndAsync(
        IApplicationDbContext db, Guid agencyId, Guid removedBy, IReadOnlyCollection<CourtOrderGoneRecord> gone, Guid? byUserId, DateTime nowUtc,
        CancellationToken cancellationToken, IReadOnlyDictionary<Guid, bool>? keptCourtReference = null)
    {
        var ids = gone.Select(r => r.RecordId).Distinct().ToList();
        if (ids.Count == 0)
            return [];
        var orders = await db.CourtOrders
            .Where(o => o.AgencyId == agencyId && o.Id != removedBy
                        && (o.ScopeLines.Any(l => ids.Contains(l.RecordId) || (l.PersonNameId != null && ids.Contains(l.PersonNameId.Value)))
                            || o.SetAsides.Any(a => ids.Contains(a.RecordId))))
            .OrderBy(o => o.Id).ToListAsync(cancellationToken);
        if (orders.Count == 0)
            return [];

        // One line after another: what a line kept of a name (B7) can pass to one that is ended after it, and has to move on from there.
        foreach (var order in orders)
            foreach (var line in order.LinesEndedWith(gone))
            {
                foreach (var (other, lineId, field) in (await CourtOrderNameFieldReading.KeptAsync(db, order, cancellationToken, line.Id)).TakenOver)
                    other.KeepNameField(lineId, field.NameId, field.Field, field.Value);
                order.GiveUpNameFields(line.Id);
            }

        var keepsCourtReference = (await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken)).KeepsCourtReference;
        var changed = orders.Where(o => o.RecordsRemovedElsewhere(
            gone, keptCourtReference?.TryGetValue(o.Id, out var kept) == true ? kept : keepsCourtReference, byUserId, nowUtc)).ToList();
        foreach (var order in changed)
            await ForgetBesideAsync(db, order, cancellationToken);
        // B12: as when a seal ends, an order that lets somebody see sealed records closes once it lists none.
        await CourtOrderInspections.CloseWhereNothingIsSealedAsync(
            db, RecordAccess.AllOf(agencyId), changed.Where(o => o is { IsInspection: true, Status: CourtOrders.CarriedOut }).ToList(), new HashSet<Guid>(), byUserId, nowUtc,
            cancellationToken);
        return changed;
    }

    /// <summary>
    /// What stands beside the ended lines goes in the same save: the copies that left of those records alone, each with whom it went to, and, once no line of the
    /// order holds a seal, what was decided of the texts beside one (B8). Of an order that is reduced, what its end takes with it.
    /// </summary>
    private static async Task ForgetBesideAsync(IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken)
    {
        if (order.IsReduced)
        {
            await CourtOrderEnding.ForgetBesideAsync(db, order, cancellationToken);
            return;
        }
        var ended = order.ScopeLines.Where(l => l.IsEndedAsRemoved).Select(l => l.Id).ToHashSet();
        if (ended.Count == 0)
            return;
        db.CourtOrderCopiesLeft.RemoveRange((await db.CourtOrderCopiesLeft.Where(c => c.OrderId == order.Id).ToListAsync(cancellationToken))
            .Where(c => c.Lines().All(ended.Contains)));
        if (!order.ScopeLines.Any(order.HoldsSeal))
            db.CourtOrderTextReviews.RemoveRange(await db.CourtOrderTextReviews.Where(r => r.OrderId == order.Id).ToListAsync(cancellationToken));
    }
}
