namespace Finance.Budgets;

/// <summary>The suggestion and what it came from: the average of the periods used, the rounded figure that fills the field, and how many periods were damped as outliers.</summary>
public sealed record BudgetProposal(decimal Average, decimal Suggested, int PeriodsUsed, int OutliersDamped);

/// <summary>
/// The amount a budget could have (ARCHITECTURE 14.2; FullWorth's <c>BudgetAmountSuggestion</c>, ported with its tests). From the <b>closed</b> periods only (the
/// current one is half over); newer ones weigh more (linear weights); a period above twice the median is damped to it, not deleted (a big purchase is real money),
/// from three periods on; the result is rounded <b>up</b> to a number a person writes. It fills a field that stays editable, and it is never the truth.
/// </summary>
public static class BudgetSuggestion
{
    /// <summary>How many periods at most: the shorter the period, the more.</summary>
    public static int HistoryWindow(string period) => period switch { "weekly" or "biweekly" => 12, "monthly" or "pay_cycle" => 6, "quarterly" => 4, _ => 3 };

    /// <summary>The proposal from the spends of closed periods, oldest first. An empty history gives 0.</summary>
    public static BudgetProposal Propose(IReadOnlyList<decimal> periodSpends, string period)
    {
        var used = periodSpends.TakeLast(HistoryWindow(period)).Select(Math.Abs).ToList();
        if (used.Count == 0) return new(0m, 0m, 0, 0);
        var cap = Cap(used);
        var (damped, sum, weights) = (0, 0m, 0m);
        for (var i = 0; i < used.Count; i++)
        {
            var value = used[i];
            if (cap > 0m && value > cap) { value = cap; damped++; }
            sum += value * (i + 1);
            weights += i + 1;
        }
        var average = Math.Round(sum / weights, 2, MidpointRounding.AwayFromZero);
        return new(average, RoundUp(average), used.Count, damped);
    }

    /// <summary>Twice the median, or none when there are too few periods to know what is normal.</summary>
    private static decimal Cap(IReadOnlyList<decimal> values)
    {
        if (values.Count < 3) return 0m;
        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        return (sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m) * 2m;
    }

    /// <summary>To a figure a person would write: 1 below 20, 5 below 100, 10 below 500, 50 below 2 000, 100 below 10 000, else 500. Always up: a budget below the average is broken from the start.</summary>
    public static decimal RoundUp(decimal value)
    {
        if (value <= 0m) return 0m;
        var step = value switch { < 20m => 1m, < 100m => 5m, < 500m => 10m, < 2000m => 50m, < 10000m => 100m, _ => 500m };
        return Math.Ceiling(value / step) * step;
    }
}
