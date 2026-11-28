using System.Text.Json;

namespace Finance.Banks;

/// <summary>
/// What a run of the sync did, in numbers and words (<c>bank_sync_runs.counts</c>): new, updated, same, upgraded, merged, skipped, held_back, superseded,
/// resolved, ended, balances, pages, the reasons of the rows it refused, and the flags that make a run partial. Never an amount, never a text of a booking.
/// </summary>
public sealed class SyncCounts
{
    /// <summary>What makes a run partial; each has its text <c>bank.flag.&lt;code&gt;</c>.</summary>
    public const string HistoryPageLimit = "history_page_limit", BalanceUnreadable = "balance_unreadable", RowsUnreadable = "rows_unreadable", AccountSyncFailed = "account_sync_failed";

    public static readonly string[] AllFlags = [HistoryPageLimit, BalanceUnreadable, RowsUnreadable, AccountSyncFailed];

    private readonly SortedDictionary<string, int> _numbers = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, int> _refused = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _flags = new(StringComparer.Ordinal);

    public int this[string name] => _numbers.GetValueOrDefault(name);
    public IReadOnlyDictionary<string, int> Refused => _refused;
    public IReadOnlyCollection<string> Flags => _flags;

    public void Add(string name, int n = 1) { if (n > 0) _numbers[name] = _numbers.GetValueOrDefault(name) + n; }

    public void Refuse(string reason, int n = 1) { if (n > 0) _refused[reason] = _refused.GetValueOrDefault(reason) + n; }

    /// <summary>Something was skipped or cut: the run is <c>partial</c> (ARCHITECTURE 6.5).</summary>
    public void Flag(string flag) => _flags.Add(flag);

    public string ToJson() => JsonSerializer.Serialize(new Dictionary<string, object>(_numbers.Select(n => KeyValuePair.Create(n.Key, (object)n.Value)))
    {
        ["refused"] = _refused, ["flags"] = _flags,
    });
}
