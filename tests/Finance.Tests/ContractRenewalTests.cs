using Finance.Contracts;

namespace Finance.Tests;

/// <summary>"Verlängert sich um … Monate" (ARCHITECTURE 14.2): a term that renews for another length than the payment rhythm. Invented data only (SEC-06).</summary>
public class ContractRenewalTests
{
    private static DateOnly D(string day) => DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    // paid monthly, renews by the year: the first term, then the year after it
    [InlineData(12, "2026-01-15", "2026-02-28")]
    [InlineData(12, "2026-05-01", "2027-02-28")]
    // none set: month after month, as before
    [InlineData(null, "2026-01-15", "2026-02-28")]
    [InlineData(null, "2026-05-01", "2026-05-30")]
    public void The_deadline_counts_the_terms_after_the_first_in_the_months_set(int? renew, string today, string by) =>
        Assert.Equal(D(by), ContractTerm.NextCancelBy(D("2026-03-31"), 1, "months", true, "monthly", 1, D(today), renewMonths: renew));

    [Theory]
    // the notice went out long ago: it counts from that day
    [InlineData(12, "2025-08-01", "2026-03-31")]
    [InlineData(12, "2026-03-15", "2027-03-31")]
    [InlineData(null, "2025-08-01", "2025-09-30")]
    public void The_last_day_is_the_end_of_the_term_that_could_still_be_left(int? renew, string sent, string end) =>
        Assert.Equal(D(end), ContractTerm.SuggestedEnd(D("2025-03-31"), 1, "months", true, "monthly", 1, D("2025-01-01"), D(sent), D("2026-06-15"), renew));

    [Fact]
    public void The_term_after_the_next_end_is_as_long_as_the_renewal()
    {
        Assert.Equal(D("2028-03-31"), ContractFigures.NextEnd(D("2027-03-31"), true, "monthly", 1, 12));
        Assert.Equal(D("2027-04-30"), ContractFigures.NextEnd(D("2027-03-31"), true, "monthly", 1));
        Assert.Null(ContractFigures.NextEnd(D("2027-03-31"), false, "monthly", 1, 12));
    }
}
