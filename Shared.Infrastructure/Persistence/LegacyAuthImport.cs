using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// The one-time copy of the demo's accounts from its SQLite <c>auth.db</c> into the PostgreSQL accounts database
/// (roadmap 1.6D, PR 4; <c>Documents/specs/1.6D-postgresql.md</c>, section 8, "The accounts"). Run by
/// <see cref="PostgresDatabaseStartup"/> once the accounts database is built, and so before the super-user
/// bootstrapper and the demo seeder, which would otherwise create accounts the copy is about to bring.
/// </summary>
/// <remarks>
/// <para>
/// It runs only when <see cref="SqlitePathKey"/> names a file that exists and neither PostgreSQL database holds a row
/// in any table of its model (<see cref="PostgresDatabaseStartup"/> checks). The image sets the key to the demo's file;
/// nowhere else has that file, so nowhere else imports. Both databases are empty only at the cutover, on a re-run of it
/// after its rollback dropped them, or on a start after one that failed before the seeder ran (a failed copy commits
/// nothing, and the container restarts by itself): an accounts database emptied later, beside records that are there
/// (dropped by hand, or every account deleted), is never filled again with the accounts as they were on the day of the
/// cutover. The one case left is a new cluster, both databases lost; the log then shows the file's size, time and
/// SHA-256, and PR 8 removes the import.
/// </para>
/// <para>
/// Every table of <see cref="AuthDbContext"/>'s model is copied in one transaction, in foreign-key order, keeping
/// every value, ids included, then every identity sequence is moved past the highest id copied. The emptiness check
/// runs inside that transaction under an advisory lock, so two instances starting together cannot both copy. The file
/// is read with Microsoft.Data.Sqlite directly, opened read-only, not through the EF model: after the cutover nothing
/// migrates <c>auth.db</c>, so its schema is whatever the last SQLite deploy left. A column the file lacks takes the
/// column's default, or the type's (an empty string, false, zero), as a migration that added it would have given
/// existing rows; a column only the file has is left behind.
/// </para>
/// <para>
/// It fails closed: a file with no users table, or any error, rolls the transaction back and stops startup, so the
/// deploy rolls back to SQLite. It never goes on with an empty accounts database, which the seeder would fill and the
/// copy would then never run again. It logs the number of rows per table and never a value, and an error names the
/// table and the column, not the value: the rows are password hashes and authenticator keys. A value PostgreSQL would
/// refuse (a NULL in a NOT NULL column, text longer than its column) is refused here first, because PostgreSQL's own
/// log would quote the whole row.
/// </para>
/// </remarks>
public static class LegacyAuthImport
{
    /// <summary>The SQLite accounts file to copy from. Set by the <c>Dockerfile</c>; unset, nothing is imported.</summary>
    public const string SqlitePathKey = "LegacyAuthImport:SqlitePath";

    // pg_advisory_xact_lock's key for the import: any fixed number other locks in this database do not use.
    private const long AdvisoryLockKey = 0x1_6D_4A_CC_0;

    /// <summary>Whether <see cref="SqlitePathKey"/> names a file that exists, so that an import could run.</summary>
    public static bool HasFile(IConfiguration configuration) =>
        configuration[SqlitePathKey] is { Length: > 0 } path && File.Exists(path);

    /// <param name="databasesAreEmpty">
    /// Whether neither PostgreSQL database holds a row in any table of its model (<see cref="PostgresDatabaseStartup"/>).
    /// </param>
    public static async Task RunIfNeededAsync(
        IConfiguration configuration,
        AuthDbContext target,
        bool databasesAreEmpty,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        var path = configuration[SqlitePathKey];
        if (string.IsNullOrWhiteSpace(path))
            return;
        if (!File.Exists(path))
        {
            logger.LogInformation("No SQLite accounts file at {SettingName}; nothing to import.", SqlitePathKey);
            return;
        }
        if (!databasesAreEmpty)
        {
            // A warning, so Production's log says on every start which accounts are in use: after the cutover these
            // databases' own, never the SQLite file's again (Documents/specs/1.6D-postgresql.md, section 7).
            logger.LogWarning(
                "The SQLite accounts named by {SettingName} are not imported: they go only into databases that hold no rows yet, as at the cutover. The accounts in use are the PostgreSQL database's.",
                SqlitePathKey);
            return;
        }

        var connectionString = target.Database.GetConnectionString()
            ?? throw new InvalidOperationException("The PostgreSQL accounts context has no connection string.");
        var tables = TablesInCopyOrder(target.Model);
        var users = tables.Single(t => t.EntityType.ClrType == typeof(Identity.ApplicationUser));

        await using var sqlite = new SqliteConnection(SourceConnectionString(path));
        await sqlite.OpenAsync(cancellationToken);
        if ((await SqliteColumnsAsync(sqlite, users.Name, cancellationToken)).Count == 0)
        {
            throw new InvalidOperationException(
                $"The SQLite file named by {SqlitePathKey} has no {users.Name} table, so it is not an accounts file. Nothing was imported.");
        }
        if (await SqliteRowCountAsync(sqlite, users.Name, cancellationToken) == 0)
        {
            logger.LogWarning("The SQLite file named by {SettingName} has no users; nothing is imported.", SqlitePathKey);
            return;
        }

        await using var postgres = new NpgsqlConnection(connectionString);
        await postgres.OpenAsync(cancellationToken);
        await using var transaction = await postgres.BeginTransactionAsync(cancellationToken);
        await using (var exclusive = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key)", postgres, transaction))
        {
            exclusive.Parameters.AddWithValue("key", AdvisoryLockKey);
            await exclusive.ExecuteScalarAsync(cancellationToken);
        }

        var occupied = new List<string>();
        foreach (var table in tables)
        {
            if (await HasRowsAsync(postgres, transaction, table, cancellationToken))
                occupied.Add(table.Display);
        }
        if (occupied.Contains(users.Display))
        {
            logger.LogWarning("The PostgreSQL accounts database already has users; the SQLite accounts are not imported.");
            return;
        }
        if (occupied.Count > 0)
        {
            logger.LogWarning(
                "The PostgreSQL accounts database has no users but has rows in {Tables}; the SQLite accounts would collide with them and are not imported.",
                string.Join(", ", occupied));
            return;
        }

        var file = new FileInfo(path);
        logger.LogWarning(
            "Importing the accounts from the SQLite file named by {SettingName} (roadmap 1.6D): {Bytes} bytes, last written {LastWriteUtc:u}, SHA-256 {Sha256}.",
            SqlitePathKey, file.Length, file.LastWriteTimeUtc, await Sha256Async(path, cancellationToken));
        foreach (var table in tables)
        {
            var copied = await CopyTableAsync(sqlite, postgres, transaction, table, logger, cancellationToken);
            logger.LogWarning("Copied {Rows} row(s) into {Table}.", copied, table.Display);
        }

        await ResetIdentitySequencesAsync(postgres, transaction, tables, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogWarning("The accounts import is committed.");
    }

    /// <summary>How the file is opened: read-only, and not kept open in a pool after the import.</summary>
    internal static string SourceConnectionString(string path) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = SqliteOpenMode.ReadOnly,
        Pooling = false,
    }.ConnectionString;

    private static async Task<string> Sha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return System.Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken));
    }

    private static async Task<long> SqliteRowCountAsync(SqliteConnection sqlite, string table, CancellationToken cancellationToken)
    {
        await using var command = sqlite.CreateCommand();
        command.CommandText = $"SELECT count(*) FROM \"{table}\"";
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    internal sealed record Table(IEntityType EntityType, string Name, string Schema)
    {
        public string Display => $"{Schema}.{Name}";

        public string Quoted => $"\"{Schema}\".\"{Name}\"";
    }

    private sealed record Column(string Name, string DataType, int? MaxLength, bool Nullable, bool HasDefault);

    /// <summary>The model's tables, each after the tables its foreign keys point at.</summary>
    internal static List<Table> TablesInCopyOrder(IModel model)
    {
        var entityTypes = model.GetEntityTypes().Where(e => e.GetTableName() is not null && !e.IsOwned()).ToList();
        var ordered = new List<IEntityType>();
        var visiting = new HashSet<IEntityType>();

        void Visit(IEntityType entityType)
        {
            if (ordered.Contains(entityType))
                return;
            if (!visiting.Add(entityType))
                throw new InvalidOperationException($"The accounts model has a foreign-key cycle at {entityType.GetTableName()}.");
            foreach (var key in entityType.GetForeignKeys())
            {
                if (key.PrincipalEntityType != entityType)
                    Visit(key.PrincipalEntityType);
            }

            visiting.Remove(entityType);
            ordered.Add(entityType);
        }

        foreach (var entityType in entityTypes.OrderBy(e => e.GetTableName(), StringComparer.Ordinal))
            Visit(entityType);

        return ordered
            .Select(e => new Table(e, e.GetTableName()!, e.GetSchema() ?? "public"))
            .DistinctBy(t => t.Display)
            .ToList();
    }

    private static async Task<bool> HasRowsAsync(
        NpgsqlConnection postgres, NpgsqlTransaction transaction, Table table, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM {table.Quoted})", postgres, transaction);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<long> CopyTableAsync(
        SqliteConnection sqlite,
        NpgsqlConnection postgres,
        NpgsqlTransaction transaction,
        Table table,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var sourceColumns = await SqliteColumnsAsync(sqlite, table.Name, cancellationToken);
        if (sourceColumns.Count == 0)
        {
            logger.LogWarning("The SQLite file has no table {Table}; it is left empty.", table.Name);
            return 0;
        }

        var targetColumns = await PostgresColumnsAsync(postgres, transaction, table, cancellationToken);
        var copied = targetColumns.Where(c => sourceColumns.Contains(c.Name)).ToList();
        var filled = targetColumns.Where(c => !sourceColumns.Contains(c.Name) && !c.Nullable && !c.HasDefault).ToList();
        foreach (var column in targetColumns.Where(c => !sourceColumns.Contains(c.Name)))
        {
            logger.LogWarning("The SQLite file's {Table} has no column {Column}; imported rows get {Value}.",
                table.Name, column.Name, filled.Contains(column) ? "the type's default" : "the column's default");
        }

        var columns = copied.Concat(filled).ToList();
        var columnList = string.Join(", ", columns.Select(c => $"\"{c.Name}\""));
        await using var select = sqlite.CreateCommand();
        select.CommandText = $"SELECT {string.Join(", ", copied.Select(c => $"\"{c.Name}\""))} FROM \"{table.Name}\"";

        long rows = 0;
        await using (var importer = await postgres.BeginBinaryImportAsync(
                         $"COPY {table.Quoted} ({columnList}) FROM STDIN (FORMAT BINARY)", cancellationToken))
        {
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                await importer.StartRowAsync(cancellationToken);
                for (var i = 0; i < copied.Count; i++)
                {
                    var value = Convert(reader.IsDBNull(i) ? null : reader.GetValue(i), copied[i], table);
                    if (value is null)
                        await importer.WriteNullAsync(cancellationToken);
                    else
                        await importer.WriteAsync(value, DbType(copied[i], table), cancellationToken);
                }

                foreach (var column in filled)
                    await importer.WriteAsync(TypeDefault(column, table), DbType(column, table), cancellationToken);
                rows++;
            }

            try
            {
                await importer.CompleteAsync(cancellationToken);
            }
            catch (PostgresException error)
            {
                // MessageText names the constraint or the column at most; the detail, which can quote a value, is left
                // out (Npgsql redacts it unless the connection string asks for it).
                throw new InvalidOperationException(
                    $"Importing {table.Display} failed: {error.SqlState} {error.MessageText}" +
                    (error.ColumnName is { } name ? $" (column {name})" : string.Empty), error);
            }
        }

        return rows;
    }

    private static async Task<HashSet<string>> SqliteColumnsAsync(SqliteConnection sqlite, string table, CancellationToken cancellationToken)
    {
        await using var command = sqlite.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_table_info($table)";
        command.Parameters.AddWithValue("$table", table);
        var columns = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            columns.Add(reader.GetString(0));
        return columns;
    }

    private static async Task<List<Column>> PostgresColumnsAsync(
        NpgsqlConnection postgres, NpgsqlTransaction transaction, Table table, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT column_name, data_type, character_maximum_length, is_nullable = 'YES',
                   column_default IS NOT NULL OR is_identity = 'YES'
            FROM information_schema.columns
            WHERE table_schema = @schema AND table_name = @table
            ORDER BY ordinal_position
            """, postgres, transaction);
        command.Parameters.AddWithValue("schema", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);
        var columns = new List<Column>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(new Column(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetInt32(2),
                reader.GetBoolean(3),
                reader.GetBoolean(4)));
        }

        if (columns.Count == 0)
            throw new InvalidOperationException($"The PostgreSQL accounts database has no table {table.Display}.");
        return columns;
    }

    /// <summary>A SQLite value as the .NET value the PostgreSQL column takes. Errors name the column, never the value.</summary>
    private static object? Convert(object? value, Column column, Table table)
    {
        if (value is null)
        {
            // Refused here: PostgreSQL would log the whole row, password hash included, beside its NOT NULL error.
            return column.Nullable
                ? null
                : throw new InvalidOperationException($"{table.Display}.{column.Name} is empty in the SQLite file, and PostgreSQL requires a value.");
        }
        try
        {
            switch (column.DataType)
            {
                case "text":
                case "character varying":
                case "character":
                    var text = value as string ?? System.Convert.ToString(value, CultureInfo.InvariantCulture)!;
                    // PostgreSQL counts characters, not the UTF-16 units of string.Length.
                    if (column.MaxLength is { } max && text.Length > max && text.EnumerateRunes().Count() > max)
                        throw new InvalidOperationException(
                            $"{table.Display}.{column.Name} holds a value longer than PostgreSQL's {max} characters.");
                    return text;
                case "uuid":
                    return value is byte[] bytes ? new Guid(bytes) : Guid.Parse((string)value);
                case "boolean":
                    return value is string s ? s is "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase) : System.Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0;
                case "smallint":
                    return System.Convert.ToInt16(value, CultureInfo.InvariantCulture);
                case "integer":
                    return System.Convert.ToInt32(value, CultureInfo.InvariantCulture);
                case "bigint":
                    return System.Convert.ToInt64(value, CultureInfo.InvariantCulture);
                case "numeric":
                    return System.Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                case "double precision":
                    return System.Convert.ToDouble(value, CultureInfo.InvariantCulture);
                case "timestamp with time zone":
                    // EF's SQLite provider writes a DateTimeOffset as text with its offset; one written without an
                    // offset is taken as UTC. Npgsql takes a DateTimeOffset only with a zero offset.
                    return DateTimeOffset.Parse((string)value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)
                        .ToUniversalTime();
                case "timestamp without time zone":
                    return DateTime.SpecifyKind(
                        DateTime.Parse((string)value, CultureInfo.InvariantCulture, DateTimeStyles.None), DateTimeKind.Unspecified);
                case "bytea":
                    return (byte[])value;
                default:
                    throw new InvalidOperationException(
                        $"{table.Display}.{column.Name} has the type {column.DataType}, which the accounts import does not convert.");
            }
        }
        catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException)
        {
            // Not passed on as the inner exception: a parse error's message quotes the value.
            throw new InvalidOperationException(
                $"{table.Display}.{column.Name} holds a value that is not a valid {column.DataType} ({error.GetType().Name}).");
        }
    }

    private static object TypeDefault(Column column, Table table) => column.DataType switch
    {
        "text" or "character varying" or "character" => string.Empty,
        "uuid" => Guid.Empty,
        "boolean" => false,
        "smallint" => (short)0,
        "integer" => 0,
        "bigint" => 0L,
        "numeric" => 0m,
        "double precision" => 0d,
        "bytea" => Array.Empty<byte>(),
        _ => throw new InvalidOperationException(
            $"{table.Display}.{column.Name} is not in the SQLite file, is required and has no default the import can give."),
    };

    private static NpgsqlDbType DbType(Column column, Table table) => column.DataType switch
    {
        "text" => NpgsqlDbType.Text,
        "character varying" => NpgsqlDbType.Varchar,
        "character" => NpgsqlDbType.Char,
        "uuid" => NpgsqlDbType.Uuid,
        "boolean" => NpgsqlDbType.Boolean,
        "smallint" => NpgsqlDbType.Smallint,
        "integer" => NpgsqlDbType.Integer,
        "bigint" => NpgsqlDbType.Bigint,
        "numeric" => NpgsqlDbType.Numeric,
        "double precision" => NpgsqlDbType.Double,
        "timestamp with time zone" => NpgsqlDbType.TimestampTz,
        "timestamp without time zone" => NpgsqlDbType.Timestamp,
        "bytea" => NpgsqlDbType.Bytea,
        _ => throw new InvalidOperationException(
            $"{table.Display}.{column.Name} has the type {column.DataType}, which the accounts import does not convert."),
    };

    /// <summary>
    /// Moves each identity sequence past the highest id copied. A copied id does not move the sequence, so the next
    /// claim a new visitor's account gets would otherwise collide with an imported one.
    /// </summary>
    /// <remarks>
    /// <c>setval</c> is not undone when the transaction rolls back. That is harmless: a rolled-back import leaves the
    /// tables empty, and the next attempt sets each sequence again from what it copies.
    /// </remarks>
    private static async Task ResetIdentitySequencesAsync(
        NpgsqlConnection postgres, NpgsqlTransaction transaction, IEnumerable<Table> tables, CancellationToken cancellationToken)
    {
        foreach (var table in tables)
        {
            await using var find = new NpgsqlCommand(
                """
                SELECT column_name FROM information_schema.columns
                WHERE table_schema = @schema AND table_name = @table
                  AND (is_identity = 'YES' OR column_default LIKE 'nextval(%')
                """, postgres, transaction);
            find.Parameters.AddWithValue("schema", table.Schema);
            find.Parameters.AddWithValue("table", table.Name);
            var identityColumns = new List<string>();
            await using (var reader = await find.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                    identityColumns.Add(reader.GetString(0));
            }

            foreach (var column in identityColumns)
            {
                await using var reset = new NpgsqlCommand(
                    $"SELECT setval(pg_get_serial_sequence(@table, @column), COALESCE((SELECT max(\"{column}\") FROM {table.Quoted}), 0) + 1, false)",
                    postgres, transaction);
                reset.Parameters.AddWithValue("table", table.Quoted);
                reset.Parameters.AddWithValue("column", column);
                await reset.ExecuteScalarAsync(cancellationToken);
            }
        }
    }
}
