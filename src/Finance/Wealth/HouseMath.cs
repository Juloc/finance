using Finance.Loans;

namespace Finance.Wealth;

/// <summary>The bookings of one booked payment as they count (signed, the sum of its lines).</summary>
public sealed record HouseBooking(DateOnly Day, decimal Amount, string Currency)
{
    /// <summary>It gave money back of a payment of the contract and is not linked to it itself: no list of the contract's bookings has it.</summary>
    public bool Refund { get; init; }
}

/// <summary>A contract of a property: whether it brings money in, how many months one of its payments covers, its first booked day ever and its counted bookings of the window.</summary>
public sealed record HouseContract(Guid Id, string Name, bool Income, int CycleMonths, DateOnly? FirstBooked, IReadOnlyList<HouseBooking> Bookings);

/// <summary>A loan against a property: the share of it that is this property's, the contract its payments are booked on, the split of a payment and those payments of the window.</summary>
public sealed record HousePayments(Guid LoanId, string Name, string Currency, decimal AllocationPercent, Guid? ContractId, LoanSplit? Split, DateOnly? FirstBooked, IReadOnlyList<HouseBooking> Payments);

/// <summary>
/// What a contract or a loan's interest was in the window. <see cref="Amount"/> is positive for money in the direction of the line (a cost, or an income) and is null when nothing was booked in a full month;
/// <see cref="Since"/> is the first booked day when that is after the start of the window (the line is younger than 12 months); <see cref="Months"/> is how many months the average of a month is taken over.
/// </summary>
public sealed record HouseLine(Guid Id, string Name, decimal? Amount, int Months, DateOnly? Since, bool OtherCurrency)
{
    /// <summary>A refund is taken off that is not among the contract's own bookings, so no list shows exactly these.</summary>
    public bool Refunded { get; init; }

    public decimal? PerMonth => Amount is { } a ? a / Months : null;
}

/// <summary>The interest of one loan in the window, the principal beside it (both by the allocation), and how many payments could not be split.</summary>
public sealed record HouseInterest(Guid LoanId, Guid ContractId, string Name, HouseLine Line, decimal Principal, int Unsplit);

/// <summary>A year end: the person's share of the value that day and the debt against it.</summary>
public sealed record HouseYear(int Year, decimal Value, decimal Debt)
{
    public decimal Own => Value - Debt;
    public decimal Percent => Value == 0 ? 0 : Math.Round(Own * 100m / Value, 1, MidpointRounding.AwayFromZero);
}

/// <summary>
/// The figures of the page of one property (ARCHITECTURE 15.13), pure: everything comes from what was entered and from the person's own counted bookings, and a figure that lacks what it needs is null,
/// never a guess. The value, the price and the side costs count by the person's share and the debts by their allocation; the bookings are what was booked and are never scaled by the share.
/// </summary>
public static class HouseMath
{
    public const int MonthsShown = 12;

    /// <summary>The last twelve full months before the day.</summary>
    public static (DateOnly From, DateOnly To) Window(DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        return (first.AddMonths(-MonthsShown), first.AddDays(-1));
    }

    private static decimal Round(decimal v, int digits) => Math.Round(v, digits, MidpointRounding.AwayFromZero);

    /// <summary>Price plus side costs, of the person's share; null without both.</summary>
    public static decimal? CostOfBuying(decimal? price, decimal? sideCosts, decimal sharePercent, int digits) =>
        price is { } p && sideCosts is { } s ? Round((p + s) * sharePercent / 100m, digits) : null;

    /// <summary>What it is worth more than it cost, and that in percent: against the price, and against price and side costs when side costs are entered. Null without a price above zero.</summary>
    public static (decimal Amount, decimal Percent, bool WithSideCosts)? Gain(decimal? value, decimal? price, decimal? sideCosts, decimal sharePercent, int digits)
    {
        if (value is not { } v || price is not { } p || p <= 0) return null;
        var paid = p + (sideCosts ?? 0);
        return (Round(v * sharePercent / 100m, digits) - Round(paid * sharePercent / 100m, digits), Math.Round((v - paid) * 100m / paid, 1, MidpointRounding.AwayFromZero), sideCosts is not null);
    }

    /// <summary>The own part of the value in percent (negative when more is owed than it is worth); null without a value above zero.</summary>
    public static decimal? OwnPercent(decimal value, decimal debt) => value > 0 ? Math.Round((value - debt) * 100m / value, 1, MidpointRounding.AwayFromZero) : null;

    /// <summary>The value of a square metre of the whole thing; null without value or area.</summary>
    public static decimal? PerSquareMetre(decimal? value, decimal? area, int digits) => value is { } v && area is { } a && a > 0 ? Round(v / a, digits) : null;

    public static int CycleMonths(string cycle, int interval) => cycle switch { "monthly" => interval, "quarterly" => 3 * interval, "yearly" => 12 * interval, _ => 1 };

    /// <summary>The months an average of a month is taken over: all twelve, or since the first payment when that is younger, but never less than what one payment covers.</summary>
    private static (int Months, DateOnly? Since) Age(DateOnly? first, int cycleMonths, DateOnly from, DateOnly to)
    {
        if (first is not { } f || f < from.AddMonths(1)) return (MonthsShown, null);
        var seen = (to.Year - f.Year) * 12 + to.Month - f.Month + 1;
        return (Math.Clamp(Math.Max(seen, cycleMonths), 1, MonthsShown), f);
    }

    /// <summary>What a contract cost (or brought) in the window, in the property's currency: its bookings' sum, a refund taken off. Bookings of another currency are left out and said.</summary>
    public static HouseLine Line(HouseContract c, string currency, DateOnly from, DateOnly to)
    {
        var within = c.Bookings.Where(b => b.Day >= from && b.Day <= to).ToList();
        var mine = within.Where(b => b.Currency == currency).ToList();
        var (months, since) = Age(c.FirstBooked, c.CycleMonths, from, to);
        // never booked, first booked after the window, or only in another currency: no figure; a contract that stopped booked nothing, which is 0
        var nothing = c.FirstBooked is not { } first || first > to || mine.Count == 0 && within.Count > 0;
        return new(c.Id, c.Name, nothing ? null : (c.Income ? 1 : -1) * mine.Sum(b => b.Amount), months, since, within.Count > mine.Count) { Refunded = mine.Any(b => b.Refund) };
    }

    /// <summary>The interest of a loan's payments of the window and the principal beside it; null when the loan has no contract or no plan.</summary>
    public static HouseInterest? Interest(HousePayments loan, string currency, DateOnly from, DateOnly to, int digits)
    {
        if (loan.ContractId is not { } contract || loan.Split is not { } split || loan.Currency != currency) return null;
        var (interest, principal, unsplit, counted) = (0m, 0m, 0, 0);
        var within = loan.Payments.Where(b => b.Day >= from && b.Day <= to && b.Amount < 0).ToList();
        foreach (var payment in within.Where(b => b.Currency == currency))
        {
            if (split.Of(payment.Day, payment.Amount) is not { } parts) { unsplit++; continue; }
            (interest, principal, counted) = (interest + parts.Interest, principal + parts.Principal, counted + 1);
        }
        var (months, since) = Age(loan.FirstBooked, 1, from, to);
        var share = loan.AllocationPercent / 100m;
        var line = new HouseLine(loan.LoanId, loan.Name, counted > 0 ? Round(interest * share, digits) : null, months, since, within.Any(b => b.Currency != currency));
        return new(loan.LoanId, contract, loan.Name, line, Round(principal * share, digits), unsplit);
    }

    /// <summary>The yields in percent of the cost of buying: only with a whole year of income (and of costs for the net one), else null.</summary>
    public static (decimal? Gross, decimal? Net) Yields(IReadOnlyCollection<HouseLine> income, IReadOnlyCollection<HouseLine> costs, decimal? costOfBuying)
    {
        static bool Year(IReadOnlyCollection<HouseLine> lines) => lines.Count > 0 && lines.All(l => l is { Amount: not null, Since: null, OtherCurrency: false });
        if (costOfBuying is not { } cost || cost <= 0 || !Year(income)) return (null, null);
        var earned = income.Sum(l => l.Amount!.Value);
        decimal Percent(decimal v) => Math.Round(v * 100m / cost, 2, MidpointRounding.AwayFromZero);
        return (Percent(earned), Year(costs) ? Percent(earned - costs.Sum(l => l.Amount!.Value)) : null);
    }

    /// <summary>
    /// One entry per year end from the year of the first value up to last year. <paramref name="value"/> is the person's share of what it was worth that day and <paramref name="debt"/> what was owed against it;
    /// either null leaves the year out.
    /// </summary>
    public static IReadOnlyList<HouseYear> Years(DateOnly? firstValued, DateOnly today, Func<DateOnly, decimal?> value, Func<DateOnly, decimal?> debt, int most = 12)
    {
        List<HouseYear> years = [];
        if (firstValued is not { } first) return years;
        for (var year = Math.Max(first.Year, today.Year - most); year < today.Year; year++)
        {
            var day = new DateOnly(year, 12, 31);
            if (value(day) is { } v && debt(day) is { } d) years.Add(new(year, v, d));
        }
        return years;
    }

    /// <summary>What a loan owed at the end of a day, or null when nobody knows: before its known beginning nothing was owed; before the first figure of a loan with no known beginning it is unknown.</summary>
    public static decimal? DebtAt(LoanTimeline timeline, LoanBegan began, DateOnly day)
    {
        if (timeline.FigureAt(day) is null && began.Day is null) return null;
        if (timeline.At(day) is { } at) return at.Amount;
        return began.From is LoanBegan.Entered or LoanBegan.Asset or LoanBegan.Figure && day < began.Day ? 0m : null;
    }
}
