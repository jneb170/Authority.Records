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
/// The part of the check that is about a record retained and closed inside an order to destroy (roadmap 1.20 PR 7b-3, D16, B3, B6). The order removed its
/// other records, and those are removed again by their own entries. This one was sealed and is there: a restored backup can have it without its seal, open
/// to everybody who could open it before. The check seals it again from the journal, and never takes a seal off: where the journal says that the line
/// ended since and the backup has it in force, the record stays closed, the line says that its end is to be done again, somebody is told once, and a
/// custodian of records ends it by the paper.
/// </summary>
public sealed partial class CourtOrderRestoreCheck
{
    /// <summary>What the journal says of the records one order to destroy keeps closed, by the entries that can be relied on.</summary>
    /// <param name="Lines">The latest entry of each line that sealed its record.</param>
    /// <param name="Ends">By line, the entry that says the line ended since; none for a line the journal has in force.</param>
    /// <param name="IsWhole">Every such entry of the order can be relied on. Otherwise its records are sealed by what there is, and nothing is written on the order.</param>
    /// <param name="IsEndInDoubt">An entry says that a line ended, and cannot be relied on: somebody has to look whether it did.</param>
    private sealed record RetainedOrder(
        CourtOrderJournalEntry Of, IReadOnlyList<CourtOrderJournaled> Lines, IReadOnlyDictionary<Guid, CourtOrderJournaled> Ends, bool IsWhole, bool IsEndInDoubt);

    private static List<RetainedOrder> RetainedOrders(
        IReadOnlyList<CourtOrderJournaled> retained, IReadOnlyCollection<CourtOrderJournaled> inDoubt, Func<IEnumerable<CourtOrderJournaled>, bool> canRepeat)
    {
        var doubted = inDoubt.Select(e => e.Id).ToHashSet();
        // The end of a line is written under the line's id, the lift of an order under the order's.
        var doubtedEnds = inDoubt.SelectMany(e => e.Copies).Where(c => c.Disposition == CourtOrderJournalEntry.Lifted && c.LineId != c.OrderId)
            .Select(c => c.OrderId).ToHashSet();
        var orders = new List<RetainedOrder>();
        foreach (var group in retained.GroupBy(e => e.Entry!.OrderId).Select(g => g.OrderBy(e => e.Entry!.WrittenAtUtc).ToList()))
        {
            var sound = group.Where(e => !doubted.Contains(e.Id)).ToList();
            var lines = sound.Where(e => e.Entry!.Disposition == CourtOrders.Seal).GroupBy(e => e.Entry!.LineId).Select(g => g.Last()).ToList();
            // An order carried out again by hand, after a restore to before it, keeps the record closed again: an end from before that says nothing of it.
            var ends = lines.Select(l => sound.LastOrDefault(e => e.Entry!.Disposition == CourtOrderJournalEntry.Lifted && e.Entry.LineId == l.Entry!.LineId
                                                                  && l.Entry.WrittenAtUtc <= e.Entry.WrittenAtUtc))
                .Where(e => e is not null).ToDictionary(e => e!.Entry!.LineId, e => e!);
            if (lines.Count > 0)
                orders.Add(new RetainedOrder(sound[0].Entry!, lines, ends, canRepeat(group), doubtedEnds.Contains(sound[0].Entry!.OrderId)));
        }
        return orders.OrderBy(o => o.Of.WrittenAtUtc).ToList();
    }

    /// <summary>
    /// Of entries of records retained and closed, whose order the register does not have, those whose record another order to destroy of the agency keeps closed,
    /// or kept closed until its line ended, and which was logged after the entry was written. Whatever is in the register from after the entry was put there
    /// after the restore, since a backup from after it would have the entry's order: it is that order, typed again from the paper under a new id. Its
    /// line says what became of the record, and the entry nothing more.
    /// </summary>
    private static async Task<List<CourtOrderJournaled>> KeptByALaterOrderAsync(
        AppDbContext db, IReadOnlyCollection<CourtOrderJournaled> entries, CancellationToken cancellationToken)
    {
        var records = entries.SelectMany(e => e.Records(CourtOrderRemoval.SubjectTables)).Select(r => r.Id).Distinct().ToList();
        var later = await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => o.Effect == CourtOrders.Remove && o.CarriedOutAtUtc != null)
            .SelectMany(o => o.ScopeLines, (o, l) => new { o.Id, o.JurisdictionId, o.AgencyId, o.LoggedAtUtc, l.RecordId, l.Disposition, l.RetainClosed, l.DoneAtUtc })
            .Where(l => records.Contains(l.RecordId) && l.Disposition == CourtOrders.Retain && l.RetainClosed == true && l.DoneAtUtc != null)
            .ToListAsync(cancellationToken);
        return entries.Where(e => e.Copies.Count > 0 && e.Copies[0] is var of && e.Records(CourtOrderRemoval.SubjectTables).Select(r => r.Id).ToList() is { Count: > 0 } named
            && named.TrueForAll(id => later.Any(l => l.RecordId == id && l.Id != of.OrderId && l.JurisdictionId == of.JurisdictionId && l.AgencyId == of.AgencyId
                                                     && l.LoggedAtUtc > of.WrittenAtUtc))).ToList();
    }

    /// <summary>One order: the seals of the records it keeps closed, what they emptied of a name, and what its lines say, in one transaction.</summary>
    /// <returns>Whether something was put right, and whether something is not as it should be.</returns>
    private async Task<(bool Set, bool Left)> SetRetainedLinesAsync(RetainedOrder marked, bool apply, CancellationToken cancellationToken)
    {
        var of = marked.Of;
        // As for an order that seals: no seal is put on beside a rebuild of the read models (B15 h).
        using var noRebuild = apply ? CourtOrderRepeat.TryHoldRebuilds(of.JurisdictionId) : null;
        if (apply && noRebuild is null)
            throw new InvalidOperationException("The read models are being rebuilt, and no seal is put on beside that.");
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var tables = new CourtOrderTables(db);
        var all = marked.Lines.Select(e => new CourtOrderSubjectLine(e.Entry!.LineId, e.Content!.RecordType, e.Content.RecordId, CourtOrders.Seal, null)).ToList();
        var owners = await CourtOrderMarking.HoldAsync(db, tables, all.Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken, onlyLook: !apply);

        // Read once the records are held: whoever ends a line at this moment has done so, or waits.
        var order = await db.CourtOrders.FirstOrDefaultAsync(o => o.Id == of.OrderId && o.AgencyId == of.AgencyId, cancellationToken);
        // The register and the records are of one backup: where it says that a line ended, a custodian did that, and the seal is off by it.
        var ended = order?.ScopeLines.Where(l => l.EndedAtUtc is not null).Select(l => l.Id).ToHashSet() ?? [];
        // An order the backup does not have was entered again from the paper since, as another: its own line keeps the record closed, or ended.
        if (order is null)
            ended.UnionWith((await KeptByALaterOrderAsync(db, marked.Lines, cancellationToken)).Select(e => e.Entry!.LineId));
        var lines = all.Where(l => !ended.Contains(l.Id)).ToList();
        var there = lines.Where(l => owners.TryGetValue(l.RecordId, out var owner) && owner == (of.JurisdictionId, of.AgencyId)).ToList();
        if (lines.Count(l => owners.ContainsKey(l.RecordId)) - there.Count is > 0 and var others)
            logger.LogError(
                "The journal's entries of court order {OrderId} name {Count} records of another agency, which are left as they are. Somebody has to "
                + "look at them (runbook, \"After a restore\").", of.OrderId, others);
        if (there.Count == 0)
            return (false, false);

        var isCarriedOut = order is { CarriedOutAtUtc: not null };
        var restricted = await CourtOrderRemoval.RestrictedAsync(db, tables, there, cancellationToken);
        // Whether or not the journal says that the line ended since (B6).
        var added = (await CourtOrderMarking.PutOnAsync(
            db, there.Select(l => (l.RecordType, l.RecordId)), of.JurisdictionId, of.AgencyId, cancellationToken, RecordRestrictions.Sealed)).Added;
        // The lines of an order that the system carried out again, by the entries of what it removed: such a line has no entry yet, and is written as
        // the journal has it. Nothing is written by a part of what the journal says.
        var toWrite = !marked.IsWhole || !isCarriedOut
            ? []
            : marked.Lines.Where(e => there.Any(l => l.Id == e.Entry!.LineId)
                                      && order!.ScopeLines.Any(l => l.Id == e.Entry!.LineId && l.KeepsClosed && l.JournalEntryId != e.Id)).ToList();
        // The fields of a name that the journal says each line emptied: emptied again only with the line written, which keeps what they hold.
        var emptied = toWrite.SelectMany(e => EmptiedBy(e, tables)).Distinct().ToList();
        // Those that no line of the register says, and that cannot be written now. What their seal had emptied of a name is there for everybody to read.
        var notWritten = marked.Lines.Where(e => there.Any(l => l.Id == e.Entry!.LineId) && !toWrite.Contains(e)
                                                 && !(isCarriedOut && order!.ScopeLines.Any(l => l.Id == e.Entry!.LineId && l.JournalEntryId == e.Id))).ToList();
        var toRepeat = !isCarriedOut
            ? []
            : marked.Ends.Where(end => there.Any(l => l.Id == end.Key)
                                       && order!.ScopeLines.Any(l => l.Id == end.Key && l.KeepsClosed && l.EndJournalEntryId != end.Value.Id)).ToList();

        var isNew = added.Count > 0 || toWrite.Count > 0 || toRepeat.Count > 0;
        // What is left for somebody: said once for each order, and again only when it is something else (as for an order that seals).
        var toDo = new List<(string Code, string Says)>();
        if (order is null)
            toDo.Add(("retained-not-in-register", " The register does not have the order: enter it from the paper. Until then nothing there says why the record is closed."));
        else if (!isCarriedOut)
            toDo.Add(("retained-not-carried-out", " The register has the order as not carried out. Until it is carried out again, nothing there says why the record is closed."));
        else if (notWritten.Count > 0)
            toDo.Add(("retained-not-written", " Its line is not written yet: an entry of the journal cannot be relied on."));
        if (notWritten.Exists(e => e.Content!.Emptied.Count > 0))
            toDo.Add(("name-fields", " What it emptied on name records is there again until then."));
        if (marked.Ends.Keys.Any(id => there.Any(l => l.Id == id)))
            toDo.Add(("retained-end-to-repeat", " The journal says that the retention ended since: a custodian of records ends the line again, by the paper."));
        if (marked.IsEndInDoubt)
            toDo.Add(("retained-end-in-doubt", " An entry says that the retention ended and cannot be relied on: somebody has to look."));
        var left = string.Concat(toDo.Select(t => t.Says));
        var leftToDo = string.Join(',', toDo.Select(t => t.Code));
        var saidSo = $"\"leftToDo\":\"{leftToDo}\"";
        var untold = left.Length > 0 && !await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(a => a.EventType == Writer && a.ActionType == IntegrityActions.RestoredSealsSet && a.AggregateId == of.OrderId && a.Payload.Contains(saidSo), cancellationToken);
        if (!apply || (!isNew && !untold))
            return (false, isNew || left.Length > 0);

        var sealer = new CourtOrderSealWriter(db, tables);
        var cleared = new List<(Guid LineId, Guid NameId, string Field, string? Value)>();
        if (added.Count > 0 || emptied.Count > 0)
        {
            // The names on the records sealed now, and those the journal names, are held as when the order was carried out.
            var names = (await CourtOrderRepeat.NamesOnSealedAsync(db, added, cancellationToken)).ToList();
            await tables.SelectAsync(tables["Names"], "Id", names.Concat(emptied.Select(c => c.NameId)).Distinct().ToList(), [], cancellationToken, forUpdate: true);
            cleared = await sealer.ClearNameFieldsAsync(emptied, cancellationToken);
            var shownAgain = await sealer.ShowFieldsAgainAsync(names, sealedNow: added, unsealedNow: new HashSet<Guid>(), cancellationToken);
            // A custodian's lock on a sealed record stands, and anybody else's ends: they could not open it any more (B15 d).
            var custodians = await scope.ServiceProvider.GetRequiredService<IRecordsCustodians>().IdsAsync(of.JurisdictionId, of.AgencyId, cancellationToken);
            var unlocked = await sealer.EndLocksAsync(there.Where(l => added.Contains(l.RecordId)).Select(l => (l.RecordType, l.RecordId)).ToList(), custodians, cancellationToken);
            // Where only past values were closed again, the name itself is as it was.
            var changedNames = cleared.Where(c => c.Value is not null).Select(c => c.NameId).Distinct().ToList();
            var changed = changedNames.Concat(shownAgain.Select(n => n.NameId)).Distinct().ToList();
            await sealer.EndNameLocksAsync(changed, cancellationToken);
            await CourtOrderRepeat.ResyncAsync(db, of.JurisdictionId, of.AgencyId, CourtOrderSurvivors.None with
            {
                Names = changed,
                NamesThatLostADetail = changedNames.Concat(shownAgain.Where(n => n.IsMatchedOn).Select(n => n.NameId)).Distinct().ToList(),
                Incidents = unlocked.Where(r => r.RecordType == CourtOrders.IncidentRecord).Select(r => r.RecordId).ToList(),
                Arrests = unlocked.Where(r => r.RecordType == CourtOrders.ArrestRecord).Select(r => r.RecordId).ToList(),
                Citations = unlocked.Where(r => r.RecordType == CourtOrders.CitationRecord).Select(r => r.RecordId).ToList(),
            }, cancellationToken);
        }

        foreach (var entry in toWrite)
        {
            var lineId = entry.Entry!.LineId;
            order!.NoteRetainedLineSealedAgain(lineId, new CourtOrderLineRemoval(entry.Id, restricted.Contains(lineId), WasSealed: true,
                cleared.Where(c => c.LineId == lineId).Select(c => new CourtOrderClearedNameField(c.NameId, c.Field, c.Value)).ToList()));
            var line = there.First(l => l.Id == lineId);
            if (CourtOrderMarking.HasMark(line.RecordType))
                db.CourtOrderStoreCounts.Add(new CourtOrderStoreCount(of.OrderId, lineId, CourtOrderStoreRules.RestrictionMarks, 1, 1));
            if (cleared.Count(c => c.LineId == lineId) is > 0 and var fields)
                db.CourtOrderStoreCounts.Add(new CourtOrderStoreCount(of.OrderId, lineId, "Names", fields, fields));
        }
        // The line says for itself that its end is to be done again: a custodian finds it in their queue.
        foreach (var end in toRepeat)
            order!.NoteRetainedLineEndToRepeat(end.Key, end.Value.Id);

        db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredSealsSet, of.OrderId, of.JurisdictionId, of.AgencyId,
            (isNew
                ? "A record that an order to destroy keeps closed was not as the order had left it, as after a restored backup."
                : "An order that keeps a record closed could not be held against all that the journal says of it.")
            + (added.Count > 0 ? " Its records are sealed again." : string.Empty)
            + (cleared.Count > 0 ? " What it had emptied on name records is emptied again." : string.Empty)
            + (toWrite.Count > 0 ? " Its line is written as the journal has it." : string.Empty)
            + left,
            new
            {
                lines = lines.Count, sealedAgain = added.Count, fieldsEmptied = cleared.Count, linesWritten = toWrite.Count,
                endsToRepeat = toRepeat.Count, orderStands = isCarriedOut, leftToDo,
            }));
        // Through the context: what stands beside each record is worked out again in the save that seals it (RecordRestrictionStamper).
        await db.SaveChangesAsync(cancellationToken);
        if (added.Count + cleared.Count > 0)
            await CourtOrderAfterCommit.GoneNowAsync(db, of.OrderId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (isNew)
            logger.LogWarning(
                "Court order {OrderId}, which keeps a record closed, was not as it had been carried out, as after a restored backup. {Added} records were sealed "
                + "again, and the order is in the register as carried out: {OrderStands}.", of.OrderId, added.Count, isCarriedOut);
        if (left.Length > 0)
            logger.LogError("Court order {OrderId}, which keeps a record closed, needs somebody (runbook, \"After a restore\").{Left}", of.OrderId, left);
        await AlertAsync(of.JurisdictionId,
            isNew
                ? "A record that an order keeps closed was not as the order had left it, and was put right as far as it can be. The audit entry says what is left to do."
                : "An order that keeps a record closed could not be held against all that the journal says of it. The audit entry says what is left to do.",
            cancellationToken);
        return (isNew, left.Length > 0);
    }
}
