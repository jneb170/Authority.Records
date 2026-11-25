namespace Modules.Records.UI.Helpers;

/// <summary>
/// Runs an action once calls stop arriving for a while, such as a list search once typing pauses
/// (issue #130). Each call cancels the one before it, so a burst of keystrokes ends in one run.
/// Meant for one Blazor component, whose events arrive one at a time on its renderer.
/// </summary>
public sealed class Debouncer : IDisposable
{
    /// <summary>The pause after the last keystroke before a list filters as you type.</summary>
    public static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(300);

    private readonly TimeSpan _delay;
    private readonly TimeProvider _timeProvider;
    private CancellationTokenSource? _pending;

    public Debouncer(TimeSpan delay, TimeProvider? timeProvider = null)
    {
        _delay = delay;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>True while a call is waiting out its delay.</summary>
    public bool IsPending => _pending is not null;

    /// <summary>
    /// Waits for the delay, then runs <paramref name="action"/> unless another call or
    /// <see cref="Cancel"/> came in meanwhile. Returns whether the action ran.
    /// </summary>
    public async Task<bool> RunAsync(Func<Task> action)
    {
        Cancel();
        var pending = new CancellationTokenSource();
        _pending = pending;

        try
        {
            await Task.Delay(_delay, _timeProvider, pending.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        if (!ReferenceEquals(_pending, pending))
            return false;

        _pending = null;
        pending.Dispose();
        await action();
        return true;
    }

    /// <summary>Drops the waiting call, if any, so it never runs.</summary>
    public void Cancel()
    {
        var pending = _pending;
        _pending = null;
        if (pending is null)
            return;

        pending.Cancel();
        pending.Dispose();
    }

    public void Dispose() => Cancel();
}
