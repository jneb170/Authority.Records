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
/// The part of the check that is about the register alone (roadmap 1.20 PR 10b; 3.3, B11 (4), D28, D29). A restored backup has the agency's other orders as they
/// were before a record of theirs was removed, and has an order that ended as it was before the register forgot its person: each would go on naming the person.
/// The lines are ended again, and the order is.
/// </summary>
public sealed partial class CourtOrderRestoreCheck
{
    /// <summary>What the journal says of one order that ended and was reduced.</summary>
    /// <param name="Of">Whose it is, by the sound copy of the entry that says so; by any copy where none is.</param>
    /// <param name="Note">The latest such entry that can be relied on; null when none can.</param>
    /// <param name="Lines">The latest entry of each line, and of each record, of what the order did: what it takes to write the order again.</param>
    /// <param name="IsWhole">
    /// Every entry of the order can be relied on, and none of those that the note goes with is missing. Otherwise nothing is written on it by a part of what was done.
    /// </param>
    private sealed record EndedOrder(CourtOrderJournalEntry Of, CourtOrderJournaled? Note, IReadOnlyList<CourtOrderJournaled> Lines, bool IsWhole)
    {
        public CourtOrderJournalReduction? Said => Note?.Content!.Reduction;

        /// <summary>
        /// The line of an earlier order that kept one of its records closed until this one took it away (PR 7b-4). It alone tells that this order is found by
        /// custodians of records only.
        /// </summary>
        public Guid? OfRetainedLineId { get; init; }

        /// <summary>The order took records away, or people out of them. Any other ended because another order took its records.</summary>
        public bool Removes => Said is { KindCode: { } kind } && CourtOrderKinds.FindAny(kind)?.Effect is CourtOrders.Remove or CourtOrders.ReIdentify;

        /// <summary>Null for an order that found no records, or was withdrawn: it was never carried out.</summary>
        public DateTime? CarriedOutAtUtc =>
            Said!.Status != CourtOrders.Verified ? null
            : Lines.Count == 0 ? Said.EndedAtUtc // all it reached was handled by hand, or exempt, or it let somebody look at records
            : Lines.Max(e => e.CompletedAtUtc ?? e.Entry!.WrittenAtUtc);
    }

    private static CourtOrderEnded EndOf(CourtOrderJournaled note) => EndOf(note.Id, note.Content!.Reduction!);

    private static CourtOrderEnded EndOf(Guid entryId, CourtOrderJournalReduction said)
    {
        return new CourtOrderEnded(entryId, said.Status, said.EndedAtUtc, said.EndedByUserId, said.ReceivedOn,
            [.. said.Letters.Select(l => new CourtOrderEndedLetter(l.Kind, l.SentOn, l.Method, l.IsOfEarlierReceipt))]);
    }

    /// <param name="notes">Every entry that says that an order was reduced, and was carried out.</param>
    /// <param name="understood">Those of them that this version understands.</param>
    /// <param name="entries">What the journal says that orders did, by the entries this version understands.</param>
    /// <param name="isWhole">Whether no entry that is not understood, or cannot be read, may be of the order.</param>
    private static Dictionary<Guid, EndedOrder> EndedOrders(
        IReadOnlyCollection<CourtOrderJournaled> notes, IReadOnlySet<Guid> understood, IEnumerable<CourtOrderJournaled> entries, IReadOnlySet<Guid> doubted,
        Func<Guid, bool> isWhole)
    {
        var ofOrder = entries.ToLookup(e => e.Entry!.OrderId);
        var ofRetained = ofOrder.SelectMany(o => o).Where(IsOfRetainedLine).ToList();
        static CourtOrderJournalEntry By(CourtOrderJournaled note) => note.Entry ?? note.Copies[0];
        return notes.Where(n => n.Copies.Count > 0).GroupBy(n => By(n).OrderId).ToDictionary(g => g.Key, g =>
        {
            var note = g.Where(n => understood.Contains(n.Id) && !doubted.Contains(n.Id)).MaxBy(n => n.Entry!.WrittenAtUtc);
            // One order can have been carried out twice, with a restore between: its line was taken off since and the record put on again, as another.
            var lines = ofOrder[g.Key].Where(e => !doubted.Contains(e.Id) && !CourtOrderJournalEntry.OfWholeOrder.Contains(e.Entry!.Disposition))
                .GroupBy(e => e.Entry!.LineId).Select(l => l.MaxBy(e => e.Entry!.WrittenAtUtc)!)
                .GroupBy(e => (e.Content!.RecordType, e.Content.RecordId)).Select(l => l.MaxBy(e => e.Entry!.WrittenAtUtc)!)
                .OrderBy(e => e.Entry!.WrittenAtUtc).ThenBy(e => e.Id).ToList();
            // An entry that was lost, or that nothing says was carried out, is among none of these: the note says which lines had one. That the line of a record
            // kept closed ended is an entry of its own under the line's id, and does not say that the record was closed.
            var said = ofOrder[g.Key].Where(e => !CourtOrderJournalEntry.OfWholeOrder.Contains(e.Entry!.Disposition)).Select(e => e.Entry!.LineId).ToHashSet();
            return new EndedOrder(By(note ?? g.First()), note, lines, isWhole(g.Key) && !ofOrder[g.Key].Any(e => doubted.Contains(e.Id))
                && note?.Content!.Reduction!.Lines.All(said.Contains) != false)
            {
                OfRetainedLineId = RetainedLineOf(g.Key, lines, ofRetained),
            };
        });
    }

    /// <summary>
    /// The line of another order that kept a record closed which this one removed, by what the journal says: the record was closed on that line when it was
    /// removed. An order that was not logged from the line, and removed such a record all the same, is taken for one that was: the journal does not tell them
    /// apart, and it is about a record that only a custodian could find.
    /// </summary>
    private static Guid? RetainedLineOf(Guid orderId, IReadOnlyCollection<CourtOrderJournaled> lines, IReadOnlyCollection<CourtOrderJournaled> ofRetained)
    {
        var removedAt = lines.Where(e => !IsOfRetainedLine(e) && CourtOrders.TakesAway(e.Entry!.Disposition))
            .ToLookup(e => e.Content!.RecordId, e => e.Entry!.WrittenAtUtc);
        return ofRetained.Where(kept => kept.Entry!.Disposition == CourtOrders.Seal && kept.Entry.OrderId != orderId
                && removedAt[kept.Content!.RecordId].Any(at => kept.Entry.WrittenAtUtc < at && !ofRetained.Any(end =>
                    end.Entry!.Disposition == CourtOrderJournalEntry.Lifted && end.Entry.LineId == kept.Entry.LineId
                    && end.Entry.WrittenAtUtc > kept.Entry.WrittenAtUtc && end.Entry.WrittenAtUtc < at)))
            .OrderBy(kept => kept.Entry!.WrittenAtUtc).ThenBy(kept => kept.Id).FirstOrDefault()?.Entry!.LineId;
    }

    /// <summary>
    /// Ends the lines of the agency's other orders about records that went, as the removal did (B11 (4)), and names the journal's entry on an order that is
    /// reduced with them. The caller saves.
    /// </summary>
    private static async Task<IReadOnlyList<CourtOrder>> EndOthersAsync(
        AppDbContext db, CourtOrderSubject removedBy, IReadOnlyCollection<CourtOrderGoneRecord> gone, IReadOnlyDictionary<Guid, EndedOrder> endings,
        CancellationToken cancellationToken)
    {
        var changed = await CourtOrderRecordsRemoved.EndAsync(db, removedBy.AgencyId, removedBy.OrderId, gone, byUserId: null, DateTime.UtcNow, cancellationToken,
            endings.Where(e => e.Value.Said is not null).ToDictionary(e => e.Key, e => e.Value.Said!.KeptCourtReference));
        foreach (var order in changed.Where(o => o is { IsReduced: true, ReductionJournalEntryId: null }))
            if (endings.GetValueOrDefault(order.Id) is { Note: { } note, Said.Status: { } status } && status == order.Status)
                order.EndedAsJournaled(EndOf(note));
        return changed;
    }

    /// <summary>
    /// Ends every line that is still in force about a record which the journal says another order removed, and which is not there: of an order that the check has
    /// just written again among them, or one the backup had from before the removal while the record was gone already.
    /// </summary>
    /// <param name="removals">The entries of what orders removed that can be relied on.</param>
    /// <param name="sealedRecords">The records the journal says were sealed: whether one was, when it went, can no longer be asked.</param>
    /// <returns>The orders that were put right, and how many are not as they should be.</returns>
    private async Task<(HashSet<Guid> Set, int Unresolved)> EndLinesOfRemovedAsync(
        IEnumerable<CourtOrderJournaled> removals, IReadOnlySet<Guid> sealedRecords, IReadOnlyDictionary<Guid, EndedOrder> endings, bool apply,
        CancellationToken cancellationToken)
    {
        var (set, unresolved) = (new HashSet<Guid>(), 0);
        foreach (var agency in removals.GroupBy(e => (e.Entry!.JurisdictionId, e.Entry.AgencyId)))
        {
            var removed = agency.SelectMany(e => e.Content!.Rows.Where(t => CourtOrderRemoval.SubjectTables.Contains(t.Key))
                .SelectMany(t => t.Value.Select(id => (e.Entry!.OrderId, Table: t.Key, Id: Guid.Parse(id))))).Distinct().ToList();
            var named = await StillNamedAsync(agency.Key.AgencyId, removed.Select(r => r.Id).Distinct().ToList(), cancellationToken);
            foreach (var order in removed.Where(r => named.Contains(r.Id)).GroupBy(r => r.OrderId))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(agency.Key.JurisdictionId);
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                    var types = order.Select(r => (CourtOrderRemoval.TypeOf(r.Table), r.Id)).ToList();
                    var there = await CourtOrderMarking.HoldAsync(db, new CourtOrderTables(db), types, cancellationToken, onlyLook: true);
                    // Another line can have taken the same record, and a removal that something stands in the way of has left it: then it is still named rightly.
                    var changed = await EndOthersAsync(db, new CourtOrderSubject(order.Key, agency.Key.JurisdictionId, agency.Key.AgencyId, [], [], Again: true),
                        types.Where(r => !there.ContainsKey(r.Id)).Select(r => new CourtOrderGoneRecord(r.Item1, r.Id, WasRestricted: true, sealedRecords.Contains(r.Id))).ToList(),
                        endings, cancellationToken);
                    if (changed.Count == 0)
                        continue;
                    if (!apply)
                    {
                        unresolved += changed.Count;
                        continue;
                    }
                    await db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    set.UnionWith(changed.Select(o => o.Id));
                    logger.LogWarning(
                        "{Count} court orders still named records that court order {OrderId} removed, as after a restored backup. They name them no more.", changed.Count, order.Key);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    unresolved++;
                    logger.LogError(exception,
                        "What other court orders say of the records that court order {OrderId} removed could not be ended again. The next check tries again.", order.Key);
                }
            }
        }
        return (set, unresolved);
    }

    /// <summary>
    /// Which of these records a line in force, or a decision to leave one alone, still names in the agency's register. Not the line of an order that took somebody
    /// out of its record, nor of one that is open: a person takes that off. Asked of all at once: nearly always there is none.
    /// </summary>
    private async Task<HashSet<Guid>> StillNamedAsync(Guid agencyId, IReadOnlyCollection<Guid> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0)
            return [];
        await using var scope = scopes.CreateAsyncScope();
        var orders = scope.ServiceProvider.GetRequiredService<AppDbContext>().CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => o.AgencyId == agencyId);
        var lines = await orders.SelectMany(o => o.ScopeLines.Where(l => records.Contains(l.RecordId) && l.EndedAs != CourtOrders.EndedAsRemoved),
            (o, l) => new { l.RecordId, l.Disposition, l.PersonGone, o.Status, IsCarriedOut = o.CarriedOutAtUtc != null }).ToListAsync(cancellationToken);
        var people = await orders.SelectMany(o => o.ScopeLines.Where(l => l.PersonNameId != null && records.Contains(l.PersonNameId.Value)),
            (o, l) => new { NameId = l.PersonNameId!.Value, l.Disposition, o.Status, IsCarriedOut = o.CarriedOutAtUtc != null }).ToListAsync(cancellationToken);
        var aside = await orders.Where(o => o.CarriedOutAtUtc != null || (o.RemovalAwaitedSinceUtc == null && !o.ScopeLines.Any(l => l.JournalEntryId != null)))
            .SelectMany(o => o.SetAsides.Where(a => records.Contains(a.RecordId)), (_, a) => a.RecordId).ToListAsync(cancellationToken);
        return lines.Where(l => l.IsCarriedOut ? !CourtOrders.TakesAway(l.Disposition) : CourtOrders.FinalOutcomes.Contains(l.Status) && l.PersonGone != CourtOrders.PersonIsOut)
            .Select(l => l.RecordId).Concat(aside)
            .Concat(people.Where(l => l.IsCarriedOut ? !CourtOrders.TakesAway(l.Disposition) : CourtOrders.FinalOutcomes.Contains(l.Status)).Select(l => l.NameId)).ToHashSet();
    }

    /// <summary>Holds every order that the journal says ended against the register.</summary>
    /// <param name="back">The orders of which something is back that could not be removed again: it is counted already, and the order waits.</param>
    /// <param name="removedRecords">The records the journal says orders removed: one of them that is there is back.</param>
    /// <param name="sealedRecords">As for <see cref="EndLinesOfRemovedAsync"/>.</param>
    /// <returns>The orders that ended again, and how many are not as they should be.</returns>
    private async Task<(HashSet<Guid> Set, int Unresolved)> SetEndingsAsync(
        IReadOnlyCollection<EndedOrder> endings, IReadOnlySet<Guid> back, IReadOnlySet<Guid> removedRecords, IReadOnlySet<Guid> sealedRecords, bool apply,
        CancellationToken cancellationToken)
    {
        if (endings.Count == 0)
            return ([], 0);
        var ids = endings.Select(e => e.Of.OrderId).ToList();
        HashSet<Guid> reduced;
        await using (var scope = scopes.CreateAsyncScope())
            reduced = await scope.ServiceProvider.GetRequiredService<AppDbContext>().CourtOrders.IgnoreQueryFilters().AsNoTracking()
                .Where(o => ids.Contains(o.Id) && o.IsReduced).Select(o => o.Id).ToHashSetAsync(cancellationToken);
        var (set, unresolved) = (new HashSet<Guid>(), 0);
        foreach (var ending in endings.Where(e => !reduced.Contains(e.Of.OrderId) && !back.Contains(e.Of.OrderId)).OrderBy(e => e.Of.WrittenAtUtc))
        {
            try
            {
                var (isSet, isLeft) = await SetEndingAsync(ending, removedRecords, sealedRecords, apply, cancellationToken);
                if (isSet)
                    set.Add(ending.Of.OrderId);
                unresolved += isLeft ? 1 : 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                unresolved++;
                logger.LogError(exception, "Court order {OrderId}, which had ended, could not be ended again. The next check tries again.", ending.Of.OrderId);
            }
        }
        return (set, unresolved);
    }

    /// <summary>One order that the register does not have as ended: it ends again, or is written again as it had ended, in one transaction.</summary>
    /// <returns>Whether that was done, and whether something is not as it should be.</returns>
    private async Task<(bool Set, bool Left)> SetEndingAsync(
        EndedOrder ended, IReadOnlySet<Guid> removedRecords, IReadOnlySet<Guid> sealedRecords, bool apply, CancellationToken cancellationToken)
    {
        var of = ended.Of;
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Not held: whoever changes the order at this moment has done so before this save, or it fails and the next check looks again.
        var order = await db.CourtOrders.FirstOrDefaultAsync(o => o.Id == of.OrderId && o.AgencyId == of.AgencyId, cancellationToken);
        var isVerified = ended.Said?.Status == CourtOrders.Verified;
        // By the journal's entries alone a line is written, and never by a part of them.
        var fromJournal = isVerified && order is not { CarriedOutAtUtc: not null };
        var (code, left) = ended.Note is null
                ? ("ending-in-doubt", " The entry that says so cannot be relied on: somebody has to look whether it ended.")
            : (fromJournal || order is null) && !ended.IsWhole
                ? ("ending-not-repeated", " It could not be ended again: another entry of the journal cannot be relied on, or is missing.")
            : (string.Empty, string.Empty);
        if (left.Length > 0)
            return (false, await SayLeftAsync());

        var files = await db.CourtOrderPendingFiles.IgnoreQueryFilters().AnyAsync(f => f.OrderId == of.OrderId, cancellationToken);
        var tables = new CourtOrderTables(db);
        // Where the register does not have the order, its records are those the journal names.
        var records = order?.ScopeLines.Select(l => (l.RecordType, l.RecordId)).ToList() ?? ended.Lines.Select(e => (e.Content!.RecordType, e.Content.RecordId)).ToList();
        var there = await CourtOrderMarking.HoldAsync(db, tables, records, cancellationToken, onlyLook: true);
        // An order that marked its records, or let somebody see them, ended because each of them was removed.
        var isMarked = order is { Effect: CourtOrders.Restrict or CourtOrders.Seal or CourtOrders.Inspect };
        // One that let somebody see records, or that exempted every record it had, has no entry of its lines: nothing before this carries it out again. A record of
        // its own that is there was taken off before it ended, but for one that an order removed and that could not be removed again yet.
        var isLeftOut = ended.Lines.Count == 0 && order?.ScopeLines.Any(l => there.ContainsKey(l.RecordId) && removedRecords.Contains(l.RecordId)) != true;
        // One of those that the register does not have, with a record that is back, is first written again as it was in force: written as ended it would hold the
        // record's mark or seal no more, and nothing would put that on again.
        var waits = files || order is { IsFinishedBySystem: true }
            || (order is null && !ended.Removes && there.Count > 0)
            || (isVerified && isMarked && (order!.CarriedOutAtUtc is null ? !isLeftOut
                // One that let somebody see records also ended once its person was on none of them (PR 10c).
                : order.ScopeLines.Any(l => !l.IsEndedAsRemoved && !(order.IsInspection && l.IsPersonOut))));
        if (waits)
        {
            if (apply)
                logger.LogWarning(
                    "Court order {OrderId} had ended, and the register has it from before, as after a restored backup. It ends again once its records, and those of "
                    + "the order that removed them, are as they were left. The next check tries again.", of.OrderId);
            return (false, true);
        }
        if (!apply)
            return (false, true);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.UtcNow, scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(of.AgencyId)));
        var entries = ended.Lines.ToList();
        // An order the backup does not have can have been entered again from the paper, as another: that one's line says what became of a record kept closed.
        if (order is null)
            entries = entries.Except(await KeptByALaterOrderAsync(db, entries.Where(IsOfRetainedLine).ToList(), cancellationToken)).ToList();
        // Whether everyone could open a record that is gone can no longer be asked, and nobody is told of one who could not.
        var lines = entries.Select(e => new CourtOrderMarkedLine(e.Entry!.LineId, e.Content!.RecordType, e.Content.RecordId, null,
            new CourtOrderLineRemoval(e.Id, WasRestricted: true, WasSealed: sealedRecords.Contains(e.Content.RecordId)),
            IsOfRetainedLine(e) ? CourtOrders.Retain : e.Entry.Disposition)).ToList();
        var said = ended.Said!;
        var end = EndOf(ended.Note!);
        var (isNew, wasCarriedOut, keptNumber) = (order is null, order is null or { CarriedOutAtUtc: not null }, true);
        if (order is null)
            (order, keptNumber) = await CourtOrderRepeat.WriteEndedAgainAsync(db, (of.OrderId, of.JurisdictionId, of.AgencyId), (said.Year, said.Number),
                CourtOrderKinds.FindAny(said.KindCode)!, lines, ended.CarriedOutAtUtc, end, today, cancellationToken, ended.OfRetainedLineId);
        else
        {
            if (fromJournal)
                order.CarryOutAsJournaled(lines, records.Where(r => !there.ContainsKey(r.RecordId))
                    .Select(r => new CourtOrderGoneRecord(r.RecordType, r.RecordId, WasRestricted: true, sealedRecords.Contains(r.RecordId))).ToList(),
                    ended.CarriedOutAtUtc!.Value, today, DateTime.UtcNow);
            await CourtOrderRepeat.EndAgainAsync(db, order, end, said.KeptCourtReference, cancellationToken);
        }

        db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredOrderEnded, of.OrderId, of.JurisdictionId, of.AgencyId,
            "An order that had ended was not so in the register, as after a restored backup. It has ended again, and the register keeps nothing of whom it was about."
            + (isNew ? " The register did not have it: it was written again with its number, its kind and the records the journal names." : string.Empty)
            + (isVerified && !wasCarriedOut ? " The register had it as not carried out." : string.Empty)
            + (keptNumber ? string.Empty : " Its number was given to another order since, so it has a new one."),
            new
            {
                lines = order.ScopeLines.Count, letters = order.Letters.Count, writtenAgain = isNew, wasCarriedOut,
                foundNoRecords = said.Status == CourtOrders.NoRecords, leftToDo = string.Empty,
            }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogWarning(
            "Court order {OrderId} had ended, and was not so in the register, as after a restored backup. It has ended again, and the register keeps nothing of whom it "
            + "was about. The register had it: {HadIt}.", of.OrderId, !isNew);
        await AlertAsync(of.JurisdictionId,
            "An order that had ended was in the register as before, or not at all. It has ended again, and the register keeps nothing of whom it was about.", cancellationToken);
        return (true, false);

        // What is left for somebody: said once for each order, and again only when it is something else (as for an order that seals).
        async Task<bool> SayLeftAsync()
        {
            var saidSo = $"\"leftToDo\":\"{code}\"";
            if (!apply || await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                    .AnyAsync(a => a.EventType == Writer && a.ActionType == IntegrityActions.RestoredOrderEnded && a.AggregateId == of.OrderId && a.Payload.Contains(saidSo), cancellationToken))
                return true;
            db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredOrderEnded, of.OrderId, of.JurisdictionId, of.AgencyId,
                (order is null ? "The journal says that an order ended that the register does not have." : "The journal says that an order ended, and the register does not.") + left,
                new { writtenAgain = false, leftToDo = code }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogError("Court order {OrderId}, which the journal says ended, needs somebody (runbook, \"After a restore\").{Left}", of.OrderId, left);
            await AlertAsync(of.JurisdictionId, "The journal says that an order ended, and that could not be done again. The audit entry says what is left to do.", cancellationToken);
            return true;
        }
    }
}
