namespace Finance.Budgets;

/// <summary>
/// What a budget rolls into the next period (ARCHITECTURE 14.2; <c>BudgetCarryOverCalculator</c> and <c>BudgetCarryOverWindow</c> of FullWorth, ported with their
/// tests): <c>off</c> starts every period fresh, <c>positive</c> rolls what is left but never an overspend, <c>negative</c> rolls an overspend but never what is left, <c>full</c> rolls the remainder either way. A cap
/// is the most that is ever collected; an overspend knows none. A pure
/// calculation over the spends of the earlier periods and <b>never written down</b>: history is not rewritten when a booking is corrected.
/// </summary>
public static class BudgetCarryOver
{
    public static readonly string[] Modes = ["off", "positive", "negative", "full"], Starts = ["first", "this_period", "from_date"];

    /// <summary>The periods before the current one a carry may reach: the guard against a start date a century back.</summary>
    public const int MaxPeriods = 20000;

    /// <summary>
    /// The balance carried into the current period: what each earlier period had (its base amount plus what rolled in) minus what was spent, oldest first. Positive
    /// means leftover rolls forward; negative means an overspend that is still being paid back. 0 when it is off or there is no earlier period.
    /// </summary>
    public static decimal CarriedIn(string mode, decimal baseAmount, IReadOnlyList<decimal> priorSpends, decimal? cap = null)
    {
        ArgumentNullException.ThrowIfNull(priorSpends);
        if (mode == "off") return 0m;
        var carry = 0m;
        foreach (var spend in priorSpends) carry = Rolled(mode, baseAmount + carry - spend, cap);
        return carry;
    }

    private static decimal Rolled(string mode, decimal left, decimal? cap)
    {
        if (mode == "off" || (mode == "positive" && left < 0m) || (mode == "negative" && left > 0m)) return 0m;
        return cap is { } most && left > most ? most : left;
    }

    /// <summary>What is left of each closed period and not collected by the budget itself, oldest first: what may go to a savings goal. Never less than 0; nothing for a budget that collects it.</summary>
    public static List<decimal> Rests(string mode, decimal baseAmount, IReadOnlyList<decimal> priorSpends)
    {
        var (carry, rests) = (0m, new List<decimal>(priorSpends.Count));
        foreach (var spend in priorSpends)
        {
            var left = baseAmount + carry - spend;
            carry = Rolled(mode, left, null);
            rests.Add(Math.Max(0m, left - Math.Max(0m, carry)));
        }
        return rests;
    }

    /// <summary>
    /// From which period a carry counts. <c>first</c>: the budget's own start, else the period of the day it was made; <c>this_period</c>: the period of the day the choice was saved
    /// (<paramref name="from"/>; a budget saved before that day was stored has the period it was made in), so older history does not matter and every later period carries; <c>from_date</c>: the whole period that holds the date (a half carry exists in no statement), and with no date the first start.
    /// </summary>
    public static DateOnly ActiveFrom(string start, DateOnly? from, DateOnly? startsOn, DateOnly madeOn, BudgetCycle cycle)
    {
        if (start == "this_period") return cycle.Current(from ?? madeOn).Start;
        if (start == "from_date" && from is { } chosen) return cycle.Current(chosen).Start;
        return startsOn ?? cycle.Current(madeOn).Start;
    }

    /// <summary>Every closed period from <paramref name="activeFrom"/> to the one before <paramref name="current"/>, oldest first; past <see cref="MaxPeriods"/> the <b>newest</b> are kept (the oldest are the least of the balance).</summary>
    public static List<BudgetPeriod> PriorPeriods(BudgetCycle cycle, DateOnly activeFrom, BudgetPeriod current)
    {
        var periods = new List<BudgetPeriod>();
        if (activeFrom >= current.Start) return periods;
        var first = cycle.Current(activeFrom).Start;
        var cursor = cycle.Current(current.Start.AddDays(-1));
        while (cursor.Start >= first && periods.Count < MaxPeriods)
        {
            periods.Add(cursor);
            cursor = cycle.Current(cursor.Start.AddDays(-1));
        }
        periods.Reverse();
        return periods;
    }

    /// <summary>The share spent of the effective budget, in percent. An effective budget of 0 or less is 101 when anything is spent or it is negative, else 0: a division would be a fault or an invented figure.</summary>
    public static decimal PercentUsed(decimal effective, decimal spent) =>
        effective > 0m ? Math.Round(spent / effective * 100m, 2, MidpointRounding.AwayFromZero) : spent > 0m || effective < 0m ? 101m : 0m;

    /// <summary><c>near</c> from 80 %, <c>over</c> from 100 % (FullWorth's alert thresholds, fixed; milestone 7 notifies on the same function).</summary>
    public static string State(decimal percent) => percent >= 100m ? "over" : percent >= 80m ? "near" : "ok";
}
