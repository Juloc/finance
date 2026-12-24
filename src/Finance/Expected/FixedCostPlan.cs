using Finance.Contracts;

using System.Text.Json.Serialization;

namespace Finance.Expected;

/// <summary>The fixed costs of one month (its first day): what they come to, what of it is paid and what is still open. A month ahead has nothing paid.</summary>
public sealed record FixedCostMonth(DateOnly Month, string Amount, string Paid, string Open)
{
    /// <summary>The payments of the month, by their day: what the page shows for a month that is tapped; not part of the answer of the tool.</summary>
    [JsonIgnore] public IReadOnlyList<FixedCostItem> Items { get; init; } = [];
}

/// <summary>One payment of a month of the fixed costs: the contract, its day, the amount going out (positive), and whether it is paid.</summary>
public sealed record FixedCostItem(Guid Contract, DateOnly Day, decimal Amount, bool Paid);

/// <summary>The fixed costs of one currency: the average of a month and a year (as in the summary of the contracts), this month, and the twelve months after it (the first of them is next month).</summary>
public sealed record FixedCosts(string Currency, string PerMonth, string PerYear, long Contracts, FixedCostMonth ThisMonth, IReadOnlyList<FixedCostMonth> Ahead);

/// <summary>A booking linked to a contract, as the plan counts it: signed, and whether it is booked or only noted.</summary>
public sealed record LinkedPayment(Guid Contract, Guid Id, DateOnly Day, decimal Amount, string Currency, bool Booked);

/// <summary>
/// What the fixed costs are, month by month (ARCHITECTURE 14.12). Pure. A month ahead is what the contracts expect in it by <see cref="ExpectedGenerator"/>, the one source of what is coming, so a yearly premium stands in its
/// own month, and a cancelled contract counts up to its last day. <b>This month</b> is what was paid in it plus what is open: a noted payment, one dated ahead, and an expected one that no booking met: every one of this month, however late, and one of the month before that can still come.
/// </summary>
public static class FixedCostPlan
{
    public const int Months = 12;

    /// <param name="sums">The averages per currency, already worked out by the store.</param>
    /// <param name="contracts">The running contracts that count as fixed costs; incoming ones are left out here.</param>
    /// <param name="payments">The bookings linked to fixed costs that go out, also of a contract that has ended by now: what was paid this month was paid.</param>
    public static List<FixedCosts> Of(IReadOnlyList<ContractSum> sums, IEnumerable<ExpectedContract> contracts, IReadOnlyList<LinkedPayment> payments, DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        var last = first.AddMonths(Months + 1).AddDays(-1);
        var expected = ExpectedGenerator.Contracts(contracts.Where(c => c.Direction == "expense"), today, last, first);
        var here = payments.Where(p => p.Day >= first && p.Day <= last).ToList();
        var currencies = sums.Select(s => s.Currency).Concat(expected.Select(e => e.Currency)).Concat(here.Where(p => p.Day < first.AddMonths(1)).Select(p => p.Currency)).Distinct().Order(StringComparer.Ordinal);
        return [.. currencies.Select(currency =>
        {
            FixedCostMonth Month(int n)
            {
                var (from, to) = (first.AddMonths(n), first.AddMonths(n + 1));
                var linked = here.Where(p => p.Currency == currency && p.Day >= from && p.Day < to).ToList();
                var paid = -linked.Where(p => p.Booked && p.Day <= today).Sum(p => p.Amount);
                // what is late from the month before is still to come: it belongs to this month
                var open = -linked.Where(p => !p.Booked || p.Day > today).Sum(p => p.Amount) - expected.Where(e => e.Currency == currency && e.Day < to && (n == 0 || e.Day >= from)).Sum(e => e.Amount);
                var items = linked.Select(p => new FixedCostItem(p.Contract, p.Day, -p.Amount, p.Booked && p.Day <= today))
                    .Concat(expected.Where(e => e.Currency == currency && e.Day < to && (n == 0 || e.Day >= from)).Select(e => new FixedCostItem(e.RefId, e.Day, -e.Amount, false)))
                    .OrderBy(i => i.Day).ThenBy(i => i.Contract);
                return new(from, MoneyJson.Text(paid + open), MoneyJson.Text(paid), MoneyJson.Text(open)) { Items = [.. items] };
            }
            var sum = sums.FirstOrDefault(s => s.Currency == currency);
            return new FixedCosts(currency, sum?.PerMonth ?? "0", sum?.PerYear ?? "0", sum?.Contracts ?? 0, Month(0), [.. Enumerable.Range(1, Months).Select(Month)]);
        })];
    }
}
