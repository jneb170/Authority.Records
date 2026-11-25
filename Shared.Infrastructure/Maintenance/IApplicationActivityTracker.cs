namespace Shared.Infrastructure.Maintenance;

public interface IApplicationActivityTracker
{
    DateTime LastActivityUtc { get; }

    /// <summary>
    /// When the current run of activity began: the first activity after a gap of at least
    /// <see cref="ApplicationMaintenanceOptions.InactivityThreshold"/>, or startup. The background processors poll
    /// only while there is recent activity, so this is when they last woke up and started catching up.
    /// </summary>
    DateTime ActiveSinceUtc { get; }

    bool HasRecentActivity(TimeSpan threshold, DateTime nowUtc);
    void RecordActivity(DateTime? activityUtc = null);
    Task WaitForActivityAsync(DateTime observedLastActivityUtc, CancellationToken cancellationToken);
}
