namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>A row the walk reached, and the scope line that took it: the first to reach it, so each row is counted once.</summary>
/// <param name="Id">The row's own id; null in a table whose rows have none.</param>
/// <param name="Column">The column it was found by, and <paramref name="Of"/> the id there.</param>
internal sealed record CourtOrderRow(Guid Line, Guid? Id, string Column, Guid Of);

/// <summary>Rows by table.</summary>
internal sealed class CourtOrderRows
{
    private readonly Dictionary<string, Dictionary<string, CourtOrderRow>> _tables = new(StringComparer.Ordinal);

    public IEnumerable<string> Tables => _tables.Where(t => t.Value.Count > 0).Select(t => t.Key);

    /// <summary>Adds the row unless it is there; answers whether it was added.</summary>
    public bool Add(string table, string key, CourtOrderRow row)
    {
        if (!_tables.TryGetValue(table, out var rows))
            _tables[table] = rows = new Dictionary<string, CourtOrderRow>(StringComparer.Ordinal);
        return rows.TryAdd(key, row);
    }

    public bool Add(string table, Guid id, Guid line) => Add(table, id.ToString("D"), new CourtOrderRow(line, id, "Id", id));

    /// <summary>Takes the row out again: it stays where it is. What was followed from it is the caller's to take out too.</summary>
    public bool Remove(string table, string key) => _tables.TryGetValue(table, out var rows) && rows.Remove(key);

    public IReadOnlyDictionary<string, CourtOrderRow> In(string table) =>
        _tables.TryGetValue(table, out var rows) ? rows : new Dictionary<string, CourtOrderRow>();

    public bool Has(string table, string key) => _tables.TryGetValue(table, out var rows) && rows.ContainsKey(key);
    public bool Has(string table, Guid id) => Has(table, id.ToString("D"));

    /// <summary>The ids of the table's rows, for a table whose rows have one.</summary>
    public List<Guid> Ids(string table) => In(table).Values.Select(r => r.Id).OfType<Guid>().ToList();

    public Guid LineOf(string table, Guid id) => In(table)[id.ToString("D")].Line;
}

/// <summary>
/// Columns written on a row that stays: a pointer at a removed record emptied, or what the row held of it taken out.
/// </summary>
/// <param name="Columns">What is emptied, for the journal. A version or a queue mark that moves with it is not; an edit of nothing else has none.</param>
/// <param name="IsRedaction">A text with a part taken out, which the journal keeps in a list of its own (<see cref="CourtOrderJournalText"/>).</param>
internal sealed record CourtOrderEdit(
    string Table, Guid Id, Guid Line, IReadOnlyList<string> Columns, IReadOnlyDictionary<string, object?> Set, bool IsRedaction = false);
