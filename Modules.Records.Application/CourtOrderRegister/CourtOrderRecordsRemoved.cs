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
    /// <param name="peopleOut">
    /// The lines of other orders on whose record, which stays, the removal took somebody out (<see cref="CourtOrderPeopleOut.ReadAsync"/>, read before it); null
    /// for the check after a restore, to which the journal says what became of them.
    /// </param>
    /// <returns>The orders that changed.</returns>
    public static async Task<IReadOnlyList<CourtOrder>> EndAsync(
        IApplicationDbContext db, Guid agencyId, Guid removedBy, IReadOnlyCollection<CourtOrderGoneRecord> gone, Guid? byUserId, DateTime nowUtc,
        CancellationToken cancellationToken, IReadOnlyDictionary<Guid, bool>? keptCourtReference = null, IReadOnlyCollection<CourtOrderPersonOutOf>? peopleOut = null)
    {
        var ids = gone.Select(r => r.RecordId).Distinct().ToList();
        var named = (peopleOut ?? []).Select(p => p.OrderId).Distinct().ToList();
        if (ids.Count + named.Count == 0)
            return [];
        var orders = await db.CourtOrders
            .Where(o => o.AgencyId == agencyId && o.Id != removedBy
                        && (named.Contains(o.Id)
                            || o.ScopeLines.Any(l => ids.Contains(l.RecordId) || (l.PersonNameId != null && ids.Contains(l.PersonNameId.Value))
                                                     || l.NameFields.Any(f => ids.Contains(f.NameId)))
                            || o.SetAsides.Any(a => ids.Contains(a.RecordId))))
            .OrderBy(o => o.Id).ToListAsync(cancellationToken);
        if (orders.Count == 0)
            return [];

        // One line after another: what a line kept of a name (B7) can pass to one that is ended after it, and has to move on from there.
        foreach (var order in orders)
            foreach (var line in order.LinesEndedWith(gone))
            {
                await (await CourtOrderNameFieldReading.KeptAsync(db, order, cancellationToken, line.Id)).HandOnAsync(db, putsBack: false, cancellationToken);
                order.GiveUpNameFields(line.Id);
            }
        // A line about a record that stays gives up what it kept of whoever is not on it any more, and only that.
        var goneNames = gone.Where(r => r.RecordType == CourtOrders.NameRecord).Select(r => r.RecordId).ToHashSet();
        foreach (var order in orders)
            foreach (var line in order.ScopeLines.Where(l => l.NameFields.Count > 0).ToList())
                await GiveUpAsync(db, order, line,
                    goneNames.Concat((peopleOut ?? []).Where(p => p.LineId == line.Id).SelectMany(p => p.Names)).ToHashSet(), cancellationToken);

        var keepsCourtReference = (await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken)).KeepsCourtReference;
        var changed = orders.Where(o => o.RecordsRemovedElsewhere(
            gone, keptCourtReference?.TryGetValue(o.Id, out var kept) == true ? kept : keepsCourtReference, byUserId, nowUtc,
            (peopleOut ?? []).Where(p => p.OrderId == o.Id && p.IsTheirs != false).Select(p => new CourtOrderPersonOut(p.LineId, p.IsTheirs == true)).ToList())).ToList();
        foreach (var order in changed)
            await ForgetBesideAsync(db, order, cancellationToken);
        // B12: as when a seal ends, an order that lets somebody see sealed records closes once it lists none.
        await CourtOrderInspections.CloseWhereNothingIsSealedAsync(
            db, RecordAccess.AllOf(agencyId), changed.Where(o => o is { IsInspection: true, Status: CourtOrders.CarriedOut }).ToList(), new HashSet<Guid>(), byUserId, nowUtc,
            cancellationToken);
        return changed;
    }

    /// <summary>
    /// The line gives up what it kept of <paramref name="names"/> (B7): each value goes to another line that still seals a record of that name, and is deleted
    /// where there is none. It is not put back on the name: the record it came from does not name that person any more. So does each past value that it closed (1.29,
    /// D16). The caller saves, in the transaction this is done in.
    /// </summary>
    public static async Task GiveUpAsync(
        IApplicationDbContext db, CourtOrder order, CourtOrderScopeLine line, IReadOnlySet<Guid> names, CancellationToken cancellationToken)
    {
        // It names the field of a past value that it closed too, so there is none where it names nothing of them.
        var kept = line.NameFields.Where(f => names.Contains(f.NameId)).ToList();
        if (kept.Count == 0)
            return;
        var values = kept.Where(f => !string.IsNullOrEmpty(f.Kept)).Select(f => new CourtOrderKeptNameField(f.NameId, f.Field, f.Kept!)).ToList();
        await (await CourtOrderNameFieldReading.KeptAsync(
            db, (order.Id, order.JurisdictionId, order.CarriedOutAtUtc), [line.Id], values, cancellationToken, line.Id, names)).HandOnAsync(db, putsBack: false, cancellationToken);
        order.GiveUpNameFields(line.Id, names);
    }

    /// <summary>
    /// What stands beside the ended lines goes in the same save: the copies that left of those records alone, each with whom it went to, and, once no line of the
    /// order holds a seal, what was decided of the texts beside one (B8). Of an order that is reduced, what its end takes with it.
    /// </summary>
    private static async Task ForgetBesideAsync(IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken)
    {
        if (order.IsReduced || order.IsPersonForgotten)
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
