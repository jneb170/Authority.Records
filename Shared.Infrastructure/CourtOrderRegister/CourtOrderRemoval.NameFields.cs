using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.History;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>What the own fields of a name record that stays show, once an order has taken what some of its history says (roadmap 1.29, D12; PR 2b-2a).</summary>
internal sealed partial class CourtOrderRemoval
{
    private const string Proposals = "NameProposedUpdates";

    /// <summary>The names that show something else when this is done, where it is something that the duplicate scan matches on.</summary>
    private readonly HashSet<Guid> _namesMatchedOtherwise = [];

    /// <summary>Those that show another birth date: whether somebody was a child on any other record they are on rests on it.</summary>
    private readonly HashSet<Guid> _namesOfAnotherAge = [];

    /// <summary>Each name that stays and loses a past value of its own, with its line, also where it goes on showing what it did.</summary>
    private readonly Dictionary<Guid, Guid> _namesOfPastValues = [];

    /// <summary>The properties those values are of, each with the line: the entries of the edits that wrote them, or wrote over them, hold them too (D19).</summary>
    private readonly Dictionary<(Guid Name, string Property), Guid> _pastValues = [];

    private const string LineNameFields = "CourtOrderLineNameFields";

    /// <summary>Each row of an order's line that keeps, for the lift of its seal, a value that only what goes said: its key, and what it keeps from then on.</summary>
    private readonly List<(object[] Key, string? Kept)> _keptOtherwise = [];

    /// <summary>
    /// Plans what each name that stays and loses a fact of its own fields shows from then on (<see cref="NameFieldsShown.AfterRemoval"/>), once all that goes is known.
    /// The journal says nothing of it: a removal repeated after a restore plans it again, from the facts that the same backup has. A name that changes is another
    /// version, and whoever has it open for editing holds it no longer: their form shows what went, and would save it back.
    /// </summary>
    private async Task ShowNameFieldsAgainAsync(CancellationToken cancellationToken)
    {
        if (order.OnlyLook)
            return;
        var (facts, table) = (_tables[Facts], _tables["Names"]);
        var lines = new Dictionary<Guid, Guid>();
        foreach (var row in await _tables.SelectAsync(facts, facts.KeyColumns[0], _taken.Ids(facts.Name),
                     [facts.Column(nameof(IndexFact.ItemId)), facts.Column(nameof(IndexFact.SubjectType)), facts.Column(nameof(IndexFact.SubjectId))], cancellationToken))
            if (row[^3] is null && (string)row[^2]! == MasterIndexTypes.Name && CourtOrderTables.ToGuid(row[^1]) is var name && !_taken.Has(table.Name, name))
                lines.TryAdd(name, _taken.LineOf(facts.Name, CourtOrderTables.ToGuid(row[0])));
        if (lines.Count == 0)
            return;

        // Held before they are read: what is written rests on what each shows now.
        await _tables.SelectAsync(table, table.KeyColumns[0], lines.Keys, [], cancellationToken, forUpdate: true);
        var (names, said, sealedReports, days) = await ReadNamesAsync(lines.Keys.ToList(), cancellationToken);
        var taken = _taken.Ids(facts.Name).ToHashSet();
        var going = said.SelectMany(f => f).Where(f => taken.Contains(f.Id)).ToList();
        var onlyForItsMerge = going.Where(f => f.Kind == IndexFactKinds.Unmerged && !IsOfReportOrPerson(f) && !IsOfProposal(f)).Select(f => f.Id).ToHashSet();
        var proposed = _taken.Ids(Proposals).ToList();
        var proposals = await db.NameProposedUpdates.IgnoreQueryFilters().AsNoTracking().Where(p => proposed.Contains(p.Id)).Select(p => p.Values).ToListAsync(cancellationToken);
        var onlyForItsProposal = going
            .Where(f => IsOfProposal(f) && !IsOfReportOrPerson(f) && (f.Kind == IndexFactKinds.Unmerged || f.MergeId is not { } merge || !_taken.Has("NameMerges", merge)))
            .ToDictionary(f => f.Id, f => NameFieldsShown.ProposedParts(f, proposals));
        foreach (var fact in going.Where(f => !onlyForItsMerge.Contains(f.Id)))
        {
            _namesOfPastValues.TryAdd(fact.SubjectId, lines[fact.SubjectId]);
            foreach (var property in onlyForItsProposal.GetValueOrDefault(fact.Id) ?? IndexFactCatalog.Find(fact.SubjectType, fact.Field)!.Parts.Select(p => p.Property))
                _pastValues.TryAdd((fact.SubjectId, property), lines[fact.SubjectId]);
        }
        // One that took another part from a proposal, and not this one, leaves this one on the record.
        bool Goes(IndexFact fact, string property) =>
            taken.Contains(fact.Id) && !onlyForItsMerge.Contains(fact.Id) && onlyForItsProposal.GetValueOrDefault(fact.Id)?.Contains(property) != false;
        var gone = said.Select(of => (Name: of.Key, Only: NameFieldsShown.OnlyOfWhatGoes(of, Goes))).Where(of => of.Only.Count > 0).ToDictionary(of => of.Name, of => of.Only);
        await PlanKeptOtherwiseAsync(gone, (name, property, kept, line) => NameFieldsShown.KeptInstead(property, kept, said[name], Goes, line, sealedReports, days), cancellationToken);
        await PlanMergesNotedAsync(gone, lines, cancellationToken);
        foreach (var name in names)
        {
            var again = NameFieldsShown.AfterRemoval(
                property => IndexFactField.Read(name, property), said[name.Id], taken, onlyForItsMerge, onlyForItsProposal, sealedReports, days);
            if (again.Count == 0)
                continue;
            _edits.Add(new CourtOrderEdit(table.Name, name.Id, lines[name.Id], [], Showing(again)));
            if (again.Keys.Any(NameFieldsShown.MatchedOn.Contains))
                _namesMatchedOtherwise.Add(name.Id);
            if (again.ContainsKey(nameof(Name.DateOfBirth)))
                _namesOfAnotherAge.Add(name.Id);
        }
    }

    /// <summary>
    /// A seal keeps what a custodian had it take off a name, and its lift puts that back where the field holds nothing (roadmap 1.20 B7). The field is blank then, so
    /// nothing of it is chosen again here: where only what goes said a kept value, the line that keeps it, of whichever agency's order, keeps instead what the name would
    /// have shown without it, or nothing. Else the lift would show what went again.
    /// </summary>
    /// <param name="gone">What only goes said, by name and property (<see cref="NameFieldsShown.OnlyOfWhatGoes"/>).</param>
    /// <param name="instead">What a line keeps of a name's property instead of a value.</param>
    private async Task PlanKeptOtherwiseAsync(
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> gone, Func<Guid, string, string, Guid, string?> instead, CancellationToken cancellationToken)
    {
        var names = gone.Where(of => CourtOrders.NameFields.Any(of.Value.ContainsKey)).Select(of => of.Key).ToList();
        if (names.Count == 0)
            return;
        var table = _tables[LineNameFields];
        var (line, name, which, kept) = (table.Column(nameof(CourtOrderLineNameField.LineId)), table.Column(nameof(CourtOrderLineNameField.NameId)),
            table.Column(nameof(CourtOrderLineNameField.Field)), table.Column(nameof(CourtOrderLineNameField.Kept)));
        foreach (var row in await _tables.SelectAsync(table, name, names, [line, name, which, kept], cancellationToken, forUpdate: true))
            if (row[^1] is string held && (CourtOrderTables.ToGuid(row[^3]), (string)row[^2]!, held.Trim()) is var (of, property, value)
                && gone[of].GetValueOrDefault(property)?.Contains(value) == true)
                _keptOtherwise.Add((table.KeyColumns.Select((_, i) => row[i]!).ToArray(), instead(of, property, value, CourtOrderTables.ToGuid(row[^4]))));
    }

    /// <summary>
    /// The order that keeps it, which can be another agency's, is another version of its row: a lift that read it at the same moment would put back what it kept then. Its
    /// content version stays, as nobody is told of this.
    /// </summary>
    private async Task WriteKeptOtherwiseAsync(CancellationToken cancellationToken)
    {
        if (_keptOtherwise.Count == 0)
            return;
        var (table, lines, orders) = (_tables[LineNameFields], _tables["CourtOrderScopeLines"], _tables["CourtOrders"]);
        var line = table.KeyColumns.ToList().IndexOf(table.Column(nameof(CourtOrderLineNameField.LineId)));
        foreach (var (key, kept) in _keptOtherwise)
            await _tables.UpdateByKeyAsync(table, key, table.Column(nameof(CourtOrderLineNameField.Kept)), kept, cancellationToken);
        var keeping = _keptOtherwise.Select(k => CourtOrderTables.ToGuid(k.Key[line])).Distinct().ToList();
        foreach (var id in (await _tables.SelectAsync(lines, lines.KeyColumns[0], keeping, [lines.Column("OrderId")], cancellationToken))
                     .Select(row => CourtOrderTables.ToGuid(row[^1])).Distinct().Order())
            await _tables.UpdateAsync(orders, id, new Dictionary<string, object?> { [orders.Column("RowVersion")] = Guid.NewGuid().ToByteArray() }, cancellationToken);
    }

    /// <summary>
    /// A merge notes what each field of the surviving record held before it and what it gave, for its undoing, and keeps both once it is undone. What only goes said leaves
    /// those notes too (<see cref="NameFieldsShown.NotedByMerge"/>). The merge is another version: whoever undoes it at the same moment read the notes as they were.
    /// </summary>
    private async Task PlanMergesNotedAsync(
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> gone, IReadOnlyDictionary<Guid, Guid> lines, CancellationToken cancellationToken)
    {
        if (gone.Count == 0)
            return;
        var names = gone.Keys.ToList();
        var table = _tables["NameMergeEntries"];
        var merges = new Dictionary<Guid, Guid>();
        foreach (var note in await db.NameMerges.IgnoreQueryFilters().AsNoTracking().Where(m => names.Contains(m.SurvivorNameId))
                     .SelectMany(m => m.Entries.Where(e => e.Kind == NameMergeEntryKinds.Field),
                         (m, e) => new { m.SurvivorNameId, e.MergeId, e.Id, e.FieldKey, e.PreviousValue, e.MergedValue }).ToListAsync(cancellationToken))
            if (!_taken.Has(table.Name, note.Id)
                && NameFieldsShown.NotedByMerge(note.FieldKey, note.PreviousValue, note.MergedValue, gone[note.SurvivorNameId]) is var (previous, merged))
            {
                _edits.Add(new CourtOrderEdit(table.Name, note.Id, lines[note.SurvivorNameId], [], new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [table.Column(nameof(NameMergeEntry.PreviousValue))] = previous, [table.Column(nameof(NameMergeEntry.MergedValue))] = merged,
                }));
                merges.TryAdd(note.MergeId, lines[note.SurvivorNameId]);
            }
        foreach (var (merge, line) in merges)
            _edits.Add(new CourtOrderEdit("NameMerges", merge, line, [], _tables.AnotherVersion("NameMerges")));
    }

    /// <summary>
    /// Whether the order takes the fact for a report or a person, and not only for the merge or the proposal it names: a row keeps only the first reason it was taken for.
    /// One that a report gave of which the person is taken out counts as that report's, also on the record of somebody else, where what the report gave them says the same.
    /// </summary>
    private bool IsOfReportOrPerson(IndexFact fact) =>
        IsOfReport(fact.SourceOwnerId) || IsOfReport(fact.AlsoSourceOwnerId) || (fact.RefersToNameId is { } person && _taken.Has("Names", person));

    private bool IsOfProposal(IndexFact fact) => fact.ProposalId is { } proposal && _taken.Has(Proposals, proposal);

    private bool IsOfReport(Guid? report) => report is { } id
        && (_reportsCleared.ContainsKey(id) || _identities.ContainsKey(id) || CourtOrderStoreCatalog.ReportTables.Any(table => _taken.Has(table, id)));

    /// <summary>
    /// Shows on the names of whoever takes a wrongly named person's place what their history was given (<see cref="NameFieldsShown.AfterGiven"/>). Only a description is
    /// given so (<see cref="CourtOrderSourcedRows.Allowed"/>), which no duplicate is matched on; what the index shows of them is made again with the rest
    /// (<see cref="NamesOfIdentities"/>).
    /// </summary>
    private async Task ShowGivenAsync(IReadOnlySet<Guid> given, CancellationToken cancellationToken)
    {
        if (given.Count == 0)
            return;
        var ids = await db.IndexFacts.IgnoreQueryFilters().AsNoTracking().Where(f => given.Contains(f.Id)).Select(f => f.SubjectId).Distinct().ToListAsync(cancellationToken);
        var (names, said, sealedReports, days) = await ReadNamesAsync(ids, cancellationToken);
        foreach (var name in names)
            if (NameFieldsShown.AfterGiven(property => IndexFactField.Read(name, property), said[name.Id], given, sealedReports, days) is { Count: > 0 } again)
                await _tables.UpdateAsync(_tables["Names"], name.Id, Showing(again), cancellationToken);
    }

    private async Task<(List<Name> Names, ILookup<Guid, IndexFact> Said, IReadOnlySet<Guid> SealedReports, IndexFactDays Days)> ReadNamesAsync(
        List<Guid> ids, CancellationToken cancellationToken)
    {
        var names = await db.Names.IgnoreQueryFilters().AsNoTracking().Where(n => ids.Contains(n.Id)).OrderBy(n => n.Id).ToListAsync(cancellationToken);
        var own = await db.IndexFacts.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.SubjectType == MasterIndexTypes.Name && f.ItemId == null && ids.Contains(f.SubjectId)).ToListAsync(cancellationToken);
        return (names, own.ToLookup(f => f.SubjectId), await IndexFactOrder.SealedReportsAsync(db, own, cancellationToken),
            await IndexFactDays.ReadAsync(db, own.Select(f => f.RecordedByAgencyId), cancellationToken));
    }

    /// <summary>The columns of a name that say <paramref name="again"/>, with another version of it and nobody's lock on it.</summary>
    private Dictionary<string, object?> Showing(IReadOnlyDictionary<string, string?> again)
    {
        var table = _tables["Names"];
        var set = _tables.ColumnsSaying(again);
        foreach (var (column, value) in _tables.AnotherVersion(table.Name))
            set[column] = value;
        foreach (var column in new[] { nameof(Name.LockedByUserId), nameof(Name.LockedAtUtc) })
            set[table.Column(column)] = null;
        return set;
    }
}
