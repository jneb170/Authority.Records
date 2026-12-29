using Modules.Records.Application.CourtOrderRegister;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>Follows the catalog's keys from a set of rows (D22): what goes with them, and what they name.</summary>
internal sealed class CourtOrderWalk(CourtOrderTables tables)
{
    private static readonly ILookup<string, (CourtOrderStore Store, CourtOrderStoreKey Key)> KeysOf =
        CourtOrderStoreCatalog.All.SelectMany(s => s.Keys.SelectMany(k => k.Of.Select(of => (Of: of, Store: s, Key: k))))
            .ToLookup(x => x.Of, x => (x.Store, x.Key), StringComparer.Ordinal);

    /// <summary>The keys that name rows of <paramref name="table"/>, of the rules given.</summary>
    public static IEnumerable<(CourtOrderStore Store, CourtOrderStoreKey Key)> Naming(string table, params CourtOrderKeyRule[] rules) =>
        KeysOf[table].Where(x => rules.Contains(x.Key.Rule));

    /// <summary>
    /// Adds <paramref name="seeds"/> to <paramref name="rows"/>, and every row that goes with one of them, and with one of those,
    /// to the end.
    /// </summary>
    /// <param name="except">Rows to leave out, and not to follow.</param>
    /// <param name="rules">The keys followed: what goes with a row, and for what a record that stays holds, also what stops its removal.</param>
    /// <param name="notInto">Tables whose rows are left where they are, and not followed.</param>
    public async Task FollowAsync(
        CourtOrderRows rows, IEnumerable<(string Table, Guid Id, Guid Line)> seeds, CourtOrderRows? except,
        CourtOrderKeyRule[] rules, CancellationToken cancellationToken, IReadOnlyList<string>? notInto = null)
    {
        var queue = new Queue<(string Table, Dictionary<Guid, Guid> Lines)>();
        foreach (var group in seeds.Where(s => except?.Has(s.Table, s.Id) != true && rows.Add(s.Table, s.Id, s.Line)).GroupBy(s => s.Table).ToList())
            queue.Enqueue((group.Key, group.ToDictionary(s => s.Id, s => s.Line)));

        while (queue.TryDequeue(out var next))
        {
            foreach (var (store, key) in Naming(next.Table, rules).Where(x => notInto?.Contains(x.Store.Table) != true))
            {
                var table = tables[store.Table];
                var column = table.Column(key.Column);
                var added = new Dictionary<Guid, Guid>();
                foreach (var row in await tables.SelectAsync(table, column, next.Lines.Keys, [column], cancellationToken))
                {
                    var of = CourtOrderTables.ToGuid(row[^1]);
                    var rowKey = CourtOrderTables.KeyOf(table, row);
                    Guid? id = table.HasOwnId ? CourtOrderTables.ToGuid(row[0]) : null;
                    var line = next.Lines[of];
                    if (except?.Has(store.Table, rowKey) == true || !rows.Add(store.Table, rowKey, new CourtOrderRow(line, id, column, of)))
                        continue;
                    if (id is { } own)
                        added[own] = line;
                }
                if (added.Count > 0)
                    queue.Enqueue((store.Table, added));
            }
        }
    }

    /// <summary>
    /// The rows each of <paramref name="ids"/> belongs to: those it would go with, or whose removal it would stop. A person's name record is
    /// not one of them.
    /// </summary>
    public async Task<List<(Guid Id, string Of, Guid OfId)>> OwnersAsync(string table, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var owners = new List<(Guid, string, Guid)>();
        if (ids.Count == 0 || CourtOrderStoreCatalog.Find(table) is not { } store)
            return owners;
        var at = tables[table];
        foreach (var key in store.Keys.Where(k => k.Rule is CourtOrderKeyRule.GoesWith or CourtOrderKeyRule.Stops))
        {
            var named = (await tables.SelectAsync(at, at.KeyColumns[0], ids, [at.Column(key.Column)], cancellationToken))
                .Where(r => r[^1] is not null).Select(r => (Id: CourtOrderTables.ToGuid(r[0]), Of: CourtOrderTables.ToGuid(r[^1]))).ToList();
            foreach (var of in key.Of.Where(o => o != "Names" || table == "Attachments"))
            {
                var here = (await tables.SelectAsync(tables[of], tables[of].KeyColumns[0], named.Select(n => n.Of).Distinct().ToList(), [], cancellationToken))
                    .Select(r => CourtOrderTables.ToGuid(r[0])).ToHashSet();
                owners.AddRange(named.Where(n => here.Contains(n.Of)).Select(n => (n.Id, of, n.Of)));
            }
        }
        return owners;
    }

    /// <summary>The rows that rows of <paramref name="table"/> name, each with the line of the row that names it.</summary>
    public async Task<List<(string Table, Guid Id, Guid Line)>> NamedByAsync(
        string table, IReadOnlyCollection<CourtOrderRow> rows, CancellationToken cancellationToken)
    {
        var named = new List<(string, Guid, Guid)>();
        if (rows.Count == 0 || CourtOrderStoreCatalog.Find(table) is not { } store)
            return named;
        var at = tables[table];
        foreach (var key in store.Keys)
        {
            var column = at.Column(key.Column);
            foreach (var by in rows.GroupBy(r => r.Id is null ? r.Column : at.KeyColumns[0]))
            {
                var lines = by.GroupBy(r => r.Id ?? r.Of).ToDictionary(g => g.Key, g => g.First().Line);
                var found = (await tables.SelectAsync(at, by.Key, lines.Keys, [by.Key, column], cancellationToken))
                    .Where(r => r[^1] is not null)
                    .Select(r => (Id: CourtOrderTables.ToGuid(r[^1]), Line: lines[CourtOrderTables.ToGuid(r[^2])]))
                    .DistinctBy(x => x.Id).ToList();
                if (key.Of.Count == 1)
                {
                    named.AddRange(found.Select(x => (key.Of[0], x.Id, x.Line)));
                    continue;
                }
                // One of several kinds: whichever table holds the id.
                foreach (var of in key.Of)
                {
                    var here = (await tables.SelectAsync(tables[of], tables[of].KeyColumns[0], found.Select(x => x.Id).ToList(), [], cancellationToken))
                        .Select(r => CourtOrderTables.ToGuid(r[0])).ToHashSet();
                    named.AddRange(found.Where(x => here.Contains(x.Id)).Select(x => (of, x.Id, x.Line)));
                }
            }
        }
        return named;
    }
}
