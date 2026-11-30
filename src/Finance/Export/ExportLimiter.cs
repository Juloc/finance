namespace Finance.Export;

/// <summary>"At most N exports an hour" per person (ARCHITECTURE 18.3), kept in memory: it resets with the app, which only ever gives a person another hour.</summary>
public sealed class ExportLimiter(TimeProvider time)
{
    private readonly Dictionary<Guid, Queue<DateTimeOffset>> _tries = [];

    /// <summary>Counts an export; 0 when it may go on, else the seconds to wait.</summary>
    public int Try(Guid person, int perHour)
    {
        lock (_tries)
        {
            var now = time.GetUtcNow();
            if (!_tries.TryGetValue(person, out var queue)) _tries[person] = queue = new Queue<DateTimeOffset>();
            while (queue.Count > 0 && now - queue.Peek() >= TimeSpan.FromHours(1)) queue.Dequeue();
            if (queue.Count >= perHour) return Math.Max(1, (int)(TimeSpan.FromHours(1) - (now - queue.Peek())).TotalSeconds);
            queue.Enqueue(now);
            return 0;
        }
    }
}
