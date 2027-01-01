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

    /// <summary>Every merge with one of them, the oldest first, and what each did to detail rows.</summary>
    private List<Merge> _merges = [];
    private ILookup<Guid, RowMerge> _mergesOfRow = Enumerable.Empty<RowMerge>().ToLookup(m => m.ItemId);

    /// <summary>The other records of those merges that the reader may open.</summary>
    private HashSet<Guid> _others = [];

    /// <summary>The undone merges with a record the reader may not open: what they gave, and that there was one, are that record's to tell.</summary>
    private HashSet<Merge> _closedMerges = [];

    private List<NameProfileItem> _rows = [];
    private List<IndexFact> _facts = [];

    /// <summary>The facts among those that the reader may not see.</summary>
    private HashSet<Guid> _hidden = [];

    /// <summary>The record each employer and each contact was merged into, where it was.</summary>
    private Dictionary<Guid, Guid> _namesNow = [];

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

        await ReadMergesAsync();
        await ReadRowsAsync(access);
        await ReadFactsAsync(access);
        await ReadNamesNowAsync();
        var withheld = await ScreenPseudonyms.ForNameAsync(_db, _user, nameId, _cancellationToken) is { Hide: true };

        _beganAtUtc = await _db.IndexFactStates.AsNoTracking().Select(s => (DateTime?)s.BeganAtUtc).SingleOrDefaultAsync(_cancellationToken) ?? DateTime.MinValue;
        var days = await IndexFactDays.ReadAsync(_db, _facts.Select(f => f.RecordedByAgencyId).Concat(_names.Values.Select(n => (Guid?)n.AgencyId))
            .Concat(_rows.OfType<NameOrganizationContact>().Select(c => (Guid?)c.RecordedByAgencyId)).Append(access.AgencyId), _cancellationToken);
        var held = await HeldAsync(nameId, withheld);
        var sealedReports = await IndexFactOrder.SealedReportsAsync(
            _db, _facts.Select(f => f.SourceOwnerId).Concat(_facts.Select(f => f.AlsoSourceOwnerId)).Concat(_rows.Select(r => r.SourceOwnerId)), _cancellationToken);
        var entries = new IndexHistoryEntries(
            days, sealedReports, _merges.Where(m => MayOpen(m.Survivor) && MayOpen(m.Retired)).Select(m => m.Id).ToHashSet(), _namesNow, _tellsErrors);
        var facts = _facts.ToLookup(f => (f.ItemId ?? f.SubjectId, f.Field));
        var shown = await ShownAsync(access, held);

        IReadOnlyList<IndexHistoryEntry> Said(IndexHeld h, bool asShown)
        {
            // Whoever is not told who a protected victim is gets no history of what would tell them, and no word that there is one (D17).
            var of = withheld && h.Field.Protects ? [] : facts[(h.ItemId ?? h.RecordId, h.Field.Key)];
            return [.. entries.Of(h, [.. of.Where(f => !_hidden.Contains(f.Id))], [.. of.Where(f => _hidden.Contains(f.Id))], asShown)
                .Select(e => e with { RecordId = MayOpen(e.RecordId) ? e.RecordId : h.RecordId })];
        }

        return new IndexHistory(
            nameId, Fields(nameId, held, days, h => Said(h, asShown: false), shown),
            _tellsErrors ? Trails(held, days, h => [.. Said(h, asShown: true).Select(e => shown(h.Field, e))]) : null,
            day => days.EndOf(_names[nameId].JurisdictionId, access.AgencyId, day));
    }

    private bool MayOpen(Guid nameId) => _names.ContainsKey(nameId) || _others.Contains(nameId);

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

    private async Task ReadMergesAsync()
    {
        var names = _names.Keys.ToList();
        var merges = _db.NameMerges.AsNoTracking().Where(m => names.Contains(m.SurvivorNameId) || names.Contains(m.RetiredNameId));
        var read = await merges.Select(m => new { m.Id, m.SurvivorNameId, m.RetiredNameId, m.MergedAtUtc, m.UnmergedAtUtc }).ToListAsync(_cancellationToken);
        if (read.Count == 0)
            return;
        var ids = read.SelectMany(m => new[] { m.SurvivorNameId, m.RetiredNameId }).Where(id => !_names.ContainsKey(id)).Distinct().ToList();
        if (ids.Count > 0)
            _others = await _db.Names.AsNoTracking().Where(n => ids.Contains(n.Id)).Select(n => n.Id).ToHashSetAsync(_cancellationToken);
        _merges = [.. read.OrderBy(m => m.MergedAtUtc).Select(m => new Merge(m.Id, m.SurvivorNameId, m.RetiredNameId, m.MergedAtUtc, m.UnmergedAtUtc))];
        _closedMerges = _merges.Where(m => m.UndoneAtUtc is not null && !(MayOpen(m.Survivor) && MayOpen(m.Retired))).ToHashSet();

        string[] kinds =
        [
            NameMergeEntryKinds.ProfileItem, NameMergeEntryKinds.AddedAlias, NameMergeEntryKinds.AddedDateOfBirth, NameMergeEntryKinds.RemovedDateOfBirth,
            NameMergeEntryKinds.RemovedContact,
        ];
        var byId = _merges.ToDictionary(m => m.Id);
        _mergesOfRow = (await merges.SelectMany(m => m.Entries.Where(e => e.ItemId != null && kinds.Contains(e.Kind)), (m, e) => new { m.Id, e.Kind, e.Detail, ItemId = e.ItemId!.Value })
                .ToListAsync(_cancellationToken))
            .Select(e => new RowMerge(e.ItemId, e.Kind, e.Detail, byId[e.Id])).OrderBy(e => e.Merge.MergedAtUtc).ToLookup(e => e.ItemId);
    }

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

        // What an undone merge with a closed record added says who that is.
        _rows = [.. _rows.Where(r => !_mergesOfRow[r.Id].Any(m => m.IsAdding && _closedMerges.Contains(m.Merge))).OrderBy(r => r.RecordedAtUtc).ThenBy(r => r.Id)];

        async Task AddAsync<T>(string kind, Expression<Func<Name, IEnumerable<T>>> of) where T : NameProfileItem
        {
            var here = await _db.Names.AsNoTracking().Where(n => names.Contains(n.Id)).SelectMany(of).WhereSourceAllows(access, i => i.SourceOwnerId).ToListAsync(_cancellationToken);
            _rows.AddRange(here);
            var elsewhere = !_tellsErrors ? [] : _mergesOfRow.Where(r => r.Any(m => m.Kind == NameMergeEntryKinds.ProfileItem && (m.RowKind ?? kind) == kind))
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

        var closedReports = await AgencyScopeExtensions.ClosedSourcesAsync(
            access, _facts.Select(f => f.SourceOwnerId).Concat(_facts.Select(f => f.AlsoSourceOwnerId)), _cancellationToken);
        bool IsClosed(Guid? report) => report is { } id && closedReports.Contains(id);

        // What a custodian closed with a sealed record is a custodian's alone, of the agency whose order it is (D16).
        var lines = _facts.Select(f => f.ClosedByOrderLineId).OfType<Guid>().Distinct().ToList();
        var ownLines = lines.Count == 0 || access.SealedRecordsHidden ? []
            : await _db.CourtOrders.AsNoTracking().SelectMany(o => o.ScopeLines).Where(l => lines.Contains(l.Id)).Select(l => l.Id).ToHashSetAsync(_cancellationToken);

        // A contact whom the reader may not see is not shown at all: a row with no name would still say that someone holds the part.
        var contacts = _rows.OfType<NameOrganizationContact>().ToDictionary(c => c.Id);
        var people = contacts.Values.Select(c => c.ContactNameId)
            .Concat(_facts.Where(f => f.ItemId is { } row && contacts.ContainsKey(row)).Select(f => f.RefersToNameId).OfType<Guid>()).Distinct().ToList();
        if (people.Count > 0)
        {
            var seen = await OrganizationPeopleRules.NamesNowAsync(_db, _names.Values.First().JurisdictionId, people, _cancellationToken);
            _rows.RemoveAll(r => r is NameOrganizationContact c && !seen.ContainsKey(c.ContactNameId));
            _hidden.UnionWith(_facts.Where(f => f.ItemId is { } row && contacts.ContainsKey(row) && f.RefersToNameId is { } person && !seen.ContainsKey(person)).Select(f => f.Id));
        }

        var (closed, undoneAt) = (_closedMerges.Select(m => m.Id).ToHashSet(), _closedMerges.Select(m => m.UndoneAtUtc).ToHashSet());
        _hidden.UnionWith(_facts.Where(f => IsClosed(f.SourceOwnerId) || IsClosed(f.AlsoSourceOwnerId)
                || f.ClosedByOrderLineId is { } line && !ownLines.Contains(line)
                // An edit beside a part that the merge gave can name another merge: the moment says which undoing marked it.
                || f.UndoneAtUtc is not null && (f.MergeId is { } merge && closed.Contains(merge) || undoneAt.Contains(f.UndoneAtUtc)))
            .Select(f => f.Id));
    }

    private async Task ReadNamesNowAsync()
    {
        var asked = _rows.Select(OtherNameOf).Concat(_facts.Where(f => f.ItemId is not null).Select(f => f.RefersToNameId)).OfType<Guid>().Distinct().ToDictionary(id => id, id => id);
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
                x.Row is null ? IndexFactMaking.Of((Name)x.Of, _beganAtUtc) : IndexFactMaking.Of(x.Row, _names.GetValueOrDefault(x.RecordId), _beganAtUtc), x.Row?.Source);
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
            // A merge with a closed record never happened, for this reader, once it is undone.
            var merges = _mergesOfRow[r.Id].Where(m => !_closedMerges.Contains(m.Merge)).ToList();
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
            .Concat(_facts.Where(f => !_hidden.Contains(f.Id)).Select(f => IndexFactCatalog.Find(f.SubjectType, f.Field) is { } field ? Address(field, f.Value, f.Label) : null))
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
