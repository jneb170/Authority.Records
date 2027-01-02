using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// What goes with a removed record by a rule the catalog's keys cannot say: what lives while a link to it does, the files, the
/// messages, and what names the record inside a content. The removal asks these, and so does the pass after it, which cleans
/// up behind a request that was already running.
/// </summary>
internal static class CourtOrderGather
{
    private static readonly CourtOrderKeyRule[] Follows = [CourtOrderKeyRule.GoesWith];

    /// <summary>The records a reader opens as one: who may open them is who may read the texts of what belongs to them.</summary>
    internal static readonly IReadOnlySet<string> OpenedWhole = new HashSet<string>(StringComparer.Ordinal)
    {
        "Incidents", "Arrests", "Citations", "Cases", "Warrants", "ProtectionOrders", "FieldContacts", "ReleaseRequests", "CallsForService",
    };

    /// <summary>
    /// An agency's own rows beside an entry of an index that the agencies share, whose words can have been learned from a report (roadmap 1.20 PR 10d): each with
    /// the entry it is of. What is taken out of the words changes the row and nothing of the entry, which other agencies read and keep a trail of.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, (string Column, string Table)> LearnedBesideIndex = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["PremiseNotes"] = ("LocationId", "Locations"), ["VehicleStatusEntries"] = ("VehicleId", "Vehicles"),
    };

    /// <summary>
    /// The log each agency keeps of what it printed: a row of it is its agency's own record of a name record that the agencies share. After a
    /// restore, one that another agency wrote before the check hid the record stays, and that agency's administrator is told (the owner,
    /// 28 December 2026; 1.20 PR 4d-2). The print's row first: the rows that say what a print of several covered follow it.
    /// </summary>
    internal static readonly IReadOnlyList<string> LogsOfTheirAgency = ["RecordOutputs", "RecordOutputSubjects"];

    /// <summary>Those of <paramref name="ids"/>, rows of one of <see cref="LogsOfTheirAgency"/>, that are another agency's, each with its agency and its print.</summary>
    public static async Task<List<(Guid Id, Guid AgencyId, Guid OutputId)>> OfOtherAgenciesAsync(
        CourtOrderTables tables, string table, IReadOnlyCollection<Guid> ids, Guid agencyId, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return [];
        var at = tables[table];
        var output = table == "RecordOutputs" ? at.KeyColumns[0] : at.Column("RecordOutputId");
        return (await tables.SelectAsync(at, at.KeyColumns[0], ids, [at.Column("AgencyId"), output], cancellationToken))
            .Select(r => (Id: CourtOrderTables.ToGuid(r[0]), AgencyId: CourtOrderTables.ToGuid(r[^2]), OutputId: CourtOrderTables.ToGuid(r[^1])))
            .Where(r => r.AgencyId != agencyId).ToList();
    }

    /// <summary>What each of <paramref name="rows"/> belongs to, and what that does, up to the records a reader opens as one.</summary>
    public static async Task<Dictionary<(string Table, Guid Id), List<(string Table, Guid Id)>>> OwnersAsync(
        AppDbContext db, CourtOrderWalk walk, IReadOnlyCollection<(string Table, Guid Id)> rows, CancellationToken cancellationToken)
    {
        var owners = rows.ToDictionary(r => r, _ => new List<(string Table, Guid Id)>());
        var next = rows;
        while (next.Count > 0)
        {
            var found = new List<(string Table, Guid Id)>();
            foreach (var group in next.Where(r => !OpenedWhole.Contains(r.Table) && !LearnedBesideIndex.ContainsKey(r.Table)).GroupBy(r => r.Table).ToList())
            {
                var ids = group.Select(r => r.Id).ToList();
                // A narrative belongs to the reports that link to it.
                var links = group.Key == "Narratives"
                    ? (await db.NarrativeLinks.IgnoreQueryFilters().AsNoTracking().Where(l => ids.Contains(l.NarrativeId))
                        .Select(l => new { l.NarrativeId, l.Id }).ToListAsync(cancellationToken)).Select(l => (Id: l.NarrativeId, Of: "NarrativeLinks", OfId: l.Id)).ToList()
                    : await walk.OwnersAsync(group.Key, ids, cancellationToken);
                foreach (var (id, of, ofId) in links)
                {
                    owners[(group.Key, id)].Add((of, ofId));
                    if (owners.TryAdd((of, ofId), []))
                        found.Add((of, ofId));
                }
            }
            next = found;
        }
        return owners;
    }

    /// <summary>
    /// Narratives and photographs live while a link to them does. A narrative goes with its last link. A photograph goes when it
    /// was the removed arrest's and no other arrest's, with its link to the person's name record; one that is another arrest's
    /// too stays that arrest's (the spec, "Links and shared rows"). What another system was sent goes with each person it named (1G.0, D32), and what it said back of the record (D24).
    /// Answers whether anything was added.
    /// </summary>
    /// <param name="keptNarratives">Set to the narratives that stay because a surviving record links to them too, each with its line.</param>
    public static async Task<bool> TakeSharedAsync(
        AppDbContext db, CourtOrderWalk walk, CourtOrderRows taken, Dictionary<Guid, Guid> keptNarratives, CancellationToken cancellationToken)
    {
        var links = taken.Ids("NarrativeLinks");
        var narratives = (await db.NarrativeLinks.IgnoreQueryFilters().AsNoTracking().Where(l => links.Contains(l.Id))
                .Select(l => new { l.Id, l.NarrativeId }).ToListAsync(cancellationToken))
            .Where(l => !taken.Has("Narratives", l.NarrativeId))
            .GroupBy(l => l.NarrativeId).ToDictionary(g => g.Key, g => taken.LineOf("NarrativeLinks", g.First().Id));
        var narrativeIds = narratives.Keys.ToList();
        var linkedStill = (await db.NarrativeLinks.IgnoreQueryFilters().AsNoTracking().Where(l => narrativeIds.Contains(l.NarrativeId))
                .Select(l => new { l.Id, l.NarrativeId }).ToListAsync(cancellationToken))
            .Where(l => !taken.Has("NarrativeLinks", l.Id)).Select(l => l.NarrativeId).ToHashSet();
        keptNarratives.Clear();
        foreach (var kept in narratives.Where(n => linkedStill.Contains(n.Key)))
            keptNarratives[kept.Key] = kept.Value;

        var photoLinks = taken.Ids("MugshotLinks");
        var photos = (await db.MugshotLinks.IgnoreQueryFilters().AsNoTracking().Where(l => photoLinks.Contains(l.Id))
                .Select(l => new { l.Id, l.MugshotId, l.OwnerType }).ToListAsync(cancellationToken))
            .Where(l => !taken.Has("Mugshots", l.MugshotId)).GroupBy(l => l.MugshotId)
            .ToDictionary(g => g.Key, g => (Line: taken.LineOf("MugshotLinks", g.First().Id), OfArrest: g.Any(l => l.OwnerType == MugshotOwnerTypes.Arrest)));
        var photoIds = photos.Keys.ToList();
        var left = (await db.MugshotLinks.IgnoreQueryFilters().AsNoTracking().Where(l => photoIds.Contains(l.MugshotId))
                .Select(l => new { l.Id, l.MugshotId, l.OwnerType }).ToListAsync(cancellationToken))
            .Where(l => !taken.Has("MugshotLinks", l.Id)).ToLookup(l => l.MugshotId, l => l.OwnerType);

        // What was sent of a record that stays says who was on it then: it goes with the line of the ledger that names a person who goes.
        var named = taken.Ids("InterfaceLedgerPeople");
        var said = (await (from entry in db.InterfaceLedgerEntries.IgnoreQueryFilters().AsNoTracking()
                           from person in entry.People
                           where named.Contains(person.Id)
                           join content in db.InterfaceSentContents.IgnoreQueryFilters() on entry.MessageId equals content.MessageId
                           where content.RecordId == entry.RecordId
                           select new { PersonId = person.Id, content.Id }).ToListAsync(cancellationToken))
            .Where(c => !taken.Has("InterfaceSentContents", c.Id)).DistinctBy(c => c.Id).ToList();

        // What the other system says of such a record is of whoever it was told of: a booking number leads to them there.
        var says = (await (from entry in db.InterfaceLedgerEntries.IgnoreQueryFilters().AsNoTracking()
                           from person in entry.People
                           where named.Contains(person.Id)
                           join reference in db.InterfaceOutsideReferences.IgnoreQueryFilters()
                               on new { entry.RecordId, entry.ConnectionId } equals new { reference.RecordId, reference.ConnectionId }
                           select new { PersonId = person.Id, reference.Id }).ToListAsync(cancellationToken))
            .Where(r => !taken.Has("InterfaceOutsideReferences", r.Id)).DistinctBy(r => r.Id).ToList();

        var gone = narratives.Where(n => !linkedStill.Contains(n.Key)).Select(n => ("Narratives", n.Key, n.Value))
            .Concat(photos.Where(p => p.Value.OfArrest ? left[p.Key].All(owner => owner == MugshotOwnerTypes.Name) : !left[p.Key].Any())
                .Select(p => ("Mugshots", p.Key, p.Value.Line)))
            .Concat(said.Select(c => ("InterfaceSentContents", c.Id, taken.LineOf("InterfaceLedgerPeople", c.PersonId))))
            .Concat(says.Select(r => ("InterfaceOutsideReferences", r.Id, taken.LineOf("InterfaceLedgerPeople", r.PersonId))))
            .ToList();
        await walk.FollowAsync(taken, gone, null, Follows, cancellationToken);
        return gone.Count > 0;
    }

    /// <summary>
    /// The aliases and the further birth dates that a merge of a removed name record added to the other one, to keep a name or a date that is no longer the first. The merge was
    /// undone, which took them off that record and left the rows; once the merge is gone as well, nothing says whose name it was. So does what a later merge
    /// added of the same name, while the other record went by it (roadmap 1.29, D15). And so does what was typed of them as an organization's contact while the merge stood,
    /// which names the other record.
    /// </summary>
    public static async Task TakeKeptByMergesAsync(
        AppDbContext db, RecordAccess access, CourtOrderWalk walk, CourtOrderRows taken, CancellationToken cancellationToken)
    {
        var going = new List<(string Table, Guid Id, Guid Line)>();
        var ids = taken.Ids("NameMerges");
        var given = new Queue<(KeptByMerge Merge, Guid Line)>((await KeptByMerge.ReadAsync(db, m => ids.Contains(m.Id), cancellationToken)).Select(m => (m, taken.LineOf("NameMerges", m.Id))));
        foreach (var (merge, line) in given)
            going.AddRange(merge.Added.Select(a => (a.Table, a.ItemId, line)));
        going.AddRange((await CourtOrderPastValues.TypedAsContactAsync(db, access, ids, taken.Ids("Names").ToHashSet(), cancellationToken))
            .Select(f => ("IndexFacts", f.FactId, taken.LineOf("Names", f.NameId))));

        var seen = ids.ToHashSet();
        while (given.TryDequeue(out var next))
        {
            var (merge, line) = next;
            if (merge.Gave.Count == 0)
                continue;
            var (holder, from, to) = (merge.SurvivorId, merge.MergedAtUtc, merge.UndoneAtUtc);
            foreach (var later in await KeptByMerge.ReadAsync(db, m => (m.SurvivorNameId == holder || m.RetiredNameId == holder) && m.MergedAtUtc >= from, cancellationToken))
            {
                if (seen.Contains(later.Id) || later.MergedAtUtc > to)
                    continue;
                going.AddRange((await later.SayingAsync(db, merge.Gave, holder, cancellationToken)).Select(a => (a.Table, a.ItemId, line)));
                // Handed on to a third record, which went by it in turn.
                if (later.RetiredId == holder && later.Gave.Where(g => merge.Gave.GetValueOrDefault(g.Key) == g.Value).ToDictionary() is { Count: > 0 } handedOn && seen.Add(later.Id))
                    given.Enqueue((later with { Gave = handedOn }, line));
            }
        }
        await walk.FollowAsync(taken, going, null, Follows, cancellationToken);
    }

    private static readonly string EditOfAName = typeof(NameDetailsUpdatedDomainEvent).FullName + ",";

    /// <summary>
    /// The outbox and the dead letters: an event of a removed row, or of another that names one, would bring it back; and one of a
    /// record whose text was redacted carries the text as it was (D23).
    /// </summary>
    /// <param name="changed">The rows that stay whose text changed, and the records they belong to, each with its line.</param>
    /// <param name="ofPastValues">
    /// The names that stay and lose a past value, each with its line: the event of an edit says all that the name held then (roadmap 1.29, D19). What one that was not delivered
    /// yet had to do for the index is done again after.
    /// </param>
    public static async Task TakeMessagesAsync(
        CourtOrderTables tables, CourtOrderRows taken, IReadOnlyDictionary<Guid, Guid> changed, IReadOnlyDictionary<Guid, Guid> ofPastValues, CancellationToken cancellationToken)
    {
        var lines = new Dictionary<Guid, Guid>(changed);
        foreach (var row in taken.Tables.SelectMany(t => taken.In(t).Values))
            if (row.Id is { } id)
                lines.TryAdd(id, row.Line);
        foreach (var store in CourtOrderStoreCatalog.All.Where(s => CourtOrderStoreRules.For(s, CourtOrders.Remove) == CourtOrderStoreEffect.Searched))
        {
            var table = tables[store.Table];
            foreach (var (id, names) in await tables.SearchAsync(table, table.Column("Content"),
                         table.Columns("AggregateId").FirstOrDefault(), lines.Keys, cancellationToken))
                taken.Add(store.Table, id, lines[names]);
            var ofNames = (await tables.SearchAsync(table, table.Column("Content"), table.Columns("AggregateId").FirstOrDefault(), ofPastValues.Keys.ToList(), cancellationToken))
                .ToDictionary(m => m.Id, m => m.Names);
            foreach (var row in await tables.SelectAsync(table, table.KeyColumns[0], ofNames.Keys, [table.Column("Type")], cancellationToken))
                if (((string)row[^1]!).StartsWith(EditOfAName, StringComparison.Ordinal) && CourtOrderTables.ToGuid(row[0]) is var id)
                    taken.Add(store.Table, id, ofPastValues[ofNames[id]]);
        }
    }

    /// <summary>The files of the photographs and attachments taken, each with the line that takes it. Read before their rows go.</summary>
    public static async Task<List<(Guid Line, string Store, string Key)>> FilesAsync(
        CourtOrderTables tables, CourtOrderRows taken, CancellationToken cancellationToken)
    {
        var files = new List<(Guid, string, string)>();
        foreach (var (name, column, store) in new[]
                 {
                     ("Mugshots", "StoragePath", CourtOrderPendingFile.MugshotStore), ("Attachments", "StorageKey", CourtOrderPendingFile.RecordFileStore),
                 })
        {
            var table = tables[name];
            foreach (var row in await tables.SelectAsync(table, table.KeyColumns[0], taken.Ids(name), [table.Column(column)], cancellationToken))
                if (row[^1] is string key && !string.IsNullOrWhiteSpace(key))
                    files.Add((taken.LineOf(name, CourtOrderTables.ToGuid(row[0])), store, key));
        }
        return files;
    }

    /// <summary>
    /// Whether anything that stays still names a removed record inside a content, where no key says so: a decision on a release
    /// copy, a blotter, a report to the state.
    /// </summary>
    public static async Task<bool> NamedInContentAsync(
        AppDbContext db, CourtOrderTables tables, CourtOrderRows taken, Guid agencyId, CancellationToken cancellationToken)
    {
        var inKeys = LinesInKeys(taken).Keys;
        if (inKeys.Count > 0)
            foreach (var (name, column) in Keyed.Append(("PreparedPublicOutputs", nameof(PreparedPublicOutput.ContentJson))))
                if ((await tables.SearchAsync(tables[name], tables[name].Column(column), null, inKeys, cancellationToken)).Count > 0)
                    return true;
        var reported = taken.Ids("Arrests").Concat(taken.Ids("Citations")).Concat(taken.Ids("Incidents")).ToList();
        if (reported.Count == 0)
            return false;
        var written = reported.Select(id => id.ToString("D")).ToList();
        return await db.NibrsSubmissions.IgnoreQueryFilters().AsNoTracking().Where(s => s.AgencyId == agencyId)
            .AnyAsync(s => (s.IncludedReports != null && written.Any(w => s.IncludedReports.Contains(w)))
                           || s.Items.Any(i => (i.SourceId != null && reported.Contains(i.SourceId.Value))
                                               || (i.ContributingRecords != null && written.Any(w => i.ContributingRecords.Contains(w)))),
                cancellationToken);
    }

    /// <summary>Whether a month's report to the state is being prepared now: it may already have read a record that is about to go.</summary>
    public static Task<bool> PreparingAsync(AppDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        db.NibrsSubmissions.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(s => s.AgencyId == agencyId && s.Status == NibrsSubmissionStatus.Preparing, cancellationToken);

    /// <summary>A request to dispose of evidence and its terms: the rows of one that belong to no single item on it.</summary>
    public static readonly IReadOnlyList<string> EvidenceRequestTables = [EvidenceRequests, "EvidenceDispositionTerms"];

    public const string EvidenceRequests = "EvidenceDispositionRequests";
    public const string EvidenceRequestItems = "EvidenceDispositionItems";

    /// <summary>
    /// Those of the rows the journal names that are there for as long as a request to dispose of evidence is: the request itself, its terms, and what the
    /// print log has of it. None goes on the journal's word: they go with the request, once nothing on it stays.
    /// </summary>
    public static async Task<HashSet<(string Table, Guid Id)>> WithRequestsAsync(
        CourtOrderTables tables, IReadOnlyCollection<(string Table, Guid Id)> journaled, CancellationToken cancellationToken)
    {
        var with = journaled.Where(r => EvidenceRequestTables.Contains(r.Table)).ToHashSet();
        var requests = with.Where(r => r.Table == EvidenceRequests).Select(r => r.Id).ToHashSet();
        if (requests.Count == 0)
            return with;
        var prints = tables[Prints];
        var named = journaled.Where(r => r.Table == Prints).Select(r => r.Id).Distinct().ToList();
        with.UnionWith((await tables.SelectAsync(prints, prints.KeyColumns[0], named, [prints.Column("SubjectId")], cancellationToken))
            .Where(row => row[^1] is not null && requests.Contains(CourtOrderTables.ToGuid(row[^1]))).Select(row => (Prints, CourtOrderTables.ToGuid(row[0]))));
        return with;
    }

    private const string Prints = "RecordOutputs";

    /// <summary>
    /// Those of <paramref name="requests"/> that hold an item that is not <paramref name="going"/>: such a request stays, with its terms and what it holds of
    /// that item (roadmap 1.20 PR 4d). The journal can name one: a restored backup brought it back, and an item was put on it since, or another line of the
    /// order, which cannot be removed again yet, has an item on it.
    /// </summary>
    public static async Task<HashSet<Guid>> RequestsKeptAsync(
        CourtOrderTables tables, CourtOrderRows going, IReadOnlyCollection<Guid> requests, CancellationToken cancellationToken)
    {
        var items = tables[EvidenceRequestItems];
        var request = items.Column("EvidenceDispositionRequestId");
        return (await tables.SelectAsync(items, request, requests, [request], cancellationToken))
            .Where(row => !going.Has(items.Name, CourtOrderTables.ToGuid(row[0])))
            .Select(row => CourtOrderTables.ToGuid(row[^1])).ToHashSet();
    }

    /// <summary>
    /// Columns that hold a key made of a record's id, "arrest.{id}.charge.{id}", "citation.{id}.name.{name id}" or
    /// "name.{id}.child": what was decided or confirmed about it for a release copy (IncidentReleaseBuilder) or a blotter (MediaBlotter).
    /// </summary>
    public static readonly IReadOnlyList<(string Table, string Column)> Keyed =
        [("ReleaseCopyDecisions", "ElementKey"), ("ReleaseCopyConfirmations", "Key"), ("PreparedPublicOutputDecisions", "Key")];

    /// <summary>The removed rows such a key can be made of, each with the line that takes it.</summary>
    public static Dictionary<Guid, Guid> LinesInKeys(CourtOrderRows taken) =>
        new[] { "Arrests", "Citations", "Incidents", "Names", "NameInvolvements", "Narratives" }
            .SelectMany(t => taken.Ids(t).Select(id => (Id: id, Line: taken.LineOf(t, id)))).ToDictionary(x => x.Id, x => x.Line);

    /// <summary>Whether a key is made of one of these ids, written with or without its hyphens.</summary>
    public static bool IsAbout(string key, IEnumerable<Guid> ids)
    {
        var digits = key.Replace("-", string.Empty, StringComparison.Ordinal);
        return ids.Any(id => digits.Contains(id.ToString("N"), StringComparison.OrdinalIgnoreCase));
    }
}
