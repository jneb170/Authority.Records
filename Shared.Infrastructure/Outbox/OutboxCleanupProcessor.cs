using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Outbox;

/// <summary>
/// Deletes the outbox messages delivered longer ago than the retention period, and the dead letters queued again longer
/// ago than it (their content went back to the outbox as a message of its own). Never a message still to be delivered, one
/// waiting for a retry, one that failed, or a dead letter nobody has queued again, however old. Nothing reads a delivered
/// message: the records and the audit trail hold their own data.
/// </summary>
public sealed class OutboxCleanupProcessor
{
    private readonly AppDbContext _dbContext;
    private readonly ILogger<OutboxCleanupProcessor> _logger;

    public OutboxCleanupProcessor(
        AppDbContext dbContext,
        ILogger<OutboxCleanupProcessor> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    /// <summary>
    /// How many rows one statement deletes. Each batch commits by itself, so a first pass over a long backlog keeps what it
    /// has done when it is stopped; one statement for all of it that passed the command timeout would be rolled back, and
    /// fail again at every pass.
    /// </summary>
    internal int BatchSize { get; init; } = 5_000;

    /// <summary>One pass. Returns how many rows it deleted.</summary>
    public async Task<int> CleanupAsync(
        TimeSpan retentionPeriod,
        CancellationToken cancellationToken = default)
    {
        var cutoffDate = DateTime.UtcNow.Subtract(retentionPeriod);

        var deleted = await DeleteAsync(
            _dbContext.OutboxMessages
                .Where(m => m.ProcessedOnUtc != null && m.ProcessedOnUtc < cutoffDate)
                .OrderBy(m => m.Id),
            "delivered messages",
            cutoffDate,
            cancellationToken);

        var deadLetterDeleted = await DeleteAsync(
            _dbContext.DeadLetterMessages
                .Where(m => m.RequeuedOnUtc != null && m.RequeuedOnUtc < cutoffDate)
                .OrderBy(m => m.Id),
            "requeued dead letters",
            cutoffDate,
            cancellationToken);

        return deleted + deadLetterDeleted;
    }

    /// <summary>
    /// Deletes the rows a batch at a time until none is left. In the order of their key, so that each batch takes up the
    /// index where the last one stopped instead of reading the whole table again: no index covers the dates.
    /// </summary>
    private async Task<int> DeleteAsync<T>(
        IQueryable<T> expired, string what, DateTime cutoffDate, CancellationToken cancellationToken)
        where T : class
    {
        var total = 0;
        try
        {
            int deleted;
            do
            {
                deleted = await expired.Take(BatchSize).ExecuteDeleteAsync(cancellationToken);
                total += deleted;
            }
            // Not "until a batch is short": a batch also comes back short when a court order's removal took some of its rows.
            while (deleted > 0);
            return total;
        }
        finally
        {
            // Whatever stops the pass, the batches before it are committed, and the log says how many rows went.
            if (total > 0)
            {
                _logger.LogInformation(
                    "Outbox cleanup removed {Count} {What} older than {Cutoff:u}.", total, what, cutoffDate);
            }
        }
    }
}
