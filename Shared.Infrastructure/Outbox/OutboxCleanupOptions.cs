namespace Shared.Infrastructure.Outbox
{
    /// <summary>
    /// How long a delivered outbox message is kept, and how often the cleanup runs (section <c>OutboxCleanup</c>, so the
    /// environment variables are <c>OutboxCleanup__RetentionPeriod</c> and <c>OutboxCleanup__ExecutionInterval</c>). Host
    /// configuration, not an agency's: the outbox is the application's own, and holds no record.
    /// </summary>
    public sealed class OutboxCleanupOptions
    {
        public TimeSpan RetentionPeriod { get; init; } = TimeSpan.FromDays(7);

        public TimeSpan ExecutionInterval { get; init; } = TimeSpan.FromHours(6);
    }
}
