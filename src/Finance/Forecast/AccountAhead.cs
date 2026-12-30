using Finance.Accounts;
using Finance.Expected;
using Finance.Owed;

namespace Finance.Forecast;

/// <summary>Whether an account is enough until <see cref="Until"/>: <see cref="Amount"/> is the least it holds (on <see cref="Day"/>), or, when it is not enough, the most that is missing, <see cref="Day"/> the first day below zero.</summary>
public sealed record AccountReach(bool Enough, decimal Amount, DateOnly Day, string Currency, DateOnly Until, DateOnly? Payday, bool SalaryKnown);

/// <summary>
/// The forecast of one account says whose it is and what goes off it and comes in (PAGES.md): its balance, until when that money must reach (<see cref="ShortAccounts.End"/>), what is missing by then and each line with
/// what is left after it. The same rows and the same rule as the warning (<see cref="ShortAccounts"/>), so the page and the warning say the same figures. What is played through on the page is not in it.
/// </summary>
/// <param name="Balance">Null when the account has no balance, or one in two currencies.</param>
/// <param name="Short">Set only where the warning is given (<see cref="ShortAccounts.Of"/>).</param>
public sealed record AccountAhead(string Name, string Bank, string? Digits, decimal? Balance, string Currency, DateOnly? AsOf, DateOnly End, ShortAccount? Short, IReadOnlyList<AheadLine> Lines)
{
    public string Kind { get; init; } = "";

    /// <summary>The day the next salary is expected; null when none is known or the last one has not come yet.</summary>
    public DateOnly? Payday { get; init; }

    /// <summary>Whether a salary is known at all (also one that is late).</summary>
    public bool SalaryKnown { get; init; }

    /// <summary>
    /// Whether the account is enough until <see cref="End"/>, from the same lines the forecast of the account shows and the warning counts. Null when that cannot be said: no balance or an old one, a currency without a rate,
    /// an account nothing is paid from (a card's debt, a loan, a depot), or one that is no current account and has nothing to come.
    /// </summary>
    public AccountReach? Reach(DateOnly today)
    {
        if (Balance is not { } balance || AsOf is { } asOf && asOf < today.AddDays(-ShortAccounts.BalanceDays)) return null;
        if (Kind is "credit_card" or "loan" or "depot" || Kind != "current" && Lines.Count == 0 || Lines.Any(l => l.Left is null)) return null;
        var lowest = Math.Min(balance, Lines.Count == 0 ? balance : Lines.Min(l => l.Left!.Value));
        var enough = lowest >= 0;
        var day = enough ? (lowest == balance ? today : Lines.First(l => l.Left == lowest).Move.Day)
            : balance < 0 ? today : Lines.First(l => l.Left < 0).Move.Day;
        return new(enough, Math.Abs(lowest), day, Currency, End, Payday, SalaryKnown);
    }

    /// <param name="plan">The plan of this account alone.</param>
    /// <param name="contracts">The expected rows of every account: the next salary can go to another one, and it says until when this account's money must reach.</param>
    public static AccountAhead? Of(ForecastPlan plan, IReadOnlyList<ExpectedItem> contracts, Guid accountId)
    {
        if (plan.All.FirstOrDefault(a => a.Id == accountId) is not { } account) return null;
        // the contracts as the warnings see them: those of the accounts the forecast counts, and this one
        var usual = plan.All.Where(a => a.Id == accountId || AccountCounting.InForecast(a)).Select(a => a.Id).ToHashSet();
        var seen = plan with
        {
            Moves = [.. plan.Moves.Where(m => m.Source != ExpectedGenerator.ContractSource),
                .. contracts.Where(r => r.Source == ExpectedGenerator.ContractSource && (r.AccountId is not { } a || usual.Contains(a)))
                    .Select(r => new Move(r.Source, r.RefId, r.Late ? plan.Today : r.Day, r.Label, r.Amount, r.Currency, r.Late, !(r.Late && r.Amount > 0), true, null, r.AccountId))],
        };
        var payday = Finance.Free.FreeMoney.NextSalary(seen);
        var known = payday is not null || Finance.Free.FreeMoney.SalaryContract(seen) is not null;
        // without a known salary it looks to the end of the month the warning's two weeks end in, never less than the warning does
        var least = ShortAccounts.End(seen);
        var month = new DateOnly(least.Year, least.Month, 1).AddMonths(1).AddDays(-1);
        var end = known ? least : month < plan.To ? month : plan.To;
        var start = plan.Starts.Where(s => s.AccountId == accountId).ToList() is [var one] ? one : null;
        return new(account.Name, account.Institution, account.IbanLast4, start?.Amount, start?.Currency ?? account.Currency, start?.AsOf, end,
            ShortAccounts.Of(seen).FirstOrDefault(s => s.AccountId == accountId), start is null ? [] : ShortAccounts.Lines(seen, accountId, start, end))
        { Kind = account.Kind, Payday = payday, SalaryKnown = known };
    }
}
