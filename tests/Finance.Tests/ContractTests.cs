using Finance.Contracts;

namespace Finance.Tests;

/// <summary>
/// The pure parts of contracts (ARCHITECTURE 14.2): the days from the anchor (FullWorth's cycle tests, kept, and the month-end case that pins the one deliberate
/// change), the detection with its worked examples and each threshold on both sides, the matcher with its tie rules, the met window for the three cycles, the term
/// and its deadline, and the price change. Invented data only (SEC-06).
/// </summary>
public class ContractTests
{
    private static readonly DateOnly Today = new(2026, 11, 30);
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static readonly IReadOnlyCollection<(string, string, decimal)> NoDismissals = [];

    // ---- the days

    [Theory]
    [InlineData("monthly", 1, 12)]
    [InlineData("monthly", 3, 4)]
    [InlineData("quarterly", 1, 4)]
    [InlineData("yearly", 1, 1)]
    [InlineData("weekly", 1, 52)]
    [InlineData("weekly", 2, 26)]
    public void Payments_a_year_follow_the_cycle(string cycle, int interval, int expected) => Assert.Equal(expected, ContractCycle.PeriodsPerYear(cycle, interval));

    [Fact]
    public void The_days_are_counted_from_the_anchor_so_a_month_end_does_not_drift()
    {
        var anchor = D(2026, 1, 31);
        Assert.Equal([D(2026, 1, 31), D(2026, 2, 28), D(2026, 3, 31), D(2026, 4, 30), D(2026, 5, 31)], Enumerable.Range(0, 5).Select(n => ContractCycle.Occurrence(anchor, "monthly", 1, n)));
        // FullWorth stepped from the previous day and came to 28 March; here the 31st comes back
    }

    [Fact]
    public void Each_cycle_steps_by_its_rhythm()
    {
        Assert.Equal(D(2026, 2, 7), ContractCycle.Occurrence(D(2026, 1, 31), "weekly", 1, 1));
        Assert.Equal(D(2026, 2, 14), ContractCycle.Occurrence(D(2026, 1, 31), "weekly", 2, 1));
        Assert.Equal(D(2027, 1, 31), ContractCycle.Occurrence(D(2026, 1, 31), "yearly", 1, 1));
        Assert.Equal(D(2026, 4, 30), ContractCycle.Occurrence(D(2026, 1, 30), "quarterly", 1, 1));
        Assert.Equal(D(2026, 7, 15), ContractCycle.Occurrence(D(2026, 1, 15), "monthly", 6, 1));
        Assert.Equal(D(2025, 12, 31), ContractCycle.Occurrence(D(2026, 1, 31), "monthly", 1, -1));
        Assert.Equal(D(2025, 2, 28), ContractCycle.Occurrence(D(2024, 2, 29), "yearly", 1, 1));
    }

    [Fact]
    public void The_cost_per_month_and_per_year_are_derived_and_rounded_to_the_minor_unit()
    {
        Assert.Equal(9.99m, ContractCycle.PerMonth(9.99m, "monthly", 1));
        Assert.Equal(119.88m, ContractCycle.PerYear(9.99m, "monthly", 1));
        Assert.Equal(10m, ContractCycle.PerMonth(120m, "yearly", 1));
        Assert.Equal(43.33m, ContractCycle.PerMonth(10m, "weekly", 1));       // 520 / 12, half away from zero
        Assert.Equal(520m, ContractCycle.PerYear(10m, "weekly", 1));
        Assert.Equal(4m, ContractCycle.PerMonth(12m, "quarterly", 1));
        Assert.Equal(1000, ContractCycle.PerMonth(12000m, "yearly", 1, 0));  // a currency with no minor unit
    }

    [Fact]
    public void The_first_day_on_or_after_a_day_is_found_for_every_cycle_also_far_from_the_anchor()
    {
        Assert.Equal(D(2026, 9, 15), ContractCycle.Occurrence(D(2000, 1, 15), "monthly", 1, ContractCycle.IndexOnOrAfter(D(2000, 1, 15), "monthly", 1, D(2026, 8, 28))));
        var week = ContractCycle.Occurrence(D(2026, 1, 1), "weekly", 2, ContractCycle.IndexOnOrAfter(D(2026, 1, 1), "weekly", 2, D(2026, 8, 28)));
        Assert.True(week >= D(2026, 8, 28));
        Assert.Equal(0, (week.DayNumber - D(2026, 1, 1).DayNumber) % 14);
        // the anchor itself, and a day before it
        Assert.Equal(0, ContractCycle.IndexOnOrAfter(D(2030, 3, 15), "monthly", 1, D(2030, 3, 15)));
        Assert.Equal(D(2030, 3, 15), ContractCycle.Occurrence(D(2030, 3, 15), "monthly", 1, ContractCycle.IndexOnOrAfter(D(2030, 3, 15), "monthly", 1, D(2030, 3, 10))));
        Assert.Equal(-1, ContractCycle.IndexOnOrAfter(D(2030, 3, 15), "monthly", 1, D(2030, 2, 15)));
    }

    [Fact]
    public void Between_gives_the_days_inclusive_at_both_ends()
    {
        var days = ContractCycle.Between(D(2026, 1, 31), "monthly", 1, D(2026, 2, 28), D(2026, 4, 30)).Select(d => d.Day).ToArray();
        Assert.Equal([D(2026, 2, 28), D(2026, 3, 31), D(2026, 4, 30)], days);
        Assert.Empty(ContractCycle.Between(D(2026, 1, 31), "monthly", 1, D(2026, 3, 1), D(2026, 3, 30)));
    }

    // ---- detection

    private static List<DetectionRow> Payments(string name, decimal amount, DateOnly start, params int[] gaps)
    {
        var rows = new List<DetectionRow> { new(Guid.NewGuid(), start, -amount, "EUR", name, null, Guid.Empty) };
        foreach (var gap in gaps) rows.Add(new(Guid.NewGuid(), rows[^1].Day.AddDays(gap), -amount, "EUR", name, null, Guid.Empty));
        return rows;
    }

    private static List<ContractProposal> Find(IEnumerable<DetectionRow> rows, IReadOnlyCollection<(string, string, decimal)>? dismissed = null, params (string, string)[] existing) =>
        ContractDetection.Find(rows, Today, dismissed ?? NoDismissals, [.. existing.Select(e => (e.Item1, e.Item2, "expense", 9.99m))]);

    [Fact]
    public void Six_payments_of_the_same_amount_a_month_apart_are_a_monthly_contract_with_the_worked_confidence()
    {
        var found = Assert.Single(Find(Payments("Streaming Beispiel GmbH", 9.99m, D(2026, 6, 1), 30, 31, 28, 31, 30)));

        Assert.Equal(("STREAMING BEISPIEL", "expense", "monthly", 1, 9.99m, 6), (found.ProviderKey, found.Direction, found.Cycle, found.Interval, found.Amount, found.Payments));
        Assert.Equal(0.988m, found.Confidence);                              // 0.45 × 0.973 + 0.35 × 1 + 0.20 × 1: the mean gap deviation is 0.8 days
        Assert.Equal(D(2026, 10, 29), found.LastDay);
        Assert.Equal(D(2026, 11, 29), found.NextDay);                        // the occurrence after the last payment
    }

    [Fact]
    public void Three_payments_with_two_gaps_of_thirty_days_have_a_confidence_of_ninety_hundredths()
    {
        Assert.Equal(0.9m, Assert.Single(Find(Payments("Streaming Beispiel", 9.99m, D(2026, 9, 1), 30, 30))).Confidence);
    }

    [Fact]
    public void Fewer_than_three_payments_or_two_gaps_are_no_contract()
    {
        Assert.Empty(Find(Payments("Streaming Beispiel", 9.99m, D(2026, 10, 1), 30)));
        // two on the same day are one gap, not two: three payments with one gap above zero
        Assert.Empty(Find([.. Payments("Streaming Beispiel", 9.99m, D(2026, 10, 1), 0, 30)]));
        Assert.Single(Find(Payments("Streaming Beispiel", 9.99m, D(2026, 9, 1), 30, 30)));
    }

    [Theory]
    [InlineData(4, null, null)]
    [InlineData(5, "weekly", 1)]
    [InlineData(9, "weekly", 1)]
    [InlineData(10, null, null)]
    [InlineData(11, null, null)]
    [InlineData(12, "weekly", 2)]
    [InlineData(16, "weekly", 2)]
    [InlineData(17, null, null)]
    [InlineData(24, null, null)]
    [InlineData(25, "monthly", 1)]
    [InlineData(36, "monthly", 1)]
    [InlineData(37, null, null)]
    [InlineData(54, null, null)]
    [InlineData(55, "monthly", 2)]
    [InlineData(70, "monthly", 2)]
    [InlineData(79, null, null)]
    [InlineData(80, "quarterly", 1)]
    [InlineData(100, "quarterly", 1)]
    [InlineData(169, null, null)]
    [InlineData(170, "monthly", 6)]
    [InlineData(195, "monthly", 6)]
    [InlineData(339, null, null)]
    [InlineData(340, "yearly", 1)]
    [InlineData(385, "yearly", 1)]
    [InlineData(386, null, null)]
    public void The_median_gap_tells_the_cycle_on_both_sides_of_every_bound(int gap, string? cycle, int? interval) =>
        Assert.Equal(cycle is null ? null : (cycle, interval!.Value), ContractDetection.CycleOf(gap));

    [Fact]
    public void The_median_of_an_even_number_of_gaps_is_the_upper_middle()
    {
        Assert.Equal(36, ContractDetection.UpperMedian(new[] { 25, 36 }));
        Assert.Equal(30, ContractDetection.UpperMedian(new[] { 28, 30, 30, 31, 31 }));
    }

    [Fact]
    public void An_amount_that_varies_by_up_to_35_percent_still_counts_and_one_that_varies_more_does_not()
    {
        var rows = Payments("Strom Beispiel", 10m, D(2026, 9, 1), 30, 30);
        var within = rows.Select((r, i) => i == 2 ? r with { Amount = -13.5m } : r).ToList();
        var beyond = rows.Select((r, i) => i == 2 ? r with { Amount = -13.6m } : r).ToList();

        Assert.Single(Find(within));                    // median 10, the largest deviation 3.5 / 10 = 0.35
        Assert.Empty(Find(beyond));                     // 0.36
    }

    [Fact]
    public void A_confidence_below_068_is_dropped_and_the_same_rhythm_with_steady_amounts_is_kept()
    {
        // monthly by the median, with one gap of five days and one of fifty-five, and one amount a third larger: 0.45 × 0.444 + 0.35 × 0.65 + 0.20 × 0.667 = 0.5608
        var steady = Payments("Markt Beispiel", 10m, Today.AddDays(-100), 5, 55, 30);
        var shaky = steady.Select((r, i) => i == 1 ? r with { Amount = -13.5m } : r).ToList();

        Assert.Empty(Find(shaky));
        Assert.Equal(0.6833m, Assert.Single(Find(steady)).Confidence);
    }

    // ---- which rhythm, and what still runs

    [Fact]
    public void A_yearly_payment_is_found_further_back_and_every_gap_has_to_fit_it()
    {
        var found = Assert.Single(Find(Payments("Versicherung Beispiel", 120m, Today.AddDays(-760), 365, 365)));

        Assert.Equal(("yearly", 1, 3), (found.Cycle, found.Interval, found.Payments));
        Assert.Empty(Find(Payments("Versicherung Beispiel", 120m, Today.AddDays(-750), 330, 385)));
        Assert.Empty(Find(Payments("Zeitung Beispiel", 12m, Today.AddDays(-900), 30, 30, 30)));      // the long look back is for the year alone
    }

    [Fact]
    public void Every_four_weeks_is_told_from_monthly_by_three_gaps_of_twenty_seven_to_twenty_nine_days()
    {
        var found = Assert.Single(Find(Payments("Abo Beispiel", 10m, Today.AddDays(-90), 28, 29, 27)));

        Assert.Equal(("weekly", 4, Today.AddDays(22)), (found.Cycle, found.Interval, found.NextDay));
        var twoGaps = Assert.Single(Find(Payments("Abo Beispiel", 10m, Today.AddDays(-60), 28, 28)));
        Assert.Equal(("monthly", 1), (twoGaps.Cycle, twoGaps.Interval));
        Assert.Equal("monthly", Assert.Single(Find(Payments("Abo Beispiel", 10m, Today.AddDays(-90), 28, 31, 28))).Cycle);
    }

    [Fact]
    public void Weekly_and_two_weekly_need_nearly_the_same_amount()
    {
        foreach (var days in new[] { 7, 14 })
        {
            var rows = Payments("Markt Beispiel", 10m, Today.AddDays(-3 * days), days, days, days);
            Assert.Single(Find(rows.Select((r, i) => i == 1 ? r with { Amount = -10.5m } : r)));
            Assert.Empty(Find(rows.Select((r, i) => i == 1 ? r with { Amount = -10.6m } : r)));
        }
    }

    [Fact]
    public void Three_payments_need_both_gaps_to_fit_the_rhythm() => Assert.Empty(Find(Payments("Laden Beispiel", 10m, Today.AddDays(-92), 30, 60)));

    [Fact]
    public void Exact_amounts_are_plans_of_their_own_before_similar_ones_are_joined()
    {
        // two plans half a month apart are not one plan every two weeks
        var two = Find([.. Payments("Mobil Beispiel", 7.99m, Today.AddDays(-106), 30, 31, 30), .. Payments("Mobil Beispiel", 9.99m, Today.AddDays(-91), 30, 31, 30)]);
        Assert.Equal([(7.99m, "monthly"), (9.99m, "monthly")], two.Select(p => (p.Amount, p.Cycle)).Order());

        // a bill that varies stays one, although every other payment is the same to the cent
        var amounts = new[] { 30m, 31m, 30m, 32m, 30m, 31m };
        var bill = Assert.Single(Find(Payments("Strom Beispiel", 30m, Today.AddDays(-151), 30, 31, 30, 30, 30).Select((r, i) => r with { Amount = -amounts[i] })));
        Assert.Equal(("monthly", 1, 6), (bill.Cycle, bill.Interval, bill.Payments));

        // a price that moved: the new one is proposed, not the old one that was paid more often
        var moved = Assert.Single(Find([.. Payments("Cloud Beispiel", 9.99m, Today.AddDays(-182), 30, 31, 30), .. Payments("Cloud Beispiel", 11.99m, Today.AddDays(-61), 31, 30)]));
        Assert.Equal(11.99m, moved.Amount);
    }

    [Fact]
    public void What_stopped_more_than_one_rhythm_ago_is_not_proposed_as_far_as_the_account_was_read()
    {
        var rows = Payments("Alt Beispiel", 10m, Today.AddDays(-150), 30, 30);

        Assert.Empty(Find(rows));
        Assert.Single(ContractDetection.Find(rows, Today, NoDismissals, [], readTo: new Dictionary<Guid, DateOnly> { [Guid.Empty] = Today.AddDays(-80) }));
    }

    [Fact]
    public void Two_incoming_payments_are_an_income_only_when_they_look_like_pay()
    {
        List<DetectionRow> Two(decimal amount, string? key = null) =>
            [.. new[] { -35, -5 }.Select(d => new DetectionRow(Guid.NewGuid(), Today.AddDays(d), amount, "EUR", "Zahler Beispiel", null, Guid.Empty, key))];

        Assert.Empty(Find(Two(20m)));
        Assert.Single(Find(Two(20m, "income.salary")));
        Assert.Single(Find(Two(2500m)));
        Assert.Empty(Find(Two(2500m, "income.refunds")));
    }

    [Fact]
    public void A_salary_is_anchored_on_its_usual_day_not_on_the_day_it_came_early()
    {
        var rows = new[] { D(2026, 8, 28), D(2026, 9, 28), D(2026, 10, 28), D(2026, 11, 25) }.Select(d => new DetectionRow(Guid.NewGuid(), d, 2500m, "EUR", "Arbeitgeber Beispiel", null, Guid.Empty));

        var pay = Assert.Single(Find(rows));

        Assert.Equal((D(2026, 11, 25), (DateOnly?)D(2026, 11, 28), D(2026, 12, 28)), (pay.LastDay, pay.AnchorOn, pay.NextDay));
    }

    [Fact]
    public void A_contract_covers_its_provider_whatever_the_size_but_a_second_plan_paid_beside_it_is_still_proposed()
    {
        List<DetectionRow> Rows() => [.. Payments("Cloud Beispiel", 9.99m, D(2026, 8, 1), 30, 31, 30), .. Payments("Cloud Beispiel", 49.99m, D(2026, 8, 3), 30, 31, 30)];

        var found = ContractDetection.Find(Rows(), Today, NoDismissals, [("CLOUD BEISPIEL", "EUR", "expense", 9.99m)]);

        Assert.Equal([49.99m], found.Select(p => p.Amount));                                                                     // two sizes paid side by side are two plans: the one without a contract is still offered
        Assert.Empty(ContractDetection.Find(Rows(), Today, NoDismissals, [("CLOUD BEISPIEL", "EUR", "expense", 9.99m), ("CLOUD BEISPIEL", "EUR", "expense", 49.99m)]));
        Assert.Equal(2, ContractDetection.Find(Rows(), Today, NoDismissals, [("CLOUD BEISPIEL", "EUR", "income", 9.99m)]).Count);      // a contract of the other direction covers nothing
        Assert.Empty(ContractDetection.Find(Payments("Cloud Beispiel", 9.99m, D(2026, 8, 1), 30, 31, 30), Today, NoDismissals, [("CLOUD BEISPIEL", "EUR", "expense", 20m)]));      // the amount of the contract does not matter
    }

    [Fact]
    public void A_dismissed_provider_and_one_that_has_a_contract_are_not_proposed_and_other_currencies_do_not_mix()
    {
        var rows = Payments("Streaming Beispiel GmbH", 9.99m, D(2026, 8, 1), 30, 31, 30);

        Assert.Empty(Find(rows, [("STREAMING BEISPIEL", "EUR", 0m)]));
        Assert.Single(Find(rows, [("STREAMING BEISPIEL", "USD", 0m)]));              // "no" is per currency
        Assert.Empty(Find(rows, null, ("STREAMING BEISPIEL", "EUR")));
        Assert.Empty(Find(rows, null, ("STREAMINGBEISPIEL", "EUR")));                                              // the same provider by the looser rule
        Assert.Single(Find(rows, null, ("STREAMING BEISPIEL", "USD")));
        // three payments in EUR and three in USD of one provider are two groups of three, not six
        Assert.Equal(2, Find([.. Payments("Streaming Beispiel GmbH", 9.99m, D(2026, 9, 1), 30, 30), .. Payments("Streaming Beispiel", 9.99m, D(2026, 9, 1), 30, 30).Select(r => r with { Currency = "USD" })]).Count);
    }

    [Fact]
    public void Payments_older_than_450_days_are_not_looked_at_and_incoming_money_gives_an_income_proposal()
    {
        Assert.Empty(Find(Payments("Streaming Beispiel", 9.99m, Today.AddDays(-452 - 60), 30, 30)));
        // the first is older; the day 450 back is still inside
        Assert.Equal(16, Assert.Single(Find(Payments("Streaming Beispiel", 9.99m, Today.AddDays(-480), [.. Enumerable.Repeat(30, 16)]))).Payments);

        var salary = Payments("Arbeitgeber Beispiel AG", 2500m, D(2026, 8, 28), 31, 30).Select(r => r with { Amount = 2500m }).ToList();
        var income = Assert.Single(Find(salary));
        Assert.Equal(("income", "ARBEITGEBER BEISPIEL", 2500m), (income.Direction, income.ProviderKey, income.Amount));
    }

    [Fact]
    public void One_provider_with_two_plans_of_different_size_gives_a_proposal_for_each()
    {
        var small = Payments("Cloud Beispiel", 4.99m, D(2026, 7, 3), 30, 31, 30, 30);
        var large = Payments("Cloud Beispiel", 19.99m, D(2026, 7, 3), 30, 31, 30, 30);

        var found = Find([.. small, .. large]);

        Assert.Equal([4.99m, 19.99m], found.Select(p => p.Amount).Order());
        Assert.All(found, p => Assert.Equal(("monthly", 1, 5), (p.Cycle, p.Interval, p.Payments)));
    }

    [Fact]
    public void A_no_is_per_size_so_the_other_plan_of_the_provider_is_still_proposed()
    {
        var rows = new List<DetectionRow>([.. Payments("Cloud Beispiel", 4.99m, D(2026, 7, 3), 30, 31, 30, 30), .. Payments("Cloud Beispiel", 19.99m, D(2026, 7, 3), 30, 31, 30, 30)]);

        Assert.Equal(19.99m, Assert.Single(Find(rows, [("CLOUD BEISPIEL", "EUR", 4.99m)])).Amount);
        Assert.Equal(4.99m, Assert.Single(Find(rows, [("CLOUD BEISPIEL", "EUR", 19.99m)])).Amount);
        Assert.Empty(Find(rows, [("CLOUD BEISPIEL", "EUR", 0m)]));                                     // a row from before the size was kept says no to all of them

        // a price that moved a little (9.99 to 10.49) keeps the no; the other plan is still proposed
        var moved = new List<DetectionRow>([.. Payments("Cloud Beispiel", 10.49m, D(2026, 7, 3), 30, 31, 30, 30), .. Payments("Cloud Beispiel", 19.99m, D(2026, 7, 3), 30, 31, 30, 30)]);
        Assert.Equal(19.99m, Assert.Single(Find(moved, [("CLOUD BEISPIEL", "EUR", 9.99m)])).Amount);
    }

    [Fact]
    public void The_most_common_name_and_category_of_the_payments_are_the_proposals()
    {
        var category = Guid.NewGuid();
        var rows = Payments("Streaming Beispiel GmbH", 9.99m, D(2026, 8, 1), 30, 31, 30).Select((r, i) => i == 0 ? r with { Counterparty = "STREAMING BEISPIEL" } : r with { CategoryId = category }).ToList();

        var p = Assert.Single(Find(rows));

        Assert.Equal(("Streaming Beispiel GmbH", category), (p.Name, p.CategoryId));
    }

    // ---- the matcher

    private static ContractRef Ref(string provider, decimal amount, string direction = "expense", string currency = "EUR", DateOnly? ends = null, DateOnly? anchor = null, Guid? account = null) =>
        new(Guid.CreateVersion7(), Finance.Bookings.Counterparty.ProviderKey(provider), direction, currency, amount, ends, null, account, anchor ?? Today, "monthly", 1);

    [Fact]
    public void A_booking_of_the_same_provider_within_35_percent_belongs_to_the_contract()
    {
        var c = Ref("Streaming Beispiel", 10m);
        var index = new ContractIndex([c]);

        Assert.Equal(c.Id, index.Match("STREAMING BEISPIEL GMBH", -10m, "EUR", Today));
        Assert.Equal(c.Id, index.Match("Streaming Beispiel", -13.5m, "EUR", Today));
        Assert.Null(index.Match("Streaming Beispiel", -13.51m, "EUR", Today));
        Assert.Equal(c.Id, index.Match("Streaming Beispiel", -6.5m, "EUR", Today));
        Assert.Null(index.Match("Streaming Beispiel", -6.49m, "EUR", Today));
        Assert.Null(index.Match("Ein Anderer", -10m, "EUR", Today));
        Assert.Null(index.Match("Streaming Beispiel", 0m, "EUR", Today));
    }

    [Fact]
    public void Currency_direction_and_the_end_of_the_contract_decide_too()
    {
        var c = Ref("Streaming Beispiel", 10m, ends: D(2026, 10, 31));
        var index = new ContractIndex([c]);

        Assert.Null(index.Match("Streaming Beispiel", -10m, "USD", D(2026, 10, 1)));
        Assert.Null(index.Match("Streaming Beispiel", 10m, "EUR", D(2026, 10, 1)));                      // incoming money is not an expense contract's payment
        Assert.Equal(c.Id, index.Match("Streaming Beispiel", -10m, "EUR", D(2026, 10, 31)));              // the last day it can be due
        Assert.Null(index.Match("Streaming Beispiel", -10m, "EUR", D(2026, 11, 1)));
        Assert.Equal(c.Id, index.Match("Streaming Beispiel", -10m, "EUR", null));                         // no day: nothing to rule it out
        Assert.Equal(c.Id, new ContractIndex([Ref("Lohn Beispiel", 10m, "income") with { Id = c.Id }]).Match("Lohn Beispiel", 10m, "EUR", Today));
    }

    [Fact]
    public void Of_several_contracts_of_one_provider_the_exact_amount_wins_else_the_strictly_nearest_else_none()
    {
        var (line1, line2) = (Ref("Mobil Beispiel", 20m), Ref("Mobil Beispiel", 25m));
        var index = new ContractIndex([line1, line2]);

        Assert.Equal(line2.Id, index.Match("Mobil Beispiel", -25m, "EUR", Today));                       // equal to the cent
        Assert.Equal(line1.Id, index.Match("Mobil Beispiel", -21m, "EUR", Today));                       // the nearest
        Assert.Null(index.Match("Mobil Beispiel", -22.5m, "EUR", Today));                                // exactly in the middle: none
        Assert.Equal(line1.Id, index.Match("Mobil Beispiel", -22.5m, "EUR", Today, current: line1.Id));    // in the middle, but it is linked: a tie never unlinks
        Assert.Null(ContractIndex.Empty.Match("Mobil Beispiel", -20m, "EUR", Today));
    }

    [Fact]
    public void Contracts_of_the_same_amount_share_the_payments_and_a_tie_never_unlinks()
    {
        var (first, second) = (Ref("Mobil Beispiel", 20m), Ref("Mobil Beispiel", 20m));

        // nothing tells them apart: one each, month by month
        var index = new ContractIndex([first, second]);
        var (a, b) = (index.Match("Mobil Beispiel", -20m, "EUR", Today), index.Match("Mobil Beispiel", -20m, "EUR", Today));
        Assert.Equal(new[] { first.Id, second.Id }.Order(), new[] { a!.Value, b!.Value }.Order());
        var next = Today.AddMonths(1);
        Assert.NotEqual(index.Match("Mobil Beispiel", -20m, "EUR", next), index.Match("Mobil Beispiel", -20m, "EUR", next));

        // judged again, each keeps its own
        Assert.Equal(b, index.Match("Mobil Beispiel", -20m, "EUR", Today, current: b));
        Assert.Equal(a, index.Match("Mobil Beispiel", -20m, "EUR", Today, current: a));

        // one that has its payment of this month is passed over, also when it is only known from the statement
        var known = new ContractIndex([first with { Paid = [Today] }, second]);
        Assert.Equal(second.Id, known.Match("Mobil Beispiel", -20m, "EUR", Today));

        // the usual account first, then the nearer due day
        var (giro, card) = (Guid.NewGuid(), Guid.NewGuid());
        var byAccount = new ContractIndex([first with { AccountId = giro }, second with { AccountId = card }]);
        Assert.Equal(second.Id, byAccount.Match("Mobil Beispiel", -20m, "EUR", Today, card));
        Assert.Equal(first.Id, byAccount.Match("Mobil Beispiel", -20m, "EUR", Today, giro));
        var byDay = new ContractIndex([first with { Anchor = Today.AddDays(-15) }, second]);
        Assert.Equal(second.Id, byDay.Match("Mobil Beispiel", -20m, "EUR", Today));
        Assert.Equal(second.Id, byDay.Match("Mobil Beispiel", -20m, "EUR", Today));                       // a second one the same day does not go to the far one
    }

    [Fact]
    public void An_amount_that_is_not_nearly_exact_links_only_near_a_due_day()
    {
        var c = Ref("Laden Beispiel", 10m);                                       // due on the 30th of every month
        var index = new ContractIndex([c]);

        Assert.Equal(c.Id, index.Match("Laden Beispiel", -10m, "EUR", Today.AddDays(12)));          // the exact amount on any day
        Assert.Equal(c.Id, index.Match("Laden Beispiel", -10.49m, "EUR", Today.AddDays(12)));       // 4.9 %
        Assert.Null(index.Match("Laden Beispiel", -10.5m, "EUR", Today.AddDays(12)));               // 5 %: a purchase
        Assert.Equal(c.Id, index.Match("Laden Beispiel", -13m, "EUR", Today.AddDays(7)));           // a week from the due day: the price of the contract may have changed
        Assert.Null(index.Match("Laden Beispiel", -13m, "EUR", Today.AddDays(8)));
        Assert.Equal(c.Id, index.Match("Laden Beispiel", -7m, "EUR", Today.AddMonths(-3).AddDays(-7)));      // any due day, also a past one
        Assert.Null(index.Match("Laden Beispiel", -13m, "EUR", null));
    }

    // ---- expected against actual

    [Theory]
    [InlineData("weekly", 1, 2)]
    [InlineData("weekly", 2, 3)]
    [InlineData("weekly", 3, 7)]
    [InlineData("monthly", 1, 7)]
    [InlineData("yearly", 1, 7)]
    public void The_window_is_two_days_for_a_week_three_for_two_weeks_else_seven(string cycle, int interval, int window) => Assert.Equal(window, ContractSchedule.Window(cycle, interval));

    [Fact]
    public void A_booking_meets_the_nearest_occurrence_and_each_side_is_used_once()
    {
        var (near, far, other) = (new Payment(Guid.NewGuid(), D(2026, 12, 3)), new Payment(Guid.NewGuid(), D(2026, 12, 9)), new Payment(Guid.NewGuid(), D(2026, 12, 20)));
        DateOnly[] occurrences = [D(2026, 12, 1), D(2026, 12, 15)];

        var met = ContractSchedule.Meet(occurrences, [far, near, other], 7);

        Assert.Equal(near.Id, met[D(2026, 12, 1)]);                          // 2 days away; the one on the 9th would be 8 away from it
        Assert.Equal(other.Id, met[D(2026, 12, 15)]);                        // 5 days away, nearer than the 6 of the one on the 9th, which stays without an occurrence
        Assert.Equal(2, met.Count);
        Assert.DoesNotContain(far.Id, met.Values);
        Assert.Empty(ContractSchedule.Meet([D(2026, 12, 1)], [new Payment(Guid.NewGuid(), D(2026, 12, 9))], 7));
        Assert.Single(ContractSchedule.Meet([D(2026, 12, 1)], [new Payment(Guid.NewGuid(), D(2026, 12, 8))], 7));      // the window is inclusive
        Assert.Single(ContractSchedule.Meet([D(2026, 12, 1), D(2026, 12, 2)], [new Payment(Guid.NewGuid(), D(2026, 12, 1))], 7));   // one booking, one occurrence
    }

    [Fact]
    public void A_payment_that_is_missing_is_the_first_unmet_occurrence_past_its_window_and_after_the_contract_was_made()
    {
        var anchor = D(2026, 8, 15);
        var made = D(2026, 8, 1);
        var paid = new[] { new Payment(Guid.NewGuid(), D(2026, 8, 16)), new Payment(Guid.NewGuid(), D(2026, 9, 14)), new Payment(Guid.NewGuid(), D(2026, 10, 15)) };

        Assert.Equal(D(2026, 11, 15), ContractSchedule.Missing(anchor, "monthly", 1, null, made, paid, Today));       // 15 Nov has gone by 15 days: the window is 7
        Assert.Null(ContractSchedule.Missing(anchor, "monthly", 1, null, made, [.. paid, new Payment(Guid.NewGuid(), D(2026, 11, 17))], Today));
        Assert.Null(ContractSchedule.Missing(anchor, "monthly", 1, null, made, paid, D(2026, 11, 22)));                // 15 Nov is 7 days back: still within the window
        Assert.Equal(D(2026, 11, 15), ContractSchedule.Missing(anchor, "monthly", 1, null, made, paid, D(2026, 11, 23)));
        Assert.Null(ContractSchedule.Missing(anchor, "monthly", 1, D(2026, 10, 31), made, paid, Today));                // it ended on 31 October
        Assert.Null(ContractSchedule.Missing(anchor, "monthly", 1, null, Today, [], Today));                            // made today: nothing was expected before
    }

    [Fact]
    public void A_day_counts_as_missed_only_when_the_account_has_been_read_past_it()
    {
        var (anchor, made) = (D(2026, 9, 15), D(2026, 8, 1));
        var paid = new[] { new Payment(Guid.NewGuid(), D(2026, 9, 15)) };

        // read up to 21 October: the 15th of October is not yet the window behind it
        Assert.Null(ContractSchedule.Missing(anchor, "monthly", 1, null, made, paid, Today, readTo: D(2026, 10, 21)));
        Assert.Equal(D(2026, 10, 15), ContractSchedule.Missing(anchor, "monthly", 1, null, made, paid, Today, readTo: D(2026, 10, 22)));
        // nothing read since the last payment: nothing is missing, however long ago that is
        Assert.Null(ContractSchedule.Missing(anchor, "monthly", 1, null, made, paid, Today, readTo: D(2026, 9, 15)));
    }

    // ---- the term

    [Fact]
    public void The_deadline_is_the_next_end_of_a_term_minus_the_notice()
    {
        // a minimum term to 31 December 2026 with three months' notice: by 30 September; the page warns 60 days before
        Assert.Equal(D(2026, 9, 30), ContractTerm.NextCancelBy(D(2026, 12, 31), 3, "months", false, "monthly", 1, Today));
        Assert.Equal(D(2026, 12, 17), ContractTerm.NextCancelBy(D(2026, 12, 31), 2, "weeks", false, "monthly", 1, Today));
        Assert.Equal(D(2026, 12, 1), ContractTerm.NextCancelBy(D(2026, 12, 31), 30, "days", false, "monthly", 1, Today));
        // the term has ended: without renewal there is no deadline, with it the next cycle's end counts
        Assert.Null(ContractTerm.NextCancelBy(D(2026, 6, 30), 1, "months", false, "monthly", 1, Today));
        // with renewal each following cycle's end counts, and a deadline that has passed is not offered: the term of 30 November would have needed notice by 30 October
        Assert.Equal(D(2026, 11, 30), ContractTerm.NextCancelBy(D(2026, 6, 30), 1, "months", true, "monthly", 1, Today));      // the term of 30 December: notice by 30 November, today
        Assert.Equal(D(2026, 11, 30), ContractTerm.NextCancelBy(D(2025, 12, 31), 1, "months", true, "yearly", 1, Today));      // the year ends 31 December 2026
        Assert.Equal(D(2026, 12, 30), ContractTerm.NextCancelBy(D(2026, 6, 30), 1, "months", true, "monthly", 1, Today.AddDays(1)));       // a day later: the term of 30 January
    }

    [Fact]
    public void A_contract_that_renews_never_has_a_deadline_in_the_past_also_in_its_first_term()
    {
        // the first term ends on 31 December, its notice of three months ran out on 30 September: the next term that can be left is the one to 31 March
        Assert.Equal(D(2026, 12, 31), ContractTerm.NextCancelBy(D(2026, 12, 31), 3, "months", true, "quarterly", 1, Today));
        Assert.Equal(D(2027, 9, 30), ContractTerm.NextCancelBy(D(2026, 12, 31), 3, "months", true, "yearly", 1, Today));
        // without renewal the one deadline is shown as it is
        Assert.Equal(D(2026, 9, 30), ContractTerm.NextCancelBy(D(2026, 12, 31), 3, "months", false, "yearly", 1, Today));
    }

    [Fact]
    public void No_notice_no_term_or_a_confirmed_cancellation_means_no_deadline()
    {
        Assert.Null(ContractTerm.NextCancelBy(null, 3, "months", true, "monthly", 1, Today));
        Assert.Null(ContractTerm.NextCancelBy(D(2026, 12, 31), null, null, false, "monthly", 1, Today));
        Assert.Null(ContractTerm.NextCancelBy(D(2026, 12, 31), 3, "months", false, "monthly", 1, Today, "confirmed"));
        Assert.Equal(D(2026, 9, 30), ContractTerm.NextCancelBy(D(2026, 12, 31), 3, "months", false, "monthly", 1, Today, "sent"));
    }

    // ---- price changes

    [Fact]
    public void A_newest_payment_that_differs_by_five_percent_or_more_is_a_price_change()
    {
        var old = (Guid.NewGuid(), Today.AddDays(-60), -9.99m);
        var fresh = (Guid.NewGuid(), Today.AddDays(-2), -11.99m);

        var change = PriceChanges.Find(9.99m, [old, fresh], Today)!;

        Assert.Equal((11.99m, 20.02m, fresh.Item1, Today.AddDays(-2)), (change.NewAmount, change.Percent, change.EvidenceId, change.DetectedOn));
        Assert.Null(PriceChanges.Find(10m, [(Guid.NewGuid(), Today, -10.49m)], Today));                  // 4.9 %
        Assert.NotNull(PriceChanges.Find(10m, [(Guid.NewGuid(), Today, -10.5m)], Today));                // 5 %
        Assert.NotNull(PriceChanges.Find(10m, [(Guid.NewGuid(), Today, -9.5m)], Today));                 // a price that falls counts too
        Assert.Null(PriceChanges.Find(10m, [(Guid.NewGuid(), Today.AddDays(-181), -20m)], Today));       // outside the window
        Assert.Null(PriceChanges.Find(10m, [], Today));
        // a price the person set from a day: what was paid before says nothing about it
        Assert.Null(PriceChanges.Find(12m, [(Guid.NewGuid(), Today.AddDays(-5), -9.99m)], Today, Today.AddDays(-4)));
        Assert.NotNull(PriceChanges.Find(12m, [(Guid.NewGuid(), Today.AddDays(-4), -9.99m)], Today, Today.AddDays(-4)));
        // twice the same amount that is not the contract's is a change at any size
        var twice = PriceChanges.Find(10m, [(Guid.NewGuid(), Today.AddDays(-31), -10.2m), (Guid.NewGuid(), Today.AddDays(-1), -10.2m)], Today)!;
        Assert.Equal((10.2m, 2m), (twice.NewAmount, twice.Percent));
        // an amount that swings within what the payments before it were is no new price
        (Guid, DateOnly, decimal)[] swinging = [(Guid.NewGuid(), Today.AddDays(-91), -30m), (Guid.NewGuid(), Today.AddDays(-61), -40m), (Guid.NewGuid(), Today.AddDays(-31), -28m), (Guid.NewGuid(), Today.AddDays(-1), -35m)];
        Assert.Null(PriceChanges.Find(30m, swinging, Today));
        Assert.NotNull(PriceChanges.Find(30m, [.. swinging.Take(3), (Guid.NewGuid(), Today.AddDays(-1), -41m)], Today));
        // the newest decides: an old high payment does not
        Assert.Null(PriceChanges.Find(10m, [(Guid.NewGuid(), Today.AddDays(-30), -20m), (Guid.NewGuid(), Today.AddDays(-1), -10m)], Today));
    }
}
