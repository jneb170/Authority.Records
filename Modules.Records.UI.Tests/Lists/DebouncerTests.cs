using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Tests.Lists;

/// <summary>
/// Filter as you type on the Arrests and Citations lists (issue #130): a burst of keystrokes
/// asks the server once, after the pause, and a cancelled wait never runs.
/// The clock is driven by hand, so no test depends on how quickly the machine reaches the
/// next call (a 30 ms real-time pause made the burst test flaky on a busy CI runner).
/// </summary>
public sealed class DebouncerTests
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(300);

    [Fact]
    public async Task ABurstOfCalls_RunsOnlyTheLast()
    {
        var clock = new ManualTimeProvider();
        using var debouncer = new Debouncer(Pause, clock);
        var runs = new List<int>();

        // Each call replaces the one before it, as keystrokes do.
        var first = debouncer.RunAsync(() => { runs.Add(1); return Task.CompletedTask; });
        var second = debouncer.RunAsync(() => { runs.Add(2); return Task.CompletedTask; });
        var third = debouncer.RunAsync(() => { runs.Add(3); return Task.CompletedTask; });
        Assert.Equal(1, clock.ScheduledTimerCount); // the replaced calls let go of their timers

        clock.Advance(Pause);

        var ran = await Task.WhenAll(first, second, third);
        Assert.Equal(new[] { false, false, true }, ran);
        Assert.Equal([3], runs);
        Assert.False(debouncer.IsPending);
    }

    [Fact]
    public async Task EachKeystroke_RestartsThePause()
    {
        var clock = new ManualTimeProvider();
        using var debouncer = new Debouncer(Pause, clock);
        var runs = new List<int>();

        var first = debouncer.RunAsync(() => { runs.Add(1); return Task.CompletedTask; });
        clock.Advance(Pause - TimeSpan.FromMilliseconds(1));
        var second = debouncer.RunAsync(() => { runs.Add(2); return Task.CompletedTask; });

        // The first call's pause would have ended here; the second call's has not.
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.False(await first);
        Assert.False(second.IsCompleted);
        Assert.True(debouncer.IsPending);
        Assert.Empty(runs);

        clock.Advance(Pause);
        Assert.True(await second);
        Assert.Equal([2], runs);
    }

    [Fact]
    public async Task ACallAfterThePause_RunsAgain()
    {
        var clock = new ManualTimeProvider();
        using var debouncer = new Debouncer(Pause, clock);
        var runs = 0;

        var firstCall = debouncer.RunAsync(() => { runs++; return Task.CompletedTask; });
        clock.Advance(Pause);
        Assert.True(await firstCall);

        var secondCall = debouncer.RunAsync(() => { runs++; return Task.CompletedTask; });
        clock.Advance(Pause);
        Assert.True(await secondCall);
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Cancel_DropsTheWaitingCall()
    {
        var clock = new ManualTimeProvider();
        using var debouncer = new Debouncer(Pause, clock);
        var ran = false;

        var waiting = debouncer.RunAsync(() => { ran = true; return Task.CompletedTask; });
        Assert.True(debouncer.IsPending);
        debouncer.Cancel();
        Assert.Equal(0, clock.ScheduledTimerCount);
        clock.Advance(Pause);

        Assert.False(await waiting);
        Assert.False(ran);
        Assert.False(debouncer.IsPending);
    }

    [Fact]
    public async Task Dispose_DropsTheWaitingCall()
    {
        var clock = new ManualTimeProvider();
        var debouncer = new Debouncer(Pause, clock);
        var ran = false;

        var waiting = debouncer.RunAsync(() => { ran = true; return Task.CompletedTask; });
        debouncer.Dispose();
        Assert.Equal(0, clock.ScheduledTimerCount);
        clock.Advance(Pause);

        Assert.False(await waiting);
        Assert.False(ran);
    }

    [Fact]
    public void TheTypingPause_IsAboutThreeHundredMilliseconds() =>
        Assert.Equal(TimeSpan.FromMilliseconds(300), Debouncer.TypingPause);
}
