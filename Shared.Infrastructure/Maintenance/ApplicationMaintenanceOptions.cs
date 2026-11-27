namespace Shared.Infrastructure.Maintenance;

public sealed class ApplicationMaintenanceOptions
{
    public TimeSpan InactivityThreshold { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan OutboxPollingInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the outbox processor's claim on a message lasts. A message claimed longer ago
    /// than this and still not processed (its processor was stopped or killed mid-message, or
    /// failed to record the outcome) can be claimed again. Dispatching one event takes well under
    /// a second, so the lease only has to outlast a slow handler.
    /// </summary>
    public TimeSpan OutboxClaimTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long one event's in-process handlers may run after a save has committed before the immediate dispatch gives
    /// up on it and leaves it, and the events after it, to the outbox processor. A projection takes milliseconds; this
    /// only bounds one that hangs, where the handler observes its token (between database commands). It is never the
    /// caller's token, which a browser aborting its fetch would cancel. A value that is not positive means the default, and
    /// one longer than about 24.8 days (the longest a cancellation token source takes) means that longest.
    /// </summary>
    public TimeSpan ImmediateDispatchTimeout { get; init; } = TimeSpan.FromSeconds(30);
}
