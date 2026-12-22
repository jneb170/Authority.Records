using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <inheritdoc cref="ICourtOrderRemoval"/>
/// <remarks>
/// Whatever is unsure refuses the order: a record of someone else's must never go with this one, and a record half removed
/// must never be called done. So the plan is made whole before anything is written, the rows deleted are the rows planned and
/// no others, and before the commit every way to a removed record is asked again and must find nothing.
/// </remarks>
internal sealed partial class CourtOrderRemoval(
    AppDbContext db, IDbContextTransaction transaction, CourtOrder order, IServiceScopeFactory scopes, ICourtOrderJournalStore journal,
    CourtOrderAfterCommit afterCommit, ILogger logger) : ICourtOrderRemoval
{
    private static readonly CourtOrderKeyRule[] Follows = [CourtOrderKeyRule.GoesWith];

    private readonly CourtOrderTables _tables = new(db);
    private readonly CourtOrderWalk _walk = new(new CourtOrderTables(db));
    private readonly CourtOrderRows _taken = new();
    private readonly List<CourtOrderEdit> _edits = [];
    private readonly List<CourtOrderObstacle> _obstacles = [];
    private readonly List<CourtOrderPendingFile> _files = [];
    private readonly Dictionary<Guid, List<CourtOrderJournalFile>> _filesOf = [];
    private readonly Dictionary<(Guid Line, string Table), int> _notCleared = [];

    /// <summary>Narratives that stay because a surviving record links to them too: their text waits for the review.</summary>
    private readonly Dictionary<Guid, Guid> _keptNarratives = [];

    /// <summary>For a surviving incident a removed arrest or citation was on: the lines of those.</summary>
    private readonly Dictionary<Guid, HashSet<Guid>> _incidents = [];

    private CourtOrderSurvivors _survivors = CourtOrderSurvivors.None;
    private Dictionary<Guid, CourtOrderLineRemoval> _entries = [];
    private HashSet<Guid> _restricted = [];
    private Dictionary<Guid, CourtOrderJournalContent> _journaled = [];
    private bool _planned;
    private bool _deleted;

    /// <summary>The lines that take their record away, as the order lists them.</summary>
    private readonly List<CourtOrderScopeLine> _lines =
        order.ScopeLines.Where(l => l.Disposition == CourtOrders.Remove).OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();

    /// <summary>The table of each kind of scope line.</summary>
    internal static string TableOf(string recordType) => recordType switch
    {
        CourtOrders.ArrestRecord => "Arrests",
        CourtOrders.CitationRecord => "Citations",
        CourtOrders.IncidentRecord => "Incidents",
        CourtOrders.CaseRecord => "Cases",
        CourtOrders.NameRecord => "Names",
        _ => throw new InvalidOperationException("Not a kind of record a scope line names."),
    };

    private static readonly IReadOnlyList<string> SubjectTables = ["Arrests", "Citations", "Incidents", "Cases", "Names"];

    public async Task<CourtOrderRemovalPlan> PlanAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
    {
        if (_planned)
            throw new InvalidOperationException("The order was already planned.");
        RequireRuleForEveryTable();
        if (await HoldRecordsAsync(cancellationToken))
        {
            await _walk.FollowAsync(_taken, _lines.Select(l => (TableOf(l.RecordType), l.RecordId, l.Id)), null, Follows, cancellationToken);
            await FindIncidentsAsync(cancellationToken);
            await TakeFilingsAsync(personNames, cancellationToken);
            await TakeProposalsAsync(personNames, cancellationToken);
            await TakeReleaseElementsAsync(cancellationToken);
            await TakeBlottersAsync(cancellationToken);
            await TakeStateReportsAsync(cancellationToken);
            while (await TakeSharedAsync(cancellationToken))
            {
            }

            CheckOtherLines();
            await CheckStopsAsync(cancellationToken);
            await CheckNamesAsync(cancellationToken);
            var emptied = await EmptyPointersAsync(cancellationToken);
            var neighbours = await NeighboursAsync(emptied, cancellationToken);
            await CheckTextAsync(neighbours, cancellationToken);
            _survivors = SurvivorsOf(neighbours);
            await TakeMessagesAsync(cancellationToken);
            await CountNotClearedAsync(cancellationToken);
            await FindRestrictedAsync(cancellationToken);
            await ListFilesAsync(cancellationToken);
        }
        _planned = true;
        var position = _lines.Select((l, i) => (l.Id, i)).ToDictionary(x => x.Id, x => x.i);
        return new CourtOrderRemovalPlan(_obstacles.Distinct().OrderBy(o => position[o.LineId]).ToList(), _survivors);
    }

    /// <summary>A table with no rule stops the order (D31): it was added since, and nobody has said what a removal does to it.</summary>
    private void RequireRuleForEveryTable()
    {
        var ruled = CourtOrderStoreCatalog.All.Where(s => CourtOrderStoreRules.For(s, CourtOrders.Remove) is not null)
            .Select(s => s.Table).ToHashSet(StringComparer.Ordinal);
        var without = db.Model.GetEntityTypes().Select(e => e.GetTableName()).OfType<string>().Distinct()
            .Where(t => !ruled.Contains(t)).Order(StringComparer.Ordinal).ToList();
        if (without.Count > 0)
            throw new InvalidOperationException($"No rule says what removing a record does to {string.Join(", ", without)}. Nothing was deleted.");
    }

    private void Refuse(Guid line, string reason) => _obstacles.Add(new CourtOrderObstacle(line, reason));

    /// <summary>
    /// Holds each record against other writers until the end, and checks that it is there and the agency's own. A name record is
    /// the jurisdiction's, and is held to nobody else's needing it (<see cref="CheckNamesAsync"/>).
    /// </summary>
    private async Task<bool> HoldRecordsAsync(CancellationToken cancellationToken)
    {
        foreach (var group in _lines.GroupBy(l => TableOf(l.RecordType)).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var table = _tables[group.Key];
            var owners = (await _tables.SelectAsync(table, "Id", group.Select(l => l.RecordId).ToList(), ["JurisdictionId", "AgencyId"],
                    cancellationToken, forUpdate: true))
                .ToDictionary(r => CourtOrderTables.ToGuid(r[0]), r => (Jurisdiction: CourtOrderTables.ToGuid(r[1]), Agency: CourtOrderTables.ToGuid(r[2])));
            foreach (var line in group)
                if (!owners.TryGetValue(line.RecordId, out var owner) || owner.Jurisdiction != order.JurisdictionId
                    || (group.Key != "Names" && owner.Agency != order.AgencyId))
                    Refuse(line.Id, "Its record is no longer there to remove. Take the line off the scope.");
        }
        return _obstacles.Count == 0;
    }

    private async Task FindIncidentsAsync(CancellationToken cancellationToken)
    {
        void Add(Guid incident, Guid line)
        {
            if (_taken.Has("Incidents", incident))
                return;
            if (!_incidents.TryGetValue(incident, out var lines))
                _incidents[incident] = lines = [];
            lines.Add(line);
        }

        var arrests = _taken.Ids("Arrests");
        var citations = _taken.Ids("Citations");
        foreach (var l in await db.IncidentArrestLinks.IgnoreQueryFilters().AsNoTracking().Where(l => arrests.Contains(l.ArrestId))
                     .Select(l => new { l.IncidentId, l.ArrestId }).ToListAsync(cancellationToken))
            Add(l.IncidentId, _taken.LineOf("Arrests", l.ArrestId));
        foreach (var a in await db.Arrests.IgnoreQueryFilters().AsNoTracking().Where(a => arrests.Contains(a.Id) && a.PrimaryIncidentId != null)
                     .Select(a => new { a.Id, a.PrimaryIncidentId }).ToListAsync(cancellationToken))
            Add(a.PrimaryIncidentId!.Value, _taken.LineOf("Arrests", a.Id));
        foreach (var l in await db.IncidentCitationLinks.IgnoreQueryFilters().AsNoTracking().Where(l => citations.Contains(l.CitationId))
                     .Select(l => new { l.IncidentId, l.CitationId }).ToListAsync(cancellationToken))
            Add(l.IncidentId, _taken.LineOf("Citations", l.CitationId));
    }

    /// <summary>
    /// The person's filings on an incident that stays. One that names the arrest went with it; one that names no arrest is this
    /// person's for this arrest only when nothing else of theirs on the incident could have been what was filed. Any other
    /// filing of the case that left a packet may hold the person, and no code can take them out of it.
    /// </summary>
    private async Task TakeFilingsAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
    {
        if (_incidents.Count == 0)
            return;
        var incidents = _incidents.Keys.ToList();
        var filings = await db.CaseFilings.IgnoreQueryFilters().AsNoTracking().Where(f => incidents.Contains(f.IncidentId))
            .Select(f => new { f.Id, f.IncidentId, f.ArrestId, f.DefendantNameId }).ToListAsync(cancellationToken);
        filings.RemoveAll(f => _taken.Has("CaseFilings", f.Id));
        if (filings.Count == 0)
            return;

        var arrested = await db.IncidentArrestLinks.IgnoreQueryFilters().AsNoTracking().Where(l => incidents.Contains(l.IncidentId))
            .Join(db.Arrests.IgnoreQueryFilters(), l => l.ArrestId, a => a.Id, (l, a) => new { l.IncidentId, Id = a.Id, a.NameId })
            .ToListAsync(cancellationToken);
        var cited = await db.IncidentCitationLinks.IgnoreQueryFilters().AsNoTracking().Where(l => incidents.Contains(l.IncidentId))
            .Join(db.Citations.IgnoreQueryFilters(), l => l.CitationId, c => c.Id, (l, c) => new { l.IncidentId, Id = c.Id, NameId = c.DefendantNameId })
            .ToListAsync(cancellationToken);
        var others = arrested.Where(a => !_taken.Has("Arrests", a.Id)).Concat(cited.Where(c => !_taken.Has("Citations", c.Id)))
            .Where(x => x.NameId != null).Select(x => (x.IncidentId, x.NameId!.Value)).ToHashSet();

        var own = new List<(string, Guid, Guid)>();
        foreach (var filing in filings.Where(f => f.ArrestId is null))
            foreach (var line in _incidents[filing.IncidentId].Where(l => personNames[l].Contains(filing.DefendantNameId)).Take(1))
                if (personNames[line].Any(n => others.Contains((filing.IncidentId, n))))
                    Refuse(line, "A filing on a report that stays names no arrest, and the person has another arrest or citation there. Say on the filing which arrest it is for.");
                else
                    own.Add(("CaseFilings", filing.Id, line));
        await _walk.FollowAsync(_taken, own, null, Follows, cancellationToken);

        var rest = filings.Where(f => !_taken.Has("CaseFilings", f.Id)).ToDictionary(f => f.Id, f => f.IncidentId);
        var ids = rest.Keys.ToList();
        var sent = await db.CaseFilingPackets.IgnoreQueryFilters().AsNoTracking().Where(p => ids.Contains(p.FilingId)).Select(p => p.FilingId)
            .Union(db.CaseFilingExports.IgnoreQueryFilters().AsNoTracking().Where(e => ids.Contains(e.FilingId)).Select(e => e.FilingId))
            .ToListAsync(cancellationToken);
        foreach (var line in sent.SelectMany(f => _incidents[rest[f]]).Distinct())
            Refuse(line, "Another filing on a report that stays keeps the packet as it was sent, which can name the person. That packet has to be dealt with first.");
    }

    /// <summary>
    /// Proposed updates of the person's name records hold what a report said of them and do not say which report, so every one
    /// still waiting goes (the spec, "Indices"). Of anyone else on a removed report, that would be a guess: somebody decides them.
    /// </summary>
    private async Task TakeProposalsAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
    {
        var lineOf = new Dictionary<Guid, Guid>();
        foreach (var line in _lines)
            foreach (var name in personNames[line.Id])
                lineOf.TryAdd(name, line.Id);
        var people = new Dictionary<Guid, Guid>();
        var incidents = _taken.Ids("Incidents");
        foreach (var x in await db.NameInvolvements.IgnoreQueryFilters().AsNoTracking().Where(x => incidents.Contains(x.OwnerId))
                     .Select(x => new { x.NameId, x.OwnerId }).ToListAsync(cancellationToken))
            people.TryAdd(x.NameId, _taken.LineOf("Incidents", x.OwnerId));

        var names = lineOf.Keys.Concat(people.Keys).Distinct().ToList();
        var waiting = await db.NameProposedUpdates.IgnoreQueryFilters().AsNoTracking()
            .Where(p => names.Contains(p.NameId) && p.Status == NameProposedUpdateStatuses.Pending)
            .Select(p => new { p.Id, p.NameId }).ToListAsync(cancellationToken);
        foreach (var p in waiting.Where(p => !_taken.Has("NameProposedUpdates", p.Id)))
            if (lineOf.TryGetValue(p.NameId, out var line))
                _taken.Add("NameProposedUpdates", p.Id, line);
            else
                Refuse(people[p.NameId], "A person on the report has a proposed update waiting, which may be from this report. Apply it or turn it down first.");
    }

    /// <summary>
    /// Narratives and photographs live while a link to them does. A narrative goes with its last link. A photograph goes when it
    /// was the removed arrest's and no other arrest's, with its link to the person's name record; one that is another arrest's
    /// too stays that arrest's (the spec, "Links and shared rows"). Answers whether anything was added.
    /// </summary>
    private async Task<bool> TakeSharedAsync(CancellationToken cancellationToken)
    {
        var links = _taken.Ids("NarrativeLinks");
        var narratives = (await db.NarrativeLinks.IgnoreQueryFilters().AsNoTracking().Where(l => links.Contains(l.Id))
                .Select(l => new { l.Id, l.NarrativeId }).ToListAsync(cancellationToken))
            .Where(l => !_taken.Has("Narratives", l.NarrativeId))
            .GroupBy(l => l.NarrativeId).ToDictionary(g => g.Key, g => _taken.LineOf("NarrativeLinks", g.First().Id));
        var narrativeIds = narratives.Keys.ToList();
        var linkedStill = (await db.NarrativeLinks.IgnoreQueryFilters().AsNoTracking().Where(l => narrativeIds.Contains(l.NarrativeId))
                .Select(l => new { l.Id, l.NarrativeId }).ToListAsync(cancellationToken))
            .Where(l => !_taken.Has("NarrativeLinks", l.Id)).Select(l => l.NarrativeId).ToHashSet();
        _keptNarratives.Clear();
        foreach (var kept in narratives.Where(n => linkedStill.Contains(n.Key)))
            _keptNarratives[kept.Key] = kept.Value;

        var photoLinks = _taken.Ids("MugshotLinks");
        var photos = (await db.MugshotLinks.IgnoreQueryFilters().AsNoTracking().Where(l => photoLinks.Contains(l.Id))
                .Select(l => new { l.Id, l.MugshotId, l.OwnerType }).ToListAsync(cancellationToken))
            .Where(l => !_taken.Has("Mugshots", l.MugshotId)).GroupBy(l => l.MugshotId)
            .ToDictionary(g => g.Key, g => (Line: _taken.LineOf("MugshotLinks", g.First().Id), OfArrest: g.Any(l => l.OwnerType == MugshotOwnerTypes.Arrest)));
        var photoIds = photos.Keys.ToList();
        var left = (await db.MugshotLinks.IgnoreQueryFilters().AsNoTracking().Where(l => photoIds.Contains(l.MugshotId))
                .Select(l => new { l.Id, l.MugshotId, l.OwnerType }).ToListAsync(cancellationToken))
            .Where(l => !_taken.Has("MugshotLinks", l.Id)).ToLookup(l => l.MugshotId, l => l.OwnerType);

        var gone = narratives.Where(n => !linkedStill.Contains(n.Key)).Select(n => ("Narratives", n.Key, n.Value))
            .Concat(photos.Where(p => p.Value.OfArrest ? left[p.Key].All(owner => owner == MugshotOwnerTypes.Name) : !left[p.Key].Any())
                .Select(p => ("Mugshots", p.Key, p.Value.Line)))
            .ToList();
        await _walk.FollowAsync(_taken, gone, null, Follows, cancellationToken);
        return gone.Count > 0;
    }

    /// <summary>A record this one takes with it (an incident's case, a name merged into another) that somebody decided should stay.</summary>
    private void CheckOtherLines()
    {
        var kept = order.ScopeLines.Where(l => l.Disposition != CourtOrders.Remove).Select(l => (l.RecordType, l.RecordId))
            .Concat(order.SetAsides.Select(s => (s.RecordType, s.RecordId)))
            .Where(r => r.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord or CourtOrders.IncidentRecord
                or CourtOrders.CaseRecord or CourtOrders.NameRecord);
        foreach (var (type, id) in kept)
            if (_taken.Has(TableOf(type), id))
                Refuse(_taken.LineOf(TableOf(type), id), "Removing it would also remove a record that this order keeps or that was set aside from it.");
    }

    private async Task CheckStopsAsync(CancellationToken cancellationToken)
    {
        foreach (var of in _taken.Tables.ToList())
            foreach (var (store, key) in CourtOrderWalk.Naming(of, CourtOrderKeyRule.Stops))
            {
                var table = _tables[store.Table];
                var column = table.Column(key.Column);
                foreach (var row in await _tables.SelectAsync(table, column, _taken.Ids(of), [column], cancellationToken))
                    if (!_taken.Has(store.Table, CourtOrderTables.KeyOf(table, row)))
                        Refuse(_taken.LineOf(of, CourtOrderTables.ToGuid(row[^1])), StopReason(store.Table));
            }
    }

    private static string StopReason(string table) => table switch
    {
        "EvidenceItems" => "Evidence was taken on it. The system cannot remove a chain of custody yet.",
        "CaseFilingDisclosedItems" => "Something of it was disclosed under a filing that stays.",
        _ => "Another part of the system still names it, and cannot be cleared yet.",
    };

    /// <summary>A name record goes only as its own line, and only when nothing of any agency refers to it (the spec, "Indices").</summary>
    private async Task CheckNamesAsync(CancellationToken cancellationToken)
    {
        var names = _taken.Ids("Names");
        if (names.Count == 0)
            return;
        foreach (var (store, key) in CourtOrderWalk.Naming("Names", CourtOrderKeyRule.RefersTo))
        {
            var table = _tables[store.Table];
            var column = table.Column(key.Column);
            foreach (var row in await _tables.SelectAsync(table, column, names, [column], cancellationToken))
                if (!_taken.Has(store.Table, CourtOrderTables.KeyOf(table, row)))
                    Refuse(_taken.LineOf("Names", CourtOrderTables.ToGuid(row[^1])), "Something that stays still refers to it.");
        }
        foreach (var n in await db.Names.IgnoreQueryFilters().AsNoTracking().Where(n => names.Contains(n.Id) && n.MergedIntoNameId != null)
                     .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value }).ToListAsync(cancellationToken))
            if (!_taken.Has("Names", n.Into))
                Refuse(_taken.LineOf("Names", n.Id), "It was merged into another record, which stays. Undo the merge first, or put that record on the order.");
    }

    /// <summary>Empties every pointer at a removed row in a row that stays, and answers those rows.</summary>
    private async Task<List<(string Table, CourtOrderRow Row)>> EmptyPointersAsync(CancellationToken cancellationToken)
    {
        var rows = new List<(string, CourtOrderRow)>();
        foreach (var of in _taken.Tables.ToList())
            foreach (var (store, key) in CourtOrderWalk.Naming(of, CourtOrderKeyRule.Empties))
            {
                var table = _tables[store.Table];
                var column = table.Column(key.Column);
                foreach (var row in await _tables.SelectAsync(table, column, _taken.Ids(of), [column], cancellationToken))
                {
                    var id = CourtOrderTables.ToGuid(row[0]);
                    if (_taken.Has(store.Table, id))
                        continue;
                    var line = _taken.LineOf(of, CourtOrderTables.ToGuid(row[^1]));
                    var set = new Dictionary<string, object?>(StringComparer.Ordinal) { [column] = null };
                    if (key.TypeColumn is { } type)
                        set[table.Column(type)] = null;
                    var columns = set.Keys.ToList();
                    if (table.Columns("ContentVersion").Count > 0)
                        set[table.Column("ContentVersion")] = Guid.NewGuid();
                    _edits.Add(new CourtOrderEdit(store.Table, id, line, columns, set));
                    rows.Add((store.Table, new CourtOrderRow(line, id, table.KeyColumns[0], id)));
                }
            }
        return rows;
    }

    /// <summary>
    /// The rows that stay and were joined to a removed one: the other side of a link, the owner of a pointer that was emptied,
    /// a narrative another record still links to.
    /// </summary>
    private async Task<List<(string Table, Guid Id, Guid Line)>> NeighboursAsync(
        List<(string Table, CourtOrderRow Row)> emptied, CancellationToken cancellationToken)
    {
        var found = new List<(string Table, Guid Id, Guid Line)>();
        foreach (var table in _taken.Tables.ToList())
            if (CourtOrderStoreCatalog.Find(table) is { Class: not (CourtOrderStoreClass.Copy or CourtOrderStoreClass.Log) })
                found.AddRange(await _walk.NamedByAsync(table, _taken.In(table).Values.ToList(), cancellationToken));
        foreach (var group in emptied.GroupBy(e => e.Table))
        {
            found.AddRange(group.Select(e => (e.Table, e.Row.Id!.Value, e.Row.Line)));
            found.AddRange(await _walk.NamedByAsync(group.Key, group.Select(e => e.Row).ToList(), cancellationToken));
        }
        found.AddRange(_keptNarratives.Select(n => ("Narratives", n.Key, n.Value)));
        return found.Where(n => !_taken.Has(n.Table, n.Id)).DistinctBy(n => (n.Table, n.Id)).ToList();
    }

    /// <summary>
    /// The texts of the records that stay and pointed at a removed one (D23): no code can find a person in prose, and the review
    /// that lets a person read them is PR 5's. Until then one of them refuses the order. A name record and an index entry did
    /// not point at the record, and what each learned from it is deleted; the state's reports are cut by their own rule.
    /// </summary>
    private async Task CheckTextAsync(List<(string Table, Guid Id, Guid Line)> neighbours, CancellationToken cancellationToken)
    {
        var readable = neighbours.Where(n => n.Table != "Names" && CourtOrderStoreCatalog.Find(n.Table) is
            { Class: not (CourtOrderStoreClass.Index or CourtOrderStoreClass.Register or CourtOrderStoreClass.NoPersonData) }).ToList();
        if (readable.Count == 0)
            return;
        CourtOrderKeyRule[] holds = [CourtOrderKeyRule.GoesWith, CourtOrderKeyRule.Stops];
        var held = new CourtOrderRows();
        await _walk.FollowAsync(held, readable, _taken, holds, cancellationToken);
        // Through a link the walk reaches the link's row, not what it links to: a report's narratives, and the requests about it.
        foreach (var link in new[] { "NarrativeLinks", "ReleaseRequestRecordLinks" })
            await _walk.FollowAsync(held,
                (await _walk.NamedByAsync(link, held.In(link).Values.ToList(), cancellationToken))
                    .Where(n => n.Table is "Narratives" or "ReleaseRequests" && !_taken.Has(n.Table, n.Id)).ToList(),
                _taken, holds, cancellationToken);

        foreach (var name in held.Tables.ToList())
        {
            var store = CourtOrderStoreCatalog.Find(name)!;
            if (store.FreeText.Length == 0 || name.StartsWith("Nibrs", StringComparison.Ordinal))
                continue;
            var table = _tables[name];
            var columns = store.FreeText.SelectMany(table.Columns).Distinct().ToList();
            foreach (var row in await _tables.SelectAsync(table, table.KeyColumns[0], held.Ids(name), columns, cancellationToken))
                if (row.Skip(table.KeyColumns.Count).Any(HoldsText))
                    Refuse(held.LineOf(name, CourtOrderTables.ToGuid(row[0])),
                        "A record that stays has text that may speak of it, and somebody has to read that text. The review comes with a later release.");
        }
    }

    private static bool HoldsText(object? value) => value switch
    {
        null => false,
        string text => !string.IsNullOrWhiteSpace(text),
        byte[] bytes => bytes.Length > 0,
        _ => true,
    };

    private CourtOrderSurvivors SurvivorsOf(List<(string Table, Guid Id, Guid Line)> neighbours)
    {
        List<Guid> Of(string table) => neighbours.Where(n => n.Table == table).Select(n => n.Id).Distinct().ToList();
        return new CourtOrderSurvivors(
            Of("Incidents").Union(_incidents.Keys).ToList(), Of("Arrests"), Of("Citations"), Of("Cases"), Of("Names"), Of("Vehicles"),
            Of("FieldContacts"));
    }

    /// <summary>The outbox and the dead letters: an event of a removed row, or of another that names one, would bring it back.</summary>
    private async Task TakeMessagesAsync(CancellationToken cancellationToken)
    {
        var lines = new Dictionary<Guid, Guid>();
        foreach (var row in _taken.Tables.SelectMany(t => _taken.In(t).Values))
            if (row.Id is { } id)
                lines.TryAdd(id, row.Line);
        foreach (var store in CourtOrderStoreCatalog.All.Where(s => CourtOrderStoreRules.For(s, CourtOrders.Remove) == CourtOrderStoreEffect.Searched))
        {
            var table = _tables[store.Table];
            foreach (var (id, names) in await _tables.SearchAsync(table, table.Column("Content"),
                         table.Columns("AggregateId").FirstOrDefault(), lines.Keys, cancellationToken))
                _taken.Add(store.Table, id, lines[names]);
        }
    }

    /// <summary>What can still hold the record and is not reached until a later slice (the audit trail, PR 9): counted, for the certificate.</summary>
    private async Task CountNotClearedAsync(CancellationToken cancellationToken)
    {
        var lines = SubjectTables.SelectMany(t => _taken.In(t).Values).ToDictionary(r => r.Id!.Value, r => r.Line);
        foreach (var (name, column) in new[] { ("AuditTrailEntries", "AggregateId"), ("AuditEntrySubjects", "RecordId") })
        {
            var table = _tables[name];
            foreach (var row in await _tables.SelectAsync(table, table.Column(column), lines.Keys, [table.Column(column)], cancellationToken))
                NotCleared(name, lines[CourtOrderTables.ToGuid(row[^1])], 1);
        }
    }

    /// <summary>The lines whose record not everyone who reads its kind could open: restricted, deleted, or a name that is only a juvenile's.</summary>
    private async Task FindRestrictedAsync(CancellationToken cancellationToken)
    {
        var cases = _taken.Ids("Cases");
        var incidentOf = await db.Cases.IgnoreQueryFilters().AsNoTracking().Where(c => cases.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        var records = _lines.Select(l => l.RecordId).Concat(incidentOf.Values).Distinct().ToList();
        var restricted = (await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking()
                .Where(r => records.Contains(r.RecordId) && r.Restrictions != 0).Select(r => r.RecordId).ToListAsync(cancellationToken))
            .Concat(await db.Set<JuvenileOnlyNameRecord>().IgnoreQueryFilters().AsNoTracking()
                .Where(r => records.Contains(r.NameId)).Select(r => r.NameId).ToListAsync(cancellationToken))
            .ToHashSet();
        foreach (var group in _lines.GroupBy(l => TableOf(l.RecordType)).Where(g => _tables[g.Key].Columns("IsDeleted").Count > 0))
            foreach (var row in await _tables.SelectAsync(_tables[group.Key], "Id", group.Select(l => l.RecordId).ToList(), ["IsDeleted"], cancellationToken))
                if (Convert.ToBoolean(row[^1], System.Globalization.CultureInfo.InvariantCulture))
                    restricted.Add(CourtOrderTables.ToGuid(row[0]));
        _restricted = _lines.Where(l => restricted.Contains(l.RecordId)
                                        || (incidentOf.TryGetValue(l.RecordId, out var incident) && restricted.Contains(incident)))
            .Select(l => l.Id).ToHashSet();
    }

    private void NotCleared(string table, Guid line, int count) =>
        _notCleared[(line, table)] = _notCleared.GetValueOrDefault((line, table)) + count;

    private async Task ListFilesAsync(CancellationToken cancellationToken)
    {
        await ListAsync("Mugshots", "StoragePath", CourtOrderPendingFile.MugshotStore);
        await ListAsync("Attachments", "StorageKey", CourtOrderPendingFile.RecordFileStore);

        async Task ListAsync(string name, string column, string store)
        {
            var table = _tables[name];
            foreach (var row in await _tables.SelectAsync(table, table.KeyColumns[0], _taken.Ids(name), [table.Column(column)], cancellationToken))
            {
                if (row[^1] is not string key || string.IsNullOrWhiteSpace(key))
                    continue;
                var line = _taken.LineOf(name, CourtOrderTables.ToGuid(row[0]));
                if (_filesOf.TryGetValue(line, out var files))
                    files.Add(new CourtOrderJournalFile(store, key));
                else
                    _filesOf[line] = [new CourtOrderJournalFile(store, key)];
                _files.Add(new CourtOrderPendingFile(order.Id, store, key, DateTime.UtcNow));
            }
        }
    }

    public async Task<CourtOrderRemovalResult> DeleteAsync(CancellationToken cancellationToken)
    {
        if (!_planned || _obstacles.Count > 0 || _deleted)
            throw new InvalidOperationException("Only a plan with nothing in its way is carried out, and once.");
        _deleted = true;

        // The pointers first: some are foreign keys, which would hold the row they name.
        foreach (var edit in _edits)
            if (await _tables.UpdateAsync(_tables[edit.Table], edit.Id, edit.Set, cancellationToken) != 1)
                throw Moved();
        foreach (var table in _tables.InDeleteOrder(_taken.Tables))
        {
            var rows = _taken.In(table.Name).Values;
            if (table.HasOwnId)
            {
                if (await _tables.DeleteAsync(table, table.KeyColumns[0], _taken.Ids(table.Name), cancellationToken) != rows.Count())
                    throw Moved();
                continue;
            }
            foreach (var by in rows.GroupBy(r => r.Column))
                await _tables.DeleteAsync(table, by.Key, by.Select(r => r.Of).Distinct().ToList(), cancellationToken);
        }

        var counts = _taken.Tables.SelectMany(t => _taken.In(t).Values.Select(r => (r.Line, Table: t)))
            .Concat(_edits.Where(e => e.Table != "CourtOrderCopiesLeft").DistinctBy(e => (e.Table, e.Id)).Select(e => (e.Line, e.Table)))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => (Found: g.Count(), Cleared: g.Count()));
        foreach (var (at, found) in _notCleared)
            counts[at] = counts.TryGetValue(at, out var c) ? (c.Found + found, c.Cleared) : (found, 0);

        _entries = _lines.ToDictionary(l => l.Id, l => new CourtOrderLineRemoval(Guid.NewGuid(), _restricted.Contains(l.Id)));
        _journaled = _lines.ToDictionary(l => l.Id, JournalOf);
        return new CourtOrderRemovalResult(
            counts.OrderBy(c => c.Key.Table, StringComparer.Ordinal)
                .Select(c => new CourtOrderStoreCount(order.Id, c.Key.Line, c.Key.Table, c.Value.Found, c.Value.Cleared)).ToList(),
            _files, _entries);
    }

    private CourtOrderJournalContent JournalOf(CourtOrderScopeLine line) => new(
        line.RecordType, line.RecordId,
        _taken.Tables.Order(StringComparer.Ordinal)
            .Select(t => (Table: t, Ids: (IReadOnlyList<string>)_taken.In(t).Values.Where(r => r.Line == line.Id)
                .Select(r => r.Id is { } id ? id.ToString("D") : $"{r.Column}={r.Of:D}").Distinct().Order(StringComparer.Ordinal).ToList()))
            .Where(x => x.Ids.Count > 0).ToDictionary(x => x.Table, x => x.Ids),
        _edits.Where(e => e.Line == line.Id).SelectMany(e => e.Columns.Select(c => (e.Table, Column: c, e.Id))).GroupBy(e => (e.Table, e.Column))
            .Select(g => new CourtOrderJournalEmptied(g.Key.Table, g.Key.Column, g.Select(e => e.Id.ToString("D")).Distinct().Order(StringComparer.Ordinal).ToList()))
            .ToList(),
        _filesOf.GetValueOrDefault(line.Id) ?? []);

    /// <summary>Asks again every way the walk came: anything it finds now was written while the order was carried out.</summary>
    private async Task CheckNothingLeftAsync(CancellationToken cancellationToken)
    {
        foreach (var of in _taken.Tables.ToList())
        {
            var ids = _taken.Ids(of);
            if (ids.Count == 0)
                continue;
            if ((await _tables.SelectAsync(_tables[of], _tables[of].KeyColumns[0], ids, [], cancellationToken)).Count > 0)
                throw Moved();
            foreach (var (store, key) in CourtOrderWalk.Naming(of, CourtOrderKeyRule.GoesWith, CourtOrderKeyRule.Empties, CourtOrderKeyRule.Stops))
            {
                var table = _tables[store.Table];
                if ((await _tables.SelectAsync(table, table.Column(key.Column), ids, [], cancellationToken)).Count > 0)
                    throw Moved();
            }
        }
    }

    private static DomainException Moved() => new("court-order.busy",
        "Someone changed a record on this order at the same moment. Nothing was deleted. Try again.");

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (!_deleted)
            throw new InvalidOperationException("Nothing was carried out.");
        // Not all of a removed record's traces are rows: whether a name is only a juvenile subject rests on every record it is on.
        await StampRestrictionsAsync(cancellationToken);
        await CheckNothingLeftAsync(cancellationToken);
        await WriteIntentsAsync(cancellationToken);
        // From here the caller's token no longer stops it: the intents are written, and the commit completes them.
        await transaction.CommitAsync(CancellationToken.None);
        AuditScope.Current?.MarkChangeRowsWritten(); // the order's own change row, now that it is there to stay
        await afterCommit.TryRunAsync(order.Id, CancellationToken.None);
    }

    private async Task StampRestrictionsAsync(CancellationToken cancellationToken)
    {
        var touched = new RecordRestrictionStamper.Touched();
        foreach (var id in _survivors.Incidents)
            touched.Add(RestrictableRecordTypes.Incident, id, contributed: false);
        foreach (var id in _survivors.Arrests)
            touched.Add(RestrictableRecordTypes.Arrest, id, contributed: false);
        foreach (var id in _survivors.Citations)
            touched.Add(RestrictableRecordTypes.Citation, id, contributed: false);
        touched.NameIds.UnionWith(_survivors.Names);
        if (touched.Any)
            await RecordRestrictionStamper.ApplyAsync(db, touched, userId: null, actor: null, db.SaveStampsAsync, cancellationToken);
    }

    /// <summary>
    /// The journal, before the commit (A4): written only afterwards, a crash between the two and a restore to before the order
    /// would bring the records back with nothing knowing. If either home cannot be written, nothing is deleted.
    /// </summary>
    private async Task WriteIntentsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var epoch = await accounts.AuditEpochs.MaxAsync(e => (long?)e.Number, cancellationToken) ?? 0;
            var now = DateTime.UtcNow;
            var entries = _lines.Select(l => new CourtOrderJournalEntry(
                _entries[l.Id].JournalEntryId, order.JurisdictionId, order.AgencyId, order.Id, l.Id, l.Disposition, epoch, _journaled[l.Id], now)).ToList();
            foreach (var entry in entries)
                await journal.WriteIntentAsync(entry, cancellationToken);
            accounts.CourtOrderJournalEntries.AddRange(entries);
            await accounts.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The carried-out journal could not be written, so court order {OrderId} was not carried out.", order.Id);
            throw new DomainException("court-order.journal",
                "The journal of carried-out orders could not be written, so nothing was deleted. Tell whoever runs the system.");
        }
    }

    public async ValueTask DisposeAsync() => await transaction.DisposeAsync();
}
