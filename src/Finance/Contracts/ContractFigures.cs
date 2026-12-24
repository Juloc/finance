namespace Finance.Contracts;

/// <summary>A price of a contract that held for a while: the amount (positive) and the first and last payment of it.</summary>
public sealed record PriceStep(decimal Amount, DateOnly From, DateOnly To);

/// <summary>What the average month of the fixed costs is made of: a main category (null: none), the currency and the amount.</summary>
public sealed record CategoryShare(Guid? Category, string Currency, decimal PerMonth);

/// <summary>Figures the pages of Verträge draw, worked out from rows already read. Pure: no clock, no database.</summary>
public static class ContractFigures
{
    /// <summary>The prices of the payments, oldest first: equal amounts that follow each other are one step.</summary>
    public static List<PriceStep> Steps(IEnumerable<(DateOnly Day, decimal Amount)> payments)
    {
        var steps = new List<PriceStep>();
        foreach (var (day, signed) in payments.OrderBy(p => p.Day))
        {
            var amount = Math.Abs(signed);
            if (steps.Count > 0 && steps[^1].Amount == amount) steps[^1] = steps[^1] with { To = day };
            else steps.Add(new(amount, day, day));
        }
        return steps;
    }

    /// <summary>The average month by main category and currency, the dearest first: the running expense contracts that count as fixed costs, without those whose payments stopped.</summary>
    public static List<CategoryShare> Shares(IEnumerable<ContractRow> contracts, IReadOnlyDictionary<Guid, ContractCategory> categories)
    {
        Guid? Main(Guid? id) => id is { } own && categories.TryGetValue(own, out var c) ? c.Parent is { } up && categories.ContainsKey(up) ? up : own : null;
        return [.. contracts.Where(c => !c.Ended && c.Direction == "expense" && c.CountsAsFixedCost && c.StoppedSince is null)
            .GroupBy(c => (Category: Main(c.CategoryId), c.Currency))
            .Select(g => new CategoryShare(g.Key.Category, g.Key.Currency, Math.Round(g.Sum(c => Yearly(c)) / 12m, Money.Digits(g.Key.Currency), MidpointRounding.AwayFromZero)))
            .OrderBy(s => s.Currency, StringComparer.Ordinal).ThenByDescending(s => s.PerMonth).ThenBy(s => s.Category)];
    }

    /// <summary>What one contract costs in a year, exact.</summary>
    public static decimal Yearly(ContractRow c) => ImportNumber.Parse(c.Amount, ImportNumber.ThreeDigitTail.Decimal) * ContractCycle.PeriodsPerYear(c.Cycle, c.Interval);

    /// <summary>The average month of some contracts per currency, exact until the end.</summary>
    public static List<(string Currency, decimal PerMonth)> Average(IEnumerable<ContractRow> contracts) =>
        [.. contracts.GroupBy(c => c.Currency).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, g.Sum(Yearly) / 12m))];

    /// <summary>
    /// How a deadline goes on: when the contract ends if it is cancelled by <paramref name="cancelBy"/> (<paramref name="end"/>), and, when it renews by itself, the end of the term after that one, which is what is
    /// missed. A contract that does not renew has none.
    /// </summary>
    public static DateOnly? NextEnd(DateOnly end, bool autoRenews, string cycle, int interval, int? renewMonths = null)
    {
        var (every, count) = ContractTerm.Terms(cycle, interval, renewMonths);
        return autoRenews ? ContractCycle.Occurrence(end, every, count, 1) : null;
    }
}
