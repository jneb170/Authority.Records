using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// What the audit trail must not say any more once an order is carried out (roadmap 1.20 PR 9, D31): the ids of what went, and of what stays
/// without a person or a text. The removal asks it, and so do the pass after it and the check after a restore, which have the journal's word.
/// </summary>
internal static class CourtOrderTrail
{
    internal const string Entries = "AuditTrailEntries";
    internal const string Listed = "AuditEntrySubjects";

    /// <summary>
    /// The tables of what an entry can be about in its own right, though it is no more than a part of what went. A request to dispose of evidence that the
    /// journal names is there again, with its terms, while an item on it stays (<see cref="CourtOrderGather.RequestsKeptAsync"/>).
    /// </summary>
    private static readonly string[] Records =
        [.. CourtOrderRemoval.SubjectTables, "Vehicles", "FieldContacts", "Narratives", .. CourtOrderGather.EvidenceRequestTables];

    /// <summary>What the journal says of one line.</summary>
    internal readonly record struct Line(Guid Id, string Disposition, CourtOrderJournalContent Content);

    /// <summary>The rows of the texts somebody read for the order, by row, with their line (<see cref="AuditTombstoneRequest.Read"/>).</summary>
    public static Dictionary<Guid, Guid> Read(IEnumerable<Line> lines) =>
        Read(lines.SelectMany(l => (l.Content.Texts ?? []).Select(t => (l.Id, t))));

    public static Dictionary<Guid, Guid> Read(IEnumerable<(Guid Line, CourtOrderJournalText Text)> texts) =>
        texts.Where(t => Guid.TryParse(t.Text.Id, out _)).DistinctBy(t => Guid.Parse(t.Text.Id)).ToDictionary(t => Guid.Parse(t.Text.Id), t => t.Line);

    /// <summary>
    /// The fields whose words the review of an order reads (<see cref="CourtOrderStore.FreeText"/>), by the names the old and new values give them
    /// (<see cref="AuditTombstoneRequest.Texts"/>). Not the state's reports: they are cut by a rule of their own and never read.
    /// </summary>
    public static IReadOnlySet<(string Entity, string Field)> TextFields(AppDbContext db, CourtOrderTables tables)
    {
        var fields = new HashSet<(string, string)>();
        foreach (var type in db.Model.GetEntityTypes().Where(t => !t.IsMappedToJson()))
            if (type.GetTableName() is { } name && HoldsReadTexts(name))
            {
                var here = StoreObjectIdentifier.Table(name, type.GetSchema());
                var columns = CourtOrderStoreCatalog.Find(name)!.FreeText.SelectMany(tables[name].Columns).ToHashSet(StringComparer.Ordinal);
                foreach (var property in type.GetProperties())
                    if (property.GetColumnName(here) is { } column && columns.Contains(column))
                        fields.Add((type.ClrType.Name, property.Name));
            }
        return fields;
    }

    /// <summary>Whether the table has texts that the review of an order lists.</summary>
    public static bool HoldsReadTexts(string table) =>
        CourtOrderStoreCatalog.Find(table) is { FreeText.Length: > 0 } && !table.StartsWith("Nibrs", StringComparison.Ordinal);

    public static CourtOrderRows RowsOf(IEnumerable<Line> lines)
    {
        var rows = new CourtOrderRows();
        foreach (var line in lines)
            foreach (var row in line.Content.Rows.SelectMany(t => t.Value.Select(r => CourtOrderJournaledLine.Read(t.Key, r))).Where(r => r.Column is null))
                rows.Add(row.Table, row.Id, line.Id);
        return rows;
    }

    /// <summary>
    /// The ids of rows that went, each with its line; asked once they are gone. A copy of a record has the record's id, or one that nothing
    /// names, and so has a row that is keyed by what it belongs to: that can stay when the row goes.
    /// </summary>
    public static async Task<Dictionary<Guid, Guid>> GoneAsync(CourtOrderTables tables, CourtOrderRows rows, CancellationToken cancellationToken)
    {
        var gone = new Dictionary<Guid, Guid>();
        foreach (var name in rows.Tables.OrderBy(t => !CourtOrderRemoval.SubjectTables.Contains(t)))
            if (CourtOrderStoreCatalog.Find(name) is { Class: not CourtOrderStoreClass.Copy } store
                && CourtOrderStoreRules.For(store, CourtOrders.Remove) != CourtOrderStoreEffect.Searched
                && !store.Keys.Any(k => tables[name].Column(k.Column) == tables[name].KeyColumns[0]))
                foreach (var row in rows.In(name).Values)
                    if (row.Id is { } id)
                        gone.TryAdd(id, row.Line);
        foreach (var name in Records)
            foreach (var row in await tables.SelectAsync(tables[name], tables[name].KeyColumns[0], gone.Keys, [], cancellationToken))
                gone.Remove(CourtOrderTables.ToGuid(row[0]));
        return gone;
    }

    /// <summary>
    /// The rows of what stays and lost something, by the journal: the reports and the cases a person was taken out of, each with all that
    /// belongs to it, and the records of a text that was redacted. A case on such a report is left out only where the register says that
    /// the order kept it.
    /// </summary>
    public static async Task<Dictionary<Guid, Guid>> ChangedAsync(
        AppDbContext db, CourtOrderWalk walk, Guid orderId, IReadOnlyCollection<Line> lines, CancellationToken cancellationToken)
    {
        var changed = new Dictionary<Guid, Guid>();
        var (records, kept) = await RecordsAsync(db, orderId, lines, cancellationToken);
        if (records.Count > 0)
            foreach (var (id, row) in await RowsOfAsync(walk, records, kept, cancellationToken))
                changed.TryAdd(id, row.Line);

        var texts = lines.SelectMany(l => (l.Content.Texts ?? []).Where(t => t.Spans.Length > 0).Select(t => (Row: (t.Table, Id: Guid.Parse(t.Id)), Line: l.Id)))
            .GroupBy(t => t.Row).ToDictionary(g => g.Key, g => g.First().Line);
        var owners = await CourtOrderGather.OwnersAsync(db, walk, texts.Keys, cancellationToken);
        foreach (var (row, line) in texts)
        {
            var queue = new Queue<(string Table, Guid Id)>([row]);
            while (queue.TryDequeue(out var at))
                if (at == row || changed.TryAdd(at.Id, line))
                {
                    changed.TryAdd(at.Id, line);
                    foreach (var owner in owners[at])
                        queue.Enqueue(owner);
                }
        }
        return changed;
    }

    /// <summary>The records a person was taken out of, a report's cases with it, and what the order leaves as it is.</summary>
    private static async Task<(IReadOnlyList<(string Table, Guid Id, Guid Line)> Records, CourtOrderRows Kept)> RecordsAsync(
        AppDbContext db, Guid orderId, IEnumerable<Line> lines, CancellationToken cancellationToken)
    {
        var reports = lines.Where(l => CourtOrders.TakesPersonOut(l.Disposition))
            .Select(l => (Table: CourtOrderRemoval.TableOf(l.Content.RecordType), Id: l.Content.RecordId, Line: l.Id)).DistinctBy(r => r.Id).ToList();
        if (reports.Count == 0)
            return ([], new CourtOrderRows());
        var kept = await KeptAsync(db, orderId, cancellationToken);
        var incidents = reports.Where(r => r.Table == "Incidents").ToDictionary(r => r.Id, r => r.Line);
        var ids = incidents.Keys.ToList();
        var cases = (await db.Cases.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.IncidentId))
            .Select(c => new { c.Id, c.IncidentId }).ToListAsync(cancellationToken)).Select(c => (Table: "Cases", c.Id, Line: incidents[c.IncidentId]));
        return ([.. reports, .. cases.Where(c => !kept.Has("Cases", c.Id))], kept);
    }

    /// <summary>
    /// Who was taken out of each of those, by the register: the journal does not say. <c>AllKnown</c> is false when the register does not either, of some line.
    /// </summary>
    public static async Task<(IReadOnlyList<AuditPersonOnRecord> People, bool AllKnown)> PeopleAsync(
        AppDbContext db, Guid agencyId, Guid orderId, IReadOnlyCollection<Line> lines, CancellationToken cancellationToken)
    {
        var (records, _) = await RecordsAsync(db, orderId, lines, cancellationToken);
        if (records.Count == 0)
            return ([], true);
        var nameOf = await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => o.Id == orderId)
            .SelectMany(o => o.ScopeLines.Where(l => l.PersonNameId != null), (_, l) => new { l.Id, NameId = l.PersonNameId!.Value })
            .ToDictionaryAsync(l => l.Id, l => l.NameId, cancellationToken);
        var people = await CourtOrderInvolvements.PeopleAsync(db, RecordAccess.AllOf(agencyId), nameOf.Values.Distinct().ToList(), cancellationToken);
        // With the filings that went to somebody else: one can be on a case that the order left as it is.
        var filings = lines.SelectMany(l => l.Content.Emptied.Where(e => e.Table == "CaseFilings" && e.Column == nameof(CaseFiling.DefendantNameId))
            .SelectMany(e => e.Ids).Select(id => (Table: "CaseFilings", Id: Guid.Parse(id), Line: l.Id)));
        return (await WithNumbersAsync(db, records.Concat(filings).Where(r => nameOf.ContainsKey(r.Line))
                .SelectMany(r => people[nameOf[r.Line]].Select(name => new AuditPersonOnRecord(name, r.Id, r.Line))), cancellationToken),
            records.All(r => nameOf.ContainsKey(r.Line)));
    }

    /// <summary>With the number of each person's name record, which stays: an export of a case lists the people on it by number.</summary>
    public static async Task<IReadOnlyList<AuditPersonOnRecord>> WithNumbersAsync(
        AppDbContext db, IEnumerable<AuditPersonOnRecord> people, CancellationToken cancellationToken)
    {
        var all = people.ToList();
        var ids = all.Select(p => p.NameId).Distinct().ToList();
        var numbers = await db.Names.IgnoreQueryFilters().AsNoTracking().Where(n => ids.Contains(n.Id))
            .ToDictionaryAsync(n => n.Id, n => n.RecordNumber, cancellationToken);
        return all.Select(p => p with { Number = numbers.TryGetValue(p.NameId, out var number) ? number : null }).ToList();
    }

    /// <summary>
    /// Everything of the records a person is taken out of that has an id of its own, with the line of each. Their narratives and photographs as well, which
    /// no key makes a part of them: a title or the name of a file can have named the person once, and a text that does not now is not one that was redacted.
    /// Never the evidence taken in on one: it stays with the record, only the texts somebody marked are taken out of its chain of custody (roadmap 1.20
    /// PR 4d-2), which empties the entries of those items alone, and the entries of a chain hold the digests it is checked by (1.11, D21).
    /// </summary>
    public static async Task<Dictionary<Guid, (string Table, Guid Line)>> RowsOfAsync(
        CourtOrderWalk walk, IEnumerable<(string Table, Guid Id, Guid Line)> records, CourtOrderRows except, CancellationToken cancellationToken)
    {
        var rows = new CourtOrderRows();
        await walk.FollowAsync(rows, records, except, [CourtOrderKeyRule.GoesWith], cancellationToken, CourtOrderStoreCatalog.GoesOnceItsReportIsGone);
        foreach (var links in new[] { "NarrativeLinks", "MugshotLinks" })
            foreach (var (table, id, line) in await walk.NamedByAsync(links, rows.In(links).Values.ToList(), cancellationToken))
                if (table is "Narratives" or "Mugshots")
                    rows.Add(table, id, line);
        var ids = new Dictionary<Guid, (string, Guid)>();
        foreach (var name in rows.Tables)
            if (CourtOrderStoreCatalog.Find(name) is { Class: not (CourtOrderStoreClass.Copy or CourtOrderStoreClass.Log) })
                foreach (var row in rows.In(name).Values)
                    if (row.Id is { } id)
                        ids.TryAdd(id, (name, row.Line));
        return ids;
    }

    /// <summary>What the order leaves as it is, by the register, where it has the order.</summary>
    private static async Task<CourtOrderRows> KeptAsync(AppDbContext db, Guid orderId, CancellationToken cancellationToken)
    {
        var kept = new CourtOrderRows();
        var orders = db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => o.Id == orderId);
        foreach (var line in await orders.SelectMany(o => o.ScopeLines, (_, l) => new { l.RecordType, l.RecordId, l.Disposition }).ToListAsync(cancellationToken))
            if (!CourtOrders.TakesAway(line.Disposition) && CourtOrderRemoval.FindTableOf(line.RecordType) is { } table)
                kept.Add(table, line.RecordId, Guid.Empty);
        foreach (var record in await orders.SelectMany(o => o.SetAsides, (_, s) => new { s.RecordType, s.RecordId }).ToListAsync(cancellationToken))
            if (CourtOrderRemoval.FindTableOf(record.RecordType) is { } table)
                kept.Add(table, record.RecordId, Guid.Empty);
        return kept;
    }

    /// <summary>
    /// Whether an entry from before <paramref name="before"/> still says any of it. Asked by what the indexes answer, the record an entry is
    /// about and those it lists, a person with a report they were taken out of among them: where a restored trail has the others, it has these.
    /// </summary>
    public static async Task<bool> IsThereAsync(AppDbContext db, AuditTombstoneRequest request, DateTime before, CancellationToken cancellationToken)
    {
        var jurisdiction = request.JurisdictionId;
        var entries = AuditTombstoner.ThatNameRecords(db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking())
            .Where(e => (e.JurisdictionId == jurisdiction || e.JurisdictionId == null) && e.OccurredOnUtc < before);
        var (gone, changed) = (request.Removed.Keys.ToList(), request.Changed.Keys.ToList());
        return (gone.Count > 0 && await entries.AnyAsync(e => gone.Contains(e.AggregateId), cancellationToken))
               || (gone.Count > 0 && await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(s => s.RecordId != null && gone.Contains(s.RecordId.Value))
                   .Join(entries, s => s.AuditEntryId, e => e.Id, (s, _) => s.Id).AnyAsync(cancellationToken))
               || (changed.Count > 0 && await entries.AnyAsync(
                   e => changed.Contains(e.AggregateId) && e.Category == AuditCategories.Change && e.Payload != AuditTombstone.Payload, cancellationToken))
               || await NamesAPersonAsync();

        async Task<bool> NamesAPersonAsync()
        {
            var listed = db.Set<AuditEntrySubjectReadModel>().AsNoTracking();
            foreach (var record in request.People.GroupBy(p => p.RecordId))
            {
                var (names, numbers) = (record.Select(p => (Guid?)p.NameId).ToList(), record.Select(p => p.Number).Where(n => n is not null).ToList());
                if (await listed.Where(s => s.RecordId == record.Key && listed.Any(p => p.AuditEntryId == s.AuditEntryId
                            && (names.Contains(p.RecordId) || (p.RecordId == null && p.RecordType == AuditSubjects.Name && numbers.Contains(p.RecordNumber)))))
                        .Join(entries, s => s.AuditEntryId, e => e.Id, (s, _) => s.Id).AnyAsync(cancellationToken))
                    return true;
            }
            return false;
        }
    }
}
