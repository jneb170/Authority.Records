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
}
