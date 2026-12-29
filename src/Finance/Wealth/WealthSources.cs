using Finance.Accounts;
using Finance.Balances;
using Finance.Depot;
using Finance.Loans;

namespace Finance.Wealth;

/// <summary>
/// What counts toward the net worth today, one <see cref="SourceValue"/> each (ARCHITECTURE 15.3). A source counts only when the person has not turned it off: an account that is hidden or has
/// <c>in_net_worth = false</c> or says it is the same money as another (<c>counts_as_id</c>), an asset or a loan with <c>in_net_worth = false</c>, a loan that is not active. A loan account counts as a debt
/// <c>−|balance|</c>: the bank's sign for a loan account is not trusted. <b>Nothing is counted twice:</b> a loan linked to a loan account is that account (the account counts, the loan only adds its plan), and a loan
/// of a flat is a debt once, the equity is only shown.
/// </summary>
public sealed class WealthSources(AccountStore accounts, BalanceStore balances, AssetStore assets, LoanStore loans, DepotService depots)
{
    /// <summary>The accounts that count and the group each belongs to.</summary>
    public static bool Counts(Account a) => a.IsActive && a.InNetWorth && a.CountsAsId is null;

    public static string GroupOf(string kind) => kind switch { "depot" => "depots", "loan" => "debts", _ => "accounts" };

    public async Task<List<SourceValue>> TodayAsync(Guid userId, CancellationToken ct, DepotHoldings? held = null)
    {
        var counted = (await accounts.AllAsync(userId, ct)).Where(Counts).ToList();
        var latest = await balances.LatestDayAsync(userId, [.. counted.Select(a => a.Id)], ct);
        // a depot with positions (a trade or a snapshot) is valued by them; its entered balance is only the fallback of a depot with none, never both (P1-7)
        var valued = await depots.SourcesAsync(userId, [.. counted.Where(a => a.Kind == "depot")], ct, held);
        var assetRows = await assets.ListAsync(userId, ct);
        var gaps = await depots.ReportGapsAsync(userId, [.. counted.Where(a => a.Kind == "depot")], ct);
        var loanRows = await loans.ListAsync(userId, ct);
        return Compose(counted, latest, valued, assetRows, gaps, loanRows.Select(l => (l.Id, l.Name, l.Currency, l.InNetWorth, l.IsActive, l.AccountId, l.DebtValue)));
    }

    /// <summary>The accounts and depots that were left out of the wealth, each with what stands on it: shown quietly on Vermögen, never added. One that is the same money as another is not listed.</summary>
    public async Task<List<SourceValue>> OutsideAsync(Guid userId, CancellationToken ct)
    {
        var left = (await accounts.AllAsync(userId, ct)).Where(a => a.IsActive && !a.InNetWorth && a.CountsAsId is null).ToList();
        if (left.Count == 0) return [];
        var latest = await balances.LatestDayAsync(userId, [.. left.Select(a => a.Id)], ct);
        var valued = await depots.SourcesAsync(userId, [.. left.Where(a => a.Kind == "depot")], ct, null);
        return Compose(left, latest, valued, [], [], []);
    }

    /// <summary>The sources from what was read: the one rule, whoever read it.</summary>
    public static List<SourceValue> Compose(IReadOnlyList<Account> counted, IEnumerable<Balance> latestRows, IReadOnlyDictionary<Guid, List<SourceValue>> valued, IEnumerable<AssetData> assetRows,
        IEnumerable<SourceValue> gaps, IEnumerable<(Guid Id, string Name, string Currency, bool InNetWorth, bool IsActive, Guid? AccountId, decimal? DebtValue)> loanRows)
    {
        var sources = new List<SourceValue>();
        var latest = latestRows.ToLookup(b => b.AccountId);
        foreach (var a in counted)
        {
            if (valued.TryGetValue(a.Id, out var fromPositions)) { sources.AddRange(fromPositions.Select(s => s with { Bank = a.Institution })); continue; }
            foreach (var b in CurrentBalance.Choose(latest[a.Id], a.Currency).PerCurrency)
                sources.Add(new(a.Kind == "depot" ? "depot" : "account", GroupOf(a.Kind), a.Id, null, null, a.Name, b.Currency, a.Kind == "loan" ? -Math.Abs(b.Amount) : b.Amount) { Bank = a.Institution });
        }
        foreach (var a in assetRows)
            if (a.Fields.InNetWorth && a.Current is { } v) sources.Add(new("asset", "assets", null, a.Id, null, a.Fields.Name, a.Fields.Currency, v.Amount * a.Fields.SharePercent / 100m));
        sources.AddRange(gaps);
        foreach (var l in loanRows)
        {
            if (!l.InNetWorth || !l.IsActive) continue;
            // a debt nobody can state (no figure, or a linked account with no balance in the loan's currency) is named, so the total reads incomplete: never a silent skip, never 0
            if (l.DebtValue is not { } debt) sources.Add(new("loan", "debts", null, null, l.Id, l.Name, l.Currency, null, "loan:" + l.Name));
            else if (l.AccountId is null) sources.Add(new("loan", "debts", null, null, l.Id, l.Name, l.Currency, -debt));
        }
        return sources;
    }
}
