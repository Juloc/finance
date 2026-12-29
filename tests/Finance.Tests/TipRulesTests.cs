using System.Text.Json;
using Finance.Tips;

namespace Finance.Tests;

/// <summary>The thresholds of the tips, each just met and just missed (invented figures).</summary>
public class TipRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 29);
    private static readonly Guid Contract = Guid.CreateVersion7();

    private static TipContract Running(decimal amount, string cycle = "monthly", string currency = "EUR", bool running = true, Guid? category = null, Guid? id = null, string name = "Dienst Eins") =>
        new(id ?? Contract, name, category, amount, currency, cycle, 1, running);

    /// <summary>A payment on the fifth of each of the last <paramref name="months"/> months, the newest <paramref name="newCount"/> at the new price.</summary>
    private static List<TipPayment> Monthly(decimal old, decimal now, int months = 14, int newCount = 2, string currency = "EUR") =>
        [.. Enumerable.Range(0, months).Select(i => new TipPayment(Contract, new DateOnly(2026, 12, 5).AddMonths(-i), i < newCount ? now : old, currency))];

    private static List<Tip> Dearer(TipContract c, List<TipPayment> p) => TipRules.Dearer([c], p, "EUR", Today);

    [Fact]
    public void Dearer_needs_five_percent_and_twelve_a_year()
    {
        var tip = Assert.Single(Dearer(Running(21m), Monthly(20m, 21m)));      // exactly 5 % and exactly 12 a year
        Assert.Equal(12m, tip.PerYear);
        Assert.Equal([20m, 21m], tip.Lines.Select(l => l.Amount));
        Assert.Empty(Dearer(Running(20.99m), Monthly(20m, 20.99m)));      // under 5 %
        Assert.Empty(Dearer(Running(10.90m), Monthly(10m, 10.90m)));      // 9 % but 10.80 a year
        Assert.Equal(12m, Assert.Single(Dearer(Running(11m), Monthly(10m, 11m))).PerYear);
        Assert.Empty(Dearer(Running(18m), Monthly(20m, 18m)));      // cheaper
    }

    [Fact]
    public void Dearer_needs_six_months_of_history_and_takes_the_price_of_a_year_ago()
    {
        Assert.Single(Dearer(Running(12m), Monthly(10m, 12m, months: 7)));      // the oldest is six months before the newest
        Assert.Empty(Dearer(Running(12m), Monthly(10m, 12m, months: 6)));
        Assert.Empty(Dearer(Running(12m), []));
        // three prices: the one of a year ago counts, not the oldest
        var paid = Monthly(10m, 14m, months: 20);
        for (var i = 13; i < paid.Count; i++) paid[i] = paid[i] with { Amount = 8m };
        Assert.Equal((14m - 10m) * 12m, Assert.Single(Dearer(Running(14m), paid)).PerYear);
    }

    [Fact]
    public void Dearer_takes_one_high_payment_one_low_first_month_or_another_rhythm_for_no_price()
    {
        Assert.Empty(Dearer(Running(10m), Monthly(10m, 30m, newCount: 1)));      // one payment above the contract's price
        Assert.Single(Dearer(Running(12m), Monthly(10m, 12m, newCount: 1)));      // the person's contract says the same
        var partial = Monthly(12m, 12m, months: 8);
        partial[^1] = partial[^1] with { Amount = 3m };
        Assert.Empty(Dearer(Running(12m), partial));      // the first month alone was lower
        var gappy = Monthly(10m, 12m);
        gappy.RemoveAt(1);
        Assert.Empty(Dearer(Running(12m), gappy));      // a missed month between the two newest
        Assert.Empty(Dearer(Running(12m, "yearly"), Monthly(10m, 12m)));      // the payments are not the contract's rhythm
    }

    [Fact]
    public void Dearer_works_for_a_yearly_contract_and_leaves_stale_stopped_and_foreign_ones_out()
    {
        List<TipPayment> yearly = [new(Contract, new(2026, 11, 1), 72m, "EUR"), new(Contract, new(2025, 11, 1), 60m, "EUR")];
        Assert.Equal(12m, Assert.Single(Dearer(Running(72m, "yearly"), yearly)).PerYear);
        Assert.Empty(Dearer(Running(72m, "yearly", running: false), yearly));
        Assert.Empty(Dearer(Running(72m, "yearly", currency: "CHF"), [.. yearly.Select(p => p with { Currency = "CHF" })]));
        Assert.Empty(Dearer(Running(12m), [.. Monthly(10m, 12m).Select(p => p with { Day = p.Day.AddMonths(-3) })]));      // nothing paid for months
        var key = Assert.Single(Dearer(Running(72m, "yearly"), yearly)).Key;
        var more = Assert.Single(Dearer(Running(80m, "yearly"), [yearly[0] with { Amount = 80m }, yearly[1]]));
        Assert.NotEqual(key, more.Key);      // a further rise is a new tip
    }

    private static TipCategory Category(string key, string? parentKey = null, Guid? id = null, Guid? parent = null, string name = "Art") => new(id ?? Guid.CreateVersion7(), key, name, parent, parentKey, false);

    [Fact]
    public void Similar_needs_two_running_contracts_of_one_leaf_category()
    {
        var streaming = Category("subscriptions.streaming", "subscriptions");
        var one = Running(9.99m, category: streaming.Id, id: Guid.CreateVersion7(), name: "Eins");
        var two = Running(60m, "yearly", category: streaming.Id, id: Guid.CreateVersion7(), name: "Zwei");
        var tip = Assert.Single(TipRules.Similar([one, two], [streaming], "EUR"));
        Assert.Equal(179.88m, tip.PerYear);
        Assert.Equal(["Eins", "Zwei"], tip.Lines.Select(l => l.Name));
        Assert.Empty(TipRules.Similar([one], [streaming], "EUR"));
        Assert.Empty(TipRules.Similar([one, two with { Running = false }], [streaming], "EUR"));
        Assert.Empty(TipRules.Similar([one, two with { Currency = "CHF" }], [streaming], "EUR"));
        var groceries = Category("food.groceries", "food");
        Assert.Empty(TipRules.Similar([one with { CategoryId = groceries.Id }, two with { CategoryId = groceries.Id }], [groceries], "EUR"));
        // a category with others under it is no kind of its own, and "insurance" alone holds many kinds
        var root = Category("subscriptions");
        var child = Category("custom.one", "subscriptions", parent: root.Id);
        Assert.Empty(TipRules.Similar([one with { CategoryId = root.Id }, two with { CategoryId = root.Id }], [root, child], "EUR"));
        Assert.Single(TipRules.Similar([one with { CategoryId = child.Id }, two with { CategoryId = child.Id }], [root, child], "EUR"));
        var insurance = Category("insurance");
        Assert.Empty(TipRules.Similar([one with { CategoryId = insurance.Id }, two with { CategoryId = insurance.Id }], [insurance], "EUR"));
        var health = Category("insurance.health", "insurance");
        Assert.Single(TipRules.Similar([one with { CategoryId = health.Id }, two with { CategoryId = health.Id }], [health], "EUR"));
        // another contract is another tip
        var three = Running(5m, category: streaming.Id, id: Guid.CreateVersion7(), name: "Drei");
        Assert.NotEqual(tip.Key, Assert.Single(TipRules.Similar([one, two, three], [streaming], "EUR")).Key);
    }

    private static TipSpend Spend(DateOnly day, decimal amount, Guid? category = null, string payee = "c:kiosk", string currency = "EUR", Guid? booking = null, Guid? contract = null) =>
        new(booking ?? Guid.CreateVersion7(), day, amount, currency, category, payee, payee[2..], null, contract);

    [Fact]
    public void Fees_count_twelve_months_from_ten_with_refunds_taken_off()
    {
        var fees = Category("fees");
        var sub = Category("custom.zinsen", "fees", parent: fees.Id);
        Tip? Of(params TipSpend[] rows) => TipRules.Fees(rows, [fees, sub], "EUR", Today);
        Assert.Equal(10m, Of(Spend(Today, -10m, fees.Id))!.PerYear);
        Assert.Null(Of(Spend(Today, -9.99m, fees.Id)));
        Assert.Null(Of(Spend(Today.AddYears(-1), -50m, fees.Id)));      // a day too old
        Assert.NotNull(Of(Spend(Today.AddYears(-1).AddDays(1), -50m, fees.Id)));
        Assert.Null(Of(Spend(Today, -12m, fees.Id), Spend(Today, 3m, fees.Id)));      // a refund
        Assert.Null(Of(Spend(Today, -50m, fees.Id, currency: "CHF")));
        var four = Of(Spend(Today, -20m, fees.Id, "c:a"), Spend(Today, -30m, sub.Id, "c:b"), Spend(Today, -5m, fees.Id, "c:c"), Spend(Today, -1m, fees.Id, "c:d"), Spend(Today, -100m, null, "c:e"))!;
        Assert.Equal(56m, four.PerYear);
        Assert.Equal(["b", "a", "c"], four.Lines.Select(l => l.Name));
    }

    /// <summary><paramref name="perMonth"/> payments of <paramref name="amount"/> in each of September to November 2026.</summary>
    private static List<TipSpend> Often(int perMonth, decimal amount, Guid? category = null, string payee = "c:kiosk") =>
        [.. Enumerable.Range(9, 3).SelectMany(m => Enumerable.Range(1, perMonth).Select(d => Spend(new DateOnly(2026, m, d), -amount, category, payee)))];

    private static List<Tip> Small(IEnumerable<TipSpend> rows, params TipCategory[] categories) => TipRules.Small(rows, categories, "EUR", Today, new DateOnly(2026, 9, 1));

    [Fact]
    public void Small_needs_six_a_month_of_at_most_twenty()
    {
        var tip = Assert.Single(Small(Often(6, 20m)));      // exactly six and exactly twenty
        Assert.Equal(1440m, tip.PerYear);
        Assert.Equal(720m, tip.Half);
        Assert.Equal(6, tip.PerMonth);
        Assert.Empty(Small(Often(6, 20.01m)));
        Assert.Empty(Small(Often(6, 3m).Skip(1)));      // 17 in three months
        Assert.Single(Small(Often(5, 3m).Concat(Often(1, 3m))));
        Assert.Empty(Small(Often(18, 3m).Where(r => r.Day.Month != 9).Concat(Often(18, 3m).Where(r => r.Day.Month == 10))));      // a month without one: no rate
        Assert.Empty(Small([.. Often(6, 3m).Select(r => r with { Day = r.Day.AddMonths(1).AddDays(20) })]));      // the running month does not count
        Assert.Empty(TipRules.Small(Often(6, 3m), [], "EUR", Today, new DateOnly(2026, 9, 2)));      // history too short
        Assert.Empty(TipRules.Small(Often(6, 3m), [], "EUR", Today, null));
        Assert.Empty(Small(Often(6, 3m).Select(r => r with { Currency = "CHF" })));
        Assert.Empty(Small(Often(6, 3m).Select(r => r with { ContractId = Contract })));
        Assert.Empty(Small(Often(6, 3m, payee: "c:x").Select(r => r with { Payee = "" })));
    }

    [Fact]
    public void Small_leaves_groceries_pharmacy_and_tickets_out_and_counts_a_split_booking_once()
    {
        foreach (var key in new[] { "food.groceries", "health.pharmacy", "transport.public", "savings" })
        {
            var category = Category(key);
            Assert.Empty(Small(Often(6, 3m, category.Id), category));
        }
        var bakery = Category("food.bakery");
        Assert.Single(Small(Often(6, 3m, bakery.Id), bakery));
        // nine a month in two lines each are nine payments, not eighteen: with 2 a month there are only two
        var lines = Often(2, 3m).SelectMany(r => Enumerable.Range(0, 3).Select(_ => r)).ToList();
        Assert.Empty(Small(lines));
        Assert.Equal(6, Assert.Single(Small(Often(6, 3m).SelectMany(r => new[] { r with { Amount = -1m }, r with { Amount = -2m } }))).PerMonth);
        // a refund lowers the sum, it is no payment
        var refunded = Often(6, 5m);
        refunded.Add(Spend(new(2026, 11, 20), 30m));
        Assert.Equal((90m - 30m) * 4m, Assert.Single(Small(refunded)).PerYear);
    }

    [Fact]
    public void Hidden_tips_last_a_year_at_most_200_and_are_read_strictly()
    {
        var hidden = TipsHidden.None.Hide("a", Today);
        Assert.True(hidden.Hides("a", Today.AddMonths(12).AddDays(-1)));
        Assert.False(hidden.Hides("a", Today.AddMonths(12)));
        Assert.False(hidden.Show("a").Hides("a", Today));
        var full = Enumerable.Range(0, 250).Aggregate(TipsHidden.None, (h, i) => h.Hide("k" + i, Today.AddDays(i)));
        Assert.Equal(TipsHidden.Most, full.Items.Count);
        Assert.True(full.Hides("k249", Today.AddDays(250)));
        Assert.Equal(full.Items, TipsHidden.Read(full.Write()).Items);
        static string? Norm(string json) { using var d = JsonDocument.Parse(json); return TipsHidden.Normalize(d.RootElement); }
        Assert.NotNull(Norm("""{"items":[]}"""));
        Assert.Null(Norm("""{"items":[{"key":"a","until":"2027-13-01"}]}"""));
        Assert.Null(Norm("""{"items":[{"key":"","until":"2027-01-01"}]}"""));
        Assert.Null(Norm("""{"items":[{"key":"a","until":"2027-01-01","more":1}]}"""));
        Assert.Null(Norm("""{"items":[{"key":"a","until":"2027-01-01"},{"key":"a","until":"2027-01-01"}]}"""));
        Assert.Null(Norm("""{"items":[],"x":1}"""));
        Assert.Null(Norm(new TipsHidden([.. Enumerable.Range(0, 201).Select(i => ("k" + i, Today))]).Write()));
    }
}
