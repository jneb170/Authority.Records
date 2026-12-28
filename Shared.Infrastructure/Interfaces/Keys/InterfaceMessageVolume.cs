using System.Diagnostics.CodeAnalysis;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Shared.Infrastructure.Interfaces.Keys;

/// <summary>
/// How much one connection's system may hand in (roadmap 1G.0 PR 11; CJIS SC-5): a day's worth at once, given back evenly over a
/// day. The limit of calls a minute alone would let one system, gone wrong or in the wrong hands, fill the disk every agency's
/// records are on within hours. In memory, so a restart gives it back in full.
/// </summary>
public sealed class InterfaceMessageVolume(IOptions<InterfaceSystemsOptions> options) : IDisposable
{
    /// <summary>
    /// What keeping a message takes beside its text: its row, its access row in the audit trail and their indexes. Counted, so
    /// that very many very small messages are bounded too, and the rows of refused ones.
    /// </summary>
    public const int RowBytes = 2 * UnitBytes;

    private const int UnitBytes = 1024;
    private const int PartsOfADay = 24 * 12;

    private readonly PartitionedRateLimiter<Guid> _connections = PartitionedRateLimiter.Create<Guid, Guid>(connection =>
        RateLimitPartition.GetTokenBucketLimiter(connection, _ =>
        {
            // At least 2: more than the largest message, which could otherwise never be let in.
            var aDay = Math.Clamp(options.Value.MegabytesPerDay, 2, 1024 * 1024) * UnitBytes;
            return new TokenBucketRateLimiterOptions
            {
                TokenLimit = aDay,
                TokensPerPeriod = Math.Max(1, aDay / PartsOfADay),
                ReplenishmentPeriod = TimeSpan.FromDays(1) / PartsOfADay,
                QueueLimit = 0,
            };
        }));

    /// <summary>Takes what a message of <paramref name="bytes"/> bytes needs from what is left; false, with when to try again, when it is more than that.</summary>
    public bool TryTake(Guid connectionId, int bytes, [NotNullWhen(false)] out TimeSpan? retryAfter)
    {
        using var lease = _connections.AttemptAcquire(connectionId, (bytes + RowBytes + UnitBytes - 1) / UnitBytes);
        retryAfter = lease.IsAcquired ? null
            : lease.TryGetMetadata(MetadataName.RetryAfter, out var after) ? after : TimeSpan.FromDays(1) / PartsOfADay;
        return lease.IsAcquired;
    }

    public void Dispose() => _connections.Dispose();
}
