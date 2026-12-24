using System.Text.Json;
using Finance.Accounts;
using Finance.Balances;
using Base.Web.Settings;

namespace Finance.Rates;

/// <summary>
/// The currency every total is shown in (ARCHITECTURE 15.2). An explicit currency in a request wins, then the person's setting <c>report.currency</c>; empty means <b>derived, not
/// hard-coded</b>: the declared currency that most of the person's accounts have, a tie going to the one with the larger holding (the sum of their latest figures, then the code), and
/// EUR only for a person with no account at all.
/// </summary>
public sealed class ReportCurrency(AccountStore accounts, BalanceStore balances, SettingsStore settings)
{
    public async Task<string> ResolveAsync(Guid userId, string? requested, CancellationToken ct)
    {
        if (requested is { Length: 3 } && requested.All(char.IsAsciiLetterUpper)) return requested;
        if ((await settings.GetAllAsync(userId, ct)).TryGetValue(RateSettings.ReportCurrency, out var json) && JsonSerializer.Deserialize<string>(json) is { Length: 3 } own) return own;
        return await DerivedAsync(userId, ct);
    }

    /// <summary>The derived currency from accounts and latest figures a caller has read (the start page).</summary>
    public static string Derived(IReadOnlyList<Account> all, IEnumerable<Balance> latest)
    {
        if (all.Count == 0) return "EUR";
        var by = latest.ToLookup(b => b.AccountId);
        var held = all.SelectMany(a => CurrentBalance.Choose(by[a.Id], a.Currency).PerCurrency).GroupBy(b => b.Currency).ToDictionary(g => g.Key, g => g.Sum(b => b.Amount));
        return all.GroupBy(a => a.Currency).OrderByDescending(g => g.Count()).ThenByDescending(g => held.GetValueOrDefault(g.Key)).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
    }

    public async Task<string> DerivedAsync(Guid userId, CancellationToken ct)
    {
        var all = await accounts.AllAsync(userId, ct);
        if (all.Count == 0) return "EUR";
        return Derived(all, await balances.LatestDayAsync(userId, [.. all.Select(a => a.Id)], ct));
    }
}
