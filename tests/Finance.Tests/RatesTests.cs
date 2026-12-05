using Finance.Rates;

namespace Finance.Tests;

/// <summary>
/// Rates and conversion (ARCHITECTURE 15.2), pure: the lookback and its stale label at their edges, a cross rate with its older fixing, the money rules (a missing rate is never 1:1 and never 0,
/// a derived figure is rounded once, an incomplete total is never an input of anything), the window planner and the reader of the provider's answer. The worked examples are the document's.
/// </summary>
public class RatesTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);

    /// <summary>The document's example: USD 1.0800 and GBP 0.8400 on Friday 2026-02-27, USD 1.1000 and GBP 0.8500 on Monday 2026-03-02.</summary>
    private static readonly RateBook Book = new(
    [
        (D("2026-02-27"), "USD", 1.08m), (D("2026-02-27"), "GBP", 0.84m), (D("2026-03-02"), "USD", 1.10m), (D("2026-03-02"), "GBP", 0.85m),
    ]);

    [Fact]
    public void A_weekend_takes_the_fixing_of_Friday_and_one_day_is_not_stale()
    {
        var c = Book.Convert(110m, "USD", "EUR", D("2026-02-28"));
        Assert.Equal(110m / 1.08m, c.Value!.Value.Amount);
        Assert.Equal("101.85", c.Value!.Value.Rounded.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var f = Assert.Single(c.Fixings);
        Assert.Equal((D("2026-02-27"), false), (f.Day, f.Stale));
    }

    [Fact]
    public void The_lookback_is_fourteen_days_and_stale_starts_after_four()
    {
        var book = new RateBook([(D("2026-03-01"), "USD", 1.1m)]);
        Assert.False(book.Fixing("USD", D("2026-03-05"))!.Stale);       // 4 days: not stale
        Assert.True(book.Fixing("USD", D("2026-03-06"))!.Stale);        // 5 days: stale
        Assert.NotNull(book.Fixing("USD", D("2026-03-15")));            // 14 days: still a fixing
        Assert.Null(book.Fixing("USD", D("2026-03-16")));               // 15 days: none
        Assert.Null(book.Fixing("USD", D("2026-02-28")));               // a rate of a later day is never used for an earlier one
    }

    [Fact]
    public void A_cross_rate_has_two_fixings_and_reports_the_older_day()
    {
        var c = Book.Convert(110m, "USD", "GBP", D("2026-03-02"));
        Assert.Equal(85m, c.Value!.Value.Amount);                       // exactly 85.00
        Assert.Equal(2, c.Fixings.Count);

        var late = Book.Convert(110m, "USD", "GBP", D("2026-03-07"));   // Saturday five days after the 2nd: stale
        Assert.True(late.Fixings.All(f => f.Stale && f.Day == D("2026-03-02")));
        var mixed = new RateBook([(D("2026-03-02"), "USD", 1.1m), (D("2026-03-04"), "GBP", 0.85m)]).Convert(110m, "USD", "GBP", D("2026-03-04"));
        Assert.Equal(D("2026-03-02"), mixed.OldestFixing);               // a total is only as current as its stalest input
    }

    [Fact]
    public void A_missing_rate_is_missing_never_one_to_one_and_never_zero()
    {
        var c = Book.Convert(110m, "USD", "EUR", D("2026-04-01"));      // no fixing within 14 days
        Assert.True(c.IsMissing);
        Assert.Null(c.Value);
        Assert.Equal("USD", c.MissingCurrency);
        // the other side missing is reported as that currency
        Assert.Equal("CHF", Book.Convert(5m, "USD", "CHF", D("2026-03-02")).MissingCurrency);
        // a currency with no rate at all
        Assert.Equal("JPY", RateBook.Empty.Convert(1m, "JPY", "EUR", D("2026-03-02")).MissingCurrency);
    }

    [Fact]
    public void The_same_currency_and_EUR_need_no_fixing_and_report_none()
    {
        var same = RateBook.Empty.Convert(12.34m, "USD", "USD", D("2026-03-02"));
        Assert.Equal(12.34m, same.Value!.Value.Amount);
        Assert.Empty(same.Fixings);
        var eur = Book.Convert(10m, "EUR", "USD", D("2026-03-02"));
        Assert.Equal(11m, eur.Value!.Value.Amount);
        Assert.Single(eur.Fixings);                                      // only the USD side: EUR invents no provenance
    }

    [Fact]
    public void A_sum_adds_unrounded_and_rounds_once()
    {
        // three parts of 0.005 each round up to 0.01 on their own (0.03 together) but are 0.015 together, which is 0.02
        var parts = Enumerable.Range(0, 3).Select(_ => new Derived(0.005m, "EUR")).ToList();
        Assert.Equal(0.03m, parts.Sum(p => p.Rounded));
        var sum = new Sum("EUR");
        foreach (var p in parts) sum.Add(new Conversion(p, null, []));
        Assert.Equal(0.02m, sum.Total().Rounded);
    }

    [Fact]
    public void An_incomplete_total_says_what_it_leaves_out_and_is_never_exact()
    {
        var sum = new Sum("EUR");
        sum.Add(Book.Convert(100m, "EUR", "EUR", D("2026-03-02")));
        sum.Add(Book.Convert(50m, "USD", "EUR", D("2026-03-02")));
        sum.Add(Book.Convert(30m, "JPY", "EUR", D("2026-03-02")));
        sum.Add(Book.Convert(40m, "JPY", "EUR", D("2026-03-02")));
        var total = sum.Total();
        Assert.False(total.Complete);
        Assert.Equal(2, total.Missing["JPY"]);
        Assert.Null(total.Exact);                                        // never the input of a change or a percentage
        Assert.Equal(100m + 50m / 1.1m, total.Amount);                   // the part that could be converted, with the words
        Assert.Null(sum.Point());                                        // a series makes a gap of it, never a smaller total
    }

    [Fact]
    public void A_complete_total_is_exact_and_names_the_fixings_it_used()
    {
        var sum = new Sum("GBP");
        sum.Add(Book.Convert(110m, "USD", "GBP", D("2026-03-02")));
        var total = sum.Total();
        Assert.Equal(85m, total.Exact);
        Assert.Equal(2, total.Fixings.Count);
        Assert.Equal(D("2026-03-02"), total.OldestFixing);
        Assert.NotNull(sum.Point());
        var dto = TotalDto.From(total);
        Assert.Equal("85.00", dto.Amount);
        Assert.Equal("1.1", dto.Fixings.Single(f => f.Currency == "USD").Rate);
    }

    [Fact]
    public void A_converted_amount_is_not_money_and_money_still_refuses_more_digits()
    {
        var c = Book.Convert(110m, "USD", "EUR", D("2026-02-28")).Value!.Value;
        Assert.True(decimal.Round(c.Amount, 2) != c.Amount);             // many digits: derived
        Assert.False(Money.Of(c.Amount, "EUR").Ok);                       // Money refuses it: the conversion cannot be stored as an amount
        Assert.True(Money.Of(c.Rounded, "EUR").Ok);
    }

    // ---- the window planner

    [Fact]
    public void The_first_fill_starts_at_today_and_walks_back_one_window_at_a_time()
    {
        var today = D("2026-11-30");
        var need = RateWindows.NeedFrom(today, null);
        Assert.Equal(today.AddDays(-400), need);
        var first = RateWindows.Backfill(null, need, today)!.Value;
        Assert.Equal((today.AddDays(-89), today), first);
        var second = RateWindows.Backfill(first.From, need, today)!.Value;
        Assert.Equal(first.From, second.To);                              // ends at the earliest stored day: never a hole in the middle
        Assert.Equal(first.From.AddDays(-89), second.From);
    }

    [Fact]
    public void The_slack_of_seven_days_ends_the_fill_and_the_need_never_goes_below_the_first_fixing()
    {
        var today = D("2026-11-30");
        var need = RateWindows.NeedFrom(today, null);
        Assert.Null(RateWindows.Backfill(need.AddDays(7), need, today));  // the window began on a weekend: no tick asks again
        Assert.NotNull(RateWindows.Backfill(need.AddDays(8), need, today));
        Assert.Equal(RateWindows.Floor, RateWindows.NeedFrom(today, D("1990-01-01")));
        Assert.Equal(D("2015-06-01"), RateWindows.NeedFrom(today, D("2015-06-01")));
        Assert.Equal(today.AddDays(-400), RateWindows.NeedFrom(today, D("2026-10-01")));   // a recent first booking does not shorten the 400 days
        var last = RateWindows.Backfill(need.AddDays(20), need, today)!.Value;
        Assert.Equal(need, last.From);                                     // the last window stops at the need, not 90 days further
    }

    [Fact]
    public void The_daily_part_overlaps_fourteen_days()
    {
        Assert.Equal((D("2026-11-16"), D("2026-11-30")), RateWindows.Daily(D("2026-11-30"), D("2026-11-30")));
    }

    // ---- the provider's answer

    [Fact]
    public void The_answer_is_read_for_its_days_and_currencies_only()
    {
        var body = """{"amount":1.0,"base":"EUR","rates":{"2026-03-02":{"USD":1.1,"GBP":0.85,"EUR":1,"usd":2,"XX":3,"JPY":0,"CHF":-1,"SEK":"x"},"2026-03-03":{"USD":1.2},"2027-01-01":{"USD":9},"nonsense":{"USD":1}}}"""u8.ToArray();
        var (rows, dropped) = RateFetcher.Parse(body, D("2026-03-01"), D("2026-03-31"));
        Assert.Equal(["2026-03-02 GBP 0.85", "2026-03-02 USD 1.1", "2026-03-03 USD 1.2"], rows.OrderBy(r => r.Day).ThenBy(r => r.Currency).Select(r => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{r.Day:yyyy-MM-dd} {r.Currency} {r.Rate}")));
        Assert.Equal(8, dropped);        // EUR, usd, XX, JPY 0, CHF -1, SEK text, the day outside, the day that is no date
    }

    [Fact]
    public void An_answer_of_another_shape_is_unreadable()
    {
        foreach (var bad in new[] { "", "[]", "{}", """{"rates":[]}""", "not json" })
            Assert.Equal("rates.unreadable", Assert.Throws<RateException>(() => RateFetcher.Parse(System.Text.Encoding.UTF8.GetBytes(bad), D("2026-03-01"), D("2026-03-31"))).Code);
    }

    [Fact]
    public void The_address_of_the_provider_is_https_on_its_own_port_and_a_name_in_production()
    {
        Assert.Equal("", RateSettings.NormalizeBase("", false));
        Assert.Equal("https://rates.example.com/v1", RateSettings.NormalizeBase("https://rates.example.com/v1/", false));
        foreach (var bad in new[] { "http://rates.example.com", "https://rates.example.com:8443", "https://user@rates.example.com", "https://203.0.113.5", "https://rates.example.com/v1?x=1", "ftp://rates.example.com", "nonsense" })
            Assert.Null(RateSettings.NormalizeBase(bad, false));
        Assert.Equal("http://fake-rates:8090/v1", RateSettings.NormalizeBase("http://fake-rates:8090/v1", true));   // development only
    }
}
