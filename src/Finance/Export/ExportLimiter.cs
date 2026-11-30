namespace Finance.Export;

/// <summary>"At most N exports an hour" (or restores: <c>what</c> names the kind of work) per person (ARCHITECTURE 18.3), kept in memory: it resets with the app, which only ever gives a person another hour.</summary>
public sealed class ExportLimiter(TimeProvider time)
{
    private readonly Dictionary<(Guid, string), Queue<DateTimeOffset>> _tries = [];

    /// <summary>Counts an export; 0 when it may go on, else the seconds to wait.</summary>
    public int Try(Guid person, int perHour, string what = "export")
    {
        lock (_tries)
        {
            var now = time.GetUtcNow();
            if (!_tries.TryGetValue((person, what), out var queue)) _tries[(person, what)] = queue = new Queue<DateTimeOffset>();
            while (queue.Count > 0 && now - queue.Peek() >= TimeSpan.FromHours(1)) queue.Dequeue();
            if (queue.Count >= perHour) return Math.Max(1, (int)(TimeSpan.FromHours(1) - (now - queue.Peek())).TotalSeconds);
            queue.Enqueue(now);
            return 0;
        }
    }
}
