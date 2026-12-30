using Base.Core;

namespace Finance.Imports;

/// <summary>A bank's CSV that waits for the person to say which column is what: its bytes (in memory only), its name and the column step it was read into.</summary>
public sealed record PendingCsv(byte[] Bytes, string FileName, ColumnsDto Columns, DateTimeOffset At);

/// <summary>
/// The CSV between its two steps (PAGES, Import): the file is read once, the page shows the first rows with a choice above every column, and the person's answer plans the file. A bank file is never stored (ARCHITECTURE 5), so what
/// waits waits in memory: at most two files per person (the oldest goes), fifteen minutes each, gone when it is planned. A person with a plan in hand does not lose it: the plan is stored, this is only the step before it.
/// </summary>
public sealed class ImportPending(TimeProvider time)
{
    private const int PerPerson = 2;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private readonly Dictionary<(Guid User, Guid Id), PendingCsv> _kept = [];

    public void Keep(Guid userId, Guid id, byte[] bytes, string fileName, ColumnsDto columns)
    {
        lock (_kept)
        {
            Sweep();
            while (_kept.Count(k => k.Key.User == userId) >= PerPerson) _kept.Remove(_kept.Where(k => k.Key.User == userId).MinBy(k => k.Value.At).Key);
            _kept[(userId, id)] = new PendingCsv(bytes, fileName, columns, time.GetUtcNow());
        }
    }

    /// <summary>The waiting file of this person (another person's id is none, as an id that never was).</summary>
    public PendingCsv? Find(Guid userId, Guid id)
    {
        lock (_kept)
        {
            Sweep();
            return _kept.GetValueOrDefault((userId, id));
        }
    }

    public void Forget(Guid userId, Guid id)
    {
        lock (_kept) _kept.Remove((userId, id));
    }

    public void ForgetAll(Guid userId)
    {
        lock (_kept)
            foreach (var key in _kept.Keys.Where(k => k.User == userId).ToArray()) _kept.Remove(key);
    }

    private void Sweep()
    {
        var old = time.GetUtcNow() - Lifetime;
        foreach (var key in _kept.Where(k => k.Value.At < old).Select(k => k.Key).ToArray()) _kept.Remove(key);
    }
}
