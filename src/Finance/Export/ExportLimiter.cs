namespace Finance.Export;

/// <summary>"At most N exports an hour" (or restores: <c>what</c> names the kind of work) per person (ARCHITECTURE 18.3), kept in memory: it resets with the app, which only ever gives a person another hour.</summary>
public sealed class ExportLimiter(TimeProvider time)
{
    private readonly Dictionary<(Guid, string), Queue<DateTimeOffset>> _tries = [];

    /// <summary>Counts an export; 0 when it may go on, else the seconds to wait.</summary>
    public int Try(Guid person, int perHour, string what = "export") => Try(person, perHour, TimeSpan.FromHours(1), what);

    /// <summary>Counts one try of <paramref name="what"/> in a sliding <paramref name="window"/>; 0 when it may go on, else the seconds to wait (the FinTS PIN and TAN use it: a window of minutes, not a minute's fixed one).</summary>
    public int Try(Guid person, int count, TimeSpan window, string what)
    {
        lock (_tries)
        {
            var now = time.GetUtcNow();
            if (!_tries.TryGetValue((person, what), out var queue)) _tries[(person, what)] = queue = new Queue<DateTimeOffset>();
            while (queue.Count > 0 && now - queue.Peek() >= window) queue.Dequeue();
            if (queue.Count >= count) return Math.Max(1, (int)(window - (now - queue.Peek())).TotalSeconds);
            queue.Enqueue(now);
            return 0;
        }
    }

    /// <summary>How many tries of <paramref name="what"/> are left in the window and, when none is, the seconds until one is: reads the count and uses nothing.</summary>
    public (int Left, int Wait) Peek(Guid person, int count, TimeSpan window, string what)
    {
        lock (_tries)
        {
            var now = time.GetUtcNow();
            if (!_tries.TryGetValue((person, what), out var queue)) return (count, 0);
            while (queue.Count > 0 && now - queue.Peek() >= window) queue.Dequeue();
            return queue.Count >= count ? (0, Math.Max(1, (int)(window - (now - queue.Peek())).TotalSeconds)) : (count - queue.Count, 0);
        }
    }
}
