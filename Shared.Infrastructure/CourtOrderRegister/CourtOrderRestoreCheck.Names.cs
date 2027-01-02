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
/// The part of the check that is about what a seal had emptied of a name (B7) where another order removed the sealed record since (roadmap 1.20 PR 10b, B11 (4)). A
/// backup from before the seal has it on the name again, and with the record gone there is nothing to seal again: it goes by itself.
/// </summary>
public sealed partial class CourtOrderRestoreCheck
{
    /// <summary>The fields of names that the journal says this seal emptied.</summary>
    private static IEnumerable<CourtOrderNameFieldToClear> EmptiedBy(CourtOrderJournaled seal, CourtOrderTables tables) =>
        seal.Content!.Emptied.SelectMany(c => c.Ids.Select(id => new CourtOrderNameFieldToClear(
            seal.Entry!.LineId, Guid.Parse(id), CourtOrderJournalForm.NameFieldOf(tables, c.Column)!)));

    /// <summary>
    /// Whether another order removed the record while this seal was on it. Then what the seal had emptied of a name never went back there. Where the seal had ended before,
    /// that had put it back, and it stayed.
    /// </summary>
    /// <param name="end">The entry that says that the order was lifted, or that the line ended; null where none does.</param>
    /// <param name="wentAt">When each record that an order removed first went, by the entries that can be relied on.</param>
    private static bool WentSealed(CourtOrderJournaled seal, CourtOrderJournaled? end, IReadOnlyDictionary<Guid, DateTime> wentAt) =>
        wentAt.TryGetValue(seal.Content!.RecordId, out var at) && (end is null || at < end.Entry!.WrittenAtUtc);

    /// <summary>
    /// The seals of which no line in the register says that they were carried out: of an order that it does not have, or of a record kept closed whose line ended, with the
    /// repeated removal, before the check could write it. A line that names its entry held what the seal had emptied, and gave it up as it ended.
    /// </summary>
    /// <param name="seals">The entries of lines that sealed, and of what ended a seal, that this version understands.</param>
    /// <returns>How many orders were put right, and how many are not as they should be.</returns>
    private async Task<(int Set, int Unresolved)> EmptyNamesOfGoneAsync(
        IReadOnlyList<CourtOrderJournaled> seals, IReadOnlyDictionary<Guid, DateTime> wentAt, Func<IEnumerable<CourtOrderJournaled>, bool> canRepeat, bool apply,
        CancellationToken cancellationToken)
    {
        var (set, unresolved) = (0, 0);
        foreach (var order in seals.GroupBy(e => e.Entry!.OrderId).Select(g => g.OrderBy(e => e.Entry!.WrittenAtUtc).ToList()).Where(g => canRepeat(g)))
        {
            // One order can have been carried out twice, with a restore between: the latest entry of each line, and of each record, says how it was. What ended a seal is
            // written under the order's id for the whole order, and under the line's for a record kept closed.
            var entries = order.Where(e => e.Entry!.Disposition == CourtOrders.Seal).GroupBy(e => e.Entry!.LineId).Select(l => l.Last())
                .GroupBy(e => (e.Content!.RecordType, e.Content.RecordId)).Select(r => r.MaxBy(e => e.Entry!.WrittenAtUtc)!).Where(e => e.Content!.Emptied.Count > 0
                && WentSealed(e, order.LastOrDefault(l => l.Entry!.Disposition == CourtOrderJournalEntry.Lifted && l.Entry.WrittenAtUtc >= e.Entry!.WrittenAtUtc
                                                          && (l.Entry.LineId == e.Entry.LineId || l.Entry.LineId == l.Entry.OrderId)), wentAt)).ToList();
            if (entries.Count == 0)
                continue;
            try
            {
                var (isSet, isLeft) = await EmptyNamesOfGoneAsync(entries, apply, cancellationToken);
                (set, unresolved) = (set + (isSet ? 1 : 0), unresolved + (isLeft ? 1 : 0));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                unresolved++;
                logger.LogError(exception,
                    "What the seals of court order {OrderId} had emptied on name records could not be emptied again. The next check tries again.", order[0].Entry!.OrderId);
            }
        }
        return (set, unresolved);
    }

    /// <summary>One order, in one transaction. Once for each entry, which the audit row names: what somebody enters there since is something else.</summary>
    /// <returns>Whether something was emptied, and whether something is still to be.</returns>
    private async Task<(bool Set, bool Left)> EmptyNamesOfGoneAsync(IReadOnlyList<CourtOrderJournaled> seals, bool apply, CancellationToken cancellationToken)
    {
        var of = seals[0].Entry!;
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ids = seals.Select(e => e.Id).ToList();
        var named = await db.CourtOrders.AsNoTracking().Where(o => o.Id == of.OrderId && o.AgencyId == of.AgencyId).SelectMany(o => o.ScopeLines)
            .Where(l => l.JournalEntryId != null && ids.Contains(l.JournalEntryId.Value)).Select(l => l.JournalEntryId!.Value).ToListAsync(cancellationToken);
        var done = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EventType == Writer && a.ActionType == IntegrityActions.RestoredSealsSet && a.AggregateId == of.OrderId).Select(a => a.Payload).ToListAsync(cancellationToken);
        var entries = seals.Where(e => !named.Contains(e.Id) && !done.Exists(p => p.Contains(e.Id.ToString("D"), StringComparison.Ordinal))).ToList();
        // One entered again from the paper, as another order, says for itself what it emptied.
        entries = entries.Except(await KeptByALaterOrderAsync(db, entries.Where(IsOfRetainedLine).ToList(), cancellationToken)).ToList();
        if (entries.Count == 0)
            return (false, false);

        // A rebuild of the read models would write back what it read of a name before this (B15 h).
        using var noRebuild = apply ? CourtOrderRepeat.TryHoldRebuilds(of.JurisdictionId) : null;
        if (apply && noRebuild is null)
            throw new InvalidOperationException("The read models are being rebuilt, and no name is changed beside that.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var tables = new CourtOrderTables(db);
        var there = await CourtOrderMarking.HoldAsync(
            db, tables, entries.Select(e => (e.Content!.RecordType, e.Content.RecordId)).ToList(), cancellationToken, onlyLook: true);
        entries.RemoveAll(e => there.ContainsKey(e.Content!.RecordId));
        if (entries.Count == 0)
            return (false, false);
        var fields = entries.SelectMany(e => EmptiedBy(e, tables)).Distinct().ToList();
        var sealer = new CourtOrderSealWriter(db, tables);
        if (!apply)
            return (false, await sealer.HoldsAnyAsync(fields, cancellationToken));

        var cleared = await sealer.ClearNameFieldsAsync(fields, cancellationToken);
        if (cleared.Count > 0)
        {
            // Where only past values were closed again, the name itself is as it was.
            var names = cleared.Where(c => c.Value is not null).Select(c => c.NameId).Distinct().ToList();
            await sealer.EndNameLocksAsync(names, cancellationToken);
            await CourtOrderRepeat.ResyncAsync(
                db, of.JurisdictionId, of.AgencyId, CourtOrderSurvivors.None with { Names = names, NamesThatLostADetail = names }, cancellationToken);
            await CourtOrderRepeat.HandOnNameFieldsAsync(db, (of.OrderId, of.JurisdictionId, entries.Max(e => e.CompletedAtUtc ?? e.Entry!.WrittenAtUtc)),
                cleared.ToLookup(c => c.LineId, c => new CourtOrderClearedNameField(c.NameId, c.Field, c.Value)), cancellationToken);
        }
        db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredSealsSet, of.OrderId, of.JurisdictionId, of.AgencyId,
            "The register did not say what an order had sealed, as after a restored backup, and another order has removed those records since."
            + (cleared.Count > 0
                ? " What it had emptied on name records was there again, and is emptied again."
                : " What it had emptied on name records is empty."),
            new { fieldsEmptied = cleared.Count, entries = entries.Select(e => e.Id.ToString("D")).ToList(), leftToDo = string.Empty }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (cleared.Count == 0)
            return (false, false);
        logger.LogWarning(
            "What the seals of court order {OrderId} had emptied on name records was there again, as after a restored backup, and is emptied again. Another order has removed "
            + "the records since.", of.OrderId);
        await AlertAsync(of.JurisdictionId,
            "What an order that sealed records had emptied on name records was there again, and is emptied again. The audit entry says which order.", cancellationToken);
        return (true, false);
    }
}
