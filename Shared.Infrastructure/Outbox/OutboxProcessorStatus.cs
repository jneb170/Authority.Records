namespace Shared.Infrastructure.Outbox;

/// <summary>
/// When the outbox processor last showed it is working, for <c>/health/ready</c>: it started, woke after an idle
/// spell, handled a message, or found nothing left to deliver. A processor that is stuck (a handler that never
/// returns) or failing every pass (the database unreachable) stops recording it; one that is busy draining a large
/// backlog keeps recording it with each message. Users' activity says only whether the processor should be running.
/// </summary>
public sealed class OutboxProcessorStatus
{
    private long _lastProgressTicks = DateTime.MinValue.Ticks;

    /// <summary>The last time the processor made progress, in UTC; <see cref="DateTime.MinValue"/> if it never has.</summary>
    public DateTime LastProgressUtc => new(Interlocked.Read(ref _lastProgressTicks), DateTimeKind.Utc);

    public void RecordProgress(DateTime utc)
    {
        var ticks = utc.ToUniversalTime().Ticks;
        long current;
        do
        {
            current = Interlocked.Read(ref _lastProgressTicks);
            if (ticks <= current)
                return;
        }
        while (Interlocked.CompareExchange(ref _lastProgressTicks, ticks, current) != current);
    }
}
