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

    /// <summary>The key of each row of an order's line that keeps, for the lift of its seal, a value that only what goes said.</summary>
    private readonly List<object[]> _keptThatGoes = [];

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
        await PlanKeptThatGoesAsync(
            said, fact => taken.Contains(fact.Id) && !onlyForItsMerge.Contains(fact.Id), onlyForItsProposal, cancellationToken);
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
    /// nothing of it is chosen again here: where only what goes said a kept value, the line that keeps it forgets it, of whichever agency's order, or the lift would
    /// show it again.
    /// </summary>
    private async Task PlanKeptThatGoesAsync(
        ILookup<Guid, IndexFact> said, Func<IndexFact, bool> goes, IReadOnlyDictionary<Guid, IReadOnlySet<string>> onlyForItsProposal, CancellationToken cancellationToken)
    {
        var gone = new Dictionary<(Guid Name, string Property), HashSet<string>>();
        foreach (var of in said)
            foreach (var property in CourtOrders.NameFields)
            {
                var field = NameFieldsShown.FieldOf(property);
                // One that took another part from a proposal, and not this one, leaves this one on the record.
                var byGoing = of.Where(f => f.Field == field.Key)
                    .ToLookup(f => goes(f) && onlyForItsProposal.GetValueOrDefault(f.Id)?.Contains(property) != false, f => field.PartsOf(f.Value, f.Text).GetValueOrDefault(property));
                var only = byGoing[true].OfType<string>().ToHashSet(StringComparer.Ordinal);
                only.ExceptWith(byGoing[false].OfType<string>());
                if (only.Count > 0)
                    gone.Add((of.Key, property), only);
            }
        if (gone.Count == 0)
            return;

        var table = _tables[LineNameFields];
        var (name, which, kept) = (table.Column(nameof(CourtOrderLineNameField.NameId)), table.Column(nameof(CourtOrderLineNameField.Field)),
            table.Column(nameof(CourtOrderLineNameField.Kept)));
        var names = gone.Keys.Select(k => k.Name).Distinct().ToList();
        foreach (var row in await _tables.SelectAsync(table, name, names, [name, which, kept], cancellationToken, forUpdate: true))
            if (row[^1] is string value && gone.TryGetValue((CourtOrderTables.ToGuid(row[^3]), (string)row[^2]!), out var only) && only.Contains(value.Trim()))
                _keptThatGoes.Add(table.KeyColumns.Select((_, i) => row[i]!).ToArray());
    }

    private async Task ForgetKeptAsync(CancellationToken cancellationToken)
    {
        if (_keptThatGoes.Count == 0)
            return;
        var table = _tables[LineNameFields];
        foreach (var key in _keptThatGoes)
            await _tables.EmptyByKeyAsync(table, table.Column(nameof(CourtOrderLineNameField.Kept)), key, cancellationToken);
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
