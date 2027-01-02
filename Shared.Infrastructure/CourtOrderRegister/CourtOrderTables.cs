using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.History;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>A table of the records database as the EF model describes it: its columns, its key and what it points at.</summary>
internal sealed class CourtOrderTable
{
    private readonly Dictionary<string, HashSet<string>> _columns = new(StringComparer.Ordinal);
    private readonly HashSet<string> _all = new(StringComparer.Ordinal);

    public required string Name { get; init; }

    /// <summary>The table's name as SQL writes it.</summary>
    public required string Sql { get; init; }

    public required IReadOnlyList<string> KeyColumns { get; init; }

    /// <summary>The rows have one id of their own; otherwise a row is known by the pair of ids it joins.</summary>
    public required bool HasOwnId { get; init; }

    /// <summary>The tables its foreign keys point at: this one's rows are deleted before theirs.</summary>
    public HashSet<string> PointsAt { get; } = new(StringComparer.Ordinal);

    /// <summary>How long a text column can be, for those with a limit.</summary>
    public Dictionary<string, int> MaxLengths { get; } = new(StringComparer.Ordinal);

    /// <summary>The columns nothing may write over: those of a chain of custody, what was recorded of the item at intake, and its state.</summary>
    public HashSet<string> Fixed { get; } = new(StringComparer.Ordinal);

    /// <summary>The column that counts a record's changes, by which a form tells that its record changed under it.</summary>
    public string? VersionColumn { get; set; }

    /// <summary>Every column of the table.</summary>
    public IReadOnlyCollection<string> All => _all;

    public void AddColumn(string property, string column)
    {
        _all.Add(column);
        if (!_columns.TryGetValue(property, out var columns))
            _columns[property] = columns = new HashSet<string>(StringComparer.Ordinal);
        columns.Add(column);
    }

    /// <summary>
    /// The columns the catalog's name stands for: the column of that name, or those of the property of that name, which on a row
    /// that holds a snapshot may be more than one.
    /// </summary>
    public IReadOnlyCollection<string> Columns(string name) =>
        _all.Contains(name) ? [name] : _columns.TryGetValue(name, out var columns) ? columns : [];

    /// <summary>The one column the catalog's key names.</summary>
    public string Column(string name) =>
        Columns(name) is { Count: 1 } one
            ? one.First()
            : throw new InvalidOperationException($"The court order catalog names {Name}.{name}, which is not one column of the table.");

    /// <summary>The columns that empty a pointer, with what says the kind of record it names.</summary>
    public Dictionary<string, object?> Emptying(CourtOrderStoreKey key)
    {
        var set = new Dictionary<string, object?>(StringComparer.Ordinal) { [Column(key.Column)] = null };
        if (key.TypeColumn is { } type)
            set[Column(type)] = null;
        return set;
    }

    /// <summary>The columns that keep a row whose pointer named a sealed record a custodian's of records (<see cref="CourtOrderStore.SealedColumn"/>); none for most.</summary>
    public Dictionary<string, object?> StayingClosed() =>
        CourtOrderStoreCatalog.Find(Name)?.SealedColumn is { } column
            ? new Dictionary<string, object?>(StringComparer.Ordinal) { [Column(column)] = true }
            : [];
}

/// <summary>Every table of the model by name, and the SQL the walk runs on them, on the context's own connection and transaction.</summary>
internal sealed class CourtOrderTables
{
    /// <summary>In an update: the number the column has, and one more.</summary>
    public static readonly object OneMore = new();

    /// <summary>How many ids one statement names.</summary>
    private const int ChunkSize = 500;

    private readonly AppDbContext _db;
    private readonly ISqlGenerationHelper _sql;
    private readonly Dictionary<string, CourtOrderTable> _tables = new(StringComparer.Ordinal);

    public CourtOrderTables(AppDbContext db)
    {
        _db = db;
        _sql = db.GetService<ISqlGenerationHelper>();
        // An owned part kept as JSON has no table of its own: it is a column of its owner's.
        foreach (var group in db.Model.GetEntityTypes().Where(e => e.GetTableName() is not null && !e.IsMappedToJson())
                     .GroupBy(e => (Table: e.GetTableName()!, Schema: e.GetSchema())))
        {
            var here = StoreObjectIdentifier.Table(group.Key.Table, group.Key.Schema);
            // Where types share the table (a row and the snapshot it owns), the one the others hang off has the key.
            var root = group.First(e => !e.FindRowInternalForeignKeys(here).Any());
            var key = root.FindPrimaryKey()!.Properties;
            var table = new CourtOrderTable
            {
                Name = group.Key.Table,
                Sql = _sql.DelimitIdentifier(group.Key.Table, group.Key.Schema),
                KeyColumns = key.Select(p => p.GetColumnName(here)!).ToList(),
                HasOwnId = key.Count == 1 && key[0].ClrType == typeof(Guid),
            };
            foreach (var type in group)
            {
                foreach (var property in type.GetProperties())
                    if (property.GetColumnName(here) is { } column)
                    {
                        table.AddColumn(property.Name, column);
                        // What the chain of custody fixes, but the typed words a court order's redaction may write (roadmap 1.20 PR 4d-2).
                        if (EvidenceAppendOnlyGuard.IsFixed(type, property.Name) && !EvidenceCourtOrderRedaction.Admits(table.Name, column)
                            && !EvidenceCourtOrderRedaction.AdmitsEmptying(table.Name, column))
                            table.Fixed.Add(column);
                        if (property.Name == nameof(AggregateRoot.Version) && typeof(AggregateRoot).IsAssignableFrom(type.ClrType))
                            table.VersionColumn = column;
                        if (property.ClrType == typeof(string) && property.GetMaxLength() is { } length)
                            table.MaxLengths[column] = length;
                    }
                foreach (var json in type.GetNavigations().Select(n => n.TargetEntityType).Where(t => t.IsMappedToJson() && t.IsOwned()))
                    if (json.GetContainerColumnName() is { } container)
                        table.AddColumn(container, container);
                foreach (var foreign in type.GetForeignKeys())
                    if (foreign.PrincipalEntityType.GetTableName() is { } principal && principal != table.Name)
                        table.PointsAt.Add(principal);
            }
            _tables.Add(table.Name, table);
        }
    }

    public CourtOrderTable this[string table] =>
        _tables.TryGetValue(table, out var found)
            ? found
            : throw new InvalidOperationException($"The court order catalog names {table}, which is not a table of the model.");

    /// <summary>The table, or null when the model has none of that name.</summary>
    public CourtOrderTable? Find(string table) => _tables.GetValueOrDefault(table);

    public bool IsNpgsql => _db.Database.IsNpgsql();

    public string Quote(string column) => _sql.DelimitIdentifier(column);

    /// <summary><paramref name="tables"/> in the order their rows can be deleted: what points at a table before the table.</summary>
    public IReadOnlyList<CourtOrderTable> InDeleteOrder(IEnumerable<string> tables)
    {
        var wanted = tables.ToHashSet(StringComparer.Ordinal);
        // A row of evidence names its report by an id that is no foreign key, and the database lets it go only once that report is gone
        // (roadmap 1.11, D6; EvidenceCourtOrderExemption): the reports are deleted before it.
        var before = _tables.Values.SelectMany(t => t.PointsAt.Select(p => (Table: p, From: t.Name)))
            .Concat(CourtOrderStoreCatalog.GoesOnceItsReportIsGone.Where(_tables.ContainsKey)
                .SelectMany(evidence => CourtOrderStoreCatalog.ReportTables.Select(report => (Table: evidence, From: report))))
            .ToLookup(x => x.Table, x => x.From);
        var done = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<CourtOrderTable>();
        // Depth first over every table of the model, wanted or not, so that an order that runs through one with no rows here holds.
        void Visit(string table)
        {
            if (!done.Add(table))
                return;
            foreach (var pointing in before[table].Order(StringComparer.Ordinal))
                Visit(pointing);
            if (wanted.Contains(table))
                ordered.Add(_tables[table]);
        }
        foreach (var table in wanted.Order(StringComparer.Ordinal))
            Visit(table);
        return ordered;
    }

    /// <summary>
    /// The rows of <paramref name="table"/> whose <paramref name="by"/> is one of <paramref name="ids"/>: the key columns, then
    /// <paramref name="columns"/>, each as the database gives it.
    /// </summary>
    public async Task<List<object?[]>> SelectAsync(
        CourtOrderTable table, string by, IReadOnlyCollection<Guid> ids, IReadOnlyCollection<string> columns, CancellationToken cancellationToken,
        bool forUpdate = false)
    {
        var select = string.Join(", ", table.KeyColumns.Concat(columns).Select(Quote));
        var rows = new List<object?[]>();
        foreach (var chunk in ids.Order().Chunk(ChunkSize))
        {
            await using var command = Command(
                $"SELECT {select} FROM {table.Sql} WHERE {Quote(by)} IN ({Parameters(chunk.Length)}) ORDER BY {Quote(table.KeyColumns[0])}"
                + (forUpdate && IsNpgsql ? " FOR UPDATE" : string.Empty), chunk.Cast<object?>());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new object?[reader.FieldCount];
                for (var i = 0; i < row.Length; i++)
                    row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(row);
            }
        }
        return rows;
    }

    /// <summary>
    /// The rows of <paramref name="table"/> whose <paramref name="content"/> holds one of <paramref name="ids"/> written out, or
    /// whose <paramref name="by"/>, where there is one, is one of them. An id is random and 32 digits long, so holding it is
    /// naming it, whether it is written with its hyphens or, as in the key of an age confirmation, without.
    /// </summary>
    public async Task<List<(Guid Id, Guid Names)>> SearchAsync(
        CourtOrderTable table, string content, string? by, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        const int patterns = 50;
        var found = new List<(Guid, Guid)>();
        foreach (var chunk in ids.Order().Chunk(patterns))
        {
            var text = $"replace(lower(CAST({Quote(content)} AS text)), '-', '')";
            var like = string.Join(" OR ", chunk.Select((_, i) => $"{text} LIKE @p{i}"));
            var values = chunk.Select(id => (object?)$"%{id:N}%").ToList();
            if (by is not null)
            {
                like += $" OR {Quote(by)} IN ({string.Join(", ", chunk.Select((_, i) => $"@p{chunk.Length + i}"))})";
                values.AddRange(chunk.Cast<object?>());
            }
            await using var command = Command(
                $"SELECT {Quote(table.KeyColumns[0])}, {text}{(by is null ? string.Empty : $", {Quote(by)}")} FROM {table.Sql} WHERE {like}", values);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var held = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var named = by is not null && !reader.IsDBNull(2) ? ToGuid(reader.GetValue(2)) : Guid.Empty;
                found.Add((ToGuid(reader.GetValue(0)),
                    chunk.Contains(named) ? named : chunk.First(id => held.Contains(id.ToString("N"), StringComparison.Ordinal))));
            }
        }
        return found;
    }

    public async Task<int> DeleteAsync(CourtOrderTable table, string by, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var deleted = 0;
        foreach (var chunk in ids.Order().Chunk(ChunkSize))
        {
            await using var command = Command(
                $"DELETE FROM {table.Sql} WHERE {Quote(by)} IN ({Parameters(chunk.Length)})", chunk.Cast<object?>());
            deleted += await command.ExecuteNonQueryAsync(cancellationToken);
        }
        return deleted;
    }

    /// <summary>
    /// Says to the database that this transaction carries out a court order, or with no order that it has done so: until then its triggers
    /// refuse the delete of a row of evidence, and with it admit one only of a row whose report is gone (roadmap 1.11, D6 and D28;
    /// <see cref="EvidenceCourtOrderExemption"/>). SQLite, the tests' database, has no such triggers and is told nothing.
    /// </summary>
    public async Task SayRemovalAsync(Guid? orderId, CancellationToken cancellationToken)
    {
        if (!IsNpgsql)
            return;
        await using var command = Command(EvidenceCourtOrderExemption.SetMarker.Replace("@order", "@p0", StringComparison.Ordinal), [orderId?.ToString("D") ?? string.Empty]);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Writes the columns of one row, directly: no event, no audit row, no review freeze (D31).</summary>
    /// <param name="set">What each column becomes: a value, nothing, or <see cref="OneMore"/>.</param>
    public async Task<int> UpdateAsync(
        CourtOrderTable table, Guid id, IReadOnlyDictionary<string, object?> set, CancellationToken cancellationToken)
    {
        var values = new List<object?>();
        var columns = new List<string>();
        foreach (var (column, value) in set)
        {
            columns.Add($"{Quote(column)} = {(value is null ? "NULL" : value == OneMore ? $"{Quote(column)} + 1" : $"@p{values.Count}")}");
            if (value is not null && value != OneMore)
                values.Add(value);
        }
        await using var command = Command(
            $"UPDATE {table.Sql} SET {string.Join(", ", columns)} WHERE {Quote(table.KeyColumns[0])} = @p{values.Count}", values.Append(id));
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Writes a column of one row of a table whose rows have no id of their own, by the whole key as it was read.</summary>
    public async Task UpdateByKeyAsync(CourtOrderTable table, IReadOnlyList<object> key, string column, object? value, CancellationToken cancellationToken)
    {
        var where = string.Join(" AND ", table.KeyColumns.Select((c, i) => $"{Quote(c)} = @p{i}"));
        await using var command = Command(
            $"UPDATE {table.Sql} SET {Quote(column)} = {(value is null ? "NULL" : $"@p{key.Count}")} WHERE {where}", key.Concat(value is null ? [] : [value]).Cast<object?>().ToList());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Whole rows by id, each as column and value, as the database gives them.</summary>
    public async Task<Dictionary<Guid, Dictionary<string, object?>>> WholeAsync(
        CourtOrderTable table, string by, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var columns = table.All.Order(StringComparer.Ordinal).ToList();
        return (await SelectAsync(table, by, ids, columns, cancellationToken)).ToDictionary(row => ToGuid(row[0]),
            row => columns.Select((c, i) => (Column: c, Value: row[table.KeyColumns.Count + i])).ToDictionary(x => x.Column, x => x.Value, StringComparer.Ordinal));
    }

    /// <summary>Writes one new row, as directly as <see cref="UpdateAsync"/> changes one.</summary>
    public async Task InsertAsync(CourtOrderTable table, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken)
    {
        var given = values.Where(v => v.Value is not null).ToList();
        await using var command = Command(
            $"INSERT INTO {table.Sql} ({string.Join(", ", given.Select(v => Quote(v.Key)))}) VALUES ({Parameters(given.Count)})", given.Select(v => v.Value));
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException($"A row could not be written to {table.Name}.");
    }

    /// <summary>The columns of an entity, or of a part it owns that shares its owner's row, as the database stores them. Its key is not among those of a part.</summary>
    public Dictionary<string, object?> ColumnsOf(CourtOrderTable table, object entity, string? navigation = null, Type? owner = null)
    {
        var type = navigation is null ? _db.Model.FindEntityType(entity.GetType())! : _db.Model.FindEntityType(owner!)!.FindNavigation(navigation)!.TargetEntityType;
        var here = StoreObjectIdentifier.Table(type.GetTableName()!, type.GetSchema());
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in type.GetProperties().Where(p => !p.IsShadowProperty() && !(navigation is not null && p.IsPrimaryKey())))
            values[property.GetColumnName(here)!] = Stored(property, property.GetGetter().GetClrValue(entity));
        if (navigation is null && table.Columns("RowVersion").Count > 0)
            values[table.Column("RowVersion")] = Guid.NewGuid().ToByteArray();
        return values;
    }

    /// <summary>
    /// What makes a row another version of itself, by column: whoever read it before, to edit it or to merge it into another, is refused when they save.
    /// </summary>
    public Dictionary<string, object?> AnotherVersion(string of)
    {
        var (table, set) = (this[of], new Dictionary<string, object?>(StringComparer.Ordinal));
        if (table.Columns("ContentVersion").Count > 0)
            set[table.Column("ContentVersion")] = Guid.NewGuid();
        if (table.Columns("SectionVersion").Count > 0)
            set[table.Column("SectionVersion")] = Guid.NewGuid();
        if (table.Columns("RowVersion").Count > 0)
            set[table.Column("RowVersion")] = Guid.NewGuid().ToByteArray();
        if (table.VersionColumn is { } version)
            set[version] = OneMore;
        return set;
    }

    /// <summary>The columns of a name that say <paramref name="values"/>, each by its property and as a fact writes it (<see cref="NameFieldsShown"/>).</summary>
    public Dictionary<string, object?> ColumnsSaying(IReadOnlyDictionary<string, string?> values)
    {
        var type = _db.Model.FindEntityType(typeof(Name))!;
        return values.ToDictionary(v => this["Names"].Column(v.Key),
            v => Stored(type.FindProperty(v.Key)!, NameFieldsShown.FieldOf(v.Key).Typed(v.Key, v.Value)), StringComparer.Ordinal);
    }

    private static object? Stored(IProperty property, object? value) =>
        value is not null && property.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(value) : value;

    /// <summary>An id as either database gives it: PostgreSQL its own type, SQLite text.</summary>
    public static Guid ToGuid(object? value) => value switch
    {
        Guid id => id,
        string text => Guid.Parse(text),
        _ => throw new InvalidOperationException("Not an id."),
    };

    /// <summary>What tells a row from the others of its table.</summary>
    public static string KeyOf(CourtOrderTable table, object?[] row) =>
        table.HasOwnId
            ? ToGuid(row[0]).ToString("D")
            : string.Join('|', row.Take(table.KeyColumns.Count).Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)!.ToLowerInvariant()));

    private static string Parameters(int count) => string.Join(", ", Enumerable.Range(0, count).Select(i => $"@p{i}"));

    // The text is built from the model's own names; every value is a parameter.
    private DbCommand Command(string text, IEnumerable<object?> values)
    {
        var transaction = _db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("A court order is carried out inside its own transaction.");
        var command = _db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = text;
        if (_db.Database.GetCommandTimeout() is { } timeout)
            command.CommandTimeout = timeout;
        var i = 0;
        foreach (var value in values)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = $"@p{i++}";
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
        return command;
    }
}
