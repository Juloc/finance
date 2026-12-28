using Finance.Categories;

namespace Finance.Analysis;

/// <summary>What came in from one place: a category of its own, else a merchant, else neither (an amount in the report currency, never negative).</summary>
public sealed record LookIncome(Guid? Category, Guid? Merchant, decimal Total);

/// <summary>One part of the flow of money, on the side it comes from or the side it goes to. <see cref="Id"/> is the category or the merchant the kind says; the amount is above 0.</summary>
public sealed record FlowPart(string Kind, Guid? Id, decimal Amount)
{
    /// <summary>Where it comes from: a category or a merchant that paid, income that is neither, several small ones together, refunds that are more than what they reduce, and what was taken from the balance because more went out than came in.</summary>
    public const string Income = "income", Payer = "payer", NoIncome = "income_none", RestIncome = "income_rest", Refund = "refund", Balance = "balance";

    /// <summary>Where it goes: a category, spending without one, the small ones together, a merchant (inside a category), what a category holds itself beside its subcategories, set aside, debt paid down, and what is left.</summary>
    public const string Category = "category", NoCategory = "category_none", Rest = "category_rest", Merchant = "merchant", NoMerchant = "merchant_none", RestMerchants = "merchant_rest", Own = "own", SetAside = "set_aside", Debt = "debt", Left = "left";

    /// <summary>The part is money that stayed the person's own.</summary>
    public bool Kept => Kind is SetAside or Debt or Left;
}

/// <summary>
/// Where the money of a period came from and where it went (ARCHITECTURE 16.1), pure and from the figures of <see cref="AnalysisLookData"/>: both sides hold the same sum, so nothing is lost in the picture. Income is what the analysis counts as
/// income; the categories, what was set aside, the debt paid down and what is left are its other figures. More spent than came in is a part "from the balance", refunds beyond what a category spent are a part of their own.
/// </summary>
public sealed record MoneyFlow(IReadOnlyList<FlowPart> From, IReadOnlyList<FlowPart> To)
{
    public const int MostFrom = 5, MostTo = 9;

    /// <summary>A difference below this is only the rounding of the parts, and no part of its own.</summary>
    private const decimal Rounding = 0.1m;

    public decimal Total => Math.Max(From.Sum(p => p.Amount), To.Sum(p => p.Amount));

    /// <summary>The whole period: what came in against the categories, what was set aside, the debt and what is left.</summary>
    public static MoneyFlow Of(AnalysisLookData look)
    {
        var f = look.Figures;
        var from = Largest([.. look.Income.Select(i => new FlowPart(i.Category is not null ? FlowPart.Income : i.Merchant is not null ? FlowPart.Payer : FlowPart.NoIncome, i.Category ?? i.Merchant, i.Total))], MostFrom, FlowPart.RestIncome);
        var to = Largest([.. look.Categories.Select(Part)], MostTo, FlowPart.Rest);
        var (aside, debt) = (f.SetAside.Amount, f.Debt?.Amount ?? 0);
        Add(from, FlowPart.Refund, look.Categories.Sum(c => c.Total) - f.Spending.Amount);
        Add(to, FlowPart.SetAside, aside);
        Add(to, FlowPart.Debt, debt);
        var left = f.Income.Amount - f.Spending.Amount - aside - debt;
        if (left > 0) Add(to, FlowPart.Left, left); else Add(from, FlowPart.Balance, -left);
        return new(from, to);
    }

    /// <summary>The small categories the whole picture shows as one; empty when it shows them all.</summary>
    public static IReadOnlyList<LookCategory> Rest(AnalysisLookData look)
    {
        var shown = Largest([.. look.Categories.Select(Part)], MostTo, FlowPart.Rest);
        return shown.Count == 0 || shown[^1].Kind != FlowPart.Rest ? [] : [.. look.Categories.Where(c => c.Total > 0 && !shown.Contains(Part(c)))];
    }

    /// <summary>What a category went on: its subcategories and what it holds itself, or its merchants when it has no subcategories.</summary>
    public static MoneyFlow Inside(LookCategory c)
    {
        List<FlowPart> from = [Part(c)], to;
        if (c.Children.Any(k => Amount(k) > 0))
        {
            var own = c.Total - c.Children.Sum(Amount);
            to = [.. c.Children.Select(k => new FlowPart(FlowPart.Category, k.Id, Amount(k)))];
            if (own > 0) Add(to, FlowPart.Own, own, c.Id); else Add(from, FlowPart.Refund, -own);
            to = Largest(to, MostTo, FlowPart.Rest);
        }
        else
        {
            to = Largest([.. c.Merchants.Select(m => new FlowPart(m.Id is null ? FlowPart.NoMerchant : FlowPart.Merchant, m.Id, m.Total))], MostTo, FlowPart.RestMerchants);
            Add(from, FlowPart.Refund, to.Sum(p => p.Amount) - c.Total);
        }
        return new(from, to);
    }

    /// <summary>The small categories one by one.</summary>
    public static MoneyFlow Of(IReadOnlyList<LookCategory> rest) => new([new(FlowPart.Rest, null, rest.Sum(c => c.Total))], [.. rest.OrderByDescending(c => c.Total).Select(Part)]);

    private static FlowPart Part(LookCategory c) => new(c.Id is null ? FlowPart.NoCategory : FlowPart.Category, c.Id, c.Total);

    private static decimal Amount(CategoryNode n) => ImportNumber.Parse(n.Total.Amount, ImportNumber.ThreeDigitTail.Decimal);

    private static void Add(List<FlowPart> parts, string kind, decimal amount, Guid? id = null)
    {
        if (amount >= Rounding) parts.Add(new(kind, id, amount));
    }

    /// <summary>The largest parts, largest first; when there are more than <paramref name="most"/>, the smaller ones are one part of the kind <paramref name="rest"/> (never a rest of only one).</summary>
    private static List<FlowPart> Largest(List<FlowPart> parts, int most, string rest)
    {
        var sorted = parts.Where(p => p.Amount > 0).OrderByDescending(p => p.Amount).ToList();
        if (sorted.Count <= most) return sorted;
        return [.. sorted.Take(most - 1), new(rest, null, sorted.Skip(most - 1).Sum(p => p.Amount))];
    }
}
