using Finance.Transfers;

namespace Finance.Tests;

/// <summary>The rule of "pay in 30 days" (ARCHITECTURE 13.2, "A payment provider"), pure; one test for every sentence. Invented data only (SEC-06).</summary>
public class PayLaterTests
{
    private static readonly DateOnly Day = new(2026, 9, 3);

    private static PayLater.Purchase Buy(int days = 0, decimal amount = 30m, string currency = "EUR") => new(Guid.NewGuid(), amount, currency, Day.AddDays(days));
    private static PayLater.Funding Plus(int days = 0, decimal amount = 30m, bool linked = false) => new(Guid.NewGuid(), amount, "EUR", Day.AddDays(days), linked);
    private static PayLater.Debit Debit(int days, decimal amount = 30m, string currency = "EUR", bool fix = false) => new(Guid.NewGuid(), amount, currency, Day.AddDays(days), fix);
    private static IReadOnlyList<PayLater.Paid> Plan(PayLater.Purchase[] p, PayLater.Debit[] d, params PayLater.Funding[] f) => PayLater.Plan(p, f, d);

    [Fact]
    public void A_debit_after_its_purchase_is_marked()
    {
        var (p, d) = (Buy(), Debit(30));

        Assert.Equal(new PayLater.Paid(d.Id, p.Id, null), Assert.Single(Plan([p], [d])));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(45, true)]
    [InlineData(46, false)]
    [InlineData(-2, false)]
    public void The_debit_lies_from_a_day_before_to_45_days_after_the_purchase(int days, bool paid) =>
        Assert.Equal(paid ? 1 : 0, Plan([Buy()], [Debit(days)]).Count);

    [Fact]
    public void A_debit_without_a_purchase_stays_an_expense() => Assert.Empty(Plan([], [Debit(30)]));

    [Fact]
    public void Another_amount_or_currency_pays_nothing()
    {
        Assert.Empty(Plan([Buy(amount: 31m)], [Debit(30)]));
        Assert.Empty(Plan([Buy(currency: "USD")], [Debit(30)]));
        Assert.Single(Plan([Buy(currency: "usd")], [Debit(30, currency: "USD")]));
    }

    [Fact]
    public void A_plus_row_of_the_day_of_the_purchase_is_linked_with_the_late_debit()
    {
        var (p, f, d) = (Buy(), Plus(1), Debit(30));

        Assert.Equal(new PayLater.Paid(d.Id, p.Id, f.Id), Assert.Single(Plan([p], [d], f)));
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(45, true)]
    [InlineData(46, false)]
    public void The_plus_row_lies_4_to_45_days_before_the_debit(int days, bool paid) => Assert.Equal(paid ? 1 : 0, Plan([Buy()], [Debit(days)], Plus()).Count);

    [Fact]
    public void A_plus_row_without_a_purchase_is_never_taken()
    {
        var p = Buy(20);
        var friend = Plus(2);
        var d = Debit(30);

        // somebody sent the same amount: the debit is marked against the purchase, the money stays income
        Assert.Equal(new PayLater.Paid(d.Id, p.Id, null), Assert.Single(Plan([p], [d], friend)));
        Assert.Empty(Plan([], [d], friend));
    }

    [Fact]
    public void A_near_plus_row_leaves_the_debit_to_the_rules_of_today()
    {
        Assert.Empty(Plan([Buy(29)], [Debit(30)], Plus(29)));
        Assert.Empty(Plan([Buy()], [Debit(30)], Plus(31)));
    }

    [Fact]
    public void A_purchase_a_linked_plus_row_paid_is_used_up() => Assert.Empty(Plan([Buy()], [Debit(30)], Plus(linked: true)));

    [Fact]
    public void A_debit_the_person_marked_uses_up_its_purchase()
    {
        Assert.Empty(Plan([Buy()], [Debit(3, fix: true), Debit(30)]));
    }

    [Fact]
    public void Two_purchases_and_one_debit_pay_the_older_purchase()
    {
        var (first, second, d) = (Buy(), Buy(2), Debit(30));

        Assert.Equal(first.Id, Assert.Single(Plan([second, first], [d])).Purchase);
    }

    [Fact]
    public void One_purchase_and_two_debits_leave_one_debit_as_an_expense()
    {
        var (a, b) = (Debit(30), Debit(31));

        Assert.Equal(a.Id, Assert.Single(Plan([Buy()], [a, b])).Debit);
    }

    [Fact]
    public void Several_equal_purchases_and_debits_come_out_even_oldest_first()
    {
        var (p1, p2, d1, d2) = (Buy(), Buy(1), Debit(30), Debit(31));

        var paid = Plan([p1, p2], [d2, d1]);

        Assert.Contains(new PayLater.Paid(d1.Id, p1.Id, null), paid);
        Assert.Contains(new PayLater.Paid(d2.Id, p2.Id, null), paid);
    }

    [Fact]
    public void A_late_debit_of_a_subscription_never_takes_the_purchase_the_near_debit_paid()
    {
        var (jan, feb, mar) = (Buy(), Buy(30), Buy(60));
        var (late, onTime, next) = (Debit(40), Debit(32), Debit(62));

        var paid = Plan([jan, feb, mar], [late, onTime, next]).ToDictionary(x => x.Debit, x => x.Purchase);

        Assert.Equal((feb.Id, jan.Id, mar.Id), (paid[onTime.Id], paid[late.Id], paid[next.Id]));
    }

    [Fact]
    public void Near_first_never_leaves_a_debit_unpaid_that_oldest_first_would_pay()
    {
        var (p1, p2) = (Buy(), Buy(44));

        Assert.Equal(2, Plan([p1, p2], [Debit(45), Debit(80)]).Count);
    }

    [Fact]
    public void A_pair_the_person_refused_is_not_linked_again()
    {
        var (p, f, d) = (Buy(), Plus(), Debit(30));

        Assert.Empty(PayLater.Plan([p], [f], [d], new HashSet<(Guid, Guid)> { (d.Id, f.Id) }));
    }

    [Fact]
    public void A_debit_that_arrives_before_the_purchase_day_pays_it() => Assert.Single(Plan([Buy(1)], [Debit(0)]));
}
