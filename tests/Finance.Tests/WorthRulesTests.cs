using Finance.Categories;
using Finance.Worth;

namespace Finance.Tests;

/// <summary>Which bookings "Hat es sich gelohnt?" asks about (WorthRules): every exclusion on its own, and what such a booking costs. Invented rows.</summary>
public class WorthRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 29);
    private static readonly Guid Shop = Guid.NewGuid(), Rent = Guid.NewGuid();
    private static readonly HashSet<Guid> Never = [Rent];

    private static WorthBooking Buy(decimal amount = -50m, Guid? category = null) => new("booked", amount, "EUR", Today.AddDays(-3), false, false, false, false, 0, true, [new(category ?? Shop, Math.Abs(amount))]);

    private static bool Waits(WorthBooking b) => WorthRules.Waits(b, Never, "EUR", Today);

    [Fact]
    public void A_purchase_waits() => Assert.True(Waits(Buy()));

    [Fact]
    public void Everything_that_is_no_purchase_is_never_asked()
    {
        var b = Buy();
        Assert.False(Waits(b with { Status = "pending" }));
        Assert.False(Waits(Buy(50m)));                                      // money in
        Assert.False(Waits(b with { Currency = "USD" }));
        Assert.False(Waits(b with { Day = null }));
        Assert.False(Waits(b with { Day = Today.AddDays(1) }));
        Assert.False(Waits(b with { Day = Today.AddDays(-WorthRules.Days - 1) }));
        Assert.True(Waits(b with { Day = Today.AddDays(-WorthRules.Days) }));
        Assert.False(Waits(b with { Contract = true }));                    // also a loan payment of a contract
        Assert.False(Waits(b with { Transfer = true }));
        Assert.False(Waits(b with { Ignored = true }));
        Assert.False(Waits(b with { Refund = true }));
        Assert.False(Waits(b with { Refunded = 50m }));                     // wholly given back
        Assert.False(Waits(b with { InSpending = false }));
        Assert.False(Waits(Buy(-19.99m)));
        Assert.True(Waits(Buy(-20m)));
        Assert.False(Waits(Buy(category: Rent)));
        Assert.True(Waits(b with { Parts = [new(null, 50m)] }));            // without a category it is asked
    }

    [Fact]
    public void The_categories_never_asked_take_everything_under_them_along()
    {
        var all = new List<WorthCategory>();
        Guid Add(string? key, Guid? parent = null) { var id = Guid.NewGuid(); all.Add(new(id, parent, key)); return id; }
        var never = WorthRules.NeverKeys.ToDictionary(k => k, k => Add(k));
        var child = Add("custom.1", never["cash"]);
        var grandchild = Add("custom.2", child);
        var (home, restaurants) = (Add("home"), Add("food.restaurants"));
        var found = WorthRules.Never(all);
        Assert.Equal(new[] { "cash", "debt", "fees", "food.bakery", "food.groceries", "health.pharmacy", "housing", "insurance", "savings", "taxes", "transfers" }, WorthRules.NeverKeys.Order(StringComparer.Ordinal));
        Assert.All(never.Values.Append(child).Append(grandchild), id => Assert.Contains(id, found));
        Assert.DoesNotContain(home, found);
        // a category the person made or an import brought is known by its name, the default's own key goes first
        Assert.Equal(("food.groceries", "food.groceries", "housing", null), (CategoryDefaults.KeyOf(null, "Lebensmittel"), CategoryDefaults.KeyOf("custom.7", " groceries "), CategoryDefaults.KeyOf("housing", "Kino"), CategoryDefaults.KeyOf("custom.8", "Kino")));
        Assert.DoesNotContain(restaurants, found);
    }

    [Fact]
    public void A_split_and_a_refund_count_what_is_kept()
    {
        var split = Buy(-100m) with { Parts = [new(Rent, 70m), new(Shop, 30m)] };
        Assert.Equal(30m, WorthRules.Cost(split, Never));
        Assert.Equal(Shop, WorthRules.Category(split, Never));
        Assert.True(Waits(split));
        Assert.False(Waits(split with { Parts = [new(Rent, 85m), new(Shop, 15m)] }));
        Assert.Equal(30m, WorthRules.Cost(Buy() with { Refunded = 20m }, Never));
        Assert.False(Waits(Buy() with { Refunded = 30.01m }));              // under the least after the refund
        Assert.Equal(20m, WorthRules.Cost(split with { Refunded = 80m }, Never));
        Assert.Equal(50m, WorthRules.Cost(Buy(category: Rent), Never));     // answered on its own page: it counts whole
    }
}
