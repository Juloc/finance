using Finance.Budgets;

namespace Finance.Tests;

/// <summary>
/// The pure parts of budgets (ARCHITECTURE 14.2): the cycles (FullWorth's <c>BudgetCycleCalculator</c> tests, ported, with the periods this app keeps), the carry-over in
/// all three modes and three starts, the percentage and its state, and the suggestion. Invented data only (SEC-06).
/// </summary>
public class BudgetTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static BudgetCycle Monthly => BudgetCycle.Resolve("monthly", null, null);

    // ---- the order on the page

    private static BudgetRow Row(string name, string state, decimal percent, bool active = true) =>
        new(Guid.CreateVersion7(), name, "100", "EUR", "monthly", null, null, null, null, "off", "start", null, active, new BudgetScope([], [], [], []),
            D(2026, 12, 1), D(2026, 12, 31), "0", "100", "0", "100", percent, state, 10, null, [], null);

    [Fact]
    public void Over_comes_first_then_nearly_then_the_most_used_and_paused_ones_last()
    {
        var rows = new[] { Row("Abos", "ok", 40), Row("Freizeit", "near", 81), Row("Ruht", "over", 200, active: false), Row("Bus", "ok", 78), Row("Essen", "over", 110), Row("Lebensmittel", "near", 85), Row("Mehr", "over", 130), Row("Alt", "ok", 40) };
        Assert.Equal(["Mehr", "Essen", "Lebensmittel", "Freizeit", "Bus", "Abos", "Alt", "Ruht"], BudgetOrder.ByUrgency(rows).Select(b => b.Name));
    }

    // ---- the cycles

    [Fact]
    public void A_calendar_month_spans_the_whole_month_also_in_a_leap_year()
    {
        Assert.Equal(new BudgetPeriod(D(2026, 8, 1), D(2026, 8, 31)), Monthly.Current(D(2026, 8, 25)));
        Assert.Equal(29, Monthly.Current(D(2024, 2, 10)).Days);
        Assert.Equal(28, Monthly.Current(D(2026, 2, 10)).Days);
        Assert.Equal(new BudgetPeriod(D(2026, 9, 1), D(2026, 9, 30)), Monthly.Next(D(2026, 8, 25)));
        Assert.Equal(new BudgetPeriod(D(2026, 7, 1), D(2026, 7, 31)), Monthly.Previous(D(2026, 8, 25)));
    }

    [Fact]
    public void A_quarter_and_a_year_are_calendar_periods()
    {
        var quarter = BudgetCycle.Resolve("quarterly", null, null);
        Assert.Equal(new BudgetPeriod(D(2026, 7, 1), D(2026, 9, 30)), quarter.Current(D(2026, 8, 25)));
        Assert.Equal(new BudgetPeriod(D(2026, 10, 1), D(2026, 12, 31)), quarter.Next(D(2026, 8, 25)));
        Assert.Equal(new BudgetPeriod(D(2026, 1, 1), D(2026, 3, 31)), quarter.Current(D(2026, 3, 31)));
        Assert.Equal(new BudgetPeriod(D(2026, 1, 1), D(2026, 12, 31)), BudgetCycle.Resolve("yearly", null, null).Current(D(2026, 8, 25)));
    }

    [Fact]
    public void A_pay_cycle_runs_from_the_pay_day_to_the_day_before_the_next()
    {
        var pay = BudgetCycle.Resolve("pay_cycle", D(2026, 1, 25), null);

        Assert.Equal(new BudgetPeriod(D(2026, 8, 25), D(2026, 9, 24)), pay.Current(D(2026, 8, 25)));
        Assert.Equal(D(2026, 8, 25), pay.Current(D(2026, 8, 26)).Start);
        Assert.Equal(new BudgetPeriod(D(2026, 7, 25), D(2026, 8, 24)), pay.Current(D(2026, 8, 24)));
        Assert.Equal(new BudgetPeriod(D(2025, 12, 25), D(2026, 1, 24)), pay.Current(D(2026, 1, 1)));       // back over the year's end
    }

    [Fact]
    public void A_pay_day_that_a_month_does_not_have_falls_on_its_last_day()
    {
        var pay = BudgetCycle.Resolve("pay_cycle", D(2026, 1, 31), null);

        Assert.Equal(new BudgetPeriod(D(2026, 1, 31), D(2026, 2, 27)), pay.Current(D(2026, 2, 15)));
        Assert.Equal(new BudgetPeriod(D(2026, 2, 28), D(2026, 3, 30)), pay.Current(D(2026, 2, 28)));
    }

    [Theory]
    [InlineData(2026, 1, 1, 2026, 1, 1, 2026, 1, 14)]       // on the anchor
    [InlineData(2026, 1, 14, 2026, 1, 1, 2026, 1, 14)]      // the last day of the first window
    [InlineData(2026, 1, 15, 2026, 1, 15, 2026, 1, 28)]     // the start of the second
    [InlineData(2025, 12, 31, 2025, 12, 18, 2025, 12, 31)]  // one day before the anchor: the window before
    [InlineData(2025, 12, 18, 2025, 12, 18, 2025, 12, 31)]  // its exact boundary
    [InlineData(2025, 12, 17, 2025, 12, 4, 2025, 12, 17)]   // two windows before
    public void A_custom_cycle_tiles_its_windows_forwards_and_backwards_from_the_anchor(int ry, int rm, int rd, int sy, int sm, int sd, int ey, int em, int ed)
    {
        var cycle = BudgetCycle.Resolve("custom", D(2026, 1, 1), 14);
        var period = cycle.Current(D(ry, rm, rd));

        Assert.Equal(new BudgetPeriod(D(sy, sm, sd), D(ey, em, ed)), period);
        Assert.Equal(14, period.Days);
    }

    [Fact]
    public void A_week_and_two_weeks_count_from_the_anchor_and_without_one_from_a_known_Monday()
    {
        Assert.Equal(new BudgetPeriod(D(2026, 11, 30), D(2026, 12, 6)), BudgetCycle.Resolve("weekly", null, null).Current(D(2026, 12, 2)));      // a Monday to a Sunday
        Assert.Equal(DayOfWeek.Monday, BudgetCycle.Resolve("weekly", null, null).Current(D(2026, 12, 2)).Start.DayOfWeek);
        Assert.Equal(new BudgetPeriod(D(2026, 12, 3), D(2026, 12, 9)), BudgetCycle.Resolve("weekly", D(2026, 12, 3), null).Current(D(2026, 12, 9)));
        Assert.Equal(14, BudgetCycle.Resolve("biweekly", null, null).Current(D(2026, 12, 2)).Days);
        // a custom period without its length is no custom period: the month stands in
        Assert.Equal(Monthly, BudgetCycle.Resolve("custom", null, null));
    }

    public static readonly TheoryData<string, DateOnly?, int?> All = new()
    {
        { "monthly", null, null }, { "quarterly", null, null }, { "yearly", null, null }, { "weekly", null, null }, { "biweekly", D(2026, 3, 3), null },
        { "pay_cycle", D(2026, 1, 25), null }, { "pay_cycle", D(2026, 1, 31), null }, { "custom", D(2026, 1, 1), 10 },
    };

    [Theory]
    [MemberData(nameof(All))]
    public void Periods_are_contiguous_and_contain_their_reference(string period, DateOnly? anchor, int? length)
    {
        var cycle = BudgetCycle.Resolve(period, anchor, length);
        foreach (var reference in new[] { D(2026, 8, 25), D(2026, 2, 28), D(2026, 12, 31), D(2026, 1, 1) })
        {
            var (current, next, previous) = (cycle.Current(reference), cycle.Next(reference), cycle.Previous(reference));
            Assert.True(current.Contains(reference));
            Assert.Equal(current.EndExclusive, next.Start);                 // no gap and no overlap
            Assert.Equal(current.Start, previous.EndExclusive);
        }
    }

    // ---- the carry-over

    [Fact]
    public void Off_carries_nothing_whatever_the_history()
    {
        Assert.Equal(0m, BudgetCarryOver.CarriedIn("off", 200m, [40m, 250m, 0m]));
        Assert.Throws<ArgumentNullException>(() => BudgetCarryOver.CarriedIn("full", 200m, null!));
    }

    [Fact]
    public void Full_rolls_the_leftover_forward_and_an_overspend_as_a_deficit_and_compounds()
    {
        Assert.Equal(0m, BudgetCarryOver.CarriedIn("full", 200m, []));
        Assert.Equal(50m, BudgetCarryOver.CarriedIn("full", 200m, [150m]));
        Assert.Equal(-60m, BudgetCarryOver.CarriedIn("full", 200m, [260m]));
        Assert.Equal(-50m, BudgetCarryOver.CarriedIn("full", 200m, [150m, 100m, 400m]));       // 50, then 150, then 350 - 400
        Assert.Equal(0m, BudgetCarryOver.CarriedIn("full", 200m, [200m, 200m]));
    }

    [Fact]
    public void Positive_never_lets_an_overspend_reduce_the_next_period()
    {
        Assert.Equal(0m, BudgetCarryOver.CarriedIn("positive", 200m, [260m]));
        Assert.Equal(50m, BudgetCarryOver.CarriedIn("positive", 200m, [150m]));
        Assert.Equal(150m, BudgetCarryOver.CarriedIn("positive", 200m, [260m, 50m]));          // the 60 over is forgotten, then 200 - 50 is left
        Assert.Equal(0m, BudgetCarryOver.CarriedIn("positive", 200m, [150m, 100m, 400m]));     // 50, 150, then 350 - 400 would be -50: kept at 0
    }

    [Fact]
    public void Negative_takes_an_overspend_off_and_never_collects_what_is_left()
    {
        Assert.Equal(-60m, BudgetCarryOver.CarriedIn("negative", 200m, [260m]));
        Assert.Equal(0m, BudgetCarryOver.CarriedIn("negative", 200m, [150m]));
        Assert.Equal(-10m, BudgetCarryOver.CarriedIn("negative", 200m, [260m, 150m]));         // 60 over, then 140 - 150
        Assert.Equal(0m, BudgetCarryOver.CarriedIn("negative", 200m, [260m, 100m]));           // 60 over, then 40 left: paid back, nothing collected
    }

    [Fact]
    public void A_cap_is_the_most_that_is_ever_collected_and_no_floor_of_an_overspend()
    {
        Assert.Equal(80m, BudgetCarryOver.CarriedIn("positive", 200m, [150m, 100m], 80m));     // 50, then 150 kept at 80
        Assert.Equal(30m, BudgetCarryOver.CarriedIn("positive", 200m, [0m, 250m], 80m));       // kept at 80 after the first, so 280 - 250 and not 400 - 250
        Assert.Equal(0m, BudgetCarryOver.CarriedIn("full", 200m, [100m], 0m));
        Assert.Equal(-100m, BudgetCarryOver.CarriedIn("full", 200m, [300m], 80m));
    }

    [Fact]
    public void The_rests_are_what_is_left_and_not_collected()
    {
        Assert.Equal([50m, 0m, 200m], BudgetCarryOver.Rests("off", 200m, [150m, 260m, 0m]));
        Assert.Equal([50m, 0m, 140m], BudgetCarryOver.Rests("negative", 200m, [150m, 260m, 0m]));   // the 60 over are paid back first
        Assert.Equal([0m, 0m, 0m], BudgetCarryOver.Rests("positive", 200m, [150m, 260m, 0m]));      // collected by the budget itself
    }

    [Fact]
    public void A_project_is_one_span_from_its_first_to_its_last_day()
    {
        var request = new BudgetRequest("Renovierung Beispiel", 2000m, "EUR", "project", null, null, D(2026, 3, 10), D(2026, 4, 20), "full", "first", null, true, null, null, null, null, 50m);
        var f = BudgetInput.Fields(request, D(2026, 3, 1), out var error)!;
        Assert.Null(error);
        Assert.Equal((D(2026, 3, 10), 42, "off", null), (f.AnchorOn, f.LengthDays, f.Carry, f.CarryCap));
        Assert.Equal(new BudgetPeriod(D(2026, 3, 10), D(2026, 4, 20)), BudgetCycle.Resolve(f.Period, f.AnchorOn, f.LengthDays).Current(D(2026, 4, 1)));
        Assert.Null(BudgetInput.Fields(request with { EndsOn = null }, D(2026, 3, 1), out error));
        Assert.Contains("endsOn", error!.Fields!.Keys);
    }

    private static readonly BudgetCycle Cycle = Monthly;
    private static readonly DateOnly Reference = D(2026, 8, 15);

    // a budget of 100 a month since 1 May with nothing spent: every closed period adds 100, so the figures can be counted
    private static decimal Carry(string start, DateOnly? from)
    {
        var current = Cycle.Current(Reference);
        var activeFrom = BudgetCarryOver.ActiveFrom(start, from, D(2026, 5, 1), D(2026, 6, 20), Cycle);
        return BudgetCarryOver.CarriedIn("full", 100m, [.. BudgetCarryOver.PriorPeriods(Cycle, activeFrom, current).Select(_ => 0m)]);
    }

    [Fact]
    public void The_three_starts_of_a_carry_count_from_the_budgets_start_from_this_period_or_from_a_date()
    {
        Assert.Equal(300m, Carry("first", null));                                          // May, June and July are closed
        Assert.Equal(100m, Carry("this_period", D(2026, 7, 10)));                          // the choice was saved in July: July is the first period that carries, and every later one does too (PW-2)
        Assert.Equal(0m, Carry("this_period", D(2026, 8, 3)));                             // saved in the current period: nothing is closed yet
        Assert.Equal(200m, Carry("this_period", null));                                    // saved before the day was stored: the period the budget was made in (June)
        Assert.Equal(100m, Carry("from_date", D(2026, 7, 1)));
        Assert.Equal(100m, Carry("from_date", D(2026, 7, 14)));                            // a date inside a period takes the whole period, never half
        Assert.Equal(300m, Carry("from_date", null));                                      // "from a date" without a date is no start: the budget's own
        // no start day of its own: the period the budget was made in (June), so July is the only closed one after it... and June itself
        Assert.Equal(D(2026, 6, 1), BudgetCarryOver.ActiveFrom("first", null, null, D(2026, 6, 20), Cycle));
    }

    [Fact]
    public void The_earlier_periods_are_every_closed_one_oldest_first_and_there_is_none_when_the_carry_starts_now()
    {
        var current = Cycle.Current(Reference);

        Assert.Equal([D(2026, 5, 1), D(2026, 6, 1), D(2026, 7, 1)], BudgetCarryOver.PriorPeriods(Cycle, D(2026, 5, 20), current).Select(p => p.Start));
        Assert.Empty(BudgetCarryOver.PriorPeriods(Cycle, D(2026, 8, 1), current));
        Assert.Empty(BudgetCarryOver.PriorPeriods(Cycle, D(2027, 1, 1), current));
        Assert.Equal(BudgetCarryOver.MaxPeriods, BudgetCarryOver.PriorPeriods(BudgetCycle.Resolve("custom", D(1900, 1, 1), 1), D(1900, 1, 1), current).Count);      // the guard
    }

    [Fact]
    public void Past_the_guard_the_newest_periods_are_kept_not_the_oldest()
    {
        var current = Cycle.Current(Reference);

        var periods = BudgetCarryOver.PriorPeriods(BudgetCycle.Resolve("custom", D(1900, 1, 1), 1), D(1900, 1, 1), current);

        Assert.Equal(D(2026, 7, 31), periods[^1].End);      // the one just before the current period: the carry that matters most
        Assert.Equal(BudgetCarryOver.MaxPeriods, periods.Count);
        Assert.Equal(periods.Select(p => p.Start).Order(), periods.Select(p => p.Start));      // still oldest first
    }

    [Fact]
    public void Running_totals_give_the_sum_of_any_range_of_days()
    {
        var totals = new DayTotals(new() { [D(2026, 1, 5)] = -10m, [D(2026, 1, 7)] = -5m, [D(2026, 2, 1)] = 3m });

        Assert.Equal(-15m, totals.Sum(D(2026, 1, 1), D(2026, 1, 31)));
        Assert.Equal(-10m, totals.Sum(D(2026, 1, 5), D(2026, 1, 6)));
        Assert.Equal(-5m, totals.Sum(D(2026, 1, 7), D(2026, 1, 7)));
        Assert.Equal(-12m, totals.Sum(D(2026, 1, 1), D(2026, 2, 1)));
        Assert.Equal(0m, totals.Sum(D(2026, 3, 1), D(2026, 3, 9)));
        Assert.Equal(0m, totals.Sum(D(2026, 1, 31), D(2026, 1, 1)));      // an empty range
    }

    [Theory]
    [InlineData(100, 0, 0)]
    [InlineData(100, 37.5, 37.5)]
    [InlineData(400, 150, 37.5)]
    [InlineData(100, 100, 100)]
    [InlineData(100, 120.456, 120.46)]
    [InlineData(0, 0, 0)]
    [InlineData(0, 5, 101)]
    [InlineData(-50, 0, 101)]
    [InlineData(-50, 10, 101)]
    public void The_percentage_is_of_the_effective_budget_and_never_a_division_by_nothing(decimal effective, decimal spent, decimal expected) =>
        Assert.Equal(expected, BudgetCarryOver.PercentUsed(effective, spent));

    [Theory]
    [InlineData(0, "ok")]
    [InlineData(79.99, "ok")]
    [InlineData(80, "near")]
    [InlineData(99.99, "near")]
    [InlineData(100, "over")]
    [InlineData(101, "over")]
    public void A_budget_is_near_from_80_percent_and_over_from_100(decimal percent, string state) => Assert.Equal(state, BudgetCarryOver.State(percent));

    // ---- the suggestion

    [Fact]
    public void The_proposal_rounds_up_and_weighs_newer_periods_more()
    {
        decimal[] spends = [70m, 75m, 80m, 95m, 100m, 110m];

        var proposal = BudgetSuggestion.Propose(spends, "weekly");

        Assert.True(proposal.Average > spends.Average());
        Assert.Equal(95.24m, proposal.Average);                // (70 + 2 × 75 + 3 × 80 + 4 × 95 + 5 × 100 + 6 × 110) / 21
        Assert.Equal(100m, proposal.Suggested);               // up to the next 5
        Assert.Equal(0m, proposal.Suggested % 5m);
        Assert.True(proposal.Suggested >= proposal.Average);
        Assert.Equal(6, proposal.PeriodsUsed);
    }

    [Fact]
    public void One_outlier_is_damped_to_twice_the_median_and_not_removed()
    {
        var steady = BudgetSuggestion.Propose([90m, 95m, 92m, 88m, 94m, 91m], "weekly");
        var spike = BudgetSuggestion.Propose([90m, 95m, 92m, 88m, 94m, 2000m], "weekly");

        Assert.Equal(1, spike.OutliersDamped);
        Assert.True(spike.Average < steady.Average * 3m);
        Assert.True(spike.Average > steady.Average);
        Assert.Equal(0, BudgetSuggestion.Propose([90m, 2000m], "weekly").OutliersDamped);      // two periods are too few to know what is normal
    }

    [Fact]
    public void Only_as_many_periods_as_the_period_allows_are_used_and_none_gives_zero()
    {
        Assert.Equal((12, 6, 6, 4, 3, 3), (BudgetSuggestion.HistoryWindow("weekly"), BudgetSuggestion.HistoryWindow("monthly"), BudgetSuggestion.HistoryWindow("pay_cycle"), BudgetSuggestion.HistoryWindow("quarterly"),
            BudgetSuggestion.HistoryWindow("yearly"), BudgetSuggestion.HistoryWindow("custom")));
        Assert.Equal(6, BudgetSuggestion.Propose([.. Enumerable.Repeat(100m, 20)], "monthly").PeriodsUsed);
        Assert.Equal(new BudgetProposal(0m, 0m, 0, 0), BudgetSuggestion.Propose([], "monthly"));
        Assert.Equal(100m, BudgetSuggestion.Propose([-100m, -100m], "monthly").Average);                      // a spend is read by its size
    }

    [Theory]
    [InlineData(92.18, 95)]
    [InlineData(11.4, 12)]
    [InlineData(241, 250)]
    [InlineData(1043, 1050)]
    [InlineData(19.99, 20)]
    [InlineData(20, 20)]
    [InlineData(100, 100)]
    [InlineData(101, 110)]
    [InlineData(2001, 2100)]
    [InlineData(10001, 10500)]
    [InlineData(0, 0)]
    [InlineData(-5, 0)]
    public void A_figure_is_rounded_up_to_a_number_a_person_would_write(decimal value, decimal expected) => Assert.Equal(expected, BudgetSuggestion.RoundUp(value));
}
