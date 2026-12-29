using Finance.Accounts;
using Finance.Expected;
using Finance.Owed;

namespace Finance.Forecast;

/// <summary>
/// The forecast of one account says whose it is and what goes off it and comes in (PAGES.md): its balance, until when that money must reach (<see cref="ShortAccounts.End"/>), what is missing by then and each line with
/// what is left after it. The same rows and the same rule as the warning (<see cref="ShortAccounts"/>), so the page and the warning say the same figures. What is played through on the page is not in it.
/// </summary>
/// <param name="Balance">Null when the account has no balance, or one in two currencies.</param>
/// <param name="Short">Set only where the warning is given (<see cref="ShortAccounts.Of"/>).</param>
public sealed record AccountAhead(string Name, string Bank, string? Digits, decimal? Balance, string Currency, DateOnly? AsOf, DateOnly End, ShortAccount? Short, IReadOnlyList<AheadLine> Lines)
{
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
        var end = ShortAccounts.End(seen);
        var start = plan.Starts.Where(s => s.AccountId == accountId).ToList() is [var one] ? one : null;
        return new(account.Name, account.Institution, account.IbanLast4, start?.Amount, start?.Currency ?? account.Currency, start?.AsOf, end,
            ShortAccounts.Of(seen).FirstOrDefault(s => s.AccountId == accountId), start is null ? [] : ShortAccounts.Lines(seen, accountId, start, end));
    }
}
