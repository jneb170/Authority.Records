using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.UI.Middleware;
using Shared.Infrastructure.Maintenance;

namespace Modules.Records.UI.Tests.Middleware;

/// <summary>
/// What a signed-in user does in a Blazor circuit counts as activity, so the outbox processor keeps polling and
/// <c>/health/ready</c> keeps checking it while someone works on one page for longer than the idle threshold.
/// </summary>
public sealed class ActivityCircuitHandlerTests
{
    private static readonly DateTime LongAgo = DateTime.UtcNow.AddHours(-1);

    [Fact]
    public async Task SignedInUsersCircuitActivity_IsRecorded()
    {
        var tracker = TrackerIdleSince(LongAgo);
        var nextCalls = 0;
        var handler = Handler(tracker, signedIn: true).CreateInboundActivityHandler(_ => { nextCalls++; return Task.CompletedTask; });

        await handler(null!);

        Assert.True(tracker.LastActivityUtc > LongAgo);
        Assert.True(tracker.HasRecentActivity(TimeSpan.FromMinutes(5), DateTime.UtcNow));
        Assert.Equal(1, nextCalls);
    }

    [Fact]
    public async Task AnonymousCircuitActivity_IsNotRecorded_ButStillHandled()
    {
        var tracker = TrackerIdleSince(LongAgo);
        var nextCalls = 0;
        var handler = Handler(tracker, signedIn: false).CreateInboundActivityHandler(_ => { nextCalls++; return Task.CompletedTask; });

        await handler(null!);

        Assert.Equal(LongAgo, tracker.LastActivityUtc);
        Assert.Equal(1, nextCalls);
    }

    [Fact]
    public async Task AFailingAuthenticationLookup_DoesNotBreakTheCircuit()
    {
        var tracker = TrackerIdleSince(LongAgo);
        var nextCalls = 0;
        var handler = new ActivityCircuitHandler(tracker, new ThrowingAuthenticationStateProvider(), NullLogger<ActivityCircuitHandler>.Instance)
            .CreateInboundActivityHandler(_ => { nextCalls++; return Task.CompletedTask; });

        await handler(null!);

        Assert.Equal(1, nextCalls);
    }

    private static ActivityCircuitHandler Handler(IApplicationActivityTracker tracker, bool signedIn)
        => new(tracker, new FixedAuthenticationStateProvider(signedIn), NullLogger<ActivityCircuitHandler>.Instance);

    private static FakeTracker TrackerIdleSince(DateTime utc) => new(utc);

    private sealed class FakeTracker(DateTime lastActivityUtc) : IApplicationActivityTracker
    {
        public DateTime LastActivityUtc { get; private set; } = lastActivityUtc;
        public bool HasRecentActivity(TimeSpan threshold, DateTime nowUtc) => nowUtc - LastActivityUtc < threshold;
        public void RecordActivity(DateTime? activityUtc = null) => LastActivityUtc = activityUtc ?? DateTime.UtcNow;
        public Task WaitForActivityAsync(DateTime observedLastActivityUtc, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FixedAuthenticationStateProvider(bool signedIn) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync()
            => Task.FromResult(new AuthenticationState(signedIn
                ? new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "officer")], "Test"))
                : new ClaimsPrincipal(new ClaimsIdentity())));
    }

    private sealed class ThrowingAuthenticationStateProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync()
            => throw new InvalidOperationException("No authentication state.");
    }
}
