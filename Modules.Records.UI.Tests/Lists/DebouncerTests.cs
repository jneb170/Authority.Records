using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Tests.Lists;

/// <summary>
/// Filter as you type on the Arrests and Citations lists (issue #130): a burst of keystrokes
/// asks the server once, after the pause, and a cancelled wait never runs.
/// </summary>
public sealed class DebouncerTests
{
    private static readonly TimeSpan ShortPause = TimeSpan.FromMilliseconds(30);

    [Fact]
    public async Task ABurstOfCalls_RunsOnlyTheLast()
    {
        using var debouncer = new Debouncer(ShortPause);
        var runs = new List<int>();

        // Each call replaces the one before it, as keystrokes do.
        var first = debouncer.RunAsync(() => { runs.Add(1); return Task.CompletedTask; });
        var second = debouncer.RunAsync(() => { runs.Add(2); return Task.CompletedTask; });
        var third = debouncer.RunAsync(() => { runs.Add(3); return Task.CompletedTask; });

        var ran = await Task.WhenAll(first, second, third);
        Assert.Equal(new[] { false, false, true }, ran);
        Assert.Equal([3], runs);
        Assert.False(debouncer.IsPending);
    }

    [Fact]
    public async Task ACallAfterThePause_RunsAgain()
    {
        using var debouncer = new Debouncer(ShortPause);
        var runs = 0;

        Assert.True(await debouncer.RunAsync(() => { runs++; return Task.CompletedTask; }));
        Assert.True(await debouncer.RunAsync(() => { runs++; return Task.CompletedTask; }));
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Cancel_DropsTheWaitingCall()
    {
        using var debouncer = new Debouncer(TimeSpan.FromSeconds(5));
        var ran = false;

        var waiting = debouncer.RunAsync(() => { ran = true; return Task.CompletedTask; });
        Assert.True(debouncer.IsPending);
        debouncer.Cancel();

        Assert.False(await waiting);
        Assert.False(ran);
        Assert.False(debouncer.IsPending);
    }

    [Fact]
    public async Task Dispose_DropsTheWaitingCall()
    {
        var debouncer = new Debouncer(TimeSpan.FromSeconds(5));
        var ran = false;

        var waiting = debouncer.RunAsync(() => { ran = true; return Task.CompletedTask; });
        debouncer.Dispose();

        Assert.False(await waiting);
        Assert.False(ran);
    }

    [Fact]
    public void TheTypingPause_IsAboutThreeHundredMilliseconds() =>
        Assert.Equal(TimeSpan.FromMilliseconds(300), Debouncer.TypingPause);
}
