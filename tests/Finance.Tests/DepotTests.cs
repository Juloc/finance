using System.Text;
using Finance.Depot;
using Finance.Rates;

namespace Finance.Tests;

/// <summary>
/// The pure parts of the depot (ARCHITECTURE 15.4): the ISIN, a position from the ledger and the bank's snapshots, the oversell rule, the average cost with an unknown buy, the price that counts for a day,
/// the quote currency, the two returns, the booking matcher and the reader of the price source. All ISINs are invented with a valid check digit (SEC-06).
/// </summary>
public class DepotTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly Guid Fund = Guid.Parse("00000000-0000-0000-0000-0000000000a1"), Other = Guid.Parse("00000000-0000-0000-0000-0000000000a2"), Account = Guid.NewGuid();
    private static int _n;

    private static Trade T(string type, string day, decimal? quantity, decimal? price = null, decimal? amount = null, decimal fees = 0m, Guid? security = null, decimal? costPrice = null, string currency = "EUR") =>
        new(Guid.NewGuid(), Account, security ?? Fund, type, D(day), quantity, price, amount, fees, 0m, currency, costPrice, "manual", null, "", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(_n++));

    private static Snapshot Snap(string day, decimal quantity, Guid? security = null) => new(Guid.NewGuid(), Account, D(day), [new SnapPosition(security ?? Fund, quantity, null, null, null, null, null, null, null)]);

    // ---- the ISIN

    [Fact]
    public void An_isin_is_checked_by_its_shape_and_its_check_digit()
    {
        Assert.True(Isin.IsValid("XS0000000017"));
        Assert.True(Isin.IsValid("DE000EXMPL09"));
        Assert.False(Isin.IsValid("XS0000000018"));                         // a wrong check digit
        Assert.False(Isin.IsValid("xs0000000017"));
        Assert.False(Isin.IsValid("XS000000001"));
        Assert.True(Isin.HasShape("DE000EXMPL01"));                         // a bank's report is trusted with the shape
        Assert.True(Isin.IsWkn("ABC123"));
        Assert.False(Isin.IsWkn("ABC12"));
    }

    // ---- positions

    [Fact]
    public void Without_a_snapshot_a_position_is_the_replay_of_the_ledger_and_a_split_multiplies()
    {
        var trades = new[] { T("buy", "2026-01-10", 10m), T("buy", "2026-02-10", 5m), T("split", "2026-03-01", 2m), T("sell", "2026-04-01", 6m) };
        Assert.Equal(0m, DepotPositions.QuantityAt(Fund, D("2026-01-09"), trades, []));
        Assert.Equal(10m, DepotPositions.QuantityAt(Fund, D("2026-01-10"), trades, []));
        Assert.Equal(15m, DepotPositions.QuantityAt(Fund, D("2026-02-28"), trades, []));
        Assert.Equal(30m, DepotPositions.QuantityAt(Fund, D("2026-03-01"), trades, []));
        Assert.Equal(24m, DepotPositions.QuantityAt(Fund, D("2026-12-31"), trades, []));
        Assert.Equal(new PositionAt(24m, 0m, false), DepotPositions.At(Fund, D("2026-12-31"), trades, []));
    }

    [Fact]
    public void The_walk_back_adds_sales_and_subtracts_buys_and_the_walk_forward_does_the_reverse()
    {
        var trades = new[] { T("buy", "2026-02-01", 5m), T("sell", "2026-02-20", 3m), T("buy", "2026-03-10", 4m) };
        var snapshots = new[] { Snap("2026-03-01", 20m) };
        Assert.Equal(23m, DepotPositions.QuantityAt(Fund, D("2026-02-19"), trades, snapshots));        // 20 + the sale of 3 that happened after that day
        Assert.Equal(18m, DepotPositions.QuantityAt(Fund, D("2026-01-31"), trades, snapshots));        // 23 − the buy of 5
        Assert.Equal(24m, DepotPositions.QuantityAt(Fund, D("2026-03-10"), trades, snapshots));        // forward from the newest snapshot: + 4
        Assert.Equal(24m, DepotPositions.QuantityAt(Fund, D("2026-06-01"), trades, snapshots));
    }

    [Fact]
    public void The_part_the_ledger_does_not_explain_is_shown_and_a_ledger_that_explains_more_than_the_bank_ever_showed_is_named()
    {
        var snapshots = new[] { Snap("2026-03-01", 20m) };
        var partly = DepotPositions.At(Fund, D("2026-03-01"), [T("buy", "2026-02-01", 8m)], snapshots);
        Assert.Equal((20m, 12m, false), (partly.Quantity!.Value, partly.Unexplained, partly.Overexplained));       // "Bestand ohne Kaufbeleg: 12 Stück"
        var over = DepotPositions.At(Fund, D("2026-03-01"), [T("buy", "2026-02-01", 30m)], snapshots);
        Assert.True(over.Overexplained);
        Assert.Equal(0m, over.Unexplained);
        // a bank that held nothing of it: the whole buy before the first snapshot is over-explained
        var none = DepotPositions.At(Other, D("2026-03-01"), [T("buy", "2026-02-01", 1m, security: Other)], snapshots);
        Assert.True(none.Overexplained);
    }

    [Fact]
    public void A_walk_that_goes_below_zero_is_unknown_never_negative()
    {
        Assert.Null(DepotPositions.QuantityAt(Fund, D("2026-02-01"), [T("sell", "2026-01-15", 1m)], []));
        // the snapshot says 2 and the ledger sold 5 after it: back in time that would have been −3 before the sale
        Assert.Null(DepotPositions.QuantityAt(Fund, D("2026-01-01"), [T("buy", "2026-02-01", 5m)], [Snap("2026-03-01", 2m)]));
    }

    [Fact]
    public void A_trade_that_would_take_a_position_below_zero_on_any_day_is_an_oversell_and_a_banks_holding_may_be_sold()
    {
        Assert.Equal((Fund, D("2026-02-01")), DepotLedger.Oversell([T("buy", "2026-01-01", 5m), T("sell", "2026-02-01", 6m)], []));
        Assert.Null(DepotLedger.Oversell([T("buy", "2026-01-01", 5m), T("sell", "2026-02-01", 5m)], []));
        // the same day: a buy and a sale of the same pieces are fine in order
        Assert.Null(DepotLedger.Oversell([T("buy", "2026-01-01", 5m), T("sell", "2026-01-01", 5m)], []));
        // the bank showed 10 on 03-01 that the ledger never explained: a sale before that day is inside what the bank showed
        Assert.Null(DepotLedger.Oversell([T("sell", "2026-02-15", 8m)], [Snap("2026-03-01", 10m)]));
        Assert.NotNull(DepotLedger.Oversell([T("sell", "2026-03-05", 11m)], [Snap("2026-03-01", 10m)]));      // after the snapshot the bank's figure is the limit
    }

    // ---- the average cost

    /// <summary>The average cost in EUR with every trade in EUR (nothing to convert).</summary>
    private static decimal? Avg(DateOnly day, IReadOnlyList<Trade> trades) => DepotLedger.AverageCost(Fund, day, trades, (amount, from, _) => new(new Derived(amount, from), null, [])).PerPiece;

    [Fact]
    public void The_average_cost_is_a_moving_average_with_fees_and_is_unknown_after_a_buy_without_a_price()
    {
        var day = D("2026-12-31");
        Assert.Equal(11m, Avg(day, [T("buy", "2026-01-01", 10m, amount: 100m, fees: 10m)]));                    // (100 + 10) / 10
        var two = new[] { T("buy", "2026-01-01", 10m, amount: 100m), T("buy", "2026-02-01", 10m, price: 20m), T("sell", "2026-03-01", 5m) };
        Assert.Equal(15m, Avg(day, two));                                                                      // (100 + 200) / 20; a sale keeps the average
        Assert.Equal(5m, Avg(day, [T("buy", "2026-01-01", 10m, amount: 100m), T("split", "2026-02-01", 2m), T("buy", "2026-03-01", 10m, amount: 50m)]));   // 150 / 30
        // a buy with neither price nor value: unknown, never 0 and never the price
        Assert.Null(Avg(day, [T("buy", "2026-01-01", 10m, amount: 100m), T("buy", "2026-02-01", 10m)]));
        // ... until the position is closed and a new one starts
        Assert.Equal(5m, Avg(day, [T("buy", "2026-01-01", 10m), T("sell", "2026-02-01", 10m), T("buy", "2026-03-01", 10m, amount: 50m)]));
        Assert.Null(Avg(day, [T("buy", "2026-01-01", 1m, amount: 1m), T("sell", "2026-02-01", 1m)]));        // nothing held: no cost
    }

    // ---- prices

    private static PriceRow P(string day, string source, decimal price, string currency = "EUR") => new(Fund, D(day), source, price, currency);

    [Fact]
    public void The_price_of_a_day_is_the_newest_within_ten_days_and_on_one_day_manual_beats_bank_beats_market()
    {
        var book = new PriceBook([P("2026-03-01", "market", 10m), P("2026-03-01", "bank", 11m), P("2026-03-01", "manual", 12m), P("2026-02-20", "manual", 5m)]);
        Assert.Equal(12m, book.At(Fund, D("2026-03-01"))!.Price);
        Assert.Equal(12m, book.At(Fund, D("2026-03-05"))!.Price);                       // a later day beats an earlier one whatever the source
        Assert.Equal("manual", book.At(Fund, D("2026-03-01"))!.Source);
        Assert.False(book.At(Fund, D("2026-03-06"))!.Stale);                            // 5 days: not stale
        Assert.True(book.At(Fund, D("2026-03-07"))!.Stale);                             // 6 days: stale
        Assert.NotNull(book.At(Fund, D("2026-03-11")));                                 // 10 days
        Assert.Equal((12m, D("2026-03-01"), true), book.At(Fund, D("2026-12-24")) is { } old ? (old.Price, old.Day, old.Stale) : default);      // the last known price counts on, and says it is old
        Assert.Null(book.At(Fund, D("2026-02-19")));                                    // a price of a later day is never used for an earlier one
        Assert.Null(book.At(Other, D("2026-03-01")));
        Assert.Equal(["EUR"], book.CurrenciesOf(Fund));
    }

    [Fact]
    public void A_quote_in_pence_is_divided_by_one_hundred_and_a_strange_currency_is_refused()
    {
        Assert.Equal(("GBP", 100m), QuoteCurrency.Read("GBp"));
        Assert.Equal(("GBP", 100m), QuoteCurrency.Read("GBX"));
        Assert.Equal(("ZAR", 100m), QuoteCurrency.Read("ZAc"));
        Assert.Equal(("EUR", 1m), QuoteCurrency.Read("EUR"));
        Assert.Null(QuoteCurrency.Read("eur"));
        Assert.Null(QuoteCurrency.Read("Euro"));
        Assert.Null(QuoteCurrency.Read(null));
    }

    // ---- the two returns

    [Fact]
    public void The_time_weighted_return_chains_the_subperiods_and_is_null_without_capital()
    {
        // 100 grows to 110 (+10 %), 50 more go in (160 at the start), grow to 176 (+10 %): 21 %
        Assert.Equal(0.21m, PerformanceMath.TimeWeightedReturn([new(100m, 0m, 110m), new(110m, 50m, 176m)]));
        Assert.Null(PerformanceMath.TimeWeightedReturn([new(0m, 0m, 10m)]));
        Assert.Null(PerformanceMath.TimeWeightedReturn([]));
    }

    [Fact]
    public void The_money_weighted_return_finds_one_rate_and_prefers_nothing_to_a_misleading_number()
    {
        var oneYear = PerformanceMath.Xirr([new(D("2025-01-01"), -100m), new(D("2026-01-01"), 110m)]);
        Assert.InRange(oneYear!.Value, 0.0999m, 0.1001m);
        Assert.Null(PerformanceMath.Xirr([new(D("2025-01-01"), -100m)]));                                     // one flow
        Assert.Null(PerformanceMath.Xirr([new(D("2025-01-01"), -100m), new(D("2025-06-01"), -50m)]));         // no positive flow
        // flows with two sign changes have two mathematical rates: not a personal return
        Assert.Null(PerformanceMath.Xirr([new(D("2020-01-01"), -1000m), new(D("2021-01-01"), 2300m), new(D("2022-01-01"), -1320m)]));
    }

    [Fact]
    public void A_window_is_null_with_a_reason_when_a_boundary_has_no_value_and_a_dividend_is_a_return_not_a_flow()
    {
        // 10 pieces bought on the first day for 100; value 100 -> 110 over a year; a dividend of 5 is part of the return
        decimal? Value(DateOnly d) => d < D("2026-01-01") ? 0m : d < D("2026-12-31") ? 100m : 110m;
        var flows = new[] { new DatedCashFlow(D("2026-01-01"), -100m) };
        var plain = DepotPerformance.Compute(D("2026-01-01"), D("2026-12-31"), Value, flows, []);
        Assert.Equal(0.10m, plain.Twr);
        var withDividend = DepotPerformance.Compute(D("2026-01-01"), D("2026-12-31"), Value, flows, [new(D("2026-06-01"), 5m)]);
        Assert.Equal(0.15m, withDividend.Twr);
        // a window that starts before the first purchase: the empty time before it is no sub-period
        Assert.Equal(0.10m, DepotPerformance.Compute(D("2025-06-01"), D("2026-12-31"), Value, flows, []).Twr);
        var unpriced = DepotPerformance.Compute(D("2026-01-01"), D("2026-12-31"), d => d == D("2026-12-31") ? null : Value(d), flows, []);
        Assert.Equal((null, null, DepotPerformance.Incomplete), (unpriced.Twr, unpriced.Mwr, unpriced.Reason));
        // a window of one day (since the start of the year, on 1 January) is the day's return; a window that ends before it begins is none
        Assert.Equal(0.02m, DepotPerformance.Compute(D("2027-01-01"), D("2027-01-01"), d => d.Year == 2027 ? 102m : 100m, [], []).Twr);
        Assert.Equal(DepotPerformance.NoData, DepotPerformance.Compute(D("2026-01-02"), D("2026-01-01"), Value, flows, []).Reason);
    }

    [Fact]
    public void The_money_weighted_return_of_a_short_window_is_the_return_of_the_window_not_a_rate_per_year()
    {
        // 100 grows to 103 in two weeks: 3 % (as a rate per year it is above 100 %)
        var result = DepotPerformance.Compute(D("2026-03-01"), D("2026-03-14"), d => d < D("2026-03-14") ? 100m : 103m, [], []);
        Assert.Equal(0.03m, result.Twr);
        Assert.InRange(result.Mwr!.Value, 0.0299m, 0.0301m);
    }

    // ---- proposals from the giro bookings

    private static readonly SecurityCandidate Etf = new(Fund, "XS0000000017", "ABC123");

    [Fact]
    public void A_debit_with_a_valid_isin_even_across_a_field_break_or_a_labelled_wkn_is_a_proposal_and_nothing_else_is()
    {
        var bookings = new BookingCandidate[]
        {
            new(Guid.Parse("00000000-0000-0000-0000-000000000001"), D("2026-01-10"), -500m, "EUR", "Wertpapierabrechnung ISIN XS000?200000017 Kauf"),     // the break "?20" is joined first
            new(Guid.Parse("00000000-0000-0000-0000-000000000002"), D("2026-02-10"), -300m, "EUR", "Sparplan WKN: ABC123"),
            new(Guid.Parse("00000000-0000-0000-0000-000000000003"), D("2026-03-10"), 400m, "EUR", "Verkauf XS0000000017"),                              // a credit is no purchase
            new(Guid.Parse("00000000-0000-0000-0000-000000000004"), D("2026-04-10"), -100m, "EUR", "Rechnung XS0000000018"),                           // a wrong check digit
            new(Guid.Parse("00000000-0000-0000-0000-000000000005"), D("2026-05-10"), -100m, "EUR", "Referenz ABC123 ohne Etikett"),                     // six characters alone are no anchor
        };
        var found = BookingMatcher.Match(bookings, [Etf], (_, _) => null, new Dictionary<Guid, (decimal, decimal?)>());
        Assert.Equal([D("2026-01-10"), D("2026-02-10")], found.Select(p => p.Day));
        Assert.All(found, p => { Assert.Null(p.Quantity); Assert.False(p.Confident); });                  // without a price: valid, and the number of pieces is typed
        Assert.Equal(500m, found[0].Gross);
    }

    [Fact]
    public void The_proposals_of_a_security_are_confident_together_when_they_match_the_holding_within_one_percent_and_are_scaled_to_it()
    {
        var bookings = new BookingCandidate[]
        {
            new(Guid.Parse("00000000-0000-0000-0000-000000000001"), D("2026-01-10"), -500m, "EUR", "ISIN XS0000000017"),
            new(Guid.Parse("00000000-0000-0000-0000-000000000002"), D("2026-02-10"), -300m, "EUR", "ISIN XS0000000017"),
        };
        // the price was 10 and 12: 50 and 25 pieces by the estimate; the bank holds 75.2 at a cost of 10.6 (value 797.12 against the 800 paid: within 1 %)
        var found = BookingMatcher.Match(bookings, [Etf], (_, d) => d == D("2026-01-10") ? 10m : 12m, new Dictionary<Guid, (decimal, decimal?)> { [Fund] = (75.2m, 10.6m) });
        Assert.All(found, p => Assert.True(p.Confident));
        Assert.Equal(75.2m, found.Sum(p => p.Quantity!.Value));                                           // exact: the rest goes on the largest, so the position does not drift
        var off = BookingMatcher.Match(bookings, [Etf], (_, d) => d == D("2026-01-10") ? 10m : 12m, new Dictionary<Guid, (decimal, decimal?)> { [Fund] = (100m, 10.6m) });
        Assert.All(off, p => Assert.False(p.Confident));
    }

    // ---- the reader of the price source

    /// <summary>A chart as the source answers it; quotes are written as apostrophes in the tests to keep them readable.</summary>
    private static byte[] Chart(string currency, string indicators) =>
        Encoding.UTF8.GetBytes(("{'chart':{'result':[{'meta':{'currency':'" + currency + "'},'timestamp':[1767225600,1767312000,1767398400]," + indicators + "}]}}").Replace('\'', '"'));

    [Fact]
    public void The_chart_is_read_for_its_days_plain_closes_and_a_quote_in_pence()
    {
        var (rows, dropped) = PriceFeed.ParseChart(Chart("GBp", "'indicators':{'adjclose':[{'adjclose':[1,2,3]}],'quote':[{'close':[1050.5,null,0]}]}"), D("2025-12-01"), D("2026-12-31"));
        Assert.Equal([(D("2026-01-01"), 10.505m, "GBP")], rows);                                             // pence divided by 100, a null skipped, a 0 dropped and counted, the plain close and never the adjusted one
        Assert.Equal(1, dropped);
        var closes = PriceFeed.ParseChart(Chart("EUR", "'indicators':{'quote':[{'close':[1.5,2.5,3.5]}]}"), D("2026-01-02"), D("2026-01-03")).Rows;
        Assert.Equal([D("2026-01-02"), D("2026-01-03")], closes.Select(r => r.Day));                         // only the days of the window
    }

    [Fact]
    public void A_chart_that_names_an_unknown_currency_or_is_no_chart_is_refused_with_a_code()
    {
        Assert.Equal("prices.currency_unknown", Assert.Throws<PriceException>(() => PriceFeed.ParseChart(Chart("Euro", "'indicators':{'quote':[{'close':[1,2,3]}]}"), D("2025-01-01"), D("2027-01-01"))).Code);
        Assert.Equal("prices.not_found", Assert.Throws<PriceException>(() => PriceFeed.ParseChart("""{"chart":{"result":null}}"""u8.ToArray(), D("2025-01-01"), D("2027-01-01"))).Code);
        Assert.Equal("prices.unreadable", Assert.Throws<PriceException>(() => PriceFeed.ParseChart("nonsense"u8.ToArray(), D("2025-01-01"), D("2027-01-01"))).Code);
        Assert.Equal("IWDA.AS", PriceFeed.ParseSymbol("""{"quotes":[{"symbol":"IWDA.AS"}]}"""u8.ToArray()));
        Assert.Null(PriceFeed.ParseSymbol("""{"quotes":[]}"""u8.ToArray()));
        Assert.Null(PriceFeed.ParseSymbol("""{"quotes":[{"symbol":"../../etc"}]}"""u8.ToArray()));          // a symbol that is no symbol is never put into an address
    }
}

public class TradeFormNumberTests
{
    [Fact]
    public void A_trade_form_number_gets_the_comma_without_culture_data()
    {
        Assert.Equal("1234,5", Finance.Pages.TradeForm.Comma(1234.5m, "0.######"));
        Assert.Equal("10", Finance.Pages.TradeForm.Comma(10m, "0.########"));
        Assert.Equal("0,125", Finance.Pages.TradeForm.Comma(0.125m, "0.########"));
    }
}
