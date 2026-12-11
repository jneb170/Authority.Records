using System.Data.Common;
using System.Globalization;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3 (D14): record restrictions and access grants are written in the save's own transaction, so a save whose
/// restriction stamp fails fails as a whole and leaves nothing committed: no record visible that should be restricted, no
/// record without its author's grant, no change row, outbox row or read-model row for a change that did not happen
/// (<c>AppDbContext.SaveChangesAsync</c>, where it calls <c>RecordRestrictionStamper.ApplyAsync</c>). Until now only the
/// PostgreSQL race test touched this path; nothing failed the stamp itself.
/// </summary>
/// <remarks>
/// The real pipeline on in-memory SQLite. The stamp is failed through EF Core's own interceptors, added to the harness's
/// context options by <see cref="ConfigureServices"/>; no product code has a hook for it. <see cref="StampFailure"/> waits
/// for the transaction the save opens when it touches a restriction's inputs, lets the record's own write through, and
/// then fails the stamp at one of two points: its first read (before it has written anything), or its own save (after it
/// has worked out every flag and grant). The exception is checked to have come out of <c>ApplyAsync</c>, so a test cannot
/// pass because the failure landed somewhere else. "Nothing committed" is checked on every table, row for row.
/// </remarks>
public sealed class RestrictionStampFailureTests : MasterIndexHarness
{
    private readonly StampFailure _failure = new();

    protected override void ConfigureServices(IServiceCollection services) =>
        services.ConfigureDbContext<SqliteTestAppDbContext>(options => options.AddInterceptors(_failure));

    public enum FailurePoint
    {
        /// <summary>The stamp's first database command after the record's write: it has written nothing yet.</summary>
        StampRead,

        /// <summary>The stamp's own save: its flags, grants and their change rows are about to be written.</summary>
        StampSave,
    }

    [Theory]
    [InlineData(FailurePoint.StampRead)]
    [InlineData(FailurePoint.StampSave)]
    public async Task A_new_record_whose_stamp_fails_is_not_saved_at_all(FailurePoint point)
    {
        var before = await RowsAsync();

        _failure.Arm(point);
        var failed = await Assert.ThrowsAsync<StampFailedException>(() => CreateIncidentAsync());

        AssertFailedInTheStamp(failed, point);
        // No incident, read-model row, outbox or change row, "recent work" row or grant: the database is as it was.
        var after = await RowsAsync();
        Assert.Equal([], Difference(after, before));
        Assert.Equal([], Difference(before, after));

        // The same save without the failure commits the record with its author's grant: the stamp the failure stopped is
        // one this save needs.
        var incidentId = await CreateIncidentAsync();
        await using var db = CreateDb();
        Assert.True(await db.Incidents.IgnoreQueryFilters().AnyAsync(i => i.Id == incidentId));
        var grants = await db.RecordAccessGrants.IgnoreQueryFilters().Where(g => g.RecordId == incidentId).ToListAsync();
        Assert.Contains(grants, g => g.UserId == UserA && g.Reason == RecordAccessReason.Author);
    }

    [Theory]
    [InlineData(FailurePoint.StampRead)]
    [InlineData(FailurePoint.StampSave)]
    public async Task A_change_that_would_restrict_a_record_is_not_saved_when_its_stamp_fails(FailurePoint point)
    {
        // An open incident, and a 14-year-old to name on it as a suspect: the link makes the incident Juvenile (D12).
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("YOUNG", "SAM", DateTime.UtcNow.Date.AddYears(-14).AddDays(-10));
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        var link = new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, suspect);
        var before = await RowsAsync();
        var auditRowsBefore = await AuditRowIdsAsync();

        _failure.Arm(point);
        var failed = await Assert.ThrowsAsync<StampFailedException>(() => Send(link));

        AssertFailedInTheStamp(failed, point);
        // Nothing of the change was committed: not the link, so the record cannot be left visible without the restriction
        // it brings. What is new is the audit trail's record of the failed attempt (its row, and the incident and name it
        // names), written after it in a context of its own (AuditBehavior), as for any request that fails.
        var after = await RowsAsync();
        Assert.Equal([], Difference(before, after));
        var added = Difference(after, before);
        Assert.Equal([], added.Where(row => !row.StartsWith("AuditTrailEntries: ", StringComparison.Ordinal)
            && !row.StartsWith("AuditEntrySubjects: ", StringComparison.Ordinal)));
        await using (var db = CreateDb())
        {
            var attempt = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => !auditRowsBefore.Contains(a.Id)).ToListAsync());
            Assert.Equal((nameof(LinkNameInvolvementCommand), AuditOutcomes.Failed), (attempt.RequestName, attempt.Outcome));
            // Every new audit row is that row or one of the subjects it lists.
            var itsRow = $"AuditTrailEntries: Id={attempt.Id.ToString().ToUpperInvariant()},";
            var itsSubject = $"AuditEntryId={attempt.Id.ToString().ToUpperInvariant()},";
            Assert.Single(added, row => row.StartsWith(itsRow, StringComparison.Ordinal));
            Assert.Equal([], added.Where(row => !row.StartsWith(itsRow, StringComparison.Ordinal)
                && !(row.StartsWith("AuditEntrySubjects: ", StringComparison.Ordinal) && row.Contains(itsSubject, StringComparison.Ordinal))));
            Assert.False(await db.RestrictedRecords.AnyAsync(r => r.RecordId == incidentId));
        }

        // Sent again without the failure, the same change links the suspect and restricts the incident in one save: the
        // failed attempt left nothing in its way.
        await Send(link);
        await using (var db = CreateDb())
        {
            var restricted = await db.RestrictedRecords.SingleAsync(r => r.RecordId == incidentId);
            Assert.Equal(RecordRestrictions.Juvenile, restricted.Flags);
        }
    }

    /// <summary>
    /// The failure is the one <see cref="StampFailure"/> threw, out of the stamp (not some other step of the save) and once,
    /// and the save let it through to its caller rather than committing without it.
    /// </summary>
    private void AssertFailedInTheStamp(StampFailedException failed, FailurePoint point)
    {
        Assert.Equal(point, failed.Point);
        Assert.Equal(1, _failure.Thrown);
        Assert.Contains("RecordRestrictionStamper.ApplyAsync", failed.StackTrace, StringComparison.Ordinal);
    }

    private async Task<HashSet<Guid>> AuditRowIdsAsync()
    {
        await using var db = CreateDb();
        return (await db.AuditLogReadModels.IgnoreQueryFilters().Select(a => a.Id).ToListAsync()).ToHashSet();
    }

    // ---- The database, row for row ----

    /// <summary>
    /// Every row of every table, as "Table: Column=value, ...", read straight from the harness's SQLite connection past
    /// every query filter and mapping. SQLite's own bookkeeping tables are left out.
    /// </summary>
    private async Task<List<string>> RowsAsync()
    {
        await using var db = CreateDb();
        // The harness's one connection, open for the whole test: read through it, never close it.
        var connection = db.Database.GetDbConnection();
        var tables = new List<string>();
        await using (var list = connection.CreateCommand())
        {
            list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite%' ORDER BY name";
            await using var reader = await list.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                tables.Add(reader.GetString(0));
        }

        Assert.Contains("Incidents", tables); // a read of nothing would prove nothing
        var rows = new List<string>();
        foreach (var table in tables)
        {
            await using var select = connection.CreateCommand();
            select.CommandText = $"SELECT * FROM \"{table}\"";
            await using var reader = await select.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                rows.Add(table + ": " + string.Join(", ", Enumerable.Range(0, reader.FieldCount)
                    .Select(i => reader.GetName(i) + "=" + Text(reader.GetValue(i)))) + ",");
        }

        return rows;
    }

    private static string Text(object value) => value switch
    {
        DBNull => "null",
        byte[] bytes => Convert.ToHexString(bytes),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    /// <summary>The rows of <paramref name="rows"/> that <paramref name="minus"/> does not hold, counting repeats.</summary>
    private static List<string> Difference(IEnumerable<string> rows, IEnumerable<string> minus)
    {
        var left = minus.GroupBy(row => row, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var row in rows)
        {
            if (left.TryGetValue(row, out var count) && count > 0)
                left[row] = count - 1;
            else
                result.Add(row);
        }

        return result;
    }

    // ---- The failure ----

    private sealed class StampFailedException(FailurePoint point) : Exception($"The record-restriction stamp failed ({point}), as the test asked.")
    {
        public FailurePoint Point { get; } = point;
    }

    /// <summary>
    /// Fails the restriction stamp of the next save that has one. That save opens its own transaction only when it touches
    /// a restriction's inputs; inside it, the first save is the record's own write and everything after it, up to the
    /// commit, is the stamp's (<c>RecordRestrictionStamper.ApplyAsync</c>, then its save through <c>AppDbContext.WriteAsync</c>). Other
    /// contexts, and the same context before it is armed or after it has thrown, are left alone.
    /// </summary>
    private sealed class StampFailure : IDbTransactionInterceptor, ISaveChangesInterceptor, IDbCommandInterceptor
    {
        private FailurePoint? _armed;
        private DbContext? _saving;
        private bool _recordWritten;

        /// <summary>How many times it has failed a stamp.</summary>
        public int Thrown { get; private set; }

        public void Arm(FailurePoint point)
        {
            _armed = point;
            _saving = null;
            _recordWritten = false;
        }

        private void Started(DbContext? context)
        {
            if (_armed is not null && _saving is null)
                _saving = context;
        }

        private void Saved(DbContext? context)
        {
            if (_saving is not null && ReferenceEquals(context, _saving))
                _recordWritten = true;
        }

        private void FailAt(FailurePoint point, DbContext? context)
        {
            if (_armed != point || !_recordWritten || !ReferenceEquals(context, _saving))
                return;
            _armed = null;
            _saving = null;
            Thrown++;
            throw new StampFailedException(point);
        }

        DbTransaction IDbTransactionInterceptor.TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
        {
            Started(eventData.Context);
            return result;
        }

        ValueTask<DbTransaction> IDbTransactionInterceptor.TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken)
        {
            Started(eventData.Context);
            return ValueTask.FromResult(result);
        }

        InterceptionResult<int> ISaveChangesInterceptor.SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            FailAt(FailurePoint.StampSave, eventData.Context);
            return result;
        }

        ValueTask<InterceptionResult<int>> ISaveChangesInterceptor.SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken)
        {
            FailAt(FailurePoint.StampSave, eventData.Context);
            return ValueTask.FromResult(result);
        }

        int ISaveChangesInterceptor.SavedChanges(SaveChangesCompletedEventData eventData, int result)
        {
            Saved(eventData.Context);
            return result;
        }

        ValueTask<int> ISaveChangesInterceptor.SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken)
        {
            Saved(eventData.Context);
            return ValueTask.FromResult(result);
        }

        InterceptionResult<DbDataReader> IDbCommandInterceptor.ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            FailAt(FailurePoint.StampRead, eventData.Context);
            return result;
        }

        ValueTask<InterceptionResult<DbDataReader>> IDbCommandInterceptor.ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken)
        {
            FailAt(FailurePoint.StampRead, eventData.Context);
            return ValueTask.FromResult(result);
        }

        InterceptionResult<int> IDbCommandInterceptor.NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            FailAt(FailurePoint.StampRead, eventData.Context);
            return result;
        }

        ValueTask<InterceptionResult<int>> IDbCommandInterceptor.NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken)
        {
            FailAt(FailurePoint.StampRead, eventData.Context);
            return ValueTask.FromResult(result);
        }

        InterceptionResult<object> IDbCommandInterceptor.ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            FailAt(FailurePoint.StampRead, eventData.Context);
            return result;
        }

        ValueTask<InterceptionResult<object>> IDbCommandInterceptor.ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken)
        {
            FailAt(FailurePoint.StampRead, eventData.Context);
            return ValueTask.FromResult(result);
        }
    }
}
