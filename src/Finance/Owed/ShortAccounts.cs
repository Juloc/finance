using Finance.Accounts;
using Finance.Expected;
using Finance.Forecast;
using Finance.Transfers;

namespace Finance.Owed;

/// <summary>One thing that goes off or comes in on an account, with its amount and what is left after it, both in the account's currency; null when a currency has no rate (from there on nothing is known).</summary>
public sealed record AheadLine(Finance.Forecast.Move Move, decimal? Amount, decimal? Left);

/// <summary>An account that will not hold what goes off it: the first day it falls below zero and the most that is missing by the end of the look ahead, in its own currency.</summary>
public sealed record ShortAccount(Guid AccountId, string Name, string Currency, DateOnly Day, decimal Missing);

/// <summary>
/// "Das Konto reicht nicht" (ARCHITECTURE 16.4), pure, over the rows of the one forecast (16.3). Only a current account of a bank (PayPal takes what it misses from one), and only what is known to go off or come in on this very account: its pending bookings, contracts, planned
/// payments and the debits of cards. What has no account and the budgets are left out, so it never warns on a guess; an income that is late is not counted on.
/// </summary>
public static class ShortAccounts
{
    /// <summary>How many days ahead it looks at least.</summary>
    public const int Days = 14;

    /// <summary>A balance older than this says nothing about today: a bank that was not read for weeks, or a card that is filled up only when it is used.</summary>
    public const int BalanceDays = 7;

    /// <summary>
    /// The last day it looks at: the day before the next salary, so that with the one that has just come in all is known that this money must reach for; two weeks when the salary is nearer or none is known.
    /// </summary>
    public static DateOnly End(ForecastPlan plan)
    {
        var least = plan.Today.AddDays(Days);
        return Finance.Free.FreeMoney.NextSalary(plan) is { } pay && pay.AddDays(-1) > least ? pay.AddDays(-1) : least;
    }

    /// <summary>
    /// What goes off and comes in on an account from today until <paramref name="end"/>, what has no day of its own left out; of one day what comes in stands first, so that the day counts as a whole (a salary and a
    /// rent of one day do not run against one another). The one source of <see cref="Of"/> and of the page of one account.
    /// </summary>
    public static List<AheadLine> Lines(ForecastPlan plan, Guid accountId, StartFigure start, DateOnly end)
    {
        var lines = new List<AheadLine>();
        decimal? left = start.Amount;
        foreach (var (m, amount) in plan.Moves.Where(m => m.AccountId == accountId && m.InPlan && m.SpreadFrom is null && m.Source != ExpectedGenerator.BudgetSource && m.Day >= plan.Today && m.Day <= end)
                     .Select(m => (m, Amount: plan.Book.Convert(m.Amount, m.Currency, start.Currency, plan.Today).Value is { } v ? decimal.Round(v.Amount, 2, MidpointRounding.AwayFromZero) : (decimal?)null))
                     .OrderBy(x => x.m.Day).ThenByDescending(x => x.m.Amount > 0).ThenBy(x => x.m.Amount))
        {
            left += amount;
            lines.Add(new(m, amount, left));
        }
        return lines;
    }

    public static List<ShortAccount> Of(ForecastPlan plan)
    {
        var found = new List<ShortAccount>();
        var end = End(plan);
        var named = AccountStore.Alone(plan.All);
        foreach (var a in plan.All.Where(a => a.Kind == "current" && ForecastService.Liquid(a) && !PaymentProviders.IsProviderAccount(a.Name, a.Institution)))
        {
            // an account in two currencies has no one figure to run out of
            if (plan.Starts.Where(s => s.AccountId == a.Id).ToList() is not [var start]) continue;
            if (start.AsOf is { } asOf && asOf < plan.Today.AddDays(-BalanceDays)) continue;
            if (start.Amount < 0) continue;                                          // overdrawn already: the person sees that, and it says nothing about what is to come
            var lines = Lines(plan, a.Id, start, end);
            if (lines.Exists(l => l.Left is null) || lines.FirstOrDefault(l => l.Left < 0) is not { } first) continue;
            found.Add(new(a.Id, named(a), start.Currency, first.Move.Day, -lines.Min(l => l.Left!.Value)));
        }
        return [.. found.OrderBy(s => s.Day).ThenBy(s => s.AccountId)];
    }
}
