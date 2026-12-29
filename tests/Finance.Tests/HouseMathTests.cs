using Finance.Loans;
using Finance.Wealth;

namespace Finance.Tests;

/// <summary>The figures of a property by worked examples (ARCHITECTURE 15.13). Invented amounts only.</summary>
public class HouseMathTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly DateOnly Today = D("2026-03-15");

    private static HouseContract Contract(string name, bool income, int cycleMonths, string? first, params (string Day, decimal Amount)[] bookings) =>
        new(Guid.NewGuid(), name, income, cycleMonths, first is null ? null : D(first), [.. bookings.Select(b => new HouseBooking(D(b.Day), b.Amount, "EUR"))]);

    [Fact]
    public void The_window_is_the_last_twelve_full_months() => Assert.Equal((D("2025-03-01"), D("2026-02-28")), HouseMath.Window(Today));

    [Fact]
    public void With_half_of_a_flat_the_cost_the_gain_and_the_value_of_a_square_metre_count_as_they_should()
    {
        Assert.Equal(110_000m, HouseMath.CostOfBuying(200_000m, 20_000m, 50m, 2));
        // 260 000 less 220 000 paid: 40 000 of the whole, 20 000 of the half, 18.2 %
        Assert.Equal((20_000m, 18.2m, true), HouseMath.Gain(260_000m, 200_000m, 20_000m, 50m, 2));
        Assert.Equal((30_000m, 30m, false), HouseMath.Gain(260_000m, 200_000m, null, 50m, 2));
        Assert.Equal(2_600m, HouseMath.PerSquareMetre(260_000m, 100m, 2));
        Assert.Equal(75m, HouseMath.OwnPercent(130_000m, 32_500m));
        Assert.Equal(-10m, HouseMath.OwnPercent(100_000m, 110_000m));
        // nothing without what it needs
        Assert.Null(HouseMath.CostOfBuying(200_000m, null, 50m, 2));
        Assert.Null(HouseMath.Gain(null, 200_000m, null, 100m, 2));
        Assert.Null(HouseMath.Gain(1m, 0m, null, 100m, 2));
        Assert.Null(HouseMath.PerSquareMetre(260_000m, null, 2));
        Assert.Null(HouseMath.OwnPercent(0m, 1m));
    }

    [Fact]
    public void A_contract_counts_its_refunds_off_leaves_another_currency_out_and_a_young_one_averages_over_its_own_months()
    {
        var (from, to) = HouseMath.Window(Today);
        var refunded = HouseMath.Line(Contract("Strom", false, 1, "2024-01-01", ("2025-04-02", -100m), ("2025-05-02", -100m), ("2025-05-20", 30m), ("2026-03-02", -100m)), "EUR", from, to);
        Assert.Equal((170m, 12, (DateOnly?)null, false), (refunded.Amount, refunded.Months, refunded.Since, refunded.OtherCurrency));

        var young = HouseMath.Line(Contract("Neu", true, 1, "2025-12-03", ("2025-12-03", 500m), ("2026-01-03", 500m), ("2026-02-03", 500m)), "EUR", from, to);
        Assert.Equal((1500m, 3, D("2025-12-03"), 500m), (young.Amount, young.Months, young.Since, young.PerMonth));
        // one yearly payment two months ago covers twelve months, not two
        Assert.Equal(12, HouseMath.Line(Contract("Versicherung", false, 12, "2026-01-05", ("2026-01-05", -240m)), "EUR", from, to).Months);

        var foreign = HouseMath.Line(Contract("Dollar", false, 1, "2024-01-01") with { Bookings = [new(D("2025-06-01"), -10m, "USD"), new(D("2025-07-01"), -20m, "EUR")] }, "EUR", from, to);
        Assert.Equal((20m, true), (foreign.Amount, foreign.OtherCurrency));
        Assert.Null(HouseMath.Line(Contract("Nur Dollar", false, 1, "2024-01-01") with { Bookings = [new(D("2025-06-01"), -10m, "USD")] }, "EUR", from, to).Amount);

        Assert.Null(HouseMath.Line(Contract("Nie", false, 1, null), "EUR", from, to).Amount);
        Assert.Null(HouseMath.Line(Contract("Erst jetzt", false, 1, "2026-03-02", ("2026-03-02", -5m)), "EUR", from, to).Amount);
        Assert.Equal(0m, HouseMath.Line(Contract("Beendet", false, 1, "2020-01-01"), "EUR", from, to).Amount);
    }

    [Fact]
    public void The_interest_and_principal_of_two_loans_count_by_their_allocation_and_a_special_repayment_is_principal()
    {
        var (from, to) = HouseMath.Window(Today);
        var plan = new LoanPlan(6m, 1000m, "monthly", 1, D("2025-02-01"));
        // 100 000 at 6 % on 01.01.2025: the February payment has 500.00 of interest
        var split = new LoanSplit([new LoanFigure(D("2025-01-01"), 100_000m)], plan);
        var march = split.Of(D("2025-03-01"), 1000m)!;
        HousePayments Loan(decimal allocation, params (string Day, decimal Amount)[] paid) => new(Guid.NewGuid(), "Kredit", "EUR", allocation, Guid.NewGuid(), split, D("2025-02-01"), [.. paid.Select(x => new HouseBooking(D(x.Day), x.Amount, "EUR"))]);

        var whole = HouseMath.Interest(Loan(100m, ("2025-03-01", -1000m)), "EUR", from, to, 2)!;
        Assert.Equal((march.Interest, march.Principal), (whole.Line.Amount, whole.Principal));
        var half = HouseMath.Interest(Loan(50m, ("2025-03-01", -6000m)), "EUR", from, to, 2)!;   // 5 000 more than the rate: all of it principal
        Assert.Equal(Math.Round(march.Interest / 2, 2), half.Line.Amount);
        Assert.Equal(Math.Round((6000m - march.Interest) / 2, 2), half.Principal);
        Assert.Null(HouseMath.Interest(Loan(100m) with { ContractId = null }, "EUR", from, to, 2));
        Assert.Null(HouseMath.Interest(Loan(100m) with { Split = null }, "EUR", from, to, 2));
        Assert.Null(HouseMath.Interest(Loan(100m), "EUR", from, to, 2)!.Line.Amount);
        Assert.Equal(1, HouseMath.Interest(Loan(100m, ("2025-03-16", -1000m)) with { Split = new LoanSplit([], plan) }, "EUR", from, to, 2)!.Unsplit);
    }

    [Fact]
    public void A_year_without_a_known_value_or_debt_is_left_out_and_the_yields_need_a_whole_year()
    {
        var years = HouseMath.Years(D("2022-06-01"), Today, d => d.Year == 2023 ? null : 100_000m, d => d.Year == 2024 ? null : 40_000m);
        Assert.Equal([(2022, 60m), (2025, 60m)], years.Select(y => (y.Year, y.Percent)));
        Assert.Empty(HouseMath.Years(null, Today, _ => 1m, _ => 0m));
        Assert.Empty(HouseMath.Years(D("2026-01-01"), Today, _ => 1m, _ => 0m));

        var line = new HouseLine(Guid.NewGuid(), "x", 12_000m, 12, null, false);
        var costs = new[] { line with { Amount = 3_000m } };
        Assert.Equal((6m, 4.5m), HouseMath.Yields([line], costs, 200_000m));
        Assert.Equal((null, null), HouseMath.Yields([line with { Since = D("2026-01-01") }], costs, 200_000m));
        Assert.Equal((null, null), HouseMath.Yields([line], costs, null));
        Assert.Equal((6m, (decimal?)null), HouseMath.Yields([line], [], 200_000m));
    }

    [Fact]
    public void Before_its_beginning_a_loan_owed_nothing_and_before_the_first_figure_of_an_unknown_one_nobody_knows()
    {
        var figures = new[] { new LoanFigure(D("2024-05-01"), 50_000m) };
        var entered = new LoanTimeline(figures, null, 2, new(D("2023-01-01")));
        Assert.Equal(0m, HouseMath.DebtAt(entered, new(D("2023-01-01"), LoanBegan.Entered), D("2022-12-31")));
        Assert.Equal(50_000m, HouseMath.DebtAt(entered, new(D("2023-01-01"), LoanBegan.Entered), D("2023-12-31")));
        Assert.Null(HouseMath.DebtAt(new LoanTimeline(figures, null), new(null, null), D("2023-12-31")));
        Assert.Null(HouseMath.DebtAt(new LoanTimeline(figures, null, 2, new(D("2024-02-01"))), new(D("2024-02-01"), LoanBegan.Payment), D("2023-12-31")));
    }
}
