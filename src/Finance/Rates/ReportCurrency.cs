using Base.Data;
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
        if (Chosen((await settings.GetAllAsync(userId, ct)).GetValueOrDefault(RateSettings.ReportCurrency)) is { } own) return own;
        return await DerivedAsync(userId, ct);
    }

    /// <summary>
    /// What <see cref="ResolveAsync"/> says without a currency asked, read as statements of a page's batch (the choice, the accounts and their latest figures travel in one trip instead of three).
    /// Call the answer after the batch ran.
    /// </summary>
    /// <param name="person">The person's stored settings, when the caller's batch reads them already.</param>
    public static Func<string> Add(SqlBatch batch, Guid userId, SqlBatch.Rows<(string Key, string Json)>? person = null)
    {
        var settings = person ?? batch.AddPerson(userId);
        var accounts = AccountStore.AddAll(batch, userId);
        var latest = BalanceStore.AddLatest(batch, userId);
        return () => Chosen(settings.Items.FirstOrDefault(s => s.Key == RateSettings.ReportCurrency).Json) ?? Derived(accounts.Items, latest.Items);
    }

    /// <summary><see cref="Add"/> in a trip of its own.</summary>
    public static async Task<string> ReadAsync(SqlScope sql, Guid userId, CancellationToken ct)
    {
        var batch = sql.Batch();
        var currency = Add(batch, userId);
        await batch.RunAsync(ct);
        return currency();
    }

    private static string? Chosen(string? json) => json is not null && JsonSerializer.Deserialize<string>(json) is { Length: 3 } own ? own : null;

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
