using Finance.Expected;
using Finance.Forecast;
using Finance.Transfers;

namespace Finance.Owed;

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

    public static List<ShortAccount> Of(ForecastPlan plan)
    {
        var found = new List<ShortAccount>();
        var end = End(plan);
        foreach (var a in plan.All.Where(a => a.Kind == "current" && ForecastService.Liquid(a) && !PaymentProviders.IsProviderAccount(a.Name, a.Institution)))
        {
            // an account in two currencies has no one figure to run out of
            if (plan.Starts.Where(s => s.AccountId == a.Id).ToList() is not [var start]) continue;
            if (start.AsOf is { } asOf && asOf < plan.Today.AddDays(-BalanceDays)) continue;
            if (start.Amount < 0) continue;                                          // overdrawn already: the person sees that, and it says nothing about what is to come
            var known = true;
            decimal Worth(Move m)
            {
                if (plan.Book.Convert(m.Amount, m.Currency, start.Currency, plan.Today).Value is { } v) return decimal.Round(v.Amount, 2, MidpointRounding.AwayFromZero);
                known = false;
                return 0;
            }
            var (running, lowest, first) = (start.Amount, 0m, (DateOnly?)null);
            // the day as a whole: a salary and a rent of one day do not run against one another
            foreach (var day in plan.Moves.Where(m => m.AccountId == a.Id && m.InPlan && m.SpreadFrom is null && m.Source != ExpectedGenerator.BudgetSource && m.Day >= plan.Today && m.Day <= end).GroupBy(m => m.Day).OrderBy(g => g.Key))
            {
                running += day.Sum(Worth);
                if (running >= 0) continue;
                first ??= day.Key;
                if (running < lowest) lowest = running;
            }
            if (known && first is { } on) found.Add(new(a.Id, a.Name, start.Currency, on, -lowest));
        }
        return [.. found.OrderBy(s => s.Day).ThenBy(s => s.AccountId)];
    }
}
