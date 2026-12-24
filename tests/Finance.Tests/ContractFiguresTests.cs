using Finance.Contracts;

namespace Finance.Tests;

/// <summary>The figures the pages of Verträge draw, worked out from rows already read. Invented figures.</summary>
public class ContractFiguresTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);

    [Fact]
    public void Equal_payments_that_follow_each_other_are_one_price_step()
    {
        var steps = ContractFigures.Steps([(D("2026-03-28"), -29.90m), (D("2026-01-28"), -24.90m), (D("2026-02-28"), -24.90m), (D("2026-04-28"), -29.90m)]);
        Assert.Equal([new PriceStep(24.90m, D("2026-01-28"), D("2026-02-28")), new PriceStep(29.90m, D("2026-03-28"), D("2026-04-28"))], steps);
        Assert.Empty(ContractFigures.Steps([]));
        Assert.Equal(3, ContractFigures.Steps([(D("2026-01-01"), -10m), (D("2026-02-01"), -12m), (D("2026-03-01"), -10m)]).Count);      // back to the old price is a new step
    }

    [Fact]
    public void The_shares_of_the_categories_add_to_the_main_category_and_leave_out_what_is_no_fixed_cost()
    {
        var (living, rent, fun) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var categories = new Dictionary<Guid, ContractCategory> { [living] = new("Wohnen", null, 1, null), [rent] = new("Miete", living, 1, null), [fun] = new("Freizeit", null, 2, null) };
        var shares = ContractFigures.Shares(
            [Row("12", "monthly", rent), Row("120", "yearly", living), Row("30", "monthly", fun), Row("99", "monthly", fun, ended: true), Row("99", "monthly", fun, fix: false), Row("99", "monthly", fun, direction: "income"), Row("99", "monthly", fun) with { StoppedSince = D("2026-03-01") }], categories);
        Assert.Equal([new CategoryShare(fun, "EUR", 30m), new CategoryShare(living, "EUR", 22m)], shares);
    }

    [Fact]
    public void A_contract_that_renews_runs_one_more_cycle_than_the_end_that_can_still_be_reached()
    {
        Assert.Equal(D("2027-03-31"), ContractFigures.NextEnd(D("2026-03-31"), true, "yearly", 1));
        Assert.Equal(D("2026-04-30"), ContractFigures.NextEnd(D("2026-03-31"), true, "monthly", 1));
        Assert.Null(ContractFigures.NextEnd(D("2026-03-31"), false, "yearly", 1));
    }

    private static ContractRow Row(string amount, string cycle, Guid category, bool ended = false, bool fix = true, string direction = "expense") =>
        new(Guid.NewGuid(), direction, "Test", amount, "EUR", cycle, 1, D("2026-01-01"), null, null, category, true, fix, false, null, null, null, false, "none", null, null, "", "", "", null, "0", "0", null, null, 0, null, null, ended, "");
}
