using System.Collections.Concurrent;

namespace Finance.Jobs;

/// <summary>The stop of the work that runs beside a person's requests (jobs, bank reads, waits for an approval): <see cref="Stop"/> cancels what holds the token of <see cref="Of"/> now; what is asked afterwards gets a new one.</summary>
public sealed class PersonStop
{
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _now = new();

    public CancellationToken Of(Guid user) => _now.GetOrAdd(user, _ => new CancellationTokenSource()).Token;

    public void Stop(Guid user)
    {
        if (_now.TryRemove(user, out var source)) source.Cancel();
    }
}
