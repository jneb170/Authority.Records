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
/// The part of the check that is about orders that seal (roadmap 1.20 PR 7b-2, D18, D29, B6). Such an order took nothing, so nothing comes back. A
/// restored backup is without the seal instead, and the record is open to everybody who could open it before. The check puts the seal on again from the
/// journal, whether the backup has the order in force or is from before it was carried out. It never takes a seal off, and never leaves one off because
/// the journal says that the order was lifted since: the records are sealed, the order says that its lift is to be done again, somebody is told once, and a
/// custodian of records lifts it by the paper.
/// </summary>
public sealed partial class CourtOrderRestoreCheck
{
    /// <summary>What the journal says of one order that sealed its records, by the entries that can be relied on.</summary>
    /// <param name="Lines">The latest entry of each line, and of each record; none where only a lift is known of the order, or is said of it.</param>
    /// <param name="Lift">The entry that says the order was lifted since; null while the journal has it in force.</param>
    /// <param name="IsWhole">
    /// Every entry of the order can be relied on. Otherwise its records are sealed by what there is, which opens nothing; and nothing is written on the
    /// order, and no field of a name emptied, by a part of what was done.
    /// </param>
    /// <param name="IsLiftInDoubt">An entry says that the order was lifted, and cannot be relied on: somebody has to look whether it was.</param>
    private sealed record SealedOrder(
        CourtOrderJournalEntry Of, IReadOnlyList<CourtOrderJournaled> Lines, CourtOrderJournaled? Lift, bool IsWhole, bool IsLiftInDoubt)
    {
        public DateTime CarriedOutAtUtc => (Lines.Count > 0 ? Lines : [Lift!]).Max(e => e.CompletedAtUtc ?? e.Entry!.WrittenAtUtc);
    }

    /// <summary>Holds every order that sealed against the register and its records.</summary>
    /// <param name="seals">The entries of lines that sealed, and of lifts of orders that sealed, that this version understands.</param>
    /// <param name="inDoubt">Every entry that was carried out and cannot be relied on, those included that this version does not understand.</param>
    /// <param name="sealing">The orders that seal, by what the journal says.</param>
    /// <param name="wentAt">When each record that an order removed first went (<see cref="WentSealed"/>).</param>
    /// <returns>How many orders were put right, how many lines are not as they should be, and of these the entries whose records are to be hidden.</returns>
    private async Task<(int Set, int Unresolved, List<CourtOrderJournaled> Failed)> SetSealsAsync(
        IReadOnlyList<CourtOrderJournaled> seals, IReadOnlyCollection<CourtOrderJournaled> inDoubt, IReadOnlySet<Guid> sealing,
        IReadOnlyDictionary<Guid, DateTime> wentAt, Func<IEnumerable<CourtOrderJournaled>, bool> canRepeat, bool apply, CancellationToken cancellationToken)
    {
        var (set, unresolved, failed) = (0, 0, new List<CourtOrderJournaled>());
        var orders = new List<SealedOrder>();
        var doubted = inDoubt.Select(e => e.Id).ToHashSet();
        var doubtedLifts = inDoubt.SelectMany(e => e.Copies).Where(c => c.Disposition == CourtOrderJournalEntry.Lifted).Select(c => c.OrderId).ToHashSet();
        // The records an order to destroy keeps closed are held by themselves (PR 7b-3): such an order is not lifted, its lines end one by one.
        var retained = seals.Where(IsOfRetainedLine).ToList();
        foreach (var group in seals.Except(retained).GroupBy(e => e.Entry!.OrderId).Select(g => g.OrderBy(e => e.Entry!.WrittenAtUtc).ToList()))
        {
            var sound = group.Where(e => !doubted.Contains(e.Id)).ToList();
            // One order can have been carried out twice, with a restore between: its line was taken off since and the record put on again, as another.
            var lines = sound.Where(e => e.Entry!.Disposition == CourtOrders.Seal).GroupBy(e => e.Entry!.LineId).Select(g => g.Last())
                .GroupBy(e => (e.Content!.RecordType, e.Content.RecordId)).Select(g => g.MaxBy(e => e.Entry!.WrittenAtUtc)!).ToList();
            // An order carried out again by hand, after a restore to before it, is in force again.
            var lift = sound.LastOrDefault(e => e.Entry!.Disposition == CourtOrderJournalEntry.Lifted
                                                && lines.TrueForAll(l => l.Entry!.WrittenAtUtc <= e.Entry.WrittenAtUtc));
            if (lines.Count > 0 || lift is not null)
                orders.Add(new SealedOrder(sound[0].Entry!, lines, lift, canRepeat(group), doubtedLifts.Contains(sound[0].Entry!.OrderId)));
        }
        // An order of which nothing can be relied on, and which somebody says was lifted: no line of it can say so.
        var held = orders.Select(o => o.Of.OrderId).ToHashSet();
        orders.AddRange(inDoubt.SelectMany(e => e.Copies).Where(c => c.Disposition == CourtOrderJournalEntry.Lifted && !held.Contains(c.OrderId) && sealing.Contains(c.OrderId))
            .DistinctBy(c => c.OrderId).Select(c => new SealedOrder(c, [], null, IsWhole: false, IsLiftInDoubt: true)));
        foreach (var order in orders.OrderBy(o => o.Of.WrittenAtUtc))
        {
            try
            {
                // Looked at first, with nothing held: nearly always nothing is missing, and nobody waits for the check.
                var (isSet, isLeft) = await SetSealsAsync(order, wentAt, apply: false, cancellationToken);
                if (apply && isLeft)
                    (isSet, isLeft) = await SetSealsAsync(order, wentAt, apply: true, cancellationToken);
                set += isSet ? 1 : 0;
                unresolved += isLeft ? Math.Max(order.Lines.Count, 1) : 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                unresolved += Math.Max(order.Lines.Count, 1);
                logger.LogError(exception,
                    "Court order {OrderId}, which seals records, could not be held against its journal, or put right. The next check tries again.", order.Of.OrderId);
                // Lifted or not by the journal: a record without its seal is hidden until the seal is on again (B6).
                if (apply)
                {
                    var accounted = await AccountedForAsync(order.Lines, cancellationToken);
                    failed.AddRange(order.Lines.Where(l => !accounted.Contains(l.Id)));
                }
            }
        }
        foreach (var order in RetainedOrders(retained, inDoubt, canRepeat))
        {
            try
            {
                var (isSet, isLeft) = await SetRetainedLinesAsync(order, apply: false, cancellationToken);
                if (apply && isLeft)
                    (isSet, isLeft) = await SetRetainedLinesAsync(order, apply: true, cancellationToken);
                set += isSet ? 1 : 0;
                unresolved += isLeft ? Math.Max(order.Lines.Count, 1) : 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                unresolved += Math.Max(order.Lines.Count, 1);
                logger.LogError(exception,
                    "Court order {OrderId}, which keeps a record closed, could not be held against its journal, or put right. The next check tries again.", order.Of.OrderId);
                // Ended or not by the journal: a record without its seal is hidden until the seal is on again (B6).
                if (apply)
                {
                    var accounted = await AccountedForAsync(order.Lines, cancellationToken);
                    failed.AddRange(order.Lines.Where(l => !accounted.Contains(l.Id)));
                }
            }
        }
        return (set, unresolved, failed);
    }

    /// <summary>One order: its seals, what they emptied of a name, and its place in the register, in one transaction.</summary>
    /// <returns>Whether something was put right, and whether something is not as it should be.</returns>
    private async Task<(bool Set, bool Left)> SetSealsAsync(
        SealedOrder marked, IReadOnlyDictionary<Guid, DateTime> wentAt, bool apply, CancellationToken cancellationToken)
    {
        var of = marked.Of;
        // A rebuild of the read models would write back what it read of a record before its seal (B15 h). While one runs nothing is sealed here: the
        // record is hidden instead, and the next check seals it.
        using var noRebuild = apply ? CourtOrderRepeat.TryHoldRebuilds(of.JurisdictionId) : null;
        if (apply && noRebuild is null)
            throw new InvalidOperationException("The read models are being rebuilt, and no seal is put on beside that.");
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var tables = new CourtOrderTables(db);
        var lines = marked.Lines.Select(e => new CourtOrderSubjectLine(e.Entry!.LineId, e.Content!.RecordType, e.Content.RecordId, CourtOrders.Seal, null)).ToList();
        var owners = await CourtOrderMarking.HoldAsync(db, tables, lines.Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken, onlyLook: !apply);
        var there = lines.Where(l => owners.TryGetValue(l.RecordId, out var owner) && owner == (of.JurisdictionId, of.AgencyId)).ToList();
        if (lines.Count(l => owners.ContainsKey(l.RecordId)) - there.Count is > 0 and var others)
            logger.LogError(
                "The journal's entries of court order {OrderId} name {Count} records of another agency, which are left as they are. Somebody has to "
                + "look at them (runbook, \"After a restore\").", of.OrderId, others);

        // Read once the records are held: whoever lifts the order at this moment has done so, or waits.
        var order = await db.CourtOrders.FirstOrDefaultAsync(o => o.Id == of.OrderId && o.AgencyId == of.AgencyId, cancellationToken);
        // The register and the records are of one backup: where it says that the order was lifted, a custodian did that, and the seals are off by it.
        // And an order that another left with no record holds no seal, and has nothing to lift (B11 (4)).
        if (order is { IsLifted: true } or { HasNoRecordLeft: true } || (order is null && there.Count == 0))
            return (false, false);
        var gone = marked.Lines.Where(e => !owners.ContainsKey(e.Content!.RecordId) && WentSealed(e, marked.Lift, wentAt)).ToList();
        // So it will be of one whose records are all gone, once its lines are ended (EndLinesOfRemovedAsync).
        var isLeftWithout = lines.Count > 0 && !lines.Exists(l => owners.ContainsKey(l.RecordId))
                            && order?.ScopeLines.Any(l => l.Disposition == CourtOrders.Exempt && !l.IsEndedAsRemoved) != true;
        if (isLeftWithout)
            marked = marked with { Lift = null, IsLiftInDoubt = false };
        var isCarriedOut = order is { CarriedOutAtUtc: not null };
        // By a lift alone no order is written: which records it sealed is what the lines say.
        var isWhole = marked.IsWhole && (isCarriedOut || lines.Count > 0);
        var stands = isCarriedOut || isWhole;
        var toWrite = isWhole && !isCarriedOut;

        var restricted = await CourtOrderRemoval.RestrictedAsync(db, tables, lines, cancellationToken);
        // Whether or not the journal says that the order was lifted since (B6).
        var added = (await CourtOrderMarking.PutOnAsync(
            db, there.Select(l => (l.RecordType, l.RecordId)), of.JurisdictionId, of.AgencyId, cancellationToken, RecordRestrictions.Sealed)).Added;
        // The fields of a name that the journal says each line emptied: emptied again only with the order written, whose line keeps what they hold. The line of
        // a record that went since gives it up again as it ends (EndLinesOfRemovedAsync).
        var emptied = marked.Lines.Where(e => there.Any(l => l.Id == e.Entry!.LineId)).Concat(gone).SelectMany(e => EmptiedBy(e, tables)).Distinct().ToList();
        var toRepeat = marked.Lift is { } said && stands && order?.Lift?.JournalEntryId != said.Id;

        var isNew = added.Count > 0 || toWrite || toRepeat;
        // What is left for somebody: said once for each order, and again only when it is something else. Which it was is asked of a code in the row's payload: the
        // message is cut to the length of its column. The sentences are short, so that the longest message there can be fits it.
        var toDo = new List<(string Code, string Says)>();
        if (!stands)
            toDo.Add(order is null
                ? ("not-in-register", " The register does not have the order, and it could not be written again: an entry of the journal cannot be relied on.")
                : ("not-carried-out", " The register has the order as not carried out, and that could not be put right: an entry of the journal cannot be relied on."));
        if (!stands && emptied.Count > 0)
            toDo.Add(("name-fields", " What it had emptied on name records is there again until that is done."));
        if (marked.Lift is not null)
            toDo.Add(("lift-to-repeat", " The journal says that it was lifted since: a custodian of records lifts the order again, by the paper."));
        if (marked.IsLiftInDoubt)
            toDo.Add(("lift-in-doubt", " An entry says that it was lifted and cannot be relied on: somebody has to look."));
        var left = string.Concat(toDo.Select(t => t.Says));
        var leftToDo = string.Join(',', toDo.Select(t => t.Code));
        var saidSo = $"\"leftToDo\":\"{leftToDo}\"";
        var untold = left.Length > 0 && !await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(a => a.EventType == Writer && a.ActionType == IntegrityActions.RestoredSealsSet && a.AggregateId == of.OrderId && a.Payload.Contains(saidSo), cancellationToken);
        if (!apply || (!isNew && !untold))
            return (false, isNew || left.Length > 0);

        var sealer = new CourtOrderSealWriter(db, tables);
        var cleared = new List<(Guid LineId, Guid NameId, string Field, string? Value)>();
        var survivors = CourtOrderSurvivors.None;
        if (added.Count > 0 || (toWrite && emptied.Count > 0))
        {
            // The names on the records sealed now, and those the journal names, are held as when the order was carried out.
            var names = (await CourtOrderRepeat.NamesOnSealedAsync(db, added, cancellationToken)).ToList();
            await tables.SelectAsync(
                tables["Names"], "Id", names.Concat(toWrite ? emptied.Select(c => c.NameId) : []).Distinct().ToList(), [], cancellationToken, forUpdate: true);
            if (toWrite)
                cleared = await sealer.ClearNameFieldsAsync(emptied, cancellationToken);
            var shownAgain = await sealer.ShowFieldsAgainAsync(names, sealedNow: added, unsealedNow: new HashSet<Guid>(), cancellationToken);
            // A custodian's lock on a sealed record stands, and anybody else's ends: they could not open it any more (B15 d).
            var custodians = await scope.ServiceProvider.GetRequiredService<IRecordsCustodians>().IdsAsync(of.JurisdictionId, of.AgencyId, cancellationToken);
            var unlocked = await sealer.EndLocksAsync(there.Where(l => added.Contains(l.RecordId)).Select(l => (l.RecordType, l.RecordId)).ToList(), custodians, cancellationToken);
            // Where only past values were closed again, the name itself is as it was.
            var changedNames = cleared.Where(c => c.Value is not null).Select(c => c.NameId).Distinct().ToList();
            var changed = changedNames.Concat(shownAgain.Select(n => n.NameId)).Distinct().ToList();
            await sealer.EndNameLocksAsync(changed, cancellationToken);
            survivors = CourtOrderSurvivors.None with
            {
                Names = changed,
                NamesThatLostADetail = changedNames.Concat(shownAgain.Where(n => n.IsMatchedOn).Select(n => n.NameId)).Distinct().ToList(),
                Incidents = unlocked.Where(r => r.RecordType == CourtOrders.IncidentRecord).Select(r => r.RecordId).ToList(),
                Arrests = unlocked.Where(r => r.RecordType == CourtOrders.ArrestRecord).Select(r => r.RecordId).ToList(),
                Citations = unlocked.Where(r => r.RecordType == CourtOrders.CitationRecord).Select(r => r.RecordId).ToList(),
                FieldContacts = unlocked.Where(r => r.RecordType == CourtOrders.FieldContactRecord).Select(r => r.RecordId).ToList(),
            };
            await CourtOrderRepeat.ResyncAsync(db, of.JurisdictionId, of.AgencyId, survivors, cancellationToken);
        }

        var (written, keptNumber) = (order, true);
        if (toWrite)
        {
            var access = RecordAccess.AllOf(of.AgencyId);
            var zone = scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(of.AgencyId);
            // A record that is gone since went with another order: whether everyone could open it can no longer be asked.
            var absent = lines.Where(l => !owners.ContainsKey(l.RecordId)).Select(l => l.Id).ToHashSet();
            var done = marked.Lines.Select(e => new CourtOrderMarkedLine(e.Entry!.LineId, e.Content!.RecordType, e.Content.RecordId, null,
                new CourtOrderLineRemoval(e.Id, restricted.Contains(e.Entry.LineId) || absent.Contains(e.Entry.LineId), WasSealed: true,
                    cleared.Where(c => c.LineId == e.Entry.LineId).Select(c => new CourtOrderClearedNameField(c.NameId, c.Field, c.Value)).ToList()),
                CourtOrders.Seal)).ToList();
            var counts = there.Where(l => CourtOrderMarking.HasMark(l.RecordType))
                .Select(l => new CourtOrderStoreCount(of.OrderId, l.Id, CourtOrderStoreRules.RestrictionMarks, 1, 1))
                .Concat(cleared.GroupBy(c => c.LineId).Select(g => new CourtOrderStoreCount(of.OrderId, g.Key, "Names", g.Count(), g.Count()))).ToList();
            if (order is not null)
                await CourtOrderRepeat.SealAgainAsync(db, access, order, done, counts, marked.CarriedOutAtUtc, zone, cancellationToken);
            else
            {
                var mark = marked.Lines[0].Content!.Mark!;
                (written, keptNumber) = await CourtOrderRepeat.WriteAgainAsync(db, access, (of.OrderId, of.JurisdictionId, of.AgencyId), (mark.Year, mark.Number),
                    CourtOrderKinds.FindAny(mark.KindCode)!, done, counts, marked.CarriedOutAtUtc, zone, cancellationToken);
            }
        }
        // The order says for itself that its lift is to be done again: a custodian finds it among the open ones.
        if (toRepeat)
            written!.NoteLiftToRepeat(marked.Lift!.Id);

        db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredSealsSet, of.OrderId, of.JurisdictionId, of.AgencyId,
            (isNew
                ? "An order that sealed records was not as it had been carried out, as after a restored backup."
                : "An order that sealed records could not be held against all that the journal says of it.")
            + (added.Count > 0 ? " Its records are sealed again." : string.Empty)
            + (cleared.Count > 0 ? " What it had emptied on name records is emptied again." : string.Empty)
            + (toWrite, order) switch
            {
                (true, null) => " The register did not have it: it was written again with the records it sealed alone. Somebody has to enter the rest from the paper, what it exempted too.",
                (true, _) => " The register had it as not carried out: it is carried out again, and seals the records that the journal says were sealed.",
                _ => string.Empty,
            }
            + left
            + (keptNumber ? string.Empty : " Its number was given to another order since, so it has a new one."),
            new
            {
                lines = lines.Count, sealedAgain = added.Count, fieldsEmptied = cleared.Count, writtenAgain = toWrite && order is null,
                liftToRepeat = marked.Lift is not null && stands, orderStands = stands, leftToDo,
            }));
        // Through the context: what stands beside each record is worked out again in the save that seals it (RecordRestrictionStamper).
        await db.SaveChangesAsync(cancellationToken);
        if (added.Count + cleared.Count > 0)
            await CourtOrderAfterCommit.GoneNowAsync(db, of.OrderId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (isNew)
            logger.LogWarning(
                "Court order {OrderId}, which seals records, was not as it had been carried out, as after a restored backup. {Added} records were sealed again, and "
                + "the order is in the register as it should be: {OrderStands}.", of.OrderId, added.Count, stands);
        if (left.Length > 0)
            logger.LogError("Court order {OrderId}, which seals records, needs somebody (runbook, \"After a restore\").{Left}", of.OrderId, left);
        await AlertAsync(of.JurisdictionId,
            isNew
                ? "An order that seals records was not as it had been carried out, and was put right as far as it can be. The audit entry says what is left to do."
                : "An order that seals records could not be held against all that the journal says of it. The audit entry says what is left to do.",
            cancellationToken);
        return (isNew, left.Length > 0);
    }
}
