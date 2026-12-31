namespace Infrastructure.IntegrationTests.Lookups;

/// <summary>
/// A clock that a test moves, timers included: what waits on it (<see cref="Task.Delay(TimeSpan, TimeProvider)"/>) goes on when <see cref="Advance"/> passes its time. To move
/// the clock past a wait of code running beside the test, wait until that code is waiting (<see cref="IsWaitedForAt"/>): a wait begun after the move would end too late.
/// </summary>
internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() { lock (_gate) return _now; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => GetUtcNow().UtcTicks;

    public DateTime UtcNow => GetUtcNow().UtcDateTime;

    public void Advance(TimeSpan by)
    {
        List<ManualTimer> due;
        lock (_gate)
        {
            _now += by;
            due = _timers.Where(t => t.DueAt <= _now).ToList();
            foreach (var timer in due)
                timer.DueAt = null;
        }
        foreach (var timer in due)
            timer.Fire();
    }

    /// <summary>Whether something waits for exactly <paramref name="atUtc"/>.</summary>
    public bool IsWaitedForAt(DateTime atUtc) { lock (_gate) return _timers.Any(t => t.DueAt is { } due && due.UtcDateTime == atUtc); }

    /// <summary>The next moment something waits for; null when nothing does.</summary>
    public DateTime? NextWait() { lock (_gate) return _timers.Min(t => t.DueAt)?.UtcDateTime; }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset? DueAt { get; set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            var now = false;
            lock (clock._gate)
            {
                clock._timers.Remove(this);
                DueAt = null;
                if (dueTime == TimeSpan.Zero)
                    now = true;
                else if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    DueAt = clock._now + dueTime;
                    clock._timers.Add(this);
                }
            }
            if (now)
                Fire();
            return true;
        }

        public void Dispose() { lock (clock._gate) clock._timers.Remove(this); }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
