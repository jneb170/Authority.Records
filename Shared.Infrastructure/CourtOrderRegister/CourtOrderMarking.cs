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
/// The record itself is not touched, not even its version: only its row of <c>RestrictedRecords</c>, which every output for the public asks, and under a
/// seal every reader but a custodian of records. A case has no such row. It follows its report, which the order names as well. A seal also empties what a
/// custodian decided the names on the record do not keep (B7), sets their description from one that no sealed record gave, and ends the locks of anybody
/// but a custodian (B15 d): each written directly, so that no event of a record tells of the seal (B15 c).
/// </remarks>
internal sealed class CourtOrderMarking(
    AppDbContext db, IDbContextTransaction transaction, CourtOrder order, IServiceScopeFactory scopes, ICourtOrderJournalStore journal,
    CourtOrderAfterCommit afterCommit, ILogger logger) : ICourtOrderMarking
{
    private readonly CourtOrderTables _tables = new(db);
    /// <summary>The lines that mark their record: under a seal those that seal, and none that exempts its record, which is left as it is (B15 e).</summary>
    private readonly List<CourtOrderScopeLine> _lines =
        order.ScopeLines.Where(l => l.Disposition == (order.Effect == CourtOrders.Seal ? CourtOrders.Seal : CourtOrders.Restrict))
            .OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();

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
                ? new CourtOrderObstacle(l.Id, order.Effect == CourtOrders.Seal
                    ? "Its record is no longer there to seal. Take the line off the scope."
                    : "Its record is no longer there to restrict. Take the line off the scope.")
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

    public async Task HoldNamesAsync(IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        if (_held is null)
            throw new InvalidOperationException("The records are held before the names on them.");
        await _tables.SelectAsync(_tables["Names"], "Id", nameIds.Distinct().ToList(), [], cancellationToken, forUpdate: true);
    }

    public async Task<CourtOrderSealResult> SealAsync(CourtOrderSealWork work, CancellationToken cancellationToken)
    {
        if (_held is null)
            throw new InvalidOperationException("The records are held before they are sealed.");
        if (order.Effect != CourtOrders.Seal)
            throw new InvalidOperationException("Only an order that seals does.");
        var subjects = _lines.Select(l => new CourtOrderSubjectLine(l.Id, l.RecordType, l.RecordId, l.Disposition, null)).ToList();
        var restricted = await CourtOrderRemoval.RestrictedAsync(db, _tables, subjects, cancellationToken);
        var marked = await PutOnAsync(
            db, _lines.Select(l => (l.RecordType, l.RecordId)), order.JurisdictionId, order.AgencyId, cancellationToken, RecordRestrictions.Sealed);

        var sealing = new CourtOrderSealWriter(db, _tables);
        var cleared = await sealing.ClearNameFieldsAsync(work.Clear, cancellationToken);
        var described = await sealing.SetDescriptionsAsync(work.Names, marked.Marked, cancellationToken);
        var unlocked = await sealing.EndLocksAsync(_lines.Select(l => (l.RecordType, l.RecordId)).ToList(), work.Custodians, cancellationToken);
        var names = cleared.Select(c => c.NameId).Concat(described).Distinct().ToList();
        // Somebody with one of those names open would save over what was emptied: they read it again first.
        await sealing.EndNameLocksAsync(names, cancellationToken);

        var counts = new List<CourtOrderStoreCount>();
        var lines = new Dictionary<Guid, CourtOrderLineRemoval>();
        foreach (var line in _lines)
        {
            var own = cleared.Where(c => c.LineId == line.Id).ToList();
            var entry = Guid.NewGuid();
            _entries.Add((entry, line.Id, CourtOrders.Seal, CourtOrderJournalContent.OfSeal(
                line.RecordType, line.RecordId, MarkOf(order, null),
                own.GroupBy(c => c.Field, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => new CourtOrderJournalEmptied("Names", _tables["Names"].Column(g.Key), g.Select(c => c.NameId.ToString("D")).Order(StringComparer.Ordinal).ToList()))
                    .ToList())));
            // Every line that seals is a custodian's to read from now on, the one of a case as well: its report carries the mark for it.
            lines[line.Id] = new CourtOrderLineRemoval(entry, restricted.Contains(line.Id), WasSealed: true,
                own.Select(c => new CourtOrderClearedNameField(c.NameId, c.Field, c.Value)).ToList());
            if (marked.Marked.Contains(line.RecordId))
                counts.Add(new CourtOrderStoreCount(order.Id, line.Id, CourtOrderStoreRules.RestrictionMarks, 1, 1));
            if (own.Count > 0)
                counts.Add(new CourtOrderStoreCount(order.Id, line.Id, "Names", own.Count, own.Count));
        }
        _isDone = true;
        return new CourtOrderSealResult(counts, lines, CourtOrderSurvivors.None with
        {
            Names = names,
            NamesThatLostADetail = cleared.Select(c => c.NameId).Distinct().ToList(),
            Incidents = unlocked.Where(r => r.RecordType == CourtOrders.IncidentRecord).Select(r => r.RecordId).ToList(),
            Arrests = unlocked.Where(r => r.RecordType == CourtOrders.ArrestRecord).Select(r => r.RecordId).ToList(),
            Citations = unlocked.Where(r => r.RecordType == CourtOrders.CitationRecord).Select(r => r.RecordId).ToList(),
            FieldContacts = unlocked.Where(r => r.RecordType == CourtOrders.FieldContactRecord).Select(r => r.RecordId).ToList(),
        });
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

    public async Task<CourtOrderUnsealResult> LiftSealAsync(CourtOrderUnsealWork work, CancellationToken cancellationToken)
    {
        if (_held is null)
            throw new InvalidOperationException("The records are held before their seal is lifted.");
        if (order.Effect != CourtOrders.Seal)
            throw new InvalidOperationException("Only an order that seals is lifted so.");
        var unsealed = await TakeSealOffAsync(db, order.Id, order.AgencyId, _lines.Where(l => _held.ContainsKey(l.RecordId)).Select(l => l.RecordId).ToList(), cancellationToken);

        var sealing = new CourtOrderSealWriter(db, _tables);
        var back = await sealing.PutBackNameFieldsAsync(work.PutBack, cancellationToken);
        var described = await sealing.SetDescriptionsAfterLiftAsync(work.Names, unsealed, cancellationToken);
        var names = back.Concat(described).Distinct().ToList();
        // Somebody with one of those names open has a form from before: they read it again first, as when the seal emptied it.
        await sealing.EndNameLocksAsync(names, cancellationToken);

        var entry = Guid.NewGuid();
        _entries.Add((entry, order.Id, CourtOrderJournalEntry.Lifted,
            CourtOrderJournalContent.OfMark(AuditSubjects.CourtOrder, order.Id, MarkOf(order, null))));
        _isDone = true;
        return new CourtOrderUnsealResult(entry, unsealed.Count, CourtOrderSurvivors.None with { Names = names });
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
        foreach (var group in records.GroupBy(r => TableOf(r.RecordType)).OrderBy(g => g.Key, StringComparer.Ordinal))
            foreach (var row in await tables.SelectAsync(tables[group.Key], "Id", group.Select(r => r.RecordId).Distinct().ToList(), ["JurisdictionId", "AgencyId"],
                         cancellationToken, forUpdate: !onlyLook))
                owners[CourtOrderTables.ToGuid(row[0])] = (CourtOrderTables.ToGuid(row[1]), CourtOrderTables.ToGuid(row[2]));
        if (!onlyLook)
            await RecordRestrictionStamper.LockRecordsAsync(db, records.Select(r => r.RecordId).Distinct().ToList(), cancellationToken);
        return owners;
    }

    /// <summary>Puts the mark on each of the records that has one of its own, whatever else restricts it. The caller holds them, and saves.</summary>
    /// <returns>Those that carry it now, and those of them that did not before.</returns>
    /// <param name="flag">The mark: of an order of nondisclosure, or a court's seal.</param>
    internal static async Task<(HashSet<Guid> Marked, HashSet<Guid> Added)> PutOnAsync(
        AppDbContext db, IEnumerable<(string RecordType, Guid RecordId)> records, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken,
        RecordRestrictions flag = RecordRestrictions.Nondisclosed)
    {
        var all = records.Where(r => HasMark(r.RecordType)).Distinct().ToList();
        var ids = all.Select(r => r.RecordId).ToList();
        var marks = await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => ids.Contains(r.RecordId)).ToDictionaryAsync(r => r.RecordId, cancellationToken);
        var added = new HashSet<Guid>();
        var now = DateTime.UtcNow;
        foreach (var (type, id) in all)
        {
            if (!marks.TryGetValue(id, out var mark))
                db.Set<RestrictedRecord>().Add(new RestrictedRecord(id, jurisdictionId, agencyId, type, flag, now));
            else if (!mark.Flags.HasFlag(flag))
                mark.Set(mark.Flags | flag, now);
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

    /// <summary>
    /// Takes the seal off the records of an order that is lifted, but for those that another order of the agency still seals: one that was carried out and
    /// is not lifted (B11). The caller holds them, and saves through the context, so that what stands beside each record is worked out again in that save
    /// (<c>RecordRestrictionStamper</c>, <c>SealChanged</c>). Whatever else restricts a record stays on it.
    /// </summary>
    /// <returns>The records that carried the seal and do not any more.</returns>
    internal static async Task<HashSet<Guid>> TakeSealOffAsync(
        AppDbContext db, Guid orderId, Guid agencyId, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        var kept = await db.CourtOrders.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.Id != orderId && o.AgencyId == agencyId && o.Effect == CourtOrders.Seal && o.CarriedOutAtUtc != null).WhereNotLifted()
            .SelectMany(o => o.ScopeLines).Where(l => l.Disposition == CourtOrders.Seal && recordIds.Contains(l.RecordId))
            .Select(l => l.RecordId).ToListAsync(cancellationToken);
        var marks = await db.Set<RestrictedRecord>().IgnoreQueryFilters()
            .Where(r => recordIds.Contains(r.RecordId) && !kept.Contains(r.RecordId) && (r.Restrictions & (int)RecordRestrictions.Sealed) != 0)
            .ToListAsync(cancellationToken);
        foreach (var mark in marks)
            if (mark.Flags == RecordRestrictions.Sealed)
                db.Set<RestrictedRecord>().Remove(mark);
            else
                mark.Set(mark.Flags & ~RecordRestrictions.Sealed, DateTime.UtcNow);
        return marks.Select(m => m.RecordId).ToHashSet();
    }

    /// <summary>A case has none: it carries its report's.</summary>
    internal static bool HasMark(string recordType) => recordType != CourtOrders.CaseRecord;

    /// <summary>The table of each kind of line that can be marked: those a removal knows, and a field contact, which only a seal reaches (B4).</summary>
    internal static string TableOf(string recordType) =>
        FindTableOf(recordType) ?? throw new InvalidOperationException("Not a kind of record a scope line names.");

    internal static string? FindTableOf(string recordType) =>
        recordType == CourtOrders.FieldContactRecord ? "FieldContacts" : CourtOrderRemoval.FindTableOf(recordType);

    /// <summary>The kind of scope line of each table of <see cref="TableOf"/>.</summary>
    internal static string TypeOf(string table) => CourtOrders.RecordTypes.First(type => FindTableOf(type) == table);
}
