namespace Shared.Infrastructure.Locks;

public sealed class LockCleanupOptions
{
    /// <summary>
    /// How often the cleanup service checks for expired locks (default: 1 minute).
    /// </summary>
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromMinutes(1);
}
