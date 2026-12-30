using System.Collections.Concurrent;
using Base.Core;

namespace Finance.Banks.FinTs;

/// <summary>
/// A PIN reaches the bank once: the same PIN of the same flow (and connection) is not sent again within a minute of the bank's last answer to it, nor while a
/// call with it is still running (a doubled tap or submit is two requests, and a bank locks the access after three wrong PINs). A second call gets the first
/// call's result, or "already running" while that call is not done; it makes no bank message and uses no try. Only a hash of the PIN (<see cref="ContentMac"/>)
/// is kept, in memory, for that minute; the PIN itself is never kept or logged. An answer that says "too many tries" or "being read" is not kept: no bank message was made.
/// </summary>
public sealed class FinTsOnce(ContentMac mac, TimeProvider time)
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
    private static readonly Error Already = Error.Conflict("bank.fints_running", "This login is running already.");

    private sealed class Entry { public DateTimeOffset? Done; public Result<FinTsAnswer> Result; }

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    /// <summary>The person's access ended: no answer of theirs is kept.</summary>
    public void Forget(Guid userId)
    {
        foreach (var key in _entries.Keys.Where(k => k.Split(':')[1] == userId.ToString())) _entries.TryRemove(key, out _);
    }

    /// <param name="flow">What is done (<c>relogin</c>, <c>pin</c>, <c>connect</c>).</param>
    /// <param name="scope">The connection id, or the bank code of a connect.</param>
    /// <param name="secret">The PIN, or for a connect the login and the PIN: only its hash is kept.</param>
    public async Task<Result<FinTsAnswer>> RunAsync(string flow, Guid userId, string scope, string secret, Func<Task<Result<FinTsAnswer>>> run)
    {
        foreach (var (k, e) in _entries) if (e.Done is { } d && time.GetUtcNow() - d >= Window) _entries.TryRemove(new KeyValuePair<string, Entry>(k, e));
        var key = $"{flow}:{userId}:{scope}:{Convert.ToHexString(mac.Of(secret))}";
        var mine = new Entry();
        while (true)
        {
            var current = _entries.GetOrAdd(key, mine);
            if (ReferenceEquals(current, mine)) break;
            if (current.Done is not { } done) return Already;
            if (time.GetUtcNow() - done < Window) return current.Result;
            _entries.TryRemove(new KeyValuePair<string, Entry>(key, current));
        }
        Result<FinTsAnswer> result;
        try { result = await run(); }
        catch { _entries.TryRemove(new KeyValuePair<string, Entry>(key, mine)); throw; }
        if (result.Error is { Kind: ErrorKind.TooMany } or { Code: "bank.sync_running" }) _entries.TryRemove(new KeyValuePair<string, Entry>(key, mine));
        else { mine.Result = result; mine.Done = time.GetUtcNow(); }
        return result;
    }
}
