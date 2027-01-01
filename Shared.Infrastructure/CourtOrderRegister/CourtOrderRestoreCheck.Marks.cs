using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// The part of the check that is about orders of nondisclosure (roadmap 1.20 PR 6b, D15, D20, D29). Such an order took nothing, so nothing
/// comes back. A restored backup is without the mark instead, and the record is open to the public's outputs again; or, from before the order
/// was lifted, it still has it.
/// </summary>
public sealed partial class CourtOrderRestoreCheck
{
    /// <summary>What the journal says of one order that marked its records, by the entries that can be relied on.</summary>
    /// <param name="Lines">The latest entry of each line, and of each record; none where only a lift is known of the order, or is said of it.</param>
    /// <param name="Lift">The entry that says the order was lifted since; null while it is in force.</param>
    /// <param name="IsWhole">
    /// Every entry of the order can be relied on. Otherwise its records are kept from the public by what there is, which harms nobody; and nothing is
    /// written on the order, and no mark taken off, by a part of what was done. Somebody has to put the entry right first.
    /// </param>
    /// <param name="IsLiftInDoubt">An entry says that the order was lifted, and cannot be relied on: somebody has to look whether it was.</param>
    private sealed record MarkedOrder(
        CourtOrderJournalEntry Of, IReadOnlyList<CourtOrderJournaled> Lines, CourtOrderJournaled? Lift, bool IsWhole, bool IsLiftInDoubt)
    {
        /// <summary>When its marks were put on; of an order that had none to put on, when it was lifted: the journal has no other time of it.</summary>
        public DateTime CarriedOutAtUtc => (Lines.Count > 0 ? Lines : [Lift!]).Max(e => e.CompletedAtUtc ?? e.Entry!.WrittenAtUtc);

        /// <summary>The records that were sealed by then: which copies that left are of one is written with the order (PR 10d).</summary>
        public IReadOnlySet<Guid> WereSealed { get; init; } = new HashSet<Guid>();
    }

    /// <summary>
    /// Holds every such order against the register and its records. Those that were lifted come first: a mark they give up can be another's, which then
    /// puts it on again.
    /// </summary>
    /// <param name="inDoubt">Every entry that was carried out and cannot be relied on, those included that this version does not understand.</param>
    /// <param name="seals">What the journal says of seals and of their ends.</param>
    /// <param name="sealing">The orders that seal, by what the journal says: they are held against it by themselves (<c>SetSealsAsync</c>).</param>
    /// <returns>How many orders were put right, how many lines are not as they should be, and of these the entries whose records are to be hidden.</returns>
    private async Task<(int Set, int Unresolved, List<CourtOrderJournaled> Failed)> SetMarksAsync(
        IReadOnlyList<CourtOrderJournaled> marks, IReadOnlyCollection<CourtOrderJournaled> inDoubt, IReadOnlyCollection<CourtOrderJournaled> seals,
        IReadOnlySet<Guid> sealing, Func<IEnumerable<CourtOrderJournaled>, bool> canRepeat, bool apply, CancellationToken cancellationToken)
    {
        var (set, unresolved, failed) = (0, 0, new List<CourtOrderJournaled>());
        var orders = new List<MarkedOrder>();
        var doubted = inDoubt.Select(e => e.Id).ToHashSet();
        var doubtedLifts = inDoubt.SelectMany(e => e.Copies).Where(c => c.Disposition == CourtOrderJournalEntry.Lifted).Select(c => c.OrderId).ToHashSet();
        foreach (var group in marks.GroupBy(e => e.Entry!.OrderId).Select(g => g.OrderBy(e => e.Entry!.WrittenAtUtc).ToList()))
        {
            var sound = group.Where(e => !doubted.Contains(e.Id)).ToList();
            // One order can have been carried out twice, with a restore between: its line was taken off since and the record put on again, as another.
            var lines = sound.Where(e => e.Entry!.Disposition == CourtOrders.Restrict).GroupBy(e => e.Entry!.LineId).Select(g => g.Last())
                .GroupBy(e => (e.Content!.RecordType, e.Content.RecordId)).Select(g => g.MaxBy(e => e.Entry!.WrittenAtUtc)!).ToList();
            // An order carried out again by hand, after a restore to before it, is in force again.
            var lift = sound.LastOrDefault(e => e.Entry!.Disposition == CourtOrderJournalEntry.Lifted
                                                && lines.TrueForAll(l => l.Entry!.WrittenAtUtc <= e.Entry.WrittenAtUtc));
            if (lines.Count > 0 || lift is not null)
                orders.Add(new MarkedOrder(sound[0].Entry!, lines, lift, canRepeat(group), doubtedLifts.Contains(sound[0].Entry!.OrderId))
                {
                    WereSealed = SealedWhen(seals, sound[0].Entry!.WrittenAtUtc),
                });
        }
        // An order of which nothing can be relied on, and which somebody says was lifted: no line of it can say so.
        var held = orders.Select(o => o.Of.OrderId).ToHashSet();
        orders.AddRange(inDoubt.SelectMany(e => e.Copies).Where(c => c.Disposition == CourtOrderJournalEntry.Lifted && !held.Contains(c.OrderId) && !sealing.Contains(c.OrderId))
            .DistinctBy(c => c.OrderId).Select(c => new MarkedOrder(c, [], null, IsWhole: false, IsLiftInDoubt: true)));
        foreach (var order in orders.OrderBy(o => o.Lift is null).ThenBy(o => o.Of.WrittenAtUtc))
        {
            try
            {
                // Looked at first, with nothing held: nearly always nothing is missing, and nobody waits for the check.
                var (isSet, isLeft) = await SetMarksAsync(order, apply: false, cancellationToken);
                if (apply && isLeft)
                    (isSet, isLeft) = await SetMarksAsync(order, apply: true, cancellationToken);
                set += isSet ? 1 : 0;
                unresolved += isLeft ? Math.Max(order.Lines.Count, 1) : 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                unresolved += Math.Max(order.Lines.Count, 1);
                logger.LogError(exception,
                    "Court order {OrderId}, which keeps records from the public, could not be held against its journal, or put right. The next check tries again.", order.Of.OrderId);
                if (apply && order.Lift is null)
                {
                    var accounted = await AccountedForAsync(order.Lines, cancellationToken);
                    failed.AddRange(order.Lines.Where(l => !accounted.Contains(l.Id)));
                }
            }
        }
        return (set, unresolved, failed);
    }

    /// <summary>One order: its marks, and its place in the register, in one transaction.</summary>
    /// <returns>Whether something was put right, and whether something is not as it should be.</returns>
    private async Task<(bool Set, bool Left)> SetMarksAsync(MarkedOrder marked, bool apply, CancellationToken cancellationToken)
    {
        var of = marked.Of;
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var tables = new CourtOrderTables(db);
        var lines = marked.Lines.Select(e => new CourtOrderSubjectLine(
            e.Entry!.LineId, e.Content!.RecordType, e.Content.RecordId, e.Entry.Disposition, null)).ToList();
        // A lift is of the whole order: of every record the register says it marked, also one whose entry the journal has lost.
        var ofRegister = marked.Lift is null ? [] : await db.CourtOrders.AsNoTracking().Where(o => o.Id == of.OrderId && o.AgencyId == of.AgencyId && o.CarriedOutAtUtc != null)
            .SelectMany(o => o.ScopeLines).Where(l => l.Disposition == CourtOrders.Restrict).Select(l => new { l.RecordType, l.RecordId }).ToListAsync(cancellationToken);
        var owners = await CourtOrderMarking.HoldAsync(db, tables,
            lines.Select(l => (l.RecordType, l.RecordId)).Union(ofRegister.Select(l => (l.RecordType, l.RecordId))).ToList(), cancellationToken, onlyLook: !apply);
        var there = lines.Where(l => owners.TryGetValue(l.RecordId, out var owner) && owner == (of.JurisdictionId, of.AgencyId)).ToList();
        if (lines.Count(l => owners.ContainsKey(l.RecordId)) - there.Count is > 0 and var others)
            logger.LogError(
                "The journal's entries of court order {OrderId} name {Count} records of another agency, which are left as they are. Somebody has to "
                + "look at them (runbook, \"After a restore\").", of.OrderId, others);

        // Read once the records are held: whoever lifts the order at this moment has done so, or waits.
        var order = await db.CourtOrders.FirstOrDefaultAsync(o => o.Id == of.OrderId && o.AgencyId == of.AgencyId, cancellationToken);
        // And an order that another left with no record keeps nothing from the public, and has nothing to lift (B11 (4)).
        if (order is { IsLifted: true } or { HasNoRecordLeft: true } || (order is null && there.Count == 0))
            return (false, false);
        var isCarriedOut = order is { CarriedOutAtUtc: not null };
        // By a lift alone no order is written: which records it was of is what the lines say, or the register. That can be none, where all the
        // order reached was handled by hand.
        var isWhole = marked.IsWhole && (isCarriedOut || lines.Count > 0 || order is { ScopeLines.Count: 0 });
        // The register has the order as it was carried out, or can be given it: by all of what the journal says, and not by a part.
        var stands = isCarriedOut || isWhole;

        var restricted = await CourtOrderRemoval.RestrictedAsync(db, tables, lines, cancellationToken);
        var (added, taken) = (0, 0);
        if (marked.Lift is null)
            added = (await CourtOrderMarking.PutOnAsync(db, there.Select(l => (l.RecordType, l.RecordId)), of.JurisdictionId, of.AgencyId, cancellationToken)).Added.Count;

        var toWrite = isWhole && (!isCarriedOut || marked.Lift is not null);
        var isNew = added > 0 || toWrite;
        // What is left for somebody: said once for each order, and again only when it is something else.
        var left = (order, stands) switch
            {
                (null, false) => " The register does not have the order, and it could not be written again: an entry of the journal cannot be relied on.",
                (_, false) => " The register has the order as not carried out, and that could not be put right: an entry of the journal cannot be relied on.",
                _ => string.Empty,
            }
            + (marked.Lift is not null && !isWhole
                ? " The journal says that it was lifted, and that could not be done again: another entry cannot be relied on. Its records are as the backup has them." : string.Empty)
            + (marked.IsLiftInDoubt ? " An entry of the journal says that it was lifted, and cannot be relied on: somebody has to look whether it was." : string.Empty);
        var untold = left.Length > 0 && !await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(a => a.EventType == Writer && a.ActionType == IntegrityActions.RestoredMarksSet && a.AggregateId == of.OrderId && a.Message!.Contains(left), cancellationToken);
        if (!apply || (!isNew && !untold))
            return (false, isNew || left.Length > 0);

        var (written, keptNumber) = (order, true);
        if (toWrite)
        {
            if (!isCarriedOut)
            {
                var access = RecordAccess.AllOf(of.AgencyId);
                var zone = scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(of.AgencyId);
                // A record that is gone since went with another order: whether everyone could open it can no longer be asked.
                var gone = lines.Where(l => !owners.ContainsKey(l.RecordId)).Select(l => l.Id).ToHashSet();
                var done = marked.Lines.Select(e => new CourtOrderMarkedLine(e.Entry!.LineId, e.Content!.RecordType, e.Content.RecordId, e.Content.Mark!.PersonNameId,
                    new CourtOrderLineRemoval(e.Id, restricted.Contains(e.Entry.LineId) || gone.Contains(e.Entry.LineId)))).ToList();
                var counts = there.Where(l => CourtOrderMarking.HasMark(l.RecordType))
                    .Select(l => new CourtOrderStoreCount(of.OrderId, l.Id, CourtOrderStoreRules.RestrictionMarks, 1, 1)).ToList();
                if (order is not null)
                    await CourtOrderRepeat.MarkAgainAsync(db, access, order, done, counts, marked.CarriedOutAtUtc, marked.WereSealed, zone, cancellationToken);
                else
                {
                    var mark = marked.Lines[0].Content!.Mark!;
                    (written, keptNumber) = await CourtOrderRepeat.WriteAgainAsync(db, access, (of.OrderId, of.JurisdictionId, of.AgencyId), (mark.Year, mark.Number),
                        CourtOrderKinds.FindAny(mark.KindCode)!, done, counts, marked.CarriedOutAtUtc, zone, cancellationToken, marked.WereSealed);
                }
            }
            if (marked.Lift is { } lift)
            {
                taken = await CourtOrderMarking.TakeOffAsync(db, of.OrderId, of.AgencyId,
                    owners.Where(o => o.Value == (of.JurisdictionId, of.AgencyId)).Select(o => o.Key).ToList(), cancellationToken);
                written!.LiftAgain(lift.CompletedAtUtc ?? lift.Entry!.WrittenAtUtc, lift.Id);
            }
        }

        db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredMarksSet, of.OrderId, of.JurisdictionId, of.AgencyId,
            (isNew
                ? "An order of nondisclosure, or its lift, was not as it had been carried out, as after a restored backup."
                // Of an order that sealed, only a lift that nobody can read comes here: nothing else of it says what kind it is.
                : order is { Effect: CourtOrders.Seal }
                    ? "An order that sealed records could not be held against all that the journal says of it."
                    : "An order of nondisclosure could not be held against all that the journal says of it.")
            + (added > 0 ? " Its records are kept from the public again." : string.Empty)
            + (toWrite && marked.Lift is not null ? " It had been lifted: its records are no longer kept from the public on its account." : string.Empty)
            + (toWrite, isCarriedOut, order) switch
            {
                (true, false, null) => " The register did not have the order. It was written again with its records alone: somebody has to enter the rest from the paper.",
                (true, false, _) => " The register had the order as not carried out. It is carried out again, and its scope is what the journal says was carried out.",
                _ => string.Empty,
            }
            + left
            + (keptNumber ? string.Empty : " Its number had been given to another order since, so it has a new one."),
            new { lines = lines.Count, marked = added, unmarked = taken, writtenAgain = toWrite && order is null, isLifted = toWrite && marked.Lift is not null, orderStands = stands, left = left.Length > 0 }));
        await db.SaveChangesAsync(cancellationToken);
        if (added > 0)
            await CourtOrderAfterCommit.GoneNowAsync(db, of.OrderId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (isNew)
            logger.LogWarning(
                "Court order {OrderId}, which keeps records from the public, was not as it had been carried out, as after a restored backup. {Added} marks were put on "
                + "again, {Taken} were taken off, and the order is in the register as it should be: {OrderStands}.", of.OrderId, added, taken, stands);
        if (left.Length > 0)
            logger.LogError(
                "Court order {OrderId}, which keeps records from the public, needs somebody (runbook, \"After a restore\").{Left}", of.OrderId, left);
        await AlertAsync(of.JurisdictionId,
            isNew
                ? "An order that keeps records from the public was not as it had been carried out, and was put right as far as it can be. The audit entry says what is left to do."
                : "An order that keeps records from the public could not be held against all that the journal says of it. The audit entry says what is left to do.",
            cancellationToken);
        return (isNew, left.Length > 0);
    }

    /// <summary>
    /// Of entries about marks that cannot be relied on, and of those about a seal, those whose record says for itself what became of it: it is under the mark, or
    /// sealed, or the register says that their order was lifted. Whether a record was only restored without its mark cannot be told of the others; one
    /// that is gone is found to be so when it is to be hidden. An entry of a lift names no record, so it hides none.
    /// </summary>
    private async Task<HashSet<Guid>> AccountedForAsync(IReadOnlyCollection<CourtOrderJournaled> entries, CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
            return [];
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orders = entries.Select(e => e.Copies[0].OrderId).Distinct().ToList();
        var lifted = (await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => orders.Contains(o.Id) && o.Lift!.ConfirmedAtUtc != null)
            .SelectMany(o => o.ScopeLines, (o, l) => new { o.Id, l.RecordId }).ToListAsync(cancellationToken)).Select(l => (l.Id, l.RecordId)).ToHashSet();
        // So is the record of a retained line that the register says ended: a custodian gave it back to ordinary use (PR 7b-3).
        lifted.UnionWith((await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => orders.Contains(o.Id))
            .SelectMany(o => o.ScopeLines.Where(l => l.EndedAtUtc != null), (o, l) => new { o.Id, l.RecordId }).ToListAsync(cancellationToken)).Select(l => (l.Id, l.RecordId)));
        var of = entries.Select(e => (e.Id, Flag: e.IsOfSeal ? RecordRestrictions.Sealed : RecordRestrictions.Nondisclosed,
            Records: e.Records(CourtOrderRemoval.SubjectTables).Select(r => r.Id).Where(id => !lifted.Contains((e.Copies[0].OrderId, id))).ToList())).ToList();
        // Asked for all of them at once: every seal there is comes here, at each check.
        var ids = of.SelectMany(e => e.Records).Distinct().ToList();
        // A case carries its report's mark.
        var reports = await db.Cases.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        var carriers = ids.Select(id => reports.GetValueOrDefault(id, id)).Distinct().ToList();
        var marks = await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking().Where(r => carriers.Contains(r.RecordId))
            .ToDictionaryAsync(r => r.RecordId, r => (RecordRestrictions)r.Restrictions, cancellationToken);
        var accounted = of.Where(e => e.Records.TrueForAll(id => marks.GetValueOrDefault(reports.GetValueOrDefault(id, id)).HasFlag(e.Flag))).Select(e => e.Id).ToHashSet();
        // And the record of a retained line whose order the register lacks, and which was entered again since: that order's line says what became of it.
        var others = entries.Where(e => !accounted.Contains(e.Id) && IsOfRetainedLine(e)).ToList();
        if (others.Count > 0)
        {
            var known = await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => orders.Contains(o.Id)).Select(o => o.Id).ToListAsync(cancellationToken);
            accounted.UnionWith((await KeptByALaterOrderAsync(db, others.Where(e => !known.Contains(e.Copies[0].OrderId)).ToList(), cancellationToken)).Select(e => e.Id));
        }
        return accounted;
    }
}
