using Finance.Loans;

namespace Finance.Tests;

/// <summary>The split of a loan payment into interest and principal without a database (ARCHITECTURE 15.12): the plan at the booking's day, a figure that re-bases it, a payment before the first figure, a plan that cannot run. Invented loans only.</summary>
public class LoanSplitTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly LoanPlan Plan = new(5m, 299.71m, "monthly", 1, D("2026-02-01"));      // 10 000 at 5 % over 36 months
    private static LoanSplit Annuity() => new([new LoanFigure(D("2026-01-15"), 10_000m)], Plan);

    [Fact]
    public void An_annuity_payment_is_the_interest_of_its_period_and_the_rest_is_principal()
    {
        var first = Annuity().Of(D("2026-02-01"), -299.71m)!;
        Assert.Equal((41.67m, 258.04m), (first.Interest, first.Principal));              // 10 000 x 5 % / 12
        Assert.Equal(299.71m, first.Interest + first.Principal);
        var second = Annuity().Of(D("2026-03-03"), 299.71m)!;                           // booked two days late; the sign does not matter
        Assert.Equal(Math.Round((10_000m - 258.04m) * 5m / 100m / 12m, 2, MidpointRounding.AwayFromZero), second.Interest);
        Assert.Equal(299.71m, second.Interest + second.Principal);
    }

    [Fact]
    public void A_new_figure_re_bases_the_plan_from_its_day()
    {
        var loan = new LoanSplit([new LoanFigure(D("2026-01-15"), 10_000m), new LoanFigure(D("2026-03-10"), 8_000m)], Plan);
        var before = loan.Of(D("2026-03-01"), -299.71m)!;
        var after = loan.Of(D("2026-04-01"), -299.71m)!;
        Assert.Equal(Math.Round((10_000m - 258.04m) * 5m / 100m / 12m, 2, MidpointRounding.AwayFromZero), before.Interest);      // still the first plan
        Assert.Equal((33.33m, 266.38m), (after.Interest, after.Principal));                                                       // 8 000 x 5 % / 12 from the new figure
    }

    [Fact]
    public void A_payment_before_the_first_figure_or_far_from_any_plan_day_is_not_split()
    {
        Assert.Null(Annuity().Of(D("2026-01-01"), -299.71m));         // no debt known yet
        Assert.Null(Annuity().Of(D("2026-01-16"), -299.71m));         // more than half a period from the first payment day
        Assert.Null(Annuity().Of(D("2026-02-01"), 0m));
        Assert.Null(new LoanSplit([new LoanFigure(D("2026-01-15"), 10_000m)], null).Of(D("2026-02-01"), -299.71m));      // no plan
        Assert.Null(new LoanSplit([], Plan).Of(D("2026-02-01"), -299.71m));                                              // no figure
        Assert.Null(new LoanSplit([new LoanFigure(D("2026-01-15"), 10_000m)], Plan with { Payment = 10m }).Of(D("2026-02-01"), -10m));      // the payment does not cover the interest: the plan cannot run
    }

    [Fact]
    public void Interest_is_never_above_the_amount_and_principal_is_never_negative()
    {
        var small = Annuity().Of(D("2026-02-01"), -20m)!;
        Assert.Equal((20m, 0m), (small.Interest, small.Principal));
        var special = Annuity().Of(D("2026-02-01"), -1_000m)!;                          // a special repayment: the plan's interest, the rest principal
        Assert.Equal((41.67m, 958.33m), (special.Interest, special.Principal));
    }

    [Fact]
    public void A_zero_percent_loan_is_all_principal()
    {
        var loan = new LoanSplit([new LoanFigure(D("2026-01-15"), 1_200m)], new LoanPlan(0m, 100m, "monthly", 1, D("2026-02-01")));
        Assert.Equal((0m, 100m), (loan.Of(D("2026-02-01"), -100m)!.Interest, loan.Of(D("2026-02-01"), -100m)!.Principal));
    }
}
