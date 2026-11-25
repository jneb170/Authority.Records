using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Shared.Infrastructure.Maintenance;

namespace Modules.Records.UI.Middleware;

/// <summary>
/// Counts what a signed-in user does in a Blazor circuit as activity, as
/// <see cref="ApplicationMaintenanceMiddleware"/> counts their HTTP requests. A Blazor Server page makes one request
/// when it loads and then talks over its circuit, so without this someone working on one page for longer than
/// <see cref="ApplicationMaintenanceOptions.InactivityThreshold"/> looked idle: the outbox processor stopped polling
/// and <c>/health/ready</c> stopped checking it. Everything the browser sends over the circuit counts: events, JS
/// interop and navigation, and also its acknowledgement of each render. A page in view mode sends nothing on its own,
/// so a tab left open there goes idle; a record page in Modify mode re-renders every second for its lock countdown,
/// so it counts as activity until the lock expires and the page leaves Modify mode.
/// </summary>
public sealed class ActivityCircuitHandler(
    IApplicationActivityTracker activityTracker,
    AuthenticationStateProvider authenticationStateProvider,
    ILogger<ActivityCircuitHandler> logger) : CircuitHandler
{
    // Recording takes a lock and wakes the outbox processor; once every few seconds per circuit is plenty
    // against an idle threshold measured in minutes.
    private static readonly TimeSpan RecordEvery = TimeSpan.FromSeconds(5);
    private DateTime _lastRecordedUtc = DateTime.MinValue;

    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(
        Func<CircuitInboundActivityContext, Task> next)
        => async context =>
        {
            await RecordAsync();
            await next(context);
        };

    private async Task RecordAsync()
    {
        var now = DateTime.UtcNow;
        if (now - _lastRecordedUtc < RecordEvery)
            return;

        try
        {
            var state = await authenticationStateProvider.GetAuthenticationStateAsync();
            if (state.User.Identity?.IsAuthenticated != true)
                return;

            _lastRecordedUtc = now;
            activityTracker.RecordActivity(now);
        }
        catch (Exception ex)
        {
            // Activity tracking must never break the user's circuit.
            logger.LogDebug(ex, "Could not record circuit activity.");
        }
    }
}
