using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Organizations.People;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <summary>
/// Reads the history of one person or organization for one reader (roadmap 1.29, D10, D11, D13, D15). In this order, which is what keeps it from telling more than the
/// record and its reports would: whether the reader may open the name at all; then every fact and every detail row they may not see is dropped; and only then are first
/// entries, kinds, dates, the clock and both answers worked out, from what is left (<see cref="IndexHistoryEntries"/>).
/// <para>
/// It asks for no permission of its own but to read names: the request on it does (PR 5a), which also says who recorded an entry and which report it came from only as
/// the name's own detail rows do. The five descriptors stay in the name's list of descriptions until PR 2b and are read there.
/// </para>
/// </summary>
internal sealed class NameHistoryReader
{
    /// <summary>A longer chain of merges is a fault in the data, as <see cref="ScreenPseudonyms"/> takes it.</summary>
    private const int MaxMerges = 10;

    private sealed record Merge(Guid Id, Guid Survivor, Guid Retired, DateTime MergedAtUtc, DateTime? UndoneAtUtc)
    {
        public IndexMergeSpan Span => new(MergedAtUtc, UndoneAtUtc, Retired, Survivor);
    }

    /// <summary>What a merge did to one detail row, one of <see cref="NameMergeEntryKinds"/>.</summary>
    /// <param name="RowKind">What sort of row, one of <see cref="NameProfileItemKinds"/>, where the merge wrote that down.</param>
    private sealed record RowMerge(Guid ItemId, string Kind, string? RowKind, Merge Merge)
    {
        /// <summary>The merge made the row, to keep a name or a date of birth that is no longer the first.</summary>
        public bool IsAdding => Kind is NameMergeEntryKinds.AddedAlias or NameMergeEntryKinds.AddedDateOfBirth;
    }

    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _user;
    private readonly bool _tellsErrors;
    private readonly CancellationToken _cancellationToken;

    /// <summary>The records the history is of: the one asked for and those merged into it, that the reader may open.</summary>
    private Dictionary<Guid, Name> _names = [];

    /// <summary>Every merge with one of them, the oldest first.</summary>
    private List<Merge> _merges = [];

    /// <summary>What these merges did to detail rows, and those that had come to the other record before it was merged into one of them (<see cref="ReadMergesBehindAsync"/>).</summary>
    private ILookup<Guid, RowMerge> _mergesOfRow = Enumerable.Empty<RowMerge>().ToLookup(m => m.ItemId);

    /// <summary>The records, of all those merges, that the reader may be told of: they may open it, and it is nobody whom they are only shown a pseudonym of (D17).</summary>
    private HashSet<Guid> _told = [];

    /// <summary>The undone merges with any other record: what they gave, and that there was one, are that record's to tell.</summary>
    private HashSet<Merge> _closedMerges = [];

    /// <summary>For an undone merge, the records that what it brought can have come from first, other than through one that is not told of.</summary>
    private Dictionary<Merge, HashSet<Guid>> _broughtFrom = [];

    private List<NameProfileItem> _rows = [];
    private List<IndexFact> _facts = [];

    /// <summary>The facts among those that the reader may not see.</summary>
    private HashSet<Guid> _hidden = [];

    /// <summary>The record each employer and each contact was merged into, where it was.</summary>
    private Dictionary<Guid, Guid> _namesNow = [];

    /// <summary>By the fact: the employer or the contact it means, where it names another record that this one was merged into then (<see cref="ReadNamesMeantAsync"/>).</summary>
    private readonly Dictionary<Guid, Guid> _namesMeant = [];

    /// <summary>For such a fact, the records that its row named then instead: the ones that the one it means had been merged into.</summary>
    private readonly Dictionary<Guid, HashSet<Guid>> _namedThen = [];

    private DateTime _beganAtUtc;

    private NameHistoryReader(IApplicationDbContext db, ICurrentUserContext user, bool tellsErrors, CancellationToken cancellationToken) =>
        (_db, _user, _tellsErrors, _cancellationToken) = (db, user, tellsErrors, cancellationToken);

    /// <summary>Null where the name is not there for the reader, as its page answers.</summary>
    /// <param name="tellsErrors">The reader may be told that a value was wrong (D18). Without it they get neither such a value nor what the record showed on a day.</param>
    public static Task<IndexHistory?> ReadAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid nameId, bool tellsErrors, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(user);
        return new NameHistoryReader(db, user, tellsErrors, cancellationToken).ReadAsync(nameId);
    }

    private async Task<IndexHistory?> ReadAsync(Guid nameId)
    {
        var access = _db.Access;
        if (!access.CanReadNames)
            return null;
        await ReadNamesAsync(nameId);
        // The name's own filters: deleted, another jurisdiction's, or only a juvenile subject whom the reader may not see (roadmap 1.3, D15).
        if (!_names.ContainsKey(nameId))
            return null;

        var withheld = await ReadMergesAsync(nameId);
        await ReadRowsAsync(access);
        await ReadFactsAsync(access);
        await ReadNamesNowAsync();

        _beganAtUtc = await _db.IndexFactStates.AsNoTracking().Select(s => (DateTime?)s.BeganAtUtc).SingleOrDefaultAsync(_cancellationToken) ?? DateTime.MinValue;
        var days = await IndexFactDays.ReadAsync(_db, _facts.Select(f => f.RecordedByAgencyId).Concat(_names.Values.Select(n => (Guid?)n.AgencyId))
            .Concat(_rows.OfType<NameOrganizationContact>().Select(c => (Guid?)c.RecordedByAgencyId)).Append(access.AgencyId), _cancellationToken);
        var held = await HeldAsync(nameId, withheld);
        var sealedReports = await IndexFactOrder.SealedReportsAsync(
            _db, _facts.Select(f => f.SourceOwnerId).Concat(_facts.Select(f => f.AlsoSourceOwnerId)).Concat(_rows.Select(r => r.SourceOwnerId)), _cancellationToken);
        var entries = new IndexHistoryEntries(
            days, sealedReports, _merges.Where(IsTold).Select(m => m.Id).ToHashSet(), _namesNow, _tellsErrors, _namesMeant);
        var facts = _facts.ToLookup(f => (f.ItemId ?? f.SubjectId, f.Field));
        var shown = await ShownAsync(access, held);

        IReadOnlyList<IndexHistoryEntry> Said(IndexHeld h, bool asShown)
        {
            // Whoever is not told who a protected victim is gets no history of what would tell them, and no word that there is one (D17).
            var of = withheld && h.Field.Protects ? [] : facts[(h.ItemId ?? h.RecordId, h.Field.Key)];
            return [.. entries.Of(h, [.. of.Where(f => !_hidden.Contains(f.Id))], [.. of.Where(f => _hidden.Contains(f.Id))], asShown)
                .Select(e => e with { RecordId = _told.Contains(e.RecordId) ? e.RecordId : h.RecordId })];
        }

        return new IndexHistory(
            nameId, Fields(nameId, held, days, h => Said(h, asShown: false), shown),
            _tellsErrors ? Trails(held, days, h => [.. Said(h, asShown: true).Select(e => shown(h.Field, e))]) : null,
            day => days.EndOf(_names[nameId].JurisdictionId, access.AgencyId, day));
    }

    private bool IsTold(Merge merge) => _told.Contains(merge.Survivor) && _told.Contains(merge.Retired);

    private bool Touches(Merge merge) => _names.ContainsKey(merge.Survivor) || _names.ContainsKey(merge.Retired);

    // ---- What is read ----

    private async Task ReadNamesAsync(Guid nameId)
    {
        var ids = new HashSet<Guid> { nameId };
        var into = ids.ToList();
        for (var hop = 0; hop < MaxMerges && into.Count > 0; hop++)
        {
            var survivors = into;
            // Through a record the reader may not open too: what was merged into that one is theirs by its own right.
            into = (await _db.Names.AsNoTracking().ReadToDecide(_db.Access)
                .Where(n => n.MergedIntoNameId != null && survivors.Contains(n.MergedIntoNameId.Value)).Select(n => n.Id).ToListAsync(_cancellationToken)).Where(ids.Add).ToList();
        }
        _names = await _db.Names.AsNoTracking().Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, _cancellationToken);
    }

    /// <summary>
    /// The merges, and which of their records the reader may be told of. Answers whether the name itself is somebody whom they are only shown a pseudonym of. Then it is read
    /// as if nothing had ever been merged with it: the records merged into it would say the same kind of thing of the same person, and to leave out of them only what tells
    /// who it is would say that there is something to leave out.
    /// </summary>
    private async Task<bool> ReadMergesAsync(Guid nameId)
    {
        var names = _names.Keys.ToList();
        _merges = await MergesAsync(_db.NameMerges.Where(m => names.Contains(m.SurvivorNameId) || names.Contains(m.RetiredNameId)));
        var behind = await ReadMergesBehindAsync();
        var all = _merges.Concat(behind.SelectMany(b => b.Value)).DistinctBy(m => m.Id).ToList();

        var others = all.SelectMany(m => new[] { m.Survivor, m.Retired }).Where(id => !_names.ContainsKey(id)).Distinct().ToList();
        var open = others.Count == 0 ? [] : await _db.Names.AsNoTracking().Where(n => others.Contains(n.Id)).Select(n => n.Id).ToListAsync(_cancellationToken);
        var hidden = await ScreenPseudonyms.HiddenAmongAsync(_db, _user, [nameId, .. open], _cancellationToken);
        var withheld = hidden.Contains(nameId);
        if (withheld)
        {
            _names = new() { [nameId] = _names[nameId] };
            _merges.RemoveAll(m => m.Survivor != nameId && m.Retired != nameId);
        }
        _told = [.. _names.Keys, .. withheld ? [] : open.Where(id => !hidden.Contains(id))];
        foreach (var (merge, before) in behind)
        {
            var from = _broughtFrom[merge] = [merge.Retired];
            foreach (var earlier in before)
                if (from.Contains(earlier.Survivor) && _told.Contains(earlier.Retired))
                    from.Add(earlier.Retired);
        }
        _closedMerges = _merges.Where(m => m.UndoneAtUtc is not null && !IsTold(m)).ToHashSet();
        if (all.Count == 0)
            return withheld;

        string[] kinds =
        [
            NameMergeEntryKinds.ProfileItem, NameMergeEntryKinds.AddedAlias, NameMergeEntryKinds.AddedDateOfBirth, NameMergeEntryKinds.RemovedDateOfBirth,
            NameMergeEntryKinds.RemovedContact,
        ];
        var byId = all.ToDictionary(m => m.Id);
        var ids = byId.Keys.ToList();
        _mergesOfRow = (await _db.NameMerges.AsNoTracking().Where(m => ids.Contains(m.Id))
                .SelectMany(m => m.Entries.Where(e => e.ItemId != null && kinds.Contains(e.Kind)), (m, e) => new { m.Id, e.Kind, e.Detail, ItemId = e.ItemId!.Value })
                .ToListAsync(_cancellationToken))
            .Select(e => new RowMerge(e.ItemId, e.Kind, e.Detail, byId[e.Id])).OrderBy(e => e.Merge.MergedAtUtc).ToLookup(e => e.ItemId);
        return withheld;
    }

    /// <summary>
    /// For each undone merge into one of these records, the merges that had been made into the other record by then, and into those, the nearest first: what it brought can have
    /// been theirs. Of a merge that stands they are among the records themselves.
    /// </summary>
    private async Task<Dictionary<Merge, List<Merge>>> ReadMergesBehindAsync()
    {
        var behind = _merges.Where(m => m.UndoneAtUtc is not null && _names.ContainsKey(m.Survivor)).ToDictionary(m => m, _ => new List<Merge>());
        var into = behind.Keys.ToDictionary(m => m, m => new HashSet<Guid> { m.Retired });
        for (var hop = 0; hop < MaxMerges && into.Values.Any(records => records.Count > 0); hop++)
        {
            var records = into.Values.SelectMany(r => r).Distinct().ToList();
            var read = await MergesAsync(_db.NameMerges.Where(m => records.Contains(m.SurvivorNameId)));
            foreach (var (merge, before) in behind)
            {
                var found = read.Where(m => into[merge].Contains(m.Survivor) && m.Span.Holds(merge.MergedAtUtc) && !before.Contains(m)).ToList();
                before.AddRange(found);
                into[merge] = [.. found.Select(m => m.Retired)];
            }
        }
        return behind;
    }

    private async Task<List<Merge>> MergesAsync(IQueryable<NameMerge> merges) =>
        [.. (await merges.AsNoTracking().Select(m => new { m.Id, m.SurvivorNameId, m.RetiredNameId, m.MergedAtUtc, m.UnmergedAtUtc }).ToListAsync(_cancellationToken))
            .OrderBy(m => m.MergedAtUtc).Select(m => new Merge(m.Id, m.SurvivorNameId, m.RetiredNameId, m.MergedAtUtc, m.UnmergedAtUtc))];

    /// <summary>
    /// The detail rows on these records, removed ones too, but not one learned from a report closed to the reader, which their pages leave out whole; and, for what a
    /// record showed on a day, those a merge has moved since to or from another record the reader may open.
    /// </summary>
    private async Task ReadRowsAsync(RecordAccess access)
    {
        var names = _names.Keys.ToList();
        await AddAsync(NameProfileItemKinds.Alias, n => n.Aliases);
        await AddAsync(NameProfileItemKinds.AdditionalDateOfBirth, n => n.AdditionalDatesOfBirth);
        await AddAsync(NameProfileItemKinds.Identifier, n => n.Identifiers);
        await AddAsync(NameProfileItemKinds.ScarMarkTattoo, n => n.ScarsMarksTattoos);
        await AddAsync(NameProfileItemKinds.Address, n => n.Addresses);
        await AddAsync(NameProfileItemKinds.Email, n => n.Emails);
        await AddAsync(NameProfileItemKinds.Employer, n => n.Employers);
        await AddAsync(NameProfileItemKinds.OrganizationContact, n => n.OrganizationContacts);

        // What an undone merge with a record that is not told of added says who that is, whichever record it has come to since.
        _rows = [.. _rows.Where(r => !_mergesOfRow[r.Id].Any(m => m.IsAdding && m.Merge.UndoneAtUtc is not null && !IsTold(m.Merge))).OrderBy(r => r.RecordedAtUtc).ThenBy(r => r.Id)];

        async Task AddAsync<T>(string kind, Expression<Func<Name, IEnumerable<T>>> of) where T : NameProfileItem
        {
            var here = await _db.Names.AsNoTracking().Where(n => names.Contains(n.Id)).SelectMany(of).WhereSourceAllows(access, i => i.SourceOwnerId).ToListAsync(_cancellationToken);
            _rows.AddRange(here);
            // Not one that had come from a record that is not told of: it is back there.
            var elsewhere = !_tellsErrors ? [] : _mergesOfRow
                .Where(r => r.Any(m => m.Kind == NameMergeEntryKinds.ProfileItem && (m.RowKind ?? kind) == kind && Touches(m.Merge)) && r.All(m => m.IsAdding || IsTold(m.Merge)))
                .Select(r => r.Key).Except(here.Select(i => i.Id)).ToList();
            if (elsewhere.Count > 0)
                _rows.AddRange(await _db.Names.AsNoTracking().SelectMany(of).Where(i => elsewhere.Contains(i.Id)).WhereSourceAllows(access, i => i.SourceOwnerId).ToListAsync(_cancellationToken));
        }
    }

    /// <summary>The facts of these records and rows, and which of them the reader may not see.</summary>
    private async Task ReadFactsAsync(RecordAccess access)
    {
        var (names, rows) = (_names.Keys.ToList(), _rows.Select(r => r.Id).ToList());
        _facts = await _db.IndexFacts.AsNoTracking().Where(f => names.Contains(f.SubjectId) && f.ItemId == null).ToListAsync(_cancellationToken);
        if (rows.Count > 0)
            _facts.AddRange(await _db.IndexFacts.AsNoTracking().Where(f => f.ItemId != null && rows.Contains(f.ItemId.Value)).ToListAsync(_cancellationToken));

        await ReadNamesMeantAsync();

        var closedReports = await AgencyScopeExtensions.ClosedSourcesAsync(
            access, _facts.Select(f => f.SourceOwnerId).Concat(_facts.Select(f => f.AlsoSourceOwnerId)), _cancellationToken);
        bool IsClosed(Guid? report) => report is { } id && closedReports.Contains(id);

        // What a custodian closed with a sealed record is a custodian's alone, of the agency whose order it is (D16).
        var lines = _facts.Select(f => f.ClosedByOrderLineId).OfType<Guid>().Distinct().ToList();
        var ownLines = lines.Count == 0 || access.SealedRecordsHidden ? []
            : await _db.CourtOrders.AsNoTracking().SelectMany(o => o.ScopeLines).Where(l => lines.Contains(l.Id)).Select(l => l.Id).ToHashSetAsync(_cancellationToken);

        // A contact whom the reader may not see is not shown at all: a row with no name would still say that someone holds the part.
        var contacts = _rows.OfType<NameOrganizationContact>().ToDictionary(c => c.Id);
        var ofContacts = _facts.Where(f => f.ItemId is { } row && contacts.ContainsKey(row)).ToList();
        var people = contacts.Values.Select(c => c.ContactNameId).Concat(ofContacts.Select(OtherNameOf).OfType<Guid>())
            .Concat(ofContacts.SelectMany(f => _namedThen.GetValueOrDefault(f.Id) ?? [])).Distinct().ToList();
        if (people.Count > 0)
        {
            var seen = await OrganizationPeopleRules.NamesNowAsync(_db, _names.Values.First().JurisdictionId, people, _cancellationToken);
            // Of a protected victim the page's own row and no more, as if it had never said anything else: a phone they were reached at before is a detail of theirs (D17).
            var withheld = await ScreenPseudonyms.HiddenAmongAsync(_db, _user, [.. seen.Keys], _cancellationToken);
            bool IsOfThem(IndexFact fact) => OtherNameOf(fact) is { } person && withheld.Contains(person);
            _rows.RemoveAll(r => r is NameOrganizationContact c && (!seen.ContainsKey(c.ContactNameId) || c.IsRemoved && withheld.Contains(c.ContactNameId)));
            var ofThemAlone = _facts.Where(f => f.ItemId is { } row && contacts.ContainsKey(row)).GroupBy(f => f.ItemId).Where(g => g.All(IsOfThem)).Select(g => g.Key).ToHashSet();
            _facts.RemoveAll(f => f.ItemId is { } row && withheld.Contains(contacts.GetValueOrDefault(row)?.ContactNameId ?? Guid.Empty) && ofThemAlone.Contains(row));
            bool IsNotTold(Guid person) => !seen.ContainsKey(person) || withheld.Contains(person);
            _hidden.UnionWith(_facts.Where(f => f.ItemId is { } row && contacts.ContainsKey(row)
                    && (OtherNameOf(f) is { } person && IsNotTold(person)
                        // What was typed on the row while it named a record that is not told of, by a merge since undone: a phone typed then can be that one's.
                        || f.Kind != IndexFactKinds.First && (_namedThen.GetValueOrDefault(f.Id)?.Any(IsNotTold) ?? false)))
                .Select(f => f.Id));
        }

        // An update proposed for another record waits on the page of the one it is merged into, and what was taken from it there stays after an undoing.
        var proposals = _facts.Where(f => f.ItemId is null).Select(f => f.ProposalId).OfType<Guid>().Distinct().ToList();
        var proposedForOthers = proposals.Count == 0 ? []
            : (await _db.NameProposedUpdates.AsNoTracking().Where(p => proposals.Contains(p.Id)).Select(p => new { p.Id, p.NameId }).ToListAsync(_cancellationToken))
                .Where(p => !_told.Contains(p.NameId)).Select(p => p.Id).ToHashSet();

        var removed = _rows.Where(r => r.IsRemoved).Select(r => r.Id).ToHashSet();
        var (closed, undoneAt) = (_closedMerges.Select(m => m.Id).ToHashSet(), _closedMerges.Select(m => m.UndoneAtUtc).ToHashSet());
        _hidden.UnionWith(_facts.Where(f => IsClosed(f.SourceOwnerId) || IsClosed(f.AlsoSourceOwnerId)
                || f.ClosedByOrderLineId is { } line && !ownLines.Contains(line)
                || f.ItemId is null && f.ProposalId is { } proposal && proposedForOthers.Contains(proposal)
                // Typed on a row while it was on a record that is not told of, before an undoing gave the row back. Not what the row said before that.
                || f.ItemId is not null && f.Kind != IndexFactKinds.First && !_told.Contains(f.SubjectId)
                // What such a merge gave a contact stays on a row that was removed before the undoing, which no page shows.
                || f.Kind != IndexFactKinds.Unmerged && f.MergeId is { } by && closed.Contains(by) && f.ItemId is { } row && removed.Contains(row)
                // An edit beside a part that the merge gave can name another merge: the moment says which undoing marked it.
                || f.UndoneAtUtc is not null && (f.MergeId is { } merge && closed.Contains(merge) || undoneAt.Contains(f.UndoneAtUtc)
                    // Whose it was first, where it came through another record or beside a part of another one's.
                    || f.ItemId is null && f.RefersToNameId is { } first && !_names.ContainsKey(first) && !(_told.Contains(first) && _broughtFrom.Values.Any(from => from.Contains(first)))))
            .Select(f => f.Id));
    }

    /// <summary>
    /// A merge points every employer and contact row at the record that stays, and its undoing points them back: the same one all along, so neither wrote a fact (D13). What was
    /// typed on such a row between the two names the record it was never about.
    /// </summary>
    private async Task ReadNamesMeantAsync()
    {
        var now = _rows.ToDictionary(r => r.Id, OtherNameOf);
        // One that still names the record which stayed was not pointed back.
        var others = _facts.Where(f => f.ItemId is { } row && f.RefersToNameId is not null && f.RefersToNameId != now.GetValueOrDefault(row)).ToList();
        var (rows, survivors) = (others.Select(f => f.ItemId!.Value).Distinct().ToList(), others.Select(f => f.RefersToNameId!.Value).ToHashSet());
        string[] kinds = [NameMergeEntryKinds.EmployerReference, NameMergeEntryKinds.OrganizationContactReference];
        var back = new List<(Guid Row, IndexMergeSpan Span)>();
        var asked = survivors.ToList();
        for (var hop = 0; hop < MaxMerges && asked.Count > 0; hop++)
        {
            var found = await _db.NameMerges.AsNoTracking().Where(m => asked.Contains(m.SurvivorNameId) && m.UnmergedAtUtc != null)
                .SelectMany(m => m.Entries.Where(e => e.ItemId != null && rows.Contains(e.ItemId.Value) && kinds.Contains(e.Kind)),
                    (m, e) => new { Row = e.ItemId!.Value, m.MergedAtUtc, m.UnmergedAtUtc, m.RetiredNameId, m.SurvivorNameId }).ToListAsync(_cancellationToken);
            back.AddRange(found.Select(x => (x.Row, new IndexMergeSpan(x.MergedAtUtc, x.UnmergedAtUtc, x.RetiredNameId, x.SurvivorNameId))));
            asked = [.. found.Select(x => x.RetiredNameId).Where(survivors.Add)];
        }
        foreach (var fact in others)
        {
            var (row, meant) = (fact.ItemId!.Value, fact.RefersToNameId!.Value);
            // What the row said first was written down with the first change of it, whatever moment it is of.
            var writtenAtUtc = fact.Kind != IndexFactKinds.First ? fact.RecordedAtUtc
                : _facts.Where(f => f.ItemId == row && f.Kind != IndexFactKinds.First).Select(f => f.RecordedAtUtc).DefaultIfEmpty(fact.RecordedAtUtc).Min();
            var through = new HashSet<Guid> { meant };
            while (back.Find(b => b.Row == row && b.Span.To == meant && b.Span.Holds(writtenAtUtc)) is { Span: { } span } && through.Add(span.From))
                meant = span.From;
            if (meant == fact.RefersToNameId)
                continue;
            _namesMeant[fact.Id] = meant;
            through.Remove(meant);
            _namedThen[fact.Id] = through;
        }
    }

    private async Task ReadNamesNowAsync()
    {
        var asked = _rows.Select(OtherNameOf).Concat(_facts.Where(f => f.ItemId is not null).Select(OtherNameOf)).OfType<Guid>().Distinct().ToDictionary(id => id, id => id);
        for (var hop = 0; hop < MaxMerges; hop++)
        {
            var ids = asked.Values.Distinct().ToList();
            var into = ids.Count == 0 ? [] : await _db.Names.AsNoTracking().ReadToDecide(_db.Access).Where(n => ids.Contains(n.Id) && n.MergedIntoNameId != null)
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value }).ToDictionaryAsync(n => n.Id, n => n.Into, _cancellationToken);
            if (into.Count == 0)
                break;
            foreach (var (id, now) in asked)
                if (into.TryGetValue(now, out var next))
                    asked[id] = next;
        }
        _namesNow = asked.Where(x => x.Key != x.Value).ToDictionary();
    }

    private static Guid? OtherNameOf(NameProfileItem row) => row switch
    {
        NameEmployer employer => employer.EmployerNameId,
        NameOrganizationContact contact => contact.ContactNameId,
        _ => null,
    };

    /// <summary>The employer or the contact that a fact of such a row means.</summary>
    private Guid? OtherNameOf(IndexFact fact) => _namesMeant.TryGetValue(fact.Id, out var meant) ? meant : fact.RefersToNameId;

    // ---- What it comes to ----

    /// <summary>What each record and each row holds now, with today's words, which stands as the first value where no fact says another (D10).</summary>
    private async Task<IReadOnlyList<IndexHeld>> HeldAsync(Guid nameId, bool withheld)
    {
        var all = new List<(Guid RecordId, NameProfileItem? Row, object Of, IndexFactField Field)>();
        foreach (var name in _names.Values)
            all.AddRange(IndexFactCatalog.Of(typeof(Name)).Where(f => f.KeptIn is null && (!withheld || !f.Protects || name.Id == nameId)).Select(f => (name.Id, (NameProfileItem?)null, (object)name, f)));
        foreach (var row in _rows)
            all.AddRange(IndexFactCatalog.Of(row.GetType())
                // Of a protected victim only what the page shows.
                .Where(f => !withheld || !f.Protects || row.NameId == nameId && !row.IsRemoved).Select(f => (row.NameId, (NameProfileItem?)row, (object)row, f)));

        List<Guid> Named(IndexFactPartKind kind) => all.SelectMany(x => x.Field.Parts.Where(p => p.Kind == kind).Select(p => IndexFactField.Read(x.Of, p.Property))).OfType<Guid>().Distinct().ToList();
        var words = await IndexFactWords.ReadAsync(
            _db, _names.Values.Select(n => n.JurisdictionId).Distinct().ToList(), Named(IndexFactPartKind.Picklist), Named(IndexFactPartKind.Place), _cancellationToken);
        return [.. all.Select(x =>
        {
            object? Read(string property) => IndexFactField.Read(x.Of, property) is var value && value is Guid id && x.Row is { } row && OtherNameOf(row) == id
                ? _namesNow.GetValueOrDefault(id, id) : value;
            return new IndexHeld(
                x.RecordId, x.Row?.Id, x.Field, x.Field.ValueOf(Read) with { Label = x.Field.LabelOf(Read, words) },
                x.Row is null ? IndexFactMaking.Of((Name)x.Of, _beganAtUtc) : IndexFactMaking.Of(x.Row, _names.GetValueOrDefault(x.RecordId), _beganAtUtc), x.Row?.Source,
                x.Row?.IsRemoved == true);
        })];
    }

    private List<IndexFieldHistory> Fields(
        Guid nameId, IReadOnlyList<IndexHeld> held, IndexFactDays days, Func<IndexHeld, IReadOnlyList<IndexHistoryEntry>> said, Func<IndexFactField, IndexHistoryEntry, IndexHistoryEntry> shown)
    {
        var fields = new List<IndexFieldHistory>();
        var own = held.Where(h => h.ItemId is null).ToLookup(h => h.Field);
        foreach (var field in IndexFactCatalog.Of(typeof(Name)).Where(own.Contains))
            Add(own[field].Single(h => h.RecordId == nameId), [.. own[field].SelectMany(said)], row: null);

        var rows = _rows.ToDictionary(r => r.Id);
        foreach (var h in held.Where(h => h.ItemId is not null))
        {
            var row = rows[h.ItemId!.Value];
            // Not one that an undone merge added: the name it kept was never this person's. Nor one that is on another record now.
            if (_names.ContainsKey(row.NameId) && !_mergesOfRow[row.Id].Any(m => m.IsAdding && m.Merge.UndoneAtUtc is not null))
                Add(h, said(h), row);
        }
        return fields;

        void Add(IndexHeld h, IReadOnlyList<IndexHistoryEntry> entries, NameProfileItem? row)
        {
            var removedOn = row?.RemovedAtUtc is { } removed ? days.Of(row.JurisdictionId, _names[row.NameId].AgencyId, removed) : (DateOnly?)null;
            if (IndexFieldHistory.Of(h, entries, e => shown(h.Field, e), row?.IsRemoved == true, removedOn) is { } history)
                fields.Add(history);
        }
    }

    private List<IndexRecordTrail> Trails(IReadOnlyList<IndexHeld> held, IndexFactDays days, Func<IndexHeld, IReadOnlyList<IndexHistoryEntry>> said)
    {
        var ofRows = held.Where(h => h.ItemId is not null).ToLookup(h => h.ItemId!.Value);
        var rows = _rows.Where(r => ofRows.Contains(r.Id)).Select(r =>
        {
            // A merge with a record that is not told of never happened, for this reader.
            var merges = _mergesOfRow[r.Id].Where(m => IsTold(m.Merge)).ToList();
            return new IndexRowTrail(
                r.Id, r.NameId, r.RemovedAtUtc, [.. merges.Where(m => m.Kind == NameMergeEntryKinds.ProfileItem).Select(m => m.Merge.Span)],
                [.. merges.Where(m => m.Kind is NameMergeEntryKinds.RemovedDateOfBirth or NameMergeEntryKinds.RemovedContact && m.Merge.UndoneAtUtc is not null).Select(m => m.Merge.Span)],
                [.. ofRows[r.Id].Select(h => (h.Field, Said(h, isUndone: merges.Exists(m => m.IsAdding && m.Merge.UndoneAtUtc is not null))))]);
        }).ToList();
        var ofNames = held.Where(h => h.ItemId is null).ToLookup(h => h.RecordId);
        return [.. _names.Values.OrderBy(n => n.RecordNumber).Select(n =>
        {
            var older = n.CreatedAt < _beganAtUtc;
            return new IndexRecordTrail(
                n.Id, n.CreatedAt, _beganAtUtc, older ? days.Of(n.JurisdictionId, _db.Access.AgencyId, _beganAtUtc) : null,
                [.. _merges.Where(m => m.Retired == n.Id && !_closedMerges.Contains(m)).Select(m => m.Span)], [.. ofNames[n.Id].Select(h => (h.Field, said(h)))], rows);
        })];

        IReadOnlyList<IndexHistoryEntry> Said(IndexHeld h, bool isUndone) => isUndone ? [.. said(h).Select(e => e with { Undone = true })] : said(h);
    }

    /// <summary>
    /// An entry as the page shows its value: a Social Security number masked, and the words of an address as the reader may see the place, which a fact keeps as they were recorded
    /// (<see cref="IndexFactWords"/>): none for who may not read locations, and without the name of a protected person whose home it is.
    /// </summary>
    private async Task<Func<IndexFactField, IndexHistoryEntry, IndexHistoryEntry>> ShownAsync(RecordAccess access, IReadOnlyList<IndexHeld> held)
    {
        var addresses = held.Select(h => Address(h.Field, h.Value.Value, h.Value.Label))
            // The hidden ones too: the record can still show what one of them gave.
            .Concat(_facts.Select(f => IndexFactCatalog.Find(f.SubjectType, f.Field) is { } field ? Address(field, f.Value, f.Label) : null))
            .OfType<CopiedAddress>().ToList();
        var words = access.CanReadLocations ? await ScreenPseudonyms.ForCopiedAddressesAsync(_db, _user, addresses, _cancellationToken) : null;
        return (field, entry) =>
            field.Masked ? entry with { Value = PrintNameReportHandler.MaskedSsn(entry.Value) }
            : Address(field, entry.Value, entry.Label) is { } address ? entry with { Label = field.WithPlaceLabel(entry.Label, words?.Address(address)) }
            : entry;

        static CopiedAddress? Address(IndexFactField field, string? value, string? label) =>
            field.PlaceIn(value) is { } location && field.PlaceLabelIn(label) is { } text ? new CopiedAddress(NameId: null, location, text) : null;
    }
}
