using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Nibrs.Reports;

/// <summary>
/// <c>NibrsRecheckQueue</c>: an agency whose accepted NIBRS reports are to be re-evaluated because a setting the projection
/// reads changed (roadmap 1.10N, D14; 1.15 PR 5a, Risks 10). <see cref="NibrsReportTracker"/> adds one row when the setting
/// is saved and returns; <c>NibrsRecheckWorker</c> works it off through <see cref="NibrsRecheckQueueWork"/>, in the
/// background, so the save never waits for the agency's whole set of reports. It names the agency only, never a report or
/// a value. Rows are deleted once the agency's re-check has rebuilt every report; the same agency queued twice is
/// re-checked once per pass.
/// </summary>
public sealed class NibrsRecheckQueueEntry
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    public DateTime QueuedAtUtc { get; private set; }

    /// <summary>How many passes have re-checked the agency for this row and could not rebuild every report.</summary>
    public int Attempts { get; private set; }

    /// <summary>After a failed pass, when the agency is tried again (<see cref="NibrsRecheckRetry"/>); null until one fails.</summary>
    public DateTime? RetryAtUtc { get; private set; }

    private NibrsRecheckQueueEntry() { } // EF

    public NibrsRecheckQueueEntry(Guid jurisdictionId, Guid agencyId, DateTime nowUtc)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("A re-check is queued for an agency of a jurisdiction.");
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        QueuedAtUtc = nowUtc;
    }

    /// <summary>The pass could not rebuild every report: tried again at <paramref name="retryAtUtc"/>.</summary>
    internal void Failed(int attempts, DateTime retryAtUtc)
    {
        Attempts = attempts;
        RetryAtUtc = retryAtUtc;
    }
}

/// <summary>
/// How long the worker waits before it re-checks an agency again after a pass that could not rebuild every report: the
/// first wait, doubled after each further failure, up to the longest. A report that can't be rebuilt stays so until its
/// record is put right, and each pass re-checks the agency's every report, so the waits grow rather than repeat at the
/// worker's poll.
/// </summary>
public sealed record NibrsRecheckRetry(TimeSpan First, TimeSpan Longest)
{
    public static readonly NibrsRecheckRetry Default = new(TimeSpan.FromMinutes(1), TimeSpan.FromHours(6));

    /// <summary>The wait after the <paramref name="attempts"/>-th failed pass (1 for the first).</summary>
    public TimeSpan After(int attempts)
    {
        var wait = First;
        for (var i = 1; i < attempts && wait < Longest; i++)
            wait += wait;
        return wait < Longest ? wait : Longest;
    }
}

/// <summary>What one pass did for one agency, for the worker's log.</summary>
/// <param name="Rows">The queue rows the pass worked: every row of the agency queued by the time it began.</param>
/// <param name="Changed">Reports whose stored status or change summary was out of date, now corrected.</param>
/// <param name="Failed">Reports that could not be rebuilt (each logged by id); when any, the rows stay.</param>
/// <param name="RetryAtUtc">When a failed pass is tried again; null when the rows were deleted or there was nothing due.</param>
public sealed record NibrsRecheckPass(int Rows, int Changed, int Failed, DateTime? RetryAtUtc);

/// <summary>
/// One pass of <c>NibrsRecheckWorker</c> for one agency (roadmap 1.15 PR 5a): every accepted report of the agency is
/// re-evaluated, as the tracker's single outbox delivery did until then (<see cref="NibrsReportRecheck.AgencyAsync"/>: system
/// mode, every row and record read inside the agency, in pages of 50, each saved before the next). It is the only reader of
/// the queue's work.
/// </summary>
/// <remarks>
/// <para>It reads the agency's rows before the re-check reads the agency's settings, and deletes exactly the rows it read.
/// A row is added only after its setting is saved, so every row it read is answered by settings the re-check sees, and a
/// change saved meanwhile adds a row it did not read, left for the next pass.</para>
/// <para>A report that cannot be rebuilt is logged and left as it was, the rest are re-checked, and the rows stay with their
/// attempts counted and a later time to try again (<see cref="NibrsRecheckRetry"/>). A pass that stops with an error saves
/// nothing of the queue; the worker then marks the rows failed in a scope of its own (<see cref="MarkFailedAsync"/>):
/// counted, as a report that can't be rebuilt is, unless the error was another save of the same report row in between (a
/// conflict), which nothing needs putting right for, so the rows are tried again after the first wait, uncounted. The
/// re-check is idempotent: a page saved before the error is found already right next time.</para>
/// </remarks>
public static class NibrsRecheckQueueWork
{
    /// <summary>
    /// Re-checks the agency if any of its rows queued by <paramref name="nowUtc"/> is due, and deletes them all when every report
    /// was rebuilt. A row waiting to be tried again is worked with a newer one that is due: one re-check answers both.
    /// </summary>
    public static async Task<NibrsRecheckPass> RunAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, DateTime nowUtc, NibrsRecheckRetry retry, ILogger logger,
        CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        var rows = await QueuedAsync(db, jurisdictionId, agencyId, nowUtc, cancellationToken);
        if (!rows.Any(r => (r.RetryAtUtc ?? r.QueuedAtUtc) <= nowUtc))
        {
            Release(db, rows);
            return new NibrsRecheckPass(0, 0, 0, null);
        }

        var (changed, failed) = await NibrsReportRecheck.AgencyAsync(db, jurisdictionId, agencyId, logger, cancellationToken);
        DateTime? retryAt = null;
        if (failed == 0)
            db.NibrsRecheckQueue.RemoveRange(rows);
        else
            retryAt = Fail(rows, DateTime.UtcNow, retry);
        await db.SaveChangesAsync(cancellationToken);
        Release(db, rows);
        return new NibrsRecheckPass(rows.Count, changed, failed, retryAt);
    }

    /// <summary>
    /// After a pass for the agency stopped with an error: its rows queued by <paramref name="passStartedAtUtc"/> are tried
    /// again later, counted failed unless <paramref name="conflict"/> (another save of a report row in between: tried again
    /// after the first wait, the count left as it was). Run in a context of its own, so nothing of the failed pass is saved
    /// with it.
    /// </summary>
    public static async Task<DateTime?> MarkFailedAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, DateTime passStartedAtUtc, NibrsRecheckRetry retry,
        bool conflict, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        var rows = await QueuedAsync(db, jurisdictionId, agencyId, passStartedAtUtc, cancellationToken);
        if (rows.Count == 0)
            return null;
        var retryAt = conflict ? Retry(rows, DateTime.UtcNow + retry.First) : Fail(rows, DateTime.UtcNow, retry);
        await db.SaveChangesAsync(cancellationToken);
        Release(db, rows);
        return retryAt;
    }

    /// <summary>The agency's rows queued by then, read past the agency filter (the worker has no user; a test may act as one).</summary>
    private static Task<List<NibrsRecheckQueueEntry>> QueuedAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, DateTime byUtc, CancellationToken cancellationToken) =>
        db.NibrsRecheckQueue.IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(q => q.JurisdictionId == jurisdictionId && q.AgencyId == agencyId && q.QueuedAtUtc <= byUtc)
            .OrderBy(q => q.QueuedAtUtc)
            .ThenBy(q => q.Id)
            .ToListAsync(cancellationToken);

    private static DateTime Fail(IReadOnlyList<NibrsRecheckQueueEntry> rows, DateTime nowUtc, NibrsRecheckRetry retry)
    {
        var attempts = rows.Max(r => r.Attempts) + 1;
        return Retry(rows, nowUtc + retry.After(attempts), attempts);
    }

    private static DateTime Retry(IReadOnlyList<NibrsRecheckQueueEntry> rows, DateTime retryAtUtc, int? attempts = null)
    {
        attempts ??= rows.Max(r => r.Attempts);
        foreach (var row in rows)
            row.Failed(attempts.Value, retryAtUtc);
        return retryAtUtc;
    }

    private static void Release(IApplicationDbContext db, IEnumerable<NibrsRecheckQueueEntry> rows)
    {
        foreach (var row in rows)
            db.Detach(row);
    }
}
