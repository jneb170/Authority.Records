using Shared.Infrastructure.Identity;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>Roadmap 1.5 PR 7a (CJIS AC-7): one check at a time for an account. <c>WebSignInThrottleTests</c> has the lockout it keeps whole.</summary>
public sealed class AccountCheckGateTests
{
    private readonly AccountCheckGate _gate = new();

    [Fact]
    public async Task An_account_s_checks_take_turns_and_another_account_s_do_not_wait()
    {
        var now = 0;
        var most = 0;
        var other = await _gate.EnterAsync("other", CancellationToken.None); // Held throughout.

        await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(async () =>
        {
            using var turn = await _gate.EnterAsync("officer", CancellationToken.None);
            most = Math.Max(most, Interlocked.Increment(ref now));
            await Task.Yield();
            Interlocked.Decrement(ref now);
        }))).WaitAsync(TimeSpan.FromMinutes(1));

        Assert.Equal((1, 1), (most, _gate.Count));
        other.Dispose();
        Assert.Equal(0, _gate.Count);
    }

    [Fact]
    public async Task Whoever_goes_away_while_waiting_holds_nobody_up_and_leaves_nothing()
    {
        var first = await _gate.EnterAsync("officer", CancellationToken.None);
        using var gone = new CancellationTokenSource();
        var waiting = _gate.EnterAsync("officer", gone.Token);
        var behind = _gate.EnterAsync("officer", CancellationToken.None);

        gone.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.False(behind.IsCompleted);

        first.Dispose();
        first.Dispose(); // Twice lets nobody else in.
        var third = _gate.EnterAsync("officer", CancellationToken.None);
        using (await behind.WaitAsync(TimeSpan.FromMinutes(1)))
            Assert.False(third.IsCompleted);
        (await third.WaitAsync(TimeSpan.FromMinutes(1))).Dispose();
        Assert.Equal(0, _gate.Count);
    }
}
