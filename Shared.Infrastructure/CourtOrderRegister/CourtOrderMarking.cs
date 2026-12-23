using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <inheritdoc cref="ICourtOrderMarking"/>
/// <remarks>
/// The record itself is not touched, not even its version: only its row of <c>RestrictedRecords</c>, which every output for the public asks. A
/// case has no such row. It follows its report, which the order names as well.
/// </remarks>
internal sealed class CourtOrderMarking(
    AppDbContext db, IDbContextTransaction transaction, CourtOrder order, IServiceScopeFactory scopes, ICourtOrderJournalStore journal,
    CourtOrderAfterCommit afterCommit, ILogger logger) : ICourtOrderMarking
{
    private readonly CourtOrderTables _tables = new(db);
    private readonly List<CourtOrderScopeLine> _lines =
        order.ScopeLines.Where(l => l.Disposition == CourtOrders.Restrict).OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();

    /// <summary>
    /// What the journal will say, by the id of each entry; empty until the marks were put on or taken off. An order can have no line: all it reaches is
    /// handled by hand (a warrant, a protection order), and there is nothing to journal.
    /// </summary>
    private readonly List<(Guid Id, Guid LineId, string Disposition, CourtOrderJournalContent Content)> _entries = [];

    private Dictionary<Guid, (Guid Jurisdiction, Guid Agency)>? _held;
    private bool _isDone;

    public async Task<IReadOnlyList<CourtOrderObstacle>> HoldRecordsAsync(CancellationToken cancellationToken)
    {
        _held = await HoldAsync(db, _tables, _lines.Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken);
        return _lines
            .Select(l => !_held.TryGetValue(l.RecordId, out var owner)
                ? new CourtOrderObstacle(l.Id, "Its record is no longer there to restrict. Take the line off the scope.")
                : owner != (order.JurisdictionId, order.AgencyId)
                    ? new CourtOrderObstacle(l.Id, "Its record is another agency's.")
                    : null)
            .OfType<CourtOrderObstacle>().ToList();
    }

    public async Task<CourtOrderMarkingResult> PutOnAsync(CancellationToken cancellationToken)
    {
        if (_held is null)
            throw new InvalidOperationException("The records are held before they are marked.");
        var restricted = await CourtOrderRemoval.RestrictedAsync(
            db, _tables, _lines.Select(l => new CourtOrderSubjectLine(l.Id, l.RecordType, l.RecordId, l.Disposition, null)).ToList(), cancellationToken);
        var marked = await PutOnAsync(db, _lines.Select(l => (l.RecordType, l.RecordId)), order.JurisdictionId, order.AgencyId, cancellationToken);
        foreach (var line in _lines)
            _entries.Add((Guid.NewGuid(), line.Id, CourtOrders.Restrict,
                CourtOrderJournalContent.OfMark(line.RecordType, line.RecordId, MarkOf(order, line.PersonNameId))));
        _isDone = true;
        return new CourtOrderMarkingResult(
            _lines.Where(l => marked.Marked.Contains(l.RecordId)).Select(l => new CourtOrderStoreCount(order.Id, l.Id, CourtOrderStoreRules.RestrictionMarks, 1, 1)).ToList(),
            _entries.ToDictionary(e => e.LineId, e => new CourtOrderLineRemoval(e.Id, restricted.Contains(e.LineId))));
    }

    public async Task<Guid> TakeOffAsync(CancellationToken cancellationToken)
    {
        await HoldAsync(db, _tables, _lines.Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken);
        await TakeOffAsync(db, order.Id, order.AgencyId, _lines.Select(l => l.RecordId).ToList(), cancellationToken);
        var entry = Guid.NewGuid();
        _entries.Add((entry, order.Id, CourtOrderJournalEntry.Lifted,
            CourtOrderJournalContent.OfMark(AuditSubjects.CourtOrder, order.Id, MarkOf(order, null))));
        _isDone = true;
        return entry;
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (!_isDone)
            throw new InvalidOperationException("No mark was put on, and none was taken off.");
        await CourtOrderIntents.WriteAsync(scopes, journal, logger, order.Id,
            (epoch, now) => _entries.Select(e => new CourtOrderJournalEntry(
                e.Id, order.JurisdictionId, order.AgencyId, order.Id, e.LineId, e.Disposition, epoch, e.Content, now)),
            "nothing was changed", cancellationToken);
        // From here the caller's token no longer stops it: the intents are written, and the commit completes them.
        await transaction.CommitAsync(CancellationToken.None);
        AuditScope.Current?.MarkChangeRowsWritten(); // the order's own change row, now that it is there to stay
        await afterCommit.TryRunAsync(order.Id, CancellationToken.None);
    }

    public async ValueTask DisposeAsync() => await transaction.DisposeAsync();

    private static CourtOrderJournalMark MarkOf(CourtOrder order, Guid? personNameId) => new(order.Year, order.Number, order.KindCode, personNameId);

    // ---- What the check after a restore does as well (CourtOrderRestoreCheck.Marks.cs) ----

    /// <summary>
    /// Holds the records against other writers, and their marks against other orders and against the stamper, in the order in which every save does: a
    /// record first, then its mark.
    /// </summary>
    /// <param name="onlyLook">Nothing will be written: whose they are is read, and nothing is held.</param>
    /// <returns>Whose each record is that is there.</returns>
    internal static async Task<Dictionary<Guid, (Guid Jurisdiction, Guid Agency)>> HoldAsync(
        AppDbContext db, CourtOrderTables tables, IReadOnlyCollection<(string RecordType, Guid RecordId)> records, CancellationToken cancellationToken,
        bool onlyLook = false)
    {
        var owners = new Dictionary<Guid, (Guid, Guid)>();
        foreach (var group in records.GroupBy(r => CourtOrderRemoval.TableOf(r.RecordType)).OrderBy(g => g.Key, StringComparer.Ordinal))
            foreach (var row in await tables.SelectAsync(tables[group.Key], "Id", group.Select(r => r.RecordId).Distinct().ToList(), ["JurisdictionId", "AgencyId"],
                         cancellationToken, forUpdate: !onlyLook))
                owners[CourtOrderTables.ToGuid(row[0])] = (CourtOrderTables.ToGuid(row[1]), CourtOrderTables.ToGuid(row[2]));
        if (!onlyLook)
            await RecordRestrictionStamper.LockRecordsAsync(db, records.Select(r => r.RecordId).Distinct().ToList(), cancellationToken);
        return owners;
    }

    /// <summary>Puts the mark on each of the records that has one of its own, whatever else restricts it. The caller holds them, and saves.</summary>
    /// <returns>Those that carry it now, and those of them that did not before.</returns>
    internal static async Task<(HashSet<Guid> Marked, HashSet<Guid> Added)> PutOnAsync(
        AppDbContext db, IEnumerable<(string RecordType, Guid RecordId)> records, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        var all = records.Where(r => HasMark(r.RecordType)).Distinct().ToList();
        var ids = all.Select(r => r.RecordId).ToList();
        var marks = await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => ids.Contains(r.RecordId)).ToDictionaryAsync(r => r.RecordId, cancellationToken);
        var added = new HashSet<Guid>();
        var now = DateTime.UtcNow;
        foreach (var (type, id) in all)
        {
            if (!marks.TryGetValue(id, out var mark))
                db.Set<RestrictedRecord>().Add(new RestrictedRecord(id, jurisdictionId, agencyId, type, RecordRestrictions.Nondisclosed, now));
            else if (!mark.Flags.HasFlag(RecordRestrictions.Nondisclosed))
                mark.Set(mark.Flags | RecordRestrictions.Nondisclosed, now);
            else
                continue;
            added.Add(id);
        }
        return (ids.ToHashSet(), added);
    }

    /// <summary>
    /// Takes the mark off the records of an order that is lifted, but for those that another carried-out order of the agency keeps under it. The
    /// caller holds them, and saves. Another order that marks one of them at this moment waits for that, and puts its mark on after it.
    /// </summary>
    /// <returns>How many carried it, and do not any more.</returns>
    internal static async Task<int> TakeOffAsync(AppDbContext db, Guid orderId, Guid agencyId, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        var kept = await db.CourtOrders.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.Id != orderId && o.AgencyId == agencyId && o.CarriedOutAtUtc != null).WhereNotLifted()
            .SelectMany(o => o.ScopeLines).Where(l => l.Disposition == CourtOrders.Restrict && recordIds.Contains(l.RecordId))
            .Select(l => l.RecordId).ToListAsync(cancellationToken);
        var marks = await db.Set<RestrictedRecord>().IgnoreQueryFilters()
            .Where(r => recordIds.Contains(r.RecordId) && !kept.Contains(r.RecordId) && (r.Restrictions & (int)RecordRestrictions.Nondisclosed) != 0)
            .ToListAsync(cancellationToken);
        foreach (var mark in marks)
            if (mark.Flags == RecordRestrictions.Nondisclosed)
                db.Set<RestrictedRecord>().Remove(mark);
            else
                mark.Set(mark.Flags & ~RecordRestrictions.Nondisclosed, DateTime.UtcNow);
        return marks.Count;
    }

    /// <summary>A case has none: it carries its report's.</summary>
    internal static bool HasMark(string recordType) => recordType != CourtOrders.CaseRecord;
}
