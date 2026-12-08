using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// Which hash chain a row belongs to (D8). Change, account and integrity rows are never purged and go in their
/// jurisdiction's <c>records:</c> chain. Every other row (access, sign-in, a refused command) goes in its agency's
/// <c>access:</c> chain, which that agency's retention will shorten from its start, so purging one agency never leaves a
/// hole in another's. Rows with no agency (Super, unknown users, background work) go in <c>access:system</c>.
/// </summary>
public static class AuditChains
{
    public const string RecordsSystem = "records:system";
    public const string AccessSystem = "access:system";

    public static string For(string category, Guid? jurisdictionId, Guid? agencyId)
    {
        if (category is AuditCategories.Change or AuditCategories.Account or AuditCategories.Integrity)
            return jurisdictionId is { } j ? $"records:{j:D}" : RecordsSystem;
        return jurisdictionId is { } jurisdiction && agencyId is { } agency ? $"access:{jurisdiction:D}:{agency:D}" : AccessSystem;
    }

    /// <summary>
    /// The jurisdiction and agency a chain belongs to, for the Integrity row that reports on it. Only a <c>records:</c> or
    /// <c>access:</c> chain has one; any other name a break is filed under (the epochs, an unreadable row) is the system's.
    /// </summary>
    public static (Guid? JurisdictionId, Guid? AgencyId) Owner(string chainId) => AuditChainNames.Owner(chainId);
}

/// <summary>Reads shared by the sealer and the verifier.</summary>
internal static class AuditIntegrityReads
{
    /// <summary>
    /// Whether reading a row failed on one of its values rather than on the database: a time outside .NET's range (which
    /// PostgreSQL holds), text where a time or a number belongs (which SQLite holds). Anything else, a lost connection
    /// above all, is not this, so an outage is never reported as rows altered.
    /// </summary>
    public static bool IsUnreadableValue(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is InvalidCastException or FormatException or OverflowException or ArgumentOutOfRangeException)
                return true;
        }
        return false;
    }

    /// <summary>Whether a save failed on a unique index (PostgreSQL or SQLite), and on nothing else.</summary>
    public static bool IsUniqueViolation(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation }
                || e is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19, SqliteExtendedErrorCode: 2067 or 1555 })
                return true;
        }
        return false;
    }

    /// <summary>
    /// The rows with these ids. A row with a value the application cannot read fails the whole read, so the rows are then
    /// read one at a time and the unreadable ones named.
    /// </summary>
    public static async Task<(List<Modules.Records.Application.ReadModels.AuditLogReadModel> Rows, List<Guid> Unreadable)> ReadRowsAsync(
        AppDbContext db, List<Guid> ids, CancellationToken cancellationToken)
    {
        var rows = db.Set<Modules.Records.Application.ReadModels.AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking();
        try
        {
            return (await rows.Where(r => ids.Contains(r.Id)).ToListAsync(cancellationToken), []);
        }
        catch (Exception exception) when (IsUnreadableValue(exception))
        {
            var read = new List<Modules.Records.Application.ReadModels.AuditLogReadModel>();
            var unreadable = new List<Guid>();
            foreach (var id in ids)
            {
                try
                {
                    if (await rows.FirstOrDefaultAsync(r => r.Id == id, cancellationToken) is { } row)
                        read.Add(row);
                }
                catch (Exception inner) when (IsUnreadableValue(inner))
                {
                    unreadable.Add(id);
                }
            }
            return (read, unreadable);
        }
    }

    /// <summary>The listed subjects of each row, in order: what its content digest covers.</summary>
    public static async Task<Dictionary<Guid, IReadOnlyList<Modules.Records.Application.ReadModels.AuditEntrySubjectReadModel>>> SubjectsAsync(
        AppDbContext db, List<Guid> ids, CancellationToken cancellationToken) =>
        (await db.Set<Modules.Records.Application.ReadModels.AuditEntrySubjectReadModel>().AsNoTracking()
            .Where(s => ids.Contains(s.AuditEntryId))
            .ToListAsync(cancellationToken))
        .GroupBy(s => s.AuditEntryId)
        .ToDictionary(g => g.Key, g => (IReadOnlyList<Modules.Records.Application.ReadModels.AuditEntrySubjectReadModel>)g.OrderBy(s => s.Ordinal).ToList());
}

/// <summary>Writes the Integrity rows (roadmap 1.4 PR 5): in the records database, MAC'd and sealed like any other row.</summary>
internal static class AuditIntegrityRows
{
    /// <summary>
    /// The <see cref="IntegrityActions.MaintenanceUpdate"/> row of a background job that changed records with set-based
    /// updates, which write no change rows (roadmap 1.4 PR 5d): in the system's chain, naming the job and its counts. Never
    /// throws; a row that cannot be written is logged.
    /// </summary>
    public static Task WriteMaintenanceAsync(
        IServiceProvider services, ILogger logger, string job, string message, object payload, CancellationToken cancellationToken) =>
        WriteAsync(services.GetRequiredService<IServiceScopeFactory>(), logger, IntegrityActions.MaintenanceUpdate, job, "Information",
            null, null, message, payload, cancellationToken);

    public static async Task WriteAsync(
        IServiceScopeFactory scopes, ILogger logger, string action, string writer, string severity,
        Guid? jurisdictionId, Guid? agencyId, string message, object payload, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(new AuditAccessEntry
            {
                Category = AuditCategories.Integrity,
                ActionType = action,
                EventType = writer,
                Outcome = AuditOutcomes.Succeeded,
                Severity = severity,
                OccurredOnUtc = DateTime.UtcNow,
                JurisdictionId = jurisdictionId,
                AgencyId = jurisdictionId is null ? null : agencyId,
                Source = AuditSources.System,
                Message = message,
                Payload = JsonSerializer.Serialize(payload),
            }, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // What it would have said is already in the log line its caller wrote.
            logger.LogError(exception, "The audit integrity row {Action} could not be written.", action);
        }
    }
}

/// <summary>How a break was reported: found for the first time, known and still open, or known and acknowledged.</summary>
public enum AuditBreakReport
{
    New,
    Known,
    Acknowledged,
}

/// <summary>
/// Records a break once (roadmap 1.4 PR 5, "Breaks"): in <c>AuditChainBreaks</c> in the accounts database, as a
/// critical log entry, and as a <see cref="IntegrityActions.BreakDetected"/> row in the records database, and opens its
/// alert (PR 5e). A break found again by a later run is known and reported no more, its alert refreshed while it is open;
/// one acknowledged as a known exception is reported as acknowledged. One row deleted at a chain's end is first a deleted
/// tail and, once the chain grows past it, missing rows at the same place, which is the same break (as is a deleted chain
/// that grows again).
/// </summary>
public sealed class AuditBreakReporter(
    IServiceScopeFactory scopes, AuditKeyRing keys, AuditAlertBook alerts, TimeProvider time, ILogger<AuditBreakReporter> logger)
{
    public const string Writer = "AuditIntegrity";

    /// <summary>
    /// Returns <see cref="AuditBreakReport.New"/> when the break is new. A break that cannot be recorded in the accounts
    /// database (it is down) is still logged and written to the audit trail, and counts as new: losing it would be worse than
    /// reporting it twice. A known break counts as acknowledged only when a record of it whose MAC checks out says so.
    /// </summary>
    /// <param name="through">
    /// For a gap, the last entry it takes in (see <see cref="AuditChainBreak.ThroughSequence"/>). A gap acknowledged through an
    /// earlier entry that now reaches further is not the acknowledged break: the entries past it are reported as a break of
    /// their own, so rows deleted next to an acknowledged gap are never taken in by it (the security review of PR 5e).
    /// </param>
    public async Task<AuditBreakReport> ReportAsync(
        string chainId, int epoch, long sequence, string kind, string detail, CancellationToken cancellationToken, long? through = null)
    {
        var gap = kind is AuditBreakKinds.MissingRows or AuditBreakKinds.DeletedTail or AuditBreakKinds.DeletedChain;
        long? beyondAcknowledged = null;
        var key = await keys.CurrentAsync(cancellationToken);
        AuditChainBreak? recorded = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            // A deleted chain that grows again is missing rows from its first entry: the same break, at the same place.
            var sameKinds = kind is AuditBreakKinds.MissingRows or AuditBreakKinds.DeletedTail or AuditBreakKinds.DeletedChain
                ? new[] { AuditBreakKinds.MissingRows, AuditBreakKinds.DeletedTail, AuditBreakKinds.DeletedChain }
                : [kind];
            // Known only when the record of it is genuine: one planted to stand in for this break, with no valid MAC, is
            // replaced by a true one, and the break is reported.
            var existing = await auth.AuditChainBreaks
                .Where(b => b.ChainId == chainId && b.Epoch == epoch && b.Sequence == sequence && sameKinds.Contains(b.Kind))
                .ToListAsync(cancellationToken);
            var genuine = new List<AuditChainBreak>();
            foreach (var record in existing)
            {
                if (await ChecksOutAsync(keys, record, cancellationToken))
                    genuine.Add(record);
            }
            var acknowledged = genuine.Where(b => b.AcknowledgedUtc is not null).ToList();
            if (acknowledged.Count > 0)
            {
                // A gap covers what it was acknowledged through: reaching further, the rest is reported past it, below.
                var covered = acknowledged.Max(b => b.Through);
                if (!gap || through is not { } reach || reach <= covered)
                    return AuditBreakReport.Acknowledged;
                beyondAcknowledged = covered;
            }
            else if (genuine.Count > 0)
            {
                // Still open: the same break, recorded as far as it now reaches.
                if (gap && through is { } reach && reach > genuine[0].Through)
                {
                    genuine[0].Extend(reach, key);
                    await auth.SaveChangesAsync(cancellationToken);
                }
                await RefreshAlertAsync(genuine[0], cancellationToken);
                return AuditBreakReport.Known;
            }
            if (beyondAcknowledged is null && existing.Count > 0)
            {
                logger.LogCritical(
                    "A record of the audit break in chain {ChainId} at entry {Sequence} ({Kind}) does not match its MAC: it was planted. It is replaced.",
                    chainId, sequence, kind);
                auth.AuditChainBreaks.RemoveRange(existing.Where(b => b.Kind == kind));
                detail = "(Its earlier record did not match its MAC.) " + detail;
            }

            if (beyondAcknowledged is null)
            {
                recorded = AuditChainBreak.Detected(chainId, epoch, sequence, kind, detail, time.GetUtcNow().UtcDateTime, key, gap ? through : null);
                auth.AuditChainBreaks.Add(recorded);
                await auth.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateException exception) when (AuditIntegrityReads.IsUniqueViolation(exception))
        {
            // Another run recorded it at the same moment.
            return AuditBreakReport.Known;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            recorded = null;
            logger.LogError(exception,
                "The audit break in chain {ChainId} at entry {Sequence} ({Kind}) could not be recorded in the accounts database; it is logged and written to the audit trail all the same.",
                chainId, sequence, kind);
        }

        // Rows deleted next to an acknowledged gap: a break of their own, from the first entry past what was acknowledged.
        if (beyondAcknowledged is { } coveredThrough)
            return await ReportAsync(chainId, epoch, coveredThrough + 1, AuditBreakKinds.MissingRows,
                $"Entries {coveredThrough + 1} to {through} are missing, past the gap at entry {sequence} acknowledged through entry {coveredThrough}.",
                cancellationToken, through);

        logger.LogCritical(
            "Audit integrity break in chain {ChainId} (epoch {Epoch}) at entry {Sequence}: {Kind}. {Detail}",
            chainId, epoch, sequence, kind, detail);

        var (jurisdictionId, agencyId) = AuditChains.Owner(chainId);
        await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.BreakDetected, Writer, "Critical",
            jurisdictionId, agencyId,
            $"Audit integrity break ({Describe(kind)}) at entry {sequence} of {Name(chainId)}.",
            new { chainId, epoch, sequence, kind, detail, through = gap ? through : null },
            cancellationToken);
        // Its alert, once the break is recorded (an alert names the break it is about). One that cannot be recorded now is
        // found again by the next run, or given its alert by the alert monitor.
        if (recorded is not null)
            await RefreshAlertAsync(recorded, cancellationToken);
        return AuditBreakReport.New;
    }

    /// <summary>Opens the break's alert, or refreshes the open one; never throws, so the run goes on.</summary>
    private async Task RefreshAlertAsync(AuditChainBreak found, CancellationToken cancellationToken)
    {
        try
        {
            await alerts.OpenOrRefreshAsync(AuditAlertKinds.Break, found.ChainId, found.Id, AlertDetail(found), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "The alert of the audit break in chain {ChainId} at entry {Sequence} could not be recorded; the alert monitor tries again.",
                found.ChainId, found.Sequence);
        }
    }

    /// <summary>A break's alert's detail: its kind, place and what was found.</summary>
    internal static string AlertDetail(AuditChainBreak found) =>
        $"{char.ToUpperInvariant(Describe(found.Kind)[0])}{Describe(found.Kind)[1..]} at entry {found.Sequence} of {Name(found.ChainId)} (epoch {found.Epoch}). {found.Detail}";

    /// <summary>Whether a break's record is as the application wrote it: its MAC checks out with a key that can be read.</summary>
    internal static async Task<bool> ChecksOutAsync(AuditKeyRing keys, AuditChainBreak record, CancellationToken cancellationToken)
    {
        var (state, recordKey) = await keys.FindAsync(record.KeyId, cancellationToken);
        return state == AuditKeyState.Available && recordKey!.Verifies(record.Canonical(record.KeyId), record.Mac);
    }

    internal static string Describe(string kind) => kind switch
    {
        AuditBreakKinds.AlteredContent => "altered content",
        AuditBreakKinds.AlteredRow => "altered row",
        AuditBreakKinds.UnauthenticatedInsert => "unauthenticated insert",
        AuditBreakKinds.MissingRows => "missing rows",
        AuditBreakKinds.DeletedTail => "deleted tail",
        AuditBreakKinds.DeletedChain => "deleted chain",
        AuditBreakKinds.AlteredHead => "altered head",
        AuditBreakKinds.KeyUnavailable => "key unavailable",
        _ => kind,
    };

    internal static string Name(string chainId) => AuditChainNames.Describe(chainId);
}
