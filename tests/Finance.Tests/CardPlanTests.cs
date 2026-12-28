using Finance.Cards;
using Finance.Expected;
using Finance.Imports;

namespace Finance.Tests;

/// <summary>The instalment purchases of a card made from its statements, and the debits that follow from them (ARCHITECTURE 14.15). Pure; every value is invented.</summary>
public class CardPlanTests
{
    private static DateOnly D(int month, int day, int year = 2031) => new(year, month, day);
    private static CardRate Rate(string merchant, decimal amount, int paid, int of, decimal? interest = 0) => new(merchant, amount, paid, of, interest);
    private static StatementFacts On(int month, CardRate[] rates, params CardPlanStart[] starts) => new(D(month, 24).AddMonths(-1), D(month, 23), 0, 0, rates, starts);
    private static readonly Guid Sale = Guid.Parse("00000000-0000-0000-0000-000000000001");

    [Fact]
    public void A_purchase_becomes_a_plan_that_knows_its_booking_and_what_is_left_to_the_cent()
    {
        var plan = Assert.Single(CardPlans.Of(
            [On(4, [Rate("MOEBELHAUS BEISPIEL M", 33.34m, 1, 3)], new CardPlanStart("MOEBELHAUS BEISPI", 100m, 3, D(4, 22), 0))],
            [new(Sale, D(4, 19), -100m, "MOEBELHAUS BEISPIEL"), new(Guid.NewGuid(), D(4, 18), -100m, "Lampenladen"), new(Guid.NewGuid(), D(4, 10), -100m, "MOEBELHAUS BEISPIEL")]));

        Assert.Equal((Sale, 100m, true, false, false), (plan.BookingId, plan.Total, plan.Open, plan.Older, plan.About));
        Assert.Equal((66.66m, 33.34m, 33.32m, 0m), (plan.Rest, plan.Due(1), plan.Due(2), plan.Due(3)));      // the last rate takes the cents
        Assert.Equal(D(6, 23), plan.EndsIn);
    }

    [Theory]
    [InlineData(4, 5, 6)]
    [InlineData(6, 4, 5)]
    [InlineData(5, 6, 4)]
    public void The_order_in_which_statements_come_moves_no_plan_back(int a, int b, int c)
    {
        var plan = Assert.Single(CardPlans.Of(new[] { a, b, c }.Select(m => On(m, [Rate("KUECHENSTUDIO", 50m, m + 11, 48)])), []));

        Assert.Equal((17, D(4, 23), D(6, 23)), (plan.Paid, plan.FirstSeen, plan.LastStatement));
        Assert.Equal((true, true, 31 * 50m), (plan.Older, plan.About, plan.Rest));
    }

    [Fact]
    public void Two_purchases_at_one_merchant_stay_two_plans()
    {
        var plans = CardPlans.Of(
        [
            On(4, [Rate("LADEN BEISPIEL", 20m, 1, 12), Rate("LADEN BEISPIEL", 20m, 5, 12), Rate("LADEN BEISPIEL", 20m, 5, 24), Rate("LADEN BEISPIEL", 30m, 5, 24)]),
            On(5, [Rate("LADEN BEISPIEL", 20m, 6, 24), Rate("LADEN BEISPIEL", 30m, 6, 24), Rate("LADEN BEISPIEL", 20m, 6, 12), Rate("LADEN BEISPIEL", 20m, 2, 12)]),
        ], []);

        Assert.Equal([(20m, 2, 12), (20m, 6, 12), (20m, 6, 24), (30m, 6, 24)], plans.Select(p => (p.Rate, p.Paid, p.Months)).Order());
    }

    [Fact]
    public void A_plan_is_done_with_its_last_rate_and_one_the_newest_statement_no_longer_names_was_paid_off()
    {
        var plans = CardPlans.Of(
        [
            On(4, [Rate("LADEN EINS", 20m, 2, 3), Rate("LADEN ZWEI", 10m, 2, 10), Rate("LADEN DREI", 5m, 2, 10)]),
            On(5, [Rate("LADEN EINS", 19.98m, 3, 3), Rate("LADEN DREI", 5m, 3, 10)]),
        ], []).ToDictionary(p => p.Merchant);

        Assert.Equal((false, 3, 0m), (plans["LADEN EINS"].Open, plans["LADEN EINS"].Paid, plans["LADEN EINS"].Rest));
        Assert.Equal((false, 2, 0m), (plans["LADEN ZWEI"].Open, plans["LADEN ZWEI"].Paid, plans["LADEN ZWEI"].Rest));
        Assert.True(plans["LADEN DREI"].Open);
    }

    [Fact]
    public void With_interest_the_rest_is_only_about_right()
    {
        var plan = Assert.Single(CardPlans.Of([On(4, [Rate("MOEBELHAUS", 36m, 1, 3, 9.9m)], new CardPlanStart("MOEBELHAUS", 100m, 3, D(4, 22), 9.9m))], []));

        Assert.Equal((100m, 72m, true), (plan.Total, plan.Rest, plan.About));
    }

    [Fact]
    public void A_missing_statement_is_named_by_the_days_around_it()
    {
        (DateOnly, DateOnly, decimal, decimal)[] totals = [(D(5, 24), D(6, 23), -60m, -75m), (D(3, 24), D(4, 23), -140m, -90m), (D(2, 24), D(3, 23), -100m, -140m)];

        Assert.Equal([new CardGap(D(4, 23), D(5, 24))], CardPlans.Gaps(totals));
    }

    private static readonly Guid Card = Guid.NewGuid(), Current = Guid.NewGuid();
    private static CardOutlook Outlook(Guid? from) => new(Card, "Karte", "Ikano Bank", "EUR", D(4, 23), D(5, 2), 151m, from,
        CardPlans.Of([On(4, [Rate("LADEN EINS", 20m, 1, 3), Rate("LADEN ZWEI", 30m, 9, 10)])], []));
    private static List<(DateOnly, decimal, bool)> Rows(DateOnly today, Guid? from, params DebitCandidate[] bookings) =>
        [.. CardDebits.Rows([Outlook(from)], bookings, today, D(12, 31)).Select(r => (r.Day, r.Amount, r.Late))];
    private static DebitCandidate Paid(DateOnly day, decimal amount, string who = "Unbekannt", Guid? card = null) => new(Current, day, amount, "EUR", who, card);

    [Fact]
    public void The_next_debit_is_the_one_the_statement_names_and_after_it_only_the_rates_are_known()
    {
        Assert.Equal([(D(5, 2), -151m, false), (D(6, 2), -50m, false), (D(7, 2), -20m, false)], Rows(D(4, 24), Current));
        var row = CardDebits.Rows([Outlook(Current)], [], D(4, 24), D(5, 31)).Single();
        Assert.Equal((ExpectedGenerator.CardSource, Card, Current, "Karte"), (row.Source, row.RefId, row.AccountId!.Value, row.Label));
    }

    [Fact]
    public void The_real_debit_takes_the_place_of_its_row()
    {
        List<(DateOnly, decimal, bool)> later = [(D(6, 2), -50m, false), (D(7, 2), -20m, false)];
        Assert.Equal(later, Rows(D(5, 3), Current, Paid(D(5, 2), -151m)));                                 // the amount of the statement
        Assert.Equal(later, Rows(D(5, 3), Current, Paid(D(5, 2), -148m, card: Card)));                     // linked with the card
        Assert.Equal(later[1..], Rows(D(6, 5), Current, Paid(D(5, 2), -151m), Paid(D(6, 2), -88m, "IKANO BANK AB")));      // a later one holds new purchases too
        Assert.Equal((D(5, 2), -151m, true), Rows(D(5, 3), Current, Paid(D(5, 2), -152m, "Beispiel Bank"))[0]);            // another payment is not it: the debit is late
    }

    [Fact]
    public void A_debit_that_never_came_is_given_up_and_one_without_an_account_ends_with_its_day()
    {
        Assert.Equal([(D(7, 2), -20m, false)], Rows(D(6, 20), Current));
        Assert.Equal([(D(6, 2), -50m, false), (D(7, 2), -20m, false)], Rows(D(5, 3), null));
    }
}
