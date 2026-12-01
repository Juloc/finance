using Finance.Balances;
using Finance.Rates;

namespace Finance.Accounts;

public sealed record GroupTotal(Guid? GroupId, TotalDto Total);
public sealed record AccountTotalsDto(string Currency, TotalDto Total, IReadOnlyList<GroupTotal> Groups);

/// <summary>
/// The sums of Konten in the report currency (ARCHITECTURE 15.2): every shown account's current balance in each currency it holds, converted at <b>today's</b> rate (a stock today), added unrounded and
/// rounded once at the display. A currency without a rate leaves its part out and says so; the page keeps the per-currency figures beside it. Hidden accounts do not count.
/// No page asks for it yet: the group cards of Konten add per currency, and the sum across currencies is the net worth of Vermögen (M6, docs/MOVE-1.0.md), which reads it; the tests call it directly.
/// </summary>
public sealed class AccountTotals(AccountStore accounts, BalanceStore balances, RateStore rates, ReportCurrency report, TimeProvider time)
{
    public async Task<AccountTotalsDto> ForAsync(Guid userId, string? requested, CancellationToken ct)
    {
        var currency = await report.ResolveAsync(userId, requested, ct);
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var shown = (await accounts.AllAsync(userId, ct)).Where(a => a.IsActive).ToList();
        var latest = (await balances.LatestDayAsync(userId, [.. shown.Select(a => a.Id)], ct)).ToLookup(b => b.AccountId);
        var perAccount = shown.Select(a => (Account: a, Held: CurrentBalance.Choose(latest[a.Id], a.Currency).PerCurrency)).ToList();
        var book = await rates.LoadAsync(perAccount.SelectMany(a => a.Held.Select(b => b.Currency)).Append(currency), today, today, ct);
        var all = new Sum(currency);
        var groups = new Dictionary<Guid, Sum>();
        foreach (var (account, held) in perAccount)
            foreach (var b in held)
            {
                var c = book.Convert(b.Amount, b.Currency, currency, today);
                all.Add(c);
                if (!groups.TryGetValue(account.GroupId ?? Guid.Empty, out var sum)) groups[account.GroupId ?? Guid.Empty] = sum = new Sum(currency);
                sum.Add(c);
            }
        return new(currency, TotalDto.From(all.Total()), [.. groups.Select(g => new GroupTotal(g.Key == Guid.Empty ? null : g.Key, TotalDto.From(g.Value.Total())))]);
    }
}
