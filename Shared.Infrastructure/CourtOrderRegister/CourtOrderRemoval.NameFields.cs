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
    /// <summary>The names that show something else when this is done, each with the line of a fact that it lost.</summary>
    private readonly Dictionary<Guid, Guid> _namesShownAgain = [];

    /// <summary>Of those, the ones where it is something that the duplicate scan matches on.</summary>
    private readonly HashSet<Guid> _namesMatchedOtherwise = [];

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
        var onlyForItsMerge = said.SelectMany(f => f).Where(f => taken.Contains(f.Id) && f.Kind == IndexFactKinds.Unmerged && !GoesForMoreThanItsMerge(f)).Select(f => f.Id).ToHashSet();
        foreach (var name in names)
        {
            var again = NameFieldsShown.AfterRemoval(property => IndexFactField.Read(name, property), said[name.Id], taken, onlyForItsMerge, sealedReports, days);
            if (again.Count == 0)
                continue;
            _edits.Add(new CourtOrderEdit(table.Name, name.Id, lines[name.Id], [], Showing(again)));
            _namesShownAgain.Add(name.Id, lines[name.Id]);
            if (again.Keys.Any(NameFieldsShown.MatchedOn.Contains))
                _namesMatchedOtherwise.Add(name.Id);
        }
    }

    /// <summary>
    /// Whether the order takes the fact for something else than the merge it names: a row keeps only the first reason it was taken for. One that a report gave of which the
    /// person is taken out counts as that report's, also on the record of somebody else, where what the report gave them says the same.
    /// </summary>
    private bool GoesForMoreThanItsMerge(IndexFact fact) =>
        IsOfReport(fact.SourceOwnerId) || IsOfReport(fact.AlsoSourceOwnerId)
        || (fact.ProposalId is { } proposal && _taken.Has("NameProposedUpdates", proposal)) || (fact.RefersToNameId is { } person && _taken.Has("Names", person));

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
        foreach (var (column, value) in AnotherVersion(table.Name))
            set[column] = value;
        foreach (var column in new[] { nameof(Name.LockedByUserId), nameof(Name.LockedAtUtc) })
            set[table.Column(column)] = null;
        return set;
    }
}
