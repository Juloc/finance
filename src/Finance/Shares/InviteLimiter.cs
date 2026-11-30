namespace Finance.Shares;

/// <summary>
/// "At most N tries an hour" for inviting by name (ARCHITECTURE 17.3): every try counts, whether the name exists or not, so the answer to an unknown name is not an oracle for the names of
/// the installation. Kept in memory per owner (it resets with the app, which only ever gives a tried name another hour).
/// </summary>
public sealed class InviteLimiter(TimeProvider time)
{
    private readonly Dictionary<Guid, Queue<DateTimeOffset>> _tries = [];

    /// <summary>Counts a try; 0 when it may go on, else the seconds to wait.</summary>
    public int Try(Guid owner, int perHour)
    {
        lock (_tries)
        {
            var now = time.GetUtcNow();
            if (!_tries.TryGetValue(owner, out var queue)) _tries[owner] = queue = new Queue<DateTimeOffset>();
            while (queue.Count > 0 && now - queue.Peek() >= TimeSpan.FromHours(1)) queue.Dequeue();
            if (queue.Count >= perHour) return Math.Max(1, (int)(TimeSpan.FromHours(1) - (now - queue.Peek())).TotalSeconds);
            queue.Enqueue(now);
            return 0;
        }
    }
}
