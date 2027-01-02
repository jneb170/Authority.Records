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
/// The part of the check about an order in force whose person a later order took out of its records (roadmap 1.20 PR 10c; 3.3, D28, D29). A restored backup from
/// before the later order has the earlier one whole, and it would go on naming the person. The later order's own entries do not say whom it took out, so what
/// became of the earlier order has an entry of its own, and nobody is looked for by name again.
/// </summary>
public sealed partial class CourtOrderRestoreCheck
{
    /// <param name="entries">Every entry about an order's person that was carried out.</param>
    /// <param name="understood">Those of them, among others, that this version understands.</param>
    /// <param name="wereCarriedOut">The orders of which the journal has anything that was done.</param>
    /// <param name="back">
    /// The records that an order removed, or took somebody out of, and that could not be put right again: the person of an order about one of them can still be on it, so that
    /// order waits. Any other does not: a record of another matter can be in the way for years.
    /// </param>
    /// <returns>The orders that were put right, and how many are not as they should be.</returns>
    private async Task<(HashSet<Guid> Set, int Unresolved)> SetPeopleAsync(
        IReadOnlyCollection<CourtOrderJournaled> entries, IReadOnlySet<Guid> understood, IReadOnlySet<Guid> doubted, IReadOnlySet<Guid> wereCarriedOut, IReadOnlySet<Guid> back,
        bool apply,
        CancellationToken cancellationToken)
    {
        var (set, unresolved) = (new HashSet<Guid>(), 0);
        // By any copy: the latest entry of an order is all there is to say of its person, so where that one cannot be relied on, no earlier one is.
        foreach (var said in entries.Where(e => e.Copies.Count > 0).GroupBy(e => e.Copies[0].OrderId).Select(g => g.OrderBy(e => e.Copies[0].WrittenAtUtc).ToList()))
        {
            var latest = said[^1];
            try
            {
                var (isSet, isLeft) = await SetPersonAsync(
                    latest, said.SkipLast(1).Select(e => e.Id).ToHashSet(), understood.Contains(latest.Id) && !doubted.Contains(latest.Id),
                    wereCarriedOut.Contains(latest.Copies[0].OrderId), back, apply, cancellationToken);
                if (isSet)
                    set.Add(latest.Copies[0].OrderId);
                unresolved += isLeft ? 1 : 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                unresolved++;
                logger.LogError(exception, "What became of the person of court order {OrderId} could not be done again. The next check tries again.", latest.Copies[0].OrderId);
            }
        }
        return (set, unresolved);
    }

    /// <summary>A later order tells this one while it is open: it marks its records, or lets somebody see them, and nothing else would.</summary>
    private static bool IsToldWhileOpen(CourtOrder order) => order.Effect is CourtOrders.Restrict or CourtOrders.Seal or CourtOrders.Inspect;

    /// <summary>Whether the person of the order can still be on a record of it: on one that is back, or on the report of a case or of an arrest that is.</summary>
    private static async Task<bool> WaitsForAsync(AppDbContext db, CourtOrder order, IReadOnlySet<Guid> back, CancellationToken cancellationToken)
    {
        if (back.Count == 0)
            return false;
        var access = RecordAccess.AllOf(order.AgencyId);
        var records = order.ScopeLines.Where(l => !l.IsEndedAsRemoved).Select(l => l.RecordId).ToList();
        records.AddRange((await CourtOrderInvolvements.IncidentsOfAsync(db, access, records, cancellationToken)).Values);
        return records.Exists(back.Contains) || (await CourtOrderPeopleOut.ReportsOfAsync(db, access, back, cancellationToken)).Any(records.Contains);
    }

    /// <summary>
    /// A seal that was put on again keeps what it had emptied of every name that was on its record then (B7). Of whoever an order took out of that record since it gives that up,
    /// as it did when that order was carried out.
    /// </summary>
    /// <returns>How many could not be put right.</returns>
    private async Task<int> GiveUpWhatSealsKeptAsync(
        IEnumerable<(CourtOrderSubject By, IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> People)> takenOut, CancellationToken cancellationToken)
    {
        var unresolved = 0;
        foreach (var (by, people) in takenOut)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(by.JurisdictionId);
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                // What a line closed of a name's history is given up past the save: together with the line, or not at all.
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                if (!await CourtOrderPeopleOut.GiveUpNameFieldsAsync(db, by.AgencyId, by.OrderId, people, cancellationToken))
                    continue;
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                unresolved++;
                logger.LogError(exception,
                    "What a seal had emptied of whoever court order {OrderId} took out of its record could not be given up again. Somebody has to look at the orders that seal a "
                    + "record of that order before one of them is lifted (runbook, \"After a restore\").", by.OrderId);
            }
        }
        return unresolved;
    }

    /// <param name="earlier">The entries about the same order that <paramref name="entry"/> took the place of.</param>
    /// <returns>Whether the order says less than it did, and whether something is not as it should be.</returns>
    private async Task<(bool Set, bool Left)> SetPersonAsync(
        CourtOrderJournaled entry, IReadOnlySet<Guid> earlier, bool canRely, bool wasCarriedOut, IReadOnlySet<Guid> back, bool apply, CancellationToken cancellationToken)
    {
        var of = entry.Entry ?? entry.Copies[0];
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // An order the register does not have names nobody. One that the marks and the seals write again comes before this.
        if (await db.CourtOrders.FirstOrDefaultAsync(o => o.Id == of.OrderId && o.AgencyId == of.AgencyId, cancellationToken) is not { } order
            // It names this entry, or one that this home of the journal does not have: it is not from before it.
            || order.PersonJournalEntryId == entry.Id || (order.PersonJournalEntryId is { } named && !earlier.Contains(named))
            // One that was withdrawn and forgot its person since says nothing any more. One that the backup has as open again, and that takes something away, waits
            // for nothing here: its own steps tell whoever works it that somebody is not on a record, and once it is withdrawn again this is done. One that marks
            // records, or lets somebody see them, is told by nothing, so it is put right while open.
            || (order.CarriedOutAtUtc is null && (order.IsReduced || (order.IsOpen && !wasCarriedOut && !IsToldWhileOpen(order)))))
            return (false, false);
        if (!canRely)
            return (false, await SayLeftAsync("entry-in-doubt",
                "What the register keeps of an order was changed later, by the journal, and the register has it from before. The entry that says so cannot be relied on: somebody has to look.",
                "What the journal says of an order could not be done again. The audit entry says what is left to do."));
        // Nothing it did is in the journal, as of one that seals and exempted each of its records: nothing here carries it out again, and it would wait for good.
        if (order.CarriedOutAtUtc is null && order.IsOpen && !wasCarriedOut && entry.Content!.Person!.Forgotten is not null)
            return (false, await SayLeftAsync("not-carried-out",
                "An order had been carried out and verified, and the register has it from before, as after a restored backup. The journal names no record "
                + "that it changed, so nothing here does it again: somebody has to carry it out.",
                "An order that had been carried out is open again, as after a restored backup. The audit entry says what is left to do."));
        // One that was carried out waits until that is done again.
        if (order.IsFinishedBySystem || (order.CarriedOutAtUtc is null && order.IsOpen && wasCarriedOut) || await WaitsForAsync(db, order, back, cancellationToken))
        {
            logger.LogWarning(
                "The register has court order {OrderId} from before a later order, as after a restored backup. It is put right once it is carried out again, and its records are as "
                + "they were left. The next check tries again.", of.OrderId);
            return (false, true);
        }
        if (!apply)
            return (false, true);

        var said = entry.Content!.Person!;
        var forgets = said.Forgotten is not null && !order.IsPersonForgotten && !order.IsReduced;
        var saysLess = await CourtOrderRepeat.PersonGoneAgainAsync(
            db, order, new CourtOrderPersonSaid(entry.Id, said.Out, said.InDoubt, said.Forgotten is { } end ? EndOf(entry.Id, end) : null),
            said.Forgotten?.KeptCourtReference == true, cancellationToken);
        // That somebody still has to look at a record of it is told to those alone who may be asked, as when it was first so (D25): neither the trail nor the version has it.
        if (saysLess)
            db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredOrderEnded, of.OrderId, of.JurisdictionId, of.AgencyId,
                "What the register keeps of an order was not as it had been left, as after a restored backup. It is so again."
                + (forgets ? " The register keeps nothing of whom the order was about." : string.Empty),
                // No count of lines: it would say that somebody has to look at one, to those who may not be told.
                new { forgotten = order.IsPersonForgotten, leftToDo = string.Empty }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogWarning("What the register keeps of court order {OrderId} was not as it had been left, as after a restored backup. It is so again.", of.OrderId);
        if (forgets)
            await AlertAsync(of.JurisdictionId,
                "What the register keeps of an order was as before, as after a restored backup. It is as it had been left again: the audit entry says what that is.", cancellationToken);
        return (saysLess, false);

        // Said once for each order. The trail does not say of what it is in doubt: the log and the runbook do, to whoever runs the host.
        async Task<bool> SayLeftAsync(string code, string says, string alert)
        {
            var saidSo = $"\"leftToDo\":\"{code}\"";
            if (!apply || await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                    .AnyAsync(a => a.EventType == Writer && a.ActionType == IntegrityActions.RestoredOrderEnded && a.AggregateId == of.OrderId && a.Payload.Contains(saidSo), cancellationToken))
                return true;
            db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredOrderEnded, of.OrderId, of.JurisdictionId, of.AgencyId, says, new { forgotten = false, leftToDo = code }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogError(
                "What the journal says of the person of court order {OrderId} was not done again ({Code}), and the register has the order from before. Somebody has to look whether "
                + "the register should still say whom it was about (runbook, \"After a restore\").", of.OrderId, code);
            await AlertAsync(of.JurisdictionId, alert, cancellationToken);
            return true;
        }
    }
}
