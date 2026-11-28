namespace Finance.Tests;

/// <summary>
/// A clock that moves only when told to, and whose waiting (<c>Task.Delay(…, time)</c>) ends only when it moves past the end of the wait: a test
/// can step through a runner's sleeps without waiting for any of them. One-shot timers only, which is all <c>Task.Delay</c> asks for.
/// </summary>
internal sealed class StepTime(DateTimeOffset start) : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _now = start;
    private readonly List<StepTimer> _timers = [];

    public override DateTimeOffset GetUtcNow() { lock (_gate) return _now; }

    /// <summary>How many waits are open right now.</summary>
    public int Waiting { get { lock (_gate) return _timers.Count(t => t.Due is not null); } }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new StepTimer(this, callback, state);
        timer.Change(dueTime, period);
        lock (_gate) _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        StepTimer[] ripe;
        lock (_gate)
        {
            _now += by;
            ripe = [.. _timers.Where(t => t.Due <= _now)];
            foreach (var t in ripe) t.Due = null;
        }
        foreach (var t in ripe) t.Fire();
    }

    private sealed class StepTimer(StepTime owner, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset? Due;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate) Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._now + dueTime;
            return true;
        }

        public void Fire() => callback(state);

        public void Dispose() { lock (owner._gate) { Due = null; owner._timers.Remove(this); } }

        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
