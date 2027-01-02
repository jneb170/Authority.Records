using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>A record an order removes, or takes a person out of, by the scope line that names it.</summary>
/// <param name="TakenOut">
/// For a record that stays: the name records of the person taken out of it. Null for a record that is removed.
/// </param>
public sealed record CourtOrderRemovedRecord(Guid LineId, string RecordType, Guid RecordId, IReadOnlyList<Guid>? TakenOut = null)
{
    /// <summary>The records of the lines that take something away, as the order has them.</summary>
    public static List<CourtOrderRemovedRecord> Of(IEnumerable<CourtOrderScopeLine> lines) =>
        lines.Where(l => CourtOrders.TakesAway(l.Disposition))
            .Select(l => new CourtOrderRemovedRecord(l.Id, l.RecordType, l.RecordId,
                !CourtOrders.TakesPersonOut(l.Disposition) ? null : l.PersonNameId is { } person ? [person] : [])).ToList();

    /// <summary>
    /// The records an order seals, read as a removal of the same records would be to find the texts beside them and the person they are about (B8).
    /// </summary>
    /// <remarks>So are the records an order to destroy lets the agency keep closed (D16, PR 7b-3).</remarks>
    public static List<CourtOrderRemovedRecord> OfSealed(IEnumerable<CourtOrderScopeLine> lines) =>
        lines.Where(l => l.Seals).Select(l => new CourtOrderRemovedRecord(l.Id, l.RecordType, l.RecordId)).ToList();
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
    /// <param name="closedLines">Every line whose record the journal says was sealed with the order, retained and closed (PR 7b-3).</param>
    /// <param name="wereSealed">The records the journal says were sealed when it was carried out: the copies stored say which are of one (PR 10d).</param>
    public static async Task<CourtOrderRepeat?> FindAsync(
        IApplicationDbContext db, RecordAccess access, Guid orderId, IReadOnlyDictionary<Guid, string> removedLines, IReadOnlySet<Guid> closedLines, IReadOnlySet<Guid> wereSealed,
        TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        var order = await db.CourtOrders.FirstOrDefaultAsync(o => o.Id == orderId && o.AgencyId == access.AgencyId, cancellationToken);
        if (order is null || !order.WasCarriedOutAs(removedLines, closedLines))
            return null;
        return new CourtOrderRepeat(order, removedLines.Keys.ToList(), await CourtOrderCopies.ReadAsync(
            db, access, order.ScopeLines, zone, cancellationToken, wereSealed));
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
        var scopeVersion = _order.ScopeVersion;
        _order.CarryOutAgain(_removedLines, done.Lines, restricted.Union(gone.Except(counted)).ToHashSet(), carriedOutAtUtc);
        // The backup has what was decided about the texts as well, and the finished order is done with it (PR 5a). But where a text beside a record that is
        // kept closed was left as it is, against the scope the backup has: those are counted while the record is closed (B8), as after a carry-out.
        if (IsFinished)
            db.CourtOrderTextReviews.RemoveRange(await db.CourtOrderTextReviews
                .Where(r => r.OrderId == _order.Id && (r.Decision != CourtOrderTexts.LeftAsItIs || r.ScopeVersion != scopeVersion)).ToListAsync(cancellationToken));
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

    /// <summary>
    /// Writes a carried-out order of nondisclosure again that the backup does not have (PR 6b, <see cref="CourtOrder.WriteAgain"/>), with the copies that
    /// left (D30), so that the register has it and its marks can be lifted. It keeps its number unless another order was given that one since. The caller saves.
    /// </summary>
    /// <param name="counts">Which lines' records carry the mark.</param>
    /// <param name="wereSealed">The records that others had sealed by then, by what the journal says: the copies stored say which are of one (PR 10d).</param>
    /// <returns>The order, and whether it kept its number.</returns>
    public static async Task<(CourtOrder Order, bool KeptNumber)> WriteAgainAsync(
        IApplicationDbContext db, RecordAccess access, (Guid Id, Guid JurisdictionId, Guid AgencyId) of, (int Year, long Number) was, CourtOrderKind kind,
        IReadOnlyCollection<CourtOrderMarkedLine> lines, IEnumerable<CourtOrderStoreCount> counts, DateTime carriedOutAtUtc, TimeZoneInfo zone,
        CancellationToken cancellationToken, IReadOnlySet<Guid>? wereSealed = null)
    {
        var (number, isTaken) = await TakeNumberAsync(db, of, was, cancellationToken);
        var order = CourtOrder.WriteAgain(of.Id, of.JurisdictionId, of.AgencyId, was.Year, number, kind, lines, carriedOutAtUtc);
        await AddOutcomeAsync(db, access, order, counts, zone, cancellationToken, wereSealed);
        db.CourtOrders.Add(order);
        return (order, !isTaken);
    }

    /// <summary>
    /// Writes an order that had ended again that the backup does not have (PR 10b, <see cref="CourtOrder.WriteEndedAgain"/>). It keeps its number unless another
    /// order was given that one since. The caller saves.
    /// </summary>
    /// <param name="ofRetainedLineId">The line of an earlier order from which this one was logged, to destroy a record kept closed (PR 7b-4): custodians alone find it.</param>
    /// <returns>The order, and whether it kept its number.</returns>
    public static async Task<(CourtOrder Order, bool KeptNumber)> WriteEndedAgainAsync(
        IApplicationDbContext db, (Guid Id, Guid JurisdictionId, Guid AgencyId) of, (int Year, long Number) was, CourtOrderKind kind,
        IReadOnlyCollection<CourtOrderMarkedLine> lines, DateTime? carriedOutAtUtc, CourtOrderEnded ended, DateOnly today, CancellationToken cancellationToken,
        Guid? ofRetainedLineId = null)
    {
        var (number, isTaken) = await TakeNumberAsync(db, of, was, cancellationToken);
        var order = CourtOrder.WriteEndedAgain(
            of.Id, of.JurisdictionId, of.AgencyId, was.Year, number, kind, lines, carriedOutAtUtc, ended, today, DateTime.UtcNow, ofRetainedLineId);
        db.CourtOrders.Add(order);
        return (order, !isTaken);
    }

    /// <summary>
    /// Ends an order again that the backup has from before it ended (PR 10b, <see cref="CourtOrder.EndAgain"/>), with what stands beside it, as the step that
    /// ended it did. The caller saves.
    /// </summary>
    /// <param name="keepsCourtReference">The agency kept the court and the cause number then.</param>
    public static async Task EndAgainAsync(
        IApplicationDbContext db, CourtOrder order, CourtOrderEnded ended, bool keepsCourtReference, CancellationToken cancellationToken)
    {
        order.EndAgain(ended, await CourtOrderEnding.ReductionAsync(
            db, RecordAccess.AllOf(order.AgencyId), order.JurisdictionId, order, keepsCourtReference, cancellationToken));
        await CourtOrderEnding.ForgetBesideAsync(db, order, cancellationToken);
    }

    /// <summary>
    /// What became of the person of an order in force, as the journal has it (PR 10c), with what stands beside the order as when a later order took them out. The
    /// caller saves.
    /// </summary>
    public static async Task<bool> PersonGoneAgainAsync(
        IApplicationDbContext db, CourtOrder order, CourtOrderPersonSaid said, bool keepsCourtReference, CancellationToken cancellationToken)
    {
        var saysLess = order.PersonAsJournaled(said, keepsCourtReference, DateTime.UtcNow);
        // The seal, put on again, keeps what it emptied of every name (B7). Whoever is not on the record any more is one the later order took out of it.
        var access = RecordAccess.AllOf(order.AgencyId);
        foreach (var line in order.ScopeLines.Where(l => l is { IsEndedAsRemoved: false, PersonGone: not null } && l.NameFields.Count > 0).ToList())
        {
            // A case names nobody by itself: whoever is on its report is on it.
            var record = line.RecordType != CourtOrders.CaseRecord ? line.RecordId
                : (await CourtOrderInvolvements.IncidentsOfAsync(db, access, [line.RecordId], cancellationToken)).GetValueOrDefault(line.RecordId, line.RecordId);
            var on = (await CourtOrderNameFieldReading.NamesOnAsync(db, [record], cancellationToken))[record];
            await CourtOrderRecordsRemoved.GiveUpAsync(db, order, line, line.NameFields.Select(f => f.NameId).Where(n => !on.Contains(n)).ToHashSet(), cancellationToken);
        }
        await CourtOrderEnding.ForgetBesideAsync(db, order, cancellationToken);
        return saysLess;
    }

    /// <summary>The number an order had, or the agency's next one where it was given to another order since the restore.</summary>
    private static async Task<(long Number, bool IsTaken)> TakeNumberAsync(
        IApplicationDbContext db, (Guid Id, Guid JurisdictionId, Guid AgencyId) of, (int Year, long Number) was, CancellationToken cancellationToken)
    {
        var numbers = db.CourtOrders.AsNoTracking().Where(o => o.AgencyId == of.AgencyId && o.Year == was.Year);
        var isTaken = await numbers.AnyAsync(o => o.Number == was.Number, cancellationToken);
        var last = await numbers.MaxAsync(o => (long?)o.Number, cancellationToken) ?? 0;
        var counter = await db.AgencySequenceCounters.FirstOrDefaultAsync(c => c.JurisdictionId == of.JurisdictionId && c.AgencyId == of.AgencyId
            && c.CounterKey == CourtOrders.SequenceKey && c.Year == was.Year, cancellationToken);
        if (counter is null)
            db.AgencySequenceCounters.Add(counter = new AgencySequenceCounter(of.JurisdictionId, of.AgencyId, CourtOrders.SequenceKey, was.Year));
        // The backup's counter is as old as its orders: the next one logged must not be given this number.
        counter.EnsureAtLeast(isTaken ? last : was.Number);
        return (isTaken ? counter.Increment() : was.Number, isTaken);
    }

    /// <summary>
    /// Writes on an order of nondisclosure that the backup has from before it was carried out what the journal says was carried out
    /// (<see cref="CourtOrder.MarkAgain"/>), with the copies that left (D30). The caller saves.
    /// </summary>
    public static async Task MarkAgainAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, IReadOnlyCollection<CourtOrderMarkedLine> lines, IEnumerable<CourtOrderStoreCount> counts,
        DateTime carriedOutAtUtc, IReadOnlySet<Guid> wereSealed, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        order.MarkAgain(lines, carriedOutAtUtc);
        await AddOutcomeAsync(db, access, order, counts, zone, cancellationToken, wereSealed);
    }

    /// <summary>
    /// Writes on an order that seals, which the backup has from before it was carried out, what the journal says was carried out
    /// (<see cref="CourtOrder.SealAgain"/>, B6), with the copies that left (D30). The caller sealed the records and emptied the names' fields, and saves.
    /// </summary>
    public static async Task SealAgainAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, IReadOnlyCollection<CourtOrderMarkedLine> lines, IEnumerable<CourtOrderStoreCount> counts,
        DateTime carriedOutAtUtc, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        var scopeVersion = order.ScopeVersion;
        order.SealAgain(lines, carriedOutAtUtc);
        // The answers for the texts beside the seal are as the backup has them: those that left a text as it is, made against the scope it has, are kept for
        // the count (B8), and the rest are done with, as when the order was carried out.
        db.CourtOrderTextReviews.RemoveRange(await db.CourtOrderTextReviews
            .Where(r => r.OrderId == order.Id && (r.Decision != CourtOrderTexts.LeftAsItIs || r.ScopeVersion != scopeVersion)).ToListAsync(cancellationToken));
        await AddOutcomeAsync(db, access, order, counts, zone, cancellationToken);
    }

    /// <summary>
    /// The names on records that are sealed, and those that took their description from one: the names whose description a seal sets again, and whose
    /// own fields it can have emptied (B7). In system mode, one answer for everybody.
    /// </summary>
    public static Task<IReadOnlyCollection<Guid>> NamesOnSealedAsync(IApplicationDbContext db, IEnumerable<Guid> records, CancellationToken cancellationToken) =>
        CourtOrderNameFieldReading.NamesAsync(db, records.Distinct().ToList(), cancellationToken);

    /// <summary>The names on each of these records, by every way a record names one. In system mode, one answer for everybody.</summary>
    public static async Task<IReadOnlyDictionary<Guid, HashSet<Guid>>> NamesOnAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> records, CancellationToken cancellationToken) =>
        await CourtOrderNameFieldReading.NamesOnAsync(db, [.. records], cancellationToken);

    /// <summary>
    /// What the check emptied of names, by the line that had emptied it, where no line of the register holds it and another order removed the sealed record since: each
    /// value, the past ones it closed again too (1.29, D16), goes to a line that still seals a record of that name, as when its own ended
    /// (<see cref="CourtOrderRecordsRemoved"/>), and is gone where there is none (B7). The caller saves, in the transaction this is done in.
    /// </summary>
    public static async Task HandOnNameFieldsAsync(
        IApplicationDbContext db, (Guid Id, Guid JurisdictionId, DateTime? CarriedOutAtUtc) order, ILookup<Guid, CourtOrderClearedNameField> cleared,
        CancellationToken cancellationToken)
    {
        foreach (var line in cleared)
        {
            var kept = line.Where(c => c.Value is not null).Select(c => new CourtOrderKeptNameField(c.NameId, c.Field, c.Value!)).Distinct().ToList();
            await (await CourtOrderNameFieldReading.KeptAsync(db, order, [line.Key], kept, cancellationToken, line.Key)).HandOnAsync(db, putsBack: false, cancellationToken);
        }
    }

    private static async Task AddOutcomeAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, IEnumerable<CourtOrderStoreCount> counts, TimeZoneInfo zone, CancellationToken cancellationToken,
        IReadOnlySet<Guid>? wereSealed = null)
    {
        // A record that the order exempts is left as it is: what left the agency of it tells nobody of the order.
        db.CourtOrderCopiesLeft.AddRange(CopiesLeft(order.Id, await CourtOrderCopies.ReadAsync(
            db, access, order.ScopeLines.Where(l => l.Disposition != CourtOrders.Exempt).ToList(), zone, cancellationToken, wereSealed)));
        db.CourtOrderStoreCounts.AddRange(counts);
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
            orderId, from + i, c.Kind, c.Recipient, c.On, c.Format, c.Reference, c.ByUserId, c.LineIds, c.IsOfIncident, c.OfIncidentId, c.IsOfSealedRecord));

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
    /// For each arrest and citation removed, by its line, its person's name record and every record merged into it; and for a record a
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
