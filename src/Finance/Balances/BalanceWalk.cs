namespace Finance.Balances;

/// <summary>
/// The balance of one account in one currency at the end of any day, from its measured figures and the sums of its booked rows per day (ARCHITECTURE 15.3). The same rule as
/// <see cref="BalanceHistory.At"/> (the nearest figure on or after the day, minus the booked rows after the day up to it; with none after, the newest before it plus the rows since), made for
/// many days at once: the rows are summed once into a running total and a day is a binary search. <b>A measured figure of a past day is kept and the walk re-anchors on it</b>
/// (it is the nearest figure of the days before it). Before the first booked row or the first figure the account has no balance: null, and the account is not counted as missing. <b>With no figure
/// at all there is nothing to walk from</b>: every day is null (a booked row alone says what moved, never where it started), and the caller leaves the account out by name.
/// </summary>
public sealed class BalanceWalk
{
    private readonly (DateOnly Day, decimal Amount)[] _anchors;
    private readonly DateOnly[] _days;
    private readonly decimal[] _running;

    public BalanceWalk(IEnumerable<(DateOnly AsOf, decimal Amount)> anchors, IEnumerable<(DateOnly Day, decimal Sum)> daily)
    {
        _anchors = [.. anchors.OrderBy(a => a.AsOf).Select(a => (a.AsOf, a.Amount))];
        var rows = daily.GroupBy(d => d.Day).OrderBy(g => g.Key).ToArray();
        _days = [.. rows.Select(g => g.Key)];
        _running = new decimal[rows.Length];
        decimal sum = 0;
        for (var i = 0; i < rows.Length; i++) _running[i] = sum += rows[i].Sum(d => d.Sum);
        FirstDay = _anchors.Length == 0 ? null : new[] { _anchors[0].Day, _days.Length > 0 ? _days[0] : _anchors[0].Day }.Min();
    }

    /// <summary>True when the account has at least one figure to walk from.</summary>
    public bool Anchored => _anchors.Length > 0;

    /// <summary>The first day the account has a balance: its first booked row or its first figure, whichever is earlier; null for an account with no figure.</summary>
    public DateOnly? FirstDay { get; }

    /// <summary>What the account held before its first row: nothing for one that began with it, the earlier money for one whose bank only tells the last months, the first figure for one without rows. Null without a figure.</summary>
    public decimal? Opening => Anchored ? _anchors[0].Amount - Upto(_anchors[0].Day) : null;

    /// <summary>The rows up to and including <paramref name="day"/>, added up.</summary>
    private decimal Upto(DateOnly day)
    {
        int lo = 0, hi = _days.Length - 1, found = -1;
        while (lo <= hi) { var mid = (lo + hi) / 2; if (_days[mid] <= day) { found = mid; lo = mid + 1; } else hi = mid - 1; }
        return found < 0 ? 0m : _running[found];
    }

    public decimal? At(DateOnly day)
    {
        if (FirstDay is not { } first || day < first) return null;     // no figure: no first day
        // the nearest figure on or after the day
        int lo = 0, hi = _anchors.Length - 1, next = -1;
        while (lo <= hi) { var mid = (lo + hi) / 2; if (_anchors[mid].Day >= day) { next = mid; hi = mid - 1; } else lo = mid + 1; }
        if (next >= 0) return _anchors[next].Amount - (Upto(_anchors[next].Day) - Upto(day));
        var last = _anchors[^1];
        return last.Amount + (Upto(day) - Upto(last.Day));
    }
}
