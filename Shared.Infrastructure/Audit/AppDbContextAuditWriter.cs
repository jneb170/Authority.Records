using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit;

/// <summary>
/// Writes an access row through a context of its own (roadmap 1.4), from <see cref="IApplicationDbContextFactory"/>,
/// which this host maps to <see cref="OwnedAppDbContextFactory"/>: created for the write, disposed after it, and not the
/// request's, so it never saves a failed command's unsaved changes, and not tracked by the container, so a long-lived
/// Blazor circuit does not pile up contexts. A busy database is retried once before the write is reported failed.
/// </summary>
/// <remarks>
/// <para>
/// Each write takes a scope of its own from the root (<see cref="IServiceScopeFactory"/>) and builds its context there,
/// never from the caller's scope. A Blazor circuit disposes its scope when its tab closes, and the UI host waits for a
/// page's running requests only up to a limit (roadmap 1.6D), so a request may still be running then; the row that records that request must still be written, and a context built from the disposed
/// scope would throw <see cref="ObjectDisposedException"/> and read as an audit failure (CJIS AU-5) when nothing was
/// lost. The scope also keeps two audited reads running at once (a page loading its parts with <c>Task.WhenAll</c>) off
/// the caller's one scoped <c>AuthDbContext</c> when the actor's name is looked up. It is not free: the context's scoped
/// services are built afresh for each row, about 0.2 ms more per write than reusing the caller's, small beside the write.
/// </para>
/// <para>
/// Each attempt is bounded by its command timeout, not only by the caller's token: Microsoft.Data.Sqlite runs an async
/// command synchronously and checks the token only before it starts, and waits on a locked database for the command
/// timeout (30 s by default). Two attempts of <see cref="AttemptTimeout"/> and the delay between them fit inside
/// <c>AuditBehavior.WriteTimeout</c>, so a long write elsewhere (a read-model rebuild) refuses a read after about four
/// seconds, not thirty, and the retry still runs.
/// </para>
/// </remarks>
internal sealed class AppDbContextAuditWriter(
    AuditDisplayNameCache names,
    IServiceScopeFactory scopes,
    RestrictedRefusalSignal? refusals = null) : IAuditWriter
{
    /// <summary>How long one attempt waits for a locked database.</summary>
    internal static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromMilliseconds(200);

    public async Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
    {
        // Not the caller's scope, which may already be disposed (see the remarks). The accounts database is read in it
        // only on a cache miss, so a read whose actor's name is cached opens no accounts context.
        await using var scope = scopes.CreateAsyncScope();
        if (!names.TryGetCached(entry.UserId, out var displayName))
            displayName = await names.GetAsync(entry.UserId, scope.ServiceProvider.GetService<IUserLookupService>(), cancellationToken);

        var contexts = scope.ServiceProvider.GetRequiredService<IApplicationDbContextFactory>();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var lease = contexts.Create();
                BoundOnSqlite(lease.Context);
                if ((entry.Subjects.Count > 1 || entry.ConfirmsOutputs.Count > 0) && lease.Context is DbContext context)
                {
                    await WriteWithSubjectsAsync(context, entry, displayName, cancellationToken);
                }
                else
                {
                    lease.Context.AuditLogReadModels.Add(AuditLogReadModel.CreateAccess(entry, displayName));
                    // In the row's own save: the attempt and its pending refusal check are recorded together (#505).
                    if (entry.QueuesRefusalCheck is { } check)
                        lease.Context.RestrictedRefusalChecks.Add(check);
                    await lease.Context.SaveChangesAsync(cancellationToken);
                }

                if (entry.QueuesRefusalCheck is not null)
                    refusals?.Pulse();
                return;
            }
            catch (Exception exception) when (attempt == 1 && IsBusy(exception) && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(BusyRetryDelay, cancellationToken);
            }
        }
    }

    /// <summary>
    /// The row (with its pending refusal check, if any), then its listed subjects in multi-row inserts, then the outputs it
    /// confirms, in one transaction. A search
    /// or export may name up to <c>AuditBehavior.MaxSubjects</c> records, and a tracked entity each would not save inside
    /// the write timeout. Table and column names come from the model and are quoted by the provider, so the same code
    /// runs on SQLite and PostgreSQL.
    /// </summary>
    private static async Task WriteWithSubjectsAsync(
        DbContext context, AuditAccessEntry entry, string? displayName, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var row = AuditLogReadModel.CreateAccess(entry, displayName, includeSubjects: false);
        context.Set<AuditLogReadModel>().Add(row);
        if (entry.QueuesRefusalCheck is { } check)
            context.Set<RestrictedRefusalCheck>().Add(check);
        await context.SaveChangesAsync(cancellationToken);

        if (entry.Subjects.Count > 1)
            await InsertSubjectsAsync(context, row.Id, entry.Subjects, cancellationToken);
        if (entry.ConfirmsOutputs.Count > 0)
            await ConfirmOutputsAsync(context, entry.ConfirmsOutputs, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Sets each output the row confirms from <c>Prepared</c> to <c>Completed</c> (roadmap 1.4 with 1.7): an output
    /// counts as handed over only in the same transaction as the access row that records it. By id, past the tenant
    /// filter: the ids are the request's own. An output that is not Prepared (already confirmed) is left as it is.
    /// </summary>
    private static Task<int> ConfirmOutputsAsync(DbContext context, IReadOnlyList<Guid> outputIds, CancellationToken cancellationToken)
    {
        var ids = outputIds.Distinct().ToList();
        return context.Set<RecordOutput>()
            .IgnoreQueryFilters()
            .Where(o => ids.Contains(o.Id) && o.Outcome == RecordOutputs.Prepared)
            .ExecuteUpdateAsync(set => set.SetProperty(o => o.Outcome, RecordOutputs.Completed), cancellationToken);
    }

    /// <summary>Rows per insert: few enough parameters for every provider, and for SQLite's lookup of each by name.</summary>
    private const int RowsPerInsert = 40;

    /// <summary>
    /// Multi-row inserts through one reused ADO.NET command in the context's transaction, each value bound through the
    /// provider's own type mapping, so a Guid or a null is stored exactly as EF Core stores it.
    /// </summary>
    private static async Task InsertSubjectsAsync(
        DbContext context, Guid entryId, IReadOnlyList<AuditSubject> subjects, CancellationToken cancellationToken)
    {
        var mappings = context.GetService<IRelationalTypeMappingSource>();
        RelationalTypeMapping Map(Type type) => mappings.FindMapping(type)
            ?? throw new InvalidOperationException($"No type mapping for {type}.");
        var guid = Map(typeof(Guid));
        var integer = Map(typeof(int));
        var text = Map(typeof(string));
        var number = Map(typeof(long));

        var head = SubjectInsert(context);
        var connection = context.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
        if (context.Database.GetCommandTimeout() is { } seconds)
            command.CommandTimeout = seconds;

        var rowsInText = 0;
        for (var start = 0; start < subjects.Count; start += RowsPerInsert)
        {
            var count = Math.Min(RowsPerInsert, subjects.Count - start);
            if (count != rowsInText)
            {
                command.CommandText = head + string.Join(", ", Enumerable.Range(0, count).Select(i =>
                    $"(@p{i * 5}, @p{i * 5 + 1}, @p{i * 5 + 2}, @p{i * 5 + 3}, @p{i * 5 + 4})"));
                rowsInText = count;
            }

            command.Parameters.Clear();
            for (var i = 0; i < count; i++)
            {
                var subject = subjects[start + i];
                var p = i * 5;
                command.Parameters.Add(guid.CreateParameter(command, $"@p{p}", entryId));
                command.Parameters.Add(integer.CreateParameter(command, $"@p{p + 1}", start + i));
                command.Parameters.Add(text.CreateParameter(command, $"@p{p + 2}", AuditEntrySubjectReadModel.BoundRecordType(subject.RecordType)));
                command.Parameters.Add(guid.CreateParameter(command, $"@p{p + 3}", subject.RecordId, nullable: true));
                command.Parameters.Add(number.CreateParameter(command, $"@p{p + 4}", subject.RecordNumber, nullable: true));
            }

            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static string SubjectInsert(DbContext context)
    {
        var entity = context.Model.FindEntityType(typeof(AuditEntrySubjectReadModel))
            ?? throw new InvalidOperationException("AuditEntrySubjectReadModel is not in the model.");
        var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        var sql = context.GetService<ISqlGenerationHelper>();
        string Column(string property) => sql.DelimitIdentifier(entity.FindProperty(property)!.GetColumnName(table)!);

        return $"INSERT INTO {sql.DelimitIdentifier(table.Name, table.Schema)} (" +
            $"{Column(nameof(AuditEntrySubjectReadModel.AuditEntryId))}, {Column(nameof(AuditEntrySubjectReadModel.Ordinal))}, " +
            $"{Column(nameof(AuditEntrySubjectReadModel.RecordType))}, {Column(nameof(AuditEntrySubjectReadModel.RecordId))}, " +
            $"{Column(nameof(AuditEntrySubjectReadModel.RecordNumber))}) VALUES ";
    }

    /// <summary>
    /// On SQLite, every wait of the attempt: its commands' (the insert) and its connection's (the <c>BEGIN</c> of the
    /// transaction a row with several subjects is saved in). Npgsql honours the token, so PostgreSQL keeps its own timeouts.
    /// </summary>
    private static void BoundOnSqlite(IApplicationDbContext db)
    {
        if (db is not DbContext context || context.Database.GetDbConnection() is not SqliteConnection connection)
            return;

        context.Database.SetCommandTimeout(AttemptTimeout);
        connection.DefaultTimeout = (int)AttemptTimeout.TotalSeconds;
    }

    /// <summary>
    /// SQLite's "database is locked" or "busy", or a PostgreSQL deadlock or serialization failure (the server rolled the
    /// attempt back): worth one more try.
    /// </summary>
    internal static bool IsBusy(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is SqliteException { SqliteErrorCode: 5 or 6 })
                return true;
            if (e is Npgsql.PostgresException
                {
                    SqlState: Npgsql.PostgresErrorCodes.DeadlockDetected or Npgsql.PostgresErrorCodes.SerializationFailure
                })
                return true;
        }
        return false;
    }
}
