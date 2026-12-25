using Finance.Loans;

namespace Finance.Tests;

/// <summary>The debt before the first figure of a loan (pure): the plan run backwards, to the cent of <see cref="Amortization"/>, from the beginning on. All figures are invented (SEC-06).</summary>
public class LoanPastTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);

    private static LoanPlan Plan(decimal rate = 3.7m, decimal payment = 1234.56m, string first = "2026-01-31") => new(rate, payment, "monthly", 1, D(first));

    private static LoanTimeline Line(LoanPlan? plan, LoanStart start, params (string Day, decimal Amount)[] figures) =>
        new(figures.Select(f => new LoanFigure(D(f.Day), f.Amount)), plan, 2, start);

    [Fact]
    public void Backwards_and_forwards_agree_to_the_cent_with_the_schedule()
    {
        var plan = Plan();
        var rows = Amortization.Build(200_000m, D("2025-12-31"), plan).Value.Rows;
        var last = rows[29];      // the figure is stated after thirty payments
        var back = Line(plan, new(D("2025-12-31")), (last.Day.ToString("yyyy-MM-dd"), last.Remaining));
        Assert.Equal(200_000m, back.At(D("2025-12-31"))!.Value.Amount);
        foreach (var row in rows.Take(29))
        {
            Assert.Equal((row.Remaining, true), back.At(row.Day));
            Assert.Equal(row.Remaining, back.At(row.Day.AddDays(1))!.Value.Amount);
        }
        Assert.Null(back.At(D("2025-12-30")));
    }

    [Fact]
    public void Without_interest_each_payment_goes_back_in_whole()
    {
        var back = Line(Plan(0m, 100m, "2026-01-01"), new(D("2025-12-15")), ("2026-03-01", 700m));
        Assert.Equal((1000m, true), back.At(D("2025-12-20")));      // before the first payment: the amount at the beginning, level
        Assert.Equal(900m, back.At(D("2026-01-01"))!.Value.Amount);
        Assert.Equal(800m, back.At(D("2026-02-28"))!.Value.Amount);
        Assert.Equal(700m, back.At(D("2026-03-01"))!.Value.Amount);
    }

    [Fact]
    public void The_original_amount_is_never_passed()
    {
        var back = Line(Plan(0m, 100m, "2026-01-01"), new(D("2025-12-15"), 850m), ("2026-03-01", 700m));
        Assert.Equal(850m, back.At(D("2026-01-15"))!.Value.Amount);
        Assert.Equal(850m, back.At(D("2025-12-15"))!.Value.Amount);
        Assert.Equal(800m, back.At(D("2026-02-15"))!.Value.Amount);
        Assert.Equal(500m, Line(null, new(null, 500m), ("2026-03-01", 700m)).At(D("2026-01-01"))!.Value.Amount);
    }

    [Fact]
    public void A_payment_below_the_interest_and_an_overdraft_stay_level()
    {
        foreach (var plan in new[] { Plan(12m, 50m, "2026-01-01"), null })      // 1 % of 10 000 is more than 50; an overdraft has no plan
        {
            var back = Line(plan, new(D("2025-11-01")), ("2026-05-10", 10_000m));
            Assert.Equal((10_000m, true), back.At(D("2025-11-01")));
            Assert.Equal(10_000m, back.At(D("2026-04-01"))!.Value.Amount);
            Assert.Null(back.At(D("2025-10-31")));
        }
    }

    [Fact]
    public void A_special_repayment_after_the_first_figure_changes_nothing_before_it()
    {
        var plan = Plan(0m, 100m, "2026-01-01");
        var alone = Line(plan, new(D("2026-01-01")), ("2026-03-01", 700m));
        var repaid = Line(plan, new(D("2026-01-01")), ("2026-03-01", 700m), ("2026-04-15", 200m));
        Assert.Equal(alone.At(D("2026-02-01")), repaid.At(D("2026-02-01")));
        Assert.Equal(200m, repaid.At(D("2026-04-20"))!.Value.Amount);
    }

    [Fact]
    public void Without_a_known_beginning_the_first_figure_counts_for_all_the_time_before_and_without_a_start_there_is_none()
    {
        Assert.Equal((700m, true), Line(null, new(null), ("2026-03-01", 700m)).At(D("2001-01-01")));
        Assert.Null(new LoanTimeline([new(D("2026-03-01"), 700m)], null).At(D("2026-02-28")));
    }

    [Theory]
    [InlineData("2026-05-02", null, null, "2026-06-01", "2026-05-02", LoanBegan.Entered)]      // what is entered wins
    [InlineData(null, "2026-05-02", "2026-12-01", "2026-06-01", "2026-05-02", LoanBegan.Asset)]
    [InlineData(null, "2026-07-01", "2026-12-01", "2026-06-01", "2026-06-01", LoanBegan.Payment)]      // bought after the first payment
    [InlineData(null, "2026-05-20", "2026-05-02", "2026-06-01", "2026-05-02", LoanBegan.Figure)]      // bought after the first figure
    [InlineData(null, null, "2026-05-02", "2026-06-01", "2026-05-02", LoanBegan.Figure)]
    [InlineData(null, null, "2026-12-01", "2026-06-01", "2026-06-01", LoanBegan.Payment)]
    [InlineData(null, "2026-05-02", "2026-12-01", null, "2026-05-02", LoanBegan.Asset)]
    [InlineData(null, null, "2026-12-01", null, null, null)]
    public void The_beginning_is_the_first_that_applies(string? entered, string? bought, string? figure, string? payment, string? day, string? from)
    {
        DateOnly? Read(string? s) => s is null ? null : D(s);
        Assert.Equal(new LoanBegan(Read(day), from), LoanBegan.Of(Read(entered), bought is null ? [] : [D(bought)], Read(figure), Read(payment)));
    }
}
