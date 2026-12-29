using System.Text.Json;

namespace Finance.Wealth;

/// <summary>A loan that pays off no interest that can be said: its name, and why (no contract or plan, another currency, payments that fit no plan).</summary>
public sealed record HouseGap(string Name, string Key);

/// <summary>
/// Everything the page of a property shows beyond the asset itself, worked out from the asset and what was read (<see cref="HouseData"/>) with <see cref="HouseMath"/>. Null is "not known", never 0.
/// </summary>
public sealed record HouseFigures
{
    public required DateOnly From { get; init; }
    public required DateOnly To { get; init; }
    public decimal? CostOfBuying { get; init; }
    public (decimal Amount, decimal Percent, bool WithSideCosts)? Gain { get; init; }
    /// <summary>The person's share of the value and the debt against it today; the debt is null when a loan's is not known or in another currency.</summary>
    public decimal? Value { get; init; }
    public decimal? Debt { get; init; }
    public decimal? OwnPercent { get; init; }
    public decimal? PerSquareMetre { get; init; }
    public string Usage { get; init; } = "";
    public bool Rented => Usage is "let" or "both";
    public required IReadOnlyList<HouseLine> Costs { get; init; }
    public required IReadOnlyList<HouseLine> Income { get; init; }
    public required IReadOnlyList<HouseInterest> Interest { get; init; }
    public required IReadOnlyList<HouseGap> Gaps { get; init; }
    public required IReadOnlyList<HouseYear> Years { get; init; }
    public decimal? Gross { get; init; }
    public decimal? Net { get; init; }

    private IEnumerable<HouseLine> Spent => Costs.Concat(Interest.Select(i => i.Line));

    /// <summary>Costs and interest of the twelve months, and the same as an average month; null when nothing of it has a figure.</summary>
    public decimal? CostSum => Sum(Spent, l => l.Amount);
    public decimal? CostMonth => Sum(Spent, l => l.PerMonth);
    public decimal? IncomeSum => Sum(Income, l => l.Amount);
    public decimal? IncomeMonth => Sum(Income, l => l.PerMonth);
    public decimal Principal => Interest.Sum(i => i.Principal);

    /// <summary>Income less costs and interest in an average month, the principal not taken off; only with an income.</summary>
    public decimal? LeftMonth => IncomeMonth is { } i ? i - (CostMonth ?? 0) : null;

    /// <summary>The first day of the youngest line that is younger than the window; null when every line has its whole time.</summary>
    public DateOnly? Since => Spent.Concat(Income).Where(l => l.Amount is not null).Max(l => l.Since);

    private static decimal? Sum(IEnumerable<HouseLine> lines, Func<HouseLine, decimal?> of)
    {
        var known = lines.Select(of).Where(v => v is not null).ToList();
        return known.Count == 0 ? null : known.Sum(v => v!.Value);
    }

    /// <summary>The whole value and price of an asset, its facts, its loans and its bookings into the figures of its page.</summary>
    public static HouseFigures Of(AssetRow a, HouseData data, DateOnly today)
    {
        var digits = Money.Digits(a.Currency);
        var (from, to) = HouseMath.Window(today);
        var share = Num(a.SharePercent);
        decimal? Fact(string key) => a.Facts.TryGetProperty(key, out var f) && f.ValueKind == JsonValueKind.Number ? f.GetDecimal() : null;
        decimal? price = a.PurchasePrice is { } p ? Num(p) : null, side = Fact("purchaseCosts"), whole = a.Value is { } v ? Num(v.Amount) : null;
        decimal? counted = a.Value is { } c ? Num(c.Counted) : null;
        var debt = DebtOn(data, a.Currency, digits, today, atToday: a);
        var cost = HouseMath.CostOfBuying(price, side, share, digits);

        var costs = data.Contracts.Where(x => !x.Income).Select(x => HouseMath.Line(x, a.Currency, from, to)).ToList();
        var income = data.Contracts.Where(x => x.Income).Select(x => HouseMath.Line(x, a.Currency, from, to)).ToList();
        List<HouseInterest> interest = [];
        List<HouseGap> gaps = [];
        foreach (var l in data.Loans)
        {
            var f = l.Loan.Fields;
            var payments = new HousePayments(l.Loan.Id, f.Name, f.Currency, l.AllocationPercent, f.ContractId,
                l.Loan.Plan is { } plan ? new Finance.Loans.LoanSplit(l.Figures, plan, Money.Digits(f.Currency)) : null, l.FirstBooked, l.Payments);
            if (f.Currency != a.Currency) gaps.Add(new(f.Name, "house.gap.currency"));
            else if (HouseMath.Interest(payments, a.Currency, from, to, digits) is not { } found) gaps.Add(new(f.Name, f.ContractId is null ? "house.gap.contract" : "house.gap.plan"));
            else
            {
                interest.Add(found);
                if (found.Unsplit > 0) gaps.Add(new(f.Name, "house.gap.unsplit"));
                else if (found.Line.Amount is null) gaps.Add(new(f.Name, "house.gap.unpaid"));
            }
        }
        var usage = a.Facts.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() ?? "" : "";
        var yields = usage is "let" or "both" ? HouseMath.Yields(income, costs, cost) : (null, null);
        DateOnly? firstValued = a.Valuations is { Count: > 0 } values ? values.Min(x => x.ValuedOn) : null;
        return new()
        {
            From = from, To = to, CostOfBuying = cost, Gain = HouseMath.Gain(whole, price, side, share, digits), Value = counted, Debt = debt,
            OwnPercent = counted is { } own && debt is { } owed ? HouseMath.OwnPercent(own, owed) : null,
            PerSquareMetre = HouseMath.PerSquareMetre(whole, Fact("areaM2"), digits), Usage = usage, Costs = costs, Income = income, Interest = interest, Gaps = gaps,
            Gross = yields.Item1, Net = yields.Item2,
            Years = HouseMath.Years(firstValued, today,
                day => a.Valuations?.Where(x => x.ValuedOn <= day).OrderByDescending(x => x.ValuedOn).ThenByDescending(x => x.RecordedAt).FirstOrDefault() is { } known
                    ? Math.Round(Num(known.Amount) * share / 100m, digits, MidpointRounding.AwayFromZero) : null,
                day => DebtOn(data, a.Currency, digits, day, null)),
        };
    }

    /// <summary>What was owed against the property at the end of a day, by the allocations; today as the head counts it. Null when one loan's debt is not known or in another currency.</summary>
    private static decimal? DebtOn(HouseData data, string currency, int digits, DateOnly day, AssetRow? atToday)
    {
        if (atToday is not null)
        {
            if (atToday.Debts.Count == 0) return 0;
            return atToday is { Equity: { } equity, Value: { } value } ? Num(value.Counted) - Num(equity) : null;
        }
        var total = 0m;
        foreach (var l in data.Loans)
        {
            if (l.Loan.Fields.Currency != currency) return null;
            decimal? owed = l.Loan.Fields.AccountId is not null
                ? l.AccountYears.Where(x => x.AsOf <= day).OrderByDescending(x => x.AsOf).Select(x => (decimal?)x.Amount).FirstOrDefault()
                : l.Figures.Count == 0 ? null : HouseMath.DebtAt(l.Loan.Timeline(l.Figures), l.Loan.Began(l.Figures), day);
            if (owed is not { } debt) return null;
            total += l.AllocationPercent / 100m * debt;
        }
        return Math.Round(total, digits, MidpointRounding.AwayFromZero);
    }

    private static decimal Num(string text) => ImportNumber.Parse(text, ImportNumber.ThreeDigitTail.Decimal);
}
