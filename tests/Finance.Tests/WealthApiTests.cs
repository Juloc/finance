using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Rates;

namespace Finance.Tests;

/// <summary>
/// Loans, assets and the net worth on a real PostgreSQL (ARCHITECTURE 15.3 to 15.5): a loan with its first figure in one transaction, the plan through the API, a contract made from the rate, an asset whose
/// valuation names its day and whose currency cannot relabel, the net worth today with nothing counted twice and every switch honoured, the history with a late import filling the past, a measured day that is
/// not overwritten and a gap that is a gap, and everything of Anna's as "not found" for Ben. Invented figures only (SEC-06).
/// </summary>
public class WealthApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static string Today => DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd");
    private static string Ago(int days) => DateOnly.FromDateTime(DateTime.Now).AddDays(-days).ToString("yyyy-MM-dd");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("w" + Guid.NewGuid().ToString("N")[..8]);
    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    private static Task<JsonElement> LoanAsync(Person p, object body) => p.OkAsync(p.Post("/api/loans", body));

    private static object Plain(string name = "Kredit Beispiel", decimal amount = 1000m, string asOf = "2026-01-15", object? plan = null) =>
        new { name, kind = "installment", currency = "EUR", amount, asOf, interestRate = 12m, payment = 100m, cycle = "monthly", firstPaymentOn = "2026-02-01" };

    private static async Task<Guid> AccountOfKindAsync(Person p, string name, string kind, string currency = "EUR") =>
        (await p.OkAsync(p.Post("/api/accounts", new { name, kind, currency }))).GetProperty("id").GetGuid();

    // ---- loans

    [Fact]
    public async Task A_loan_always_has_a_figure_and_the_plan_rolls_forward_from_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var refused = await p.Post("/api/loans", new { name = "Ohne Stand", kind = "installment", currency = "EUR" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);                                        // no figure, no account: refused
        Assert.Equal(0, (await p.OkAsync(p.Get("/api/loans"))).GetProperty("items").GetArrayLength());   // and nothing was made

        var loan = await LoanAsync(p, Plain());
        Assert.Equal(1, loan.GetProperty("figures").GetArrayLength());                                   // the figure was made in the same step
        var id = loan.GetProperty("id").GetGuid();
        var debt = loan.GetProperty("debt");
        Assert.Equal("plan", Text(debt, "source"));                                                      // rolled by the plan to today: the payments since February are paid
        Assert.True(decimal.Parse(Text(debt, "amount"), System.Globalization.CultureInfo.InvariantCulture) < 1000m);

        var schedule = await p.OkAsync(p.Get($"/api/loans/{id}/schedule"));
        var first = schedule.GetProperty("rows")[0];
        Assert.Equal(("2026-02-01", "10", "90", "910"), (Text(first, "day"), Text(first, "interest"), Text(first, "principal"), Text(first, "remaining")));
        Assert.True(schedule.GetProperty("years").GetArrayLength() >= 1);
        Assert.True(schedule.TryGetProperty("payoffOn", out _));

        // a special repayment: a new stated figure re-bases the plan; a second figure for the same day replaces the first
        var rebased = await p.OkAsync(p.Post($"/api/loans/{id}/balances", new { amount = 500m, asOf = Today }));
        Assert.Equal(("entered", "500"), (Text(rebased.GetProperty("debt"), "source"), Text(rebased.GetProperty("debt"), "amount")));
        var again = await p.OkAsync(p.Post($"/api/loans/{id}/balances", new { amount = 450m, asOf = Today }));
        Assert.Equal(2, again.GetProperty("figures").GetArrayLength());
        Assert.Equal("450", Text(again.GetProperty("debt"), "amount"));
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post($"/api/loans/{id}/balances", new { amount = 1m, asOf = "2999-01-01" })).Status);   // a future day
    }

    [Fact]
    public async Task A_plan_that_cannot_run_is_refused_and_the_plan_is_all_or_nothing()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (status, body) = await p.Post("/api/loans", new { name = "Zu klein", kind = "mortgage", currency = "EUR", amount = 100000m, asOf = "2026-01-01", interestRate = 12m, payment = 100m, cycle = "monthly", firstPaymentOn = "2026-02-01" });
        Assert.Equal((HttpStatusCode.BadRequest, "loan.payment_too_low"), (status, body.GetProperty("error").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/loans", new { name = "Halb", kind = "mortgage", currency = "EUR", amount = 1m, asOf = "2026-01-01", payment = 100m })).Status);
        var plain = await LoanAsync(p, new { name = "Privat", kind = "private", currency = "EUR", amount = 250m, asOf = "2026-01-01" });
        Assert.Equal(("entered", "250"), (Text(plain.GetProperty("debt"), "source"), Text(plain.GetProperty("debt"), "amount")));      // without a plan the figure stands as it is
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get($"/api/loans/{plain.GetProperty("id").GetGuid()}/schedule")).Status);       // no plan, no schedule
    }

    [Fact]
    public async Task A_linked_loan_account_is_the_debt_and_the_currency_of_a_loan_cannot_change()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var current = await AccountOfKindAsync(p, "Giro", "current");
        var loanAccount = await AccountOfKindAsync(p, "Darlehenskonto", "loan");
        await p.OkAsync(p.Post($"/api/accounts/{loanAccount}/balances", new { amount = 20000m, currency = "EUR", asOf = Today }));      // the bank's sign for a loan account is not trusted
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/loans", new { name = "Falsch", kind = "mortgage", currency = "EUR", accountId = current })).Status);
        var loan = await LoanAsync(p, new { name = "Hypothek Beispiel", kind = "mortgage", currency = "EUR", accountId = loanAccount });   // no figure needed
        Assert.Equal(("account", "20000"), (Text(loan.GetProperty("debt"), "source"), Text(loan.GetProperty("debt"), "amount")));
        Assert.Equal(HttpStatusCode.Conflict, (await p.Post("/api/loans", new { name = "Zweite", kind = "mortgage", currency = "EUR", accountId = loanAccount })).Status);      // one loan per account
        var id = loan.GetProperty("id").GetGuid();
        var (status, body) = await p.Put($"/api/loans/{id}", new { name = "Hypothek Beispiel", kind = "mortgage", currency = "USD", accountId = loanAccount });
        Assert.Equal((HttpStatusCode.Conflict, "loan.currency_fixed"), (status, body.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task The_contract_is_made_from_the_rate_once_and_the_future_reads_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var id = (await LoanAsync(p, Plain())).GetProperty("id").GetGuid();
        var withContract = await p.OkAsync(p.Post($"/api/loans/{id}/contract"));
        var contractId = withContract.GetProperty("contractId").GetGuid();
        var contract = await p.OkAsync(p.Get($"/api/contracts/{contractId}"));
        Assert.Equal(("Kredit Beispiel", "100", "monthly", "2026-02-01"), (Text(contract, "name"), Text(contract, "amount"), Text(contract, "cycle"), Text(contract, "anchorOn")));
        Assert.Equal(HttpStatusCode.Conflict, (await p.Post($"/api/loans/{id}/contract")).Status);                  // not twice
        var plain = (await LoanAsync(p, new { name = "Ohne Plan", kind = "private", currency = "EUR", amount = 5m, asOf = "2026-01-01" })).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post($"/api/loans/{plain}/contract")).Status);
    }

    // ---- assets

    [Fact]
    public async Task A_valuation_names_its_day_an_older_one_is_history_and_the_currency_cannot_relabel()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var flat = await p.OkAsync(p.Post("/api/assets", new { name = "Wohnung Beispiel", kind = "real_estate", currency = "EUR", sharePercent = 50m, facts = new { areaM2 = 92.5m, builtYear = 1998, usage = "own" } }));
        var id = flat.GetProperty("id").GetGuid();
        Assert.False(flat.TryGetProperty("value", out _));                                      // no value yet: it asks for one
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post($"/api/assets/{id}/valuations", new { amount = 300000m })).Status);                    // the day is never stamped silently
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post($"/api/assets/{id}/valuations", new { amount = 300000m, valuedOn = "2999-01-01" })).Status);
        var v1 = await p.OkAsync(p.Post($"/api/assets/{id}/valuations", new { amount = 300000m, valuedOn = "2026-05-12", method = "estimate" }));
        Assert.Equal(("300000", "150000", "2026-05-12"), (Text(v1.GetProperty("value"), "amount"), Text(v1.GetProperty("value"), "counted"), Text(v1.GetProperty("value"), "valuedOn")));   // times the share
        var v2 = await p.OkAsync(p.Post($"/api/assets/{id}/valuations", new { amount = 250000m, valuedOn = "2025-05-12", method = "appraisal", note = "alt" }));
        Assert.Equal("300000", Text(v2.GetProperty("value"), "amount"));                                            // an older one is accepted as history and changes nothing about the current value
        Assert.Equal(2, v2.GetProperty("valuations").GetArrayLength());
        var (status, body) = await p.Put($"/api/assets/{id}", new { name = "Wohnung Beispiel", kind = "real_estate", currency = "USD", sharePercent = 50m });
        Assert.Equal((HttpStatusCode.Conflict, "asset.currency_fixed"), (status, body.GetProperty("error").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/assets", new { name = "Falsch", kind = "vehicle", currency = "EUR", facts = new { areaM2 = 5 } })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/assets", new { name = "Zu viel", kind = "other", currency = "EUR", sharePercent = 101m })).Status);
    }

    [Fact]
    public async Task The_equity_of_a_flat_is_its_share_of_the_value_less_the_loans_against_it_and_a_stale_value_is_marked()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var asset = (await p.OkAsync(p.Post("/api/assets", new { name = "Haus Beispiel", kind = "real_estate", currency = "EUR", amount = 400000m, valuedOn = "2024-01-02" }))).GetProperty("id").GetGuid();
        var loan = (await LoanAsync(p, new { name = "Hypothek", kind = "mortgage", currency = "EUR", amount = 100000m, asOf = "2026-01-01" })).GetProperty("id").GetGuid();
        var linked = await p.OkAsync(p.Put($"/api/assets/{asset}/debts", new { debts = new[] { new { loanId = loan, allocationPercent = 100m, relation = "mortgage" } } }));
        Assert.Equal("300000", Text(linked, "equity"));
        Assert.True(linked.GetProperty("value").GetProperty("stale").GetBoolean());                                  // older than 12 months
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Put($"/api/assets/{asset}/debts", new { debts = new[] { new { loanId = loan, allocationPercent = 0m } } })).Status);
        Assert.Equal(0, (await p.OkAsync(p.Put($"/api/assets/{asset}/debts", new { debts = Array.Empty<object>() }))).GetProperty("debts").GetArrayLength());
    }

    // ---- the net worth today

    [Fact]
    public async Task The_net_worth_counts_every_source_once_and_honours_every_switch()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, spare, copy) = (await AccountOfKindAsync(p, "Giro", "current"), await AccountOfKindAsync(p, "Rücklage", "savings"), await AccountOfKindAsync(p, "Kopie", "current"));
        var loanAccount = await AccountOfKindAsync(p, "Darlehen", "loan");
        foreach (var (account, amount) in new[] { (giro, 1000m), (spare, 500m), (copy, 999m), (loanAccount, 20000m) })
            await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount, currency = "EUR", asOf = Today }));
        await p.OkAsync(p.Put($"/api/accounts/{copy}", new { name = "Kopie", kind = "current", countsAsId = giro }));       // the same money as the Giro: it counts there
        await p.OkAsync(p.Post("/api/assets", new { name = "Auto", kind = "vehicle", currency = "EUR", sharePercent = 50m, amount = 10000m, valuedOn = "2026-01-01" }));
        await p.OkAsync(p.Post("/api/assets", new { name = "Nicht gezählt", kind = "other", currency = "EUR", inNetWorth = false, amount = 77777m, valuedOn = "2026-01-01" }));
        await p.OkAsync(p.Post("/api/assets", new { name = "Ohne Wert", kind = "other", currency = "EUR" }));                // asks for a value, counts nothing
        await LoanAsync(p, new { name = "Hypothek Konto", kind = "mortgage", currency = "EUR", accountId = loanAccount });   // linked: the account counts, the loan adds nothing
        await LoanAsync(p, new { name = "Privat", kind = "private", currency = "EUR", amount = 300m, asOf = "2026-01-01" });
        await LoanAsync(p, new { name = "Aus", kind = "private", currency = "EUR", amount = 4000m, asOf = "2026-01-01", inNetWorth = false });
        await LoanAsync(p, new { name = "Beendet", kind = "private", currency = "EUR", amount = 4000m, asOf = "2026-01-01", isActive = false });

        var today = await p.OkAsync(p.Get("/api/wealth?currency=EUR"));
        // 1000 + 500 + 5000 (half the car) − 20000 (the loan account, as a debt) − 300 (the private loan)
        Assert.Equal(("-13800", true), (Text(today.GetProperty("total"), "amount"), today.GetProperty("total").GetProperty("complete").GetBoolean()));
        var parts = today.GetProperty("parts").EnumerateArray().ToDictionary(x => Text(x, "group"));
        Assert.Equal(("1500", "5000", "-20300"), (Text(parts["accounts"].GetProperty("total"), "amount"), Text(parts["assets"].GetProperty("total"), "amount"), Text(parts["debts"].GetProperty("total"), "amount")));   // a debt is a line with its minus
        Assert.Equal("-13800", Text(today.GetProperty("holdings")[0], "amount"));

        // a hidden account leaves the sum, a negative balance counts where it is
        await p.OkAsync(p.Post($"/api/accounts/{spare}/hide"));
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = -50m, currency = "EUR", asOf = Today }));
        Assert.Equal("-15350", Text((await p.OkAsync(p.Get("/api/wealth?currency=EUR"))).GetProperty("total"), "amount"));
    }

    [Fact]
    public async Task A_foreign_currency_without_a_rate_makes_the_net_worth_incomplete_and_never_one_to_one()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var (eur, usd) = (await AccountOfKindAsync(p, "Euro", "current"), await AccountOfKindAsync(p, "Dollar", "current", "USD"));
        await p.OkAsync(p.Post($"/api/accounts/{eur}/balances", new { amount = 100m, currency = "EUR", asOf = Today }));
        await p.OkAsync(p.Post($"/api/accounts/{usd}/balances", new { amount = 110m, currency = "USD", asOf = Today }));
        var total = (await p.OkAsync(p.Get("/api/wealth?currency=EUR"))).GetProperty("total");
        Assert.Equal(("100", false, 1), (Text(total, "amount"), total.GetProperty("complete").GetBoolean(), total.GetProperty("missing").GetProperty("USD").GetInt32()));
        await new RateStore(app.Db).StoreAsync([new(DateOnly.Parse(Today), "USD", 1.1m)], DateTimeOffset.UtcNow, None);
        var done = (await p.OkAsync(p.Get("/api/wealth?currency=EUR"))).GetProperty("total");
        Assert.Equal(("200", true), (Text(done, "amount"), done.GetProperty("complete").GetBoolean()));
    }

    // ---- the history

    [Fact]
    public async Task The_notes_of_the_history_name_each_account_once_and_tell_two_of_one_name_apart()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (first, second, joins) = (await AccountOfKindAsync(p, "Extra-Konto", "current"), await AccountOfKindAsync(p, "Extra-Konto", "savings"), await AccountOfKindAsync(p, "Reisekonto", "current"));
        await app.Db.ExecAsync("update accounts set iban_last4 = '1111' where id = $1", None, first);
        await app.Db.ExecAsync("update accounts set iban_last4 = '2222' where id = $1", None, second);
        await p.BookingAsync(first, Ago(20), -5m);
        await p.BookingAsync(second, Ago(20), -5m);                                                     // booked rows and no balance: left out of the history by name
        foreach (var (currency, days) in new[] { ("EUR", 30), ("USD", 10) })
            await p.OkAsync(p.Post($"/api/accounts/{joins}/balances", new { amount = 10m, currency, asOf = Ago(days) }));
        var history = await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(100)}&currency=EUR"));
        Assert.Equal(["Extra-Konto · …1111", "Extra-Konto · …2222"], history.GetProperty("gaps").GetProperty("noBalance").EnumerateArray().Select(n => n.GetString()!).Order());
        var start = Assert.Single(history.GetProperty("starts").EnumerateArray().ToList());
        Assert.Equal(("Reisekonto", Ago(30)), (Text(start, "name"), Text(start, "day")));
    }

    [Fact]
    public async Task An_account_known_only_from_a_later_day_is_no_gain_on_the_page()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, later) = (await p.AccountAsync("Giro"), await p.AccountAsync("Spaeter"));
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = 1000m, currency = "EUR", asOf = Ago(80) }));
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = 1300m, currency = "EUR", asOf = Ago(40) }));
        await p.OkAsync(p.Post($"/api/accounts/{later}/balances", new { amount = 7000m, currency = "EUR", asOf = Ago(20) }));
        await p.OkAsync(p.Post($"/api/accounts/{later}/balances", new { amount = 7050m, currency = "EUR", asOf = Ago(5) }));
        var page = System.Net.WebUtility.HtmlDecode(await (await p.RawGetAsync("/wealth?range=3m", withCookie: true)).Content.ReadAsStringAsync(None));
        Assert.Contains("↑ 350", page);                 // 300 on the first account and 50 on the second, not the 7000 it came with
        Assert.DoesNotContain("↑ 7", page);
    }

    [Fact]
    public async Task The_history_is_a_back_cast_per_source_and_its_last_point_is_the_headline()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var giro = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = 1000m, currency = "EUR", asOf = Ago(2) }));
        await p.BookingAsync(giro, Ago(2), -50m);
        await p.BookingAsync(giro, Ago(3), 200m);
        await p.BookingAsync(giro, Ago(4), -30m);
        var history = await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(5)}&currency=EUR"));
        var points = history.GetProperty("points").EnumerateArray().ToDictionary(x => Text(x, "day"), x => x.GetProperty("total").GetString());
        Assert.Equal(("850", "1050", "1000"), (points[Ago(4)], points[Ago(3)], points[Ago(2)]));                      // the document's worked example
        Assert.DoesNotContain(Ago(5), points.Keys);                                                                 // nothing before the first day, and no gap made of it
        var headline = Text((await p.OkAsync(p.Get("/api/wealth?currency=EUR"))).GetProperty("total"), "amount");
        Assert.Equal(headline, points[Today]);                                                                      // the headline is the last point, always
        Assert.Equal("day", Text(history, "step"));
    }

    [Fact]
    public async Task A_late_import_fills_the_past_and_a_measured_day_is_never_overwritten_by_the_estimate()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var first = await p.AccountAsync("Erstes");
        await p.OkAsync(p.Post($"/api/accounts/{first}/balances", new { amount = 100m, currency = "EUR", asOf = Ago(10) }));
        // the runner measured day −3 as 120 for the first account (the estimate would be 100); later an account with years of history joins
        await app.Db.ExecAsync("insert into net_worth_parts (user_id, day, kind, account_id, currency, amount, captured_at) values ($1, $2::date, 'account', $3, 'EUR', 120, now())", None, p.Id, DateOnly.Parse(Ago(3)), first);
        var late = await p.AccountAsync("Spaet");
        await p.OkAsync(p.Post($"/api/accounts/{late}/balances", new { amount = 500m, currency = "EUR", asOf = Ago(2) }));
        await p.BookingAsync(late, Ago(6), 400m);
        await p.BookingAsync(late, Ago(2), 100m);
        var history = await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(8)}&currency=EUR"));
        var by = history.GetProperty("points").EnumerateArray().ToDictionary(x => Text(x, "day"));
        Assert.Equal("100", Text(by[Ago(7)], "total"));                    // before the late account's first day it adds nothing and is not counted as missing
        Assert.Equal("500", Text(by[Ago(6)], "total"));                    // 100 + 400: the late import fills the past instead of leaving a dent
        Assert.Equal("520", Text(by[Ago(3)], "total"));                    // the measured 120 beats the estimate of 100; the late account takes its back-cast of 400
        Assert.False(by[Ago(3)].GetProperty("measured").GetBoolean());     // mixed: the page draws it lighter
        Assert.Contains(("Spaet", Ago(6)), history.GetProperty("starts").EnumerateArray().Select(x => (Text(x, "name"), Text(x, "day"))));   // the jump is named, not hidden
        // a source that is turned off leaves every day, measured ones too
        await p.OkAsync(p.Put($"/api/accounts/{late}", new { name = "Spaet", kind = "current", inNetWorth = false }));
        var without = (await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(8)}&currency=EUR"))).GetProperty("points").EnumerateArray().ToDictionary(x => Text(x, "day"));
        Assert.Equal(("100", "120"), (Text(without[Ago(6)], "total"), Text(without[Ago(3)], "total")));
    }

    [Fact]
    public async Task A_day_without_a_rate_is_a_gap_and_never_a_smaller_total()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var (eur, usd) = (await p.AccountAsync("Euro"), await p.AccountAsync("Dollar", "USD"));
        foreach (var (account, currency) in new[] { (eur, "EUR"), (usd, "USD") })
            await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 100m, currency, asOf = Ago(6) }));
        await new RateStore(app.Db).StoreAsync([new(DateOnly.Parse(Ago(3)), "USD", 2m), new(DateOnly.Parse(Ago(2)), "USD", 2m), new(DateOnly.Parse(Ago(1)), "USD", 2m), new(DateOnly.Parse(Today), "USD", 2m)], DateTimeOffset.UtcNow, None);
        var history = await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(5)}&currency=EUR"));
        var by = history.GetProperty("points").EnumerateArray().ToDictionary(x => Text(x, "day"));
        Assert.False(by[Ago(5)].TryGetProperty("total", out _));        // no rate within 14 days of that day: a gap, not 100
        Assert.Equal("150", Text(by[Ago(3)], "total"));                                     // 100 + 100 / 2
        Assert.Equal(1, history.GetProperty("gaps").GetProperty("missing").GetArrayLength());
        Assert.Equal("USD", history.GetProperty("gaps").GetProperty("missing")[0].GetString());
        Assert.True(history.GetProperty("gaps").GetProperty("days").GetInt32() >= 1);
    }

    [Fact]
    public async Task The_capture_writes_only_today_and_a_past_day_survives_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var giro = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = 100m, currency = "EUR", asOf = Ago(10) }));
        await app.Db.ExecAsync("insert into net_worth_parts (user_id, day, kind, account_id, currency, amount, captured_at) values ($1, $2::date, 'account', $3, 'EUR', 77, now())", None, p.Id, DateOnly.Parse(Ago(4)), giro);
        var capture = app.Services.GetService(typeof(Finance.Wealth.WealthService)) as Finance.Wealth.WealthService;
        await capture!.CaptureAsync(p.Id, None);
        await capture.CaptureAsync(p.Id, None);                                              // twice: the last capture of a day is the day's measurement, not two rows
        var rows = await app.Db.QueryAsync("select day, amount from net_worth_parts where user_id = $1 order by day", r => (r.GetFieldValue<DateOnly>(0), r.GetDecimal(1)), None, p.Id);
        Assert.Equal([(DateOnly.Parse(Ago(4)), 77m), (DateOnly.Parse(Today), 100m)], rows);
    }

    [Fact]
    public void Only_the_wealth_store_writes_net_worth_parts()
    {
        var offenders = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "Finance"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && Path.GetFileName(f) != "WealthStore.cs")
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"(insert\s+into|update|delete\s+from)\s+net_worth_parts", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Select(Path.GetFileName).ToArray();
        Assert.True(offenders.Length == 0, "writes net_worth_parts outside WealthStore: " + string.Join(", ", offenders));
        // and the store has no statement that takes a day it was given: the one insert and the one delete use today's
        var store = File.ReadAllText(Path.Combine(Repository.Root, "src", "Finance", "Wealth", "WealthStore.cs"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(store, @"insert into net_worth_parts"));
        Assert.DoesNotContain("DateOnly day", store.Replace("DateOnly from, DateOnly to", ""));
    }

    // ---- Anna's and Ben's

    [Fact]
    public async Task Ben_gets_not_found_for_everything_of_Anna_and_cannot_link_her_loan_to_his_asset()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonAsync(), await PersonAsync());
        var loan = (await LoanAsync(anna, Plain())).GetProperty("id").GetGuid();
        var asset = (await anna.OkAsync(anna.Post("/api/assets", new { name = "Annas Auto", kind = "vehicle", currency = "EUR", amount = 5m, valuedOn = "2026-01-01" }))).GetProperty("id").GetGuid();
        var valuation = (await anna.OkAsync(anna.Get($"/api/assets/{asset}"))).GetProperty("valuations")[0].GetProperty("id").GetGuid();
        var bensAsset = (await ben.OkAsync(ben.Post("/api/assets", new { name = "Bens Auto", kind = "vehicle", currency = "EUR" }))).GetProperty("id").GetGuid();

        foreach (var (status, _) in new[]
        {
            await ben.Get($"/api/loans/{loan}"), await ben.Put($"/api/loans/{loan}", new { name = "x", kind = "private", currency = "EUR" }), await ben.Delete($"/api/loans/{loan}"),
            await ben.Post($"/api/loans/{loan}/balances", new { amount = 1m, asOf = Ago(1) }), await ben.Get($"/api/loans/{loan}/schedule"), await ben.Post($"/api/loans/{loan}/contract"),
            await ben.Get($"/api/assets/{asset}"), await ben.Put($"/api/assets/{asset}", new { name = "x", kind = "other", currency = "EUR" }), await ben.Delete($"/api/assets/{asset}"),
            await ben.Post($"/api/assets/{asset}/valuations", new { amount = 1m, valuedOn = Ago(1) }), await ben.Delete($"/api/assets/{asset}/valuations/{valuation}"),
            await ben.Put($"/api/assets/{asset}/debts", new { debts = Array.Empty<object>() }),
            await ben.Put($"/api/assets/{bensAsset}/debts", new { debts = new[] { new { loanId = loan, allocationPercent = 100m } } }),                 // her loan on his asset: the composite key refuses it
        }) Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal(0, (await ben.OkAsync(ben.Get("/api/loans"))).GetProperty("items").GetArrayLength());
        Assert.Single((await ben.OkAsync(ben.Get("/api/assets"))).GetProperty("items").EnumerateArray());
        Assert.Equal("0", Text((await ben.OkAsync(ben.Get("/api/wealth?currency=EUR"))).GetProperty("total"), "amount"));                             // her money is not in his net worth
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from loans where user_id = $1", None, anna.Id));
    }

    [Fact]
    public async Task Ben_cannot_put_Annas_loan_account_or_contract_on_his_loan()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonAsync(), await PersonAsync());
        var annasAccount = await AccountOfKindAsync(anna, "Annas Darlehen", "loan");
        var annasContract = (await anna.OkAsync(anna.Post("/api/contracts", new { name = "Annas Vertrag", amount = 50m, currency = "EUR", cycle = "monthly", anchorOn = "2026-01-01" }))).GetProperty("id").GetGuid();
        var bensLoan = (await LoanAsync(ben, Plain())).GetProperty("id").GetGuid();

        // her account and her contract are "not found" for him, whether he makes a loan or changes his own; nothing of his changed
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Post("/api/loans", new { name = "x", kind = "private", currency = "EUR", accountId = annasAccount })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Post("/api/loans", new { name = "x", kind = "private", currency = "EUR", amount = 1m, asOf = Ago(1), contractId = annasContract })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Put($"/api/loans/{bensLoan}", new { name = "x", kind = "private", currency = "EUR", accountId = annasAccount })).Status);
        Assert.Equal(1, (await ben.OkAsync(ben.Get("/api/loans"))).GetProperty("items").GetArrayLength());
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from loans where user_id = $1 and (account_id is not null or contract_id is not null)", None, ben.Id));
    }

    [Fact]
    public async Task The_caps_of_loans_and_assets_are_counted_under_the_persons_lock()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        // filled directly so the test is quick: the cap is the store's own check
        await app.Db.ExecAsync("insert into loans (id, user_id, name, kind, currency, created_at, updated_at) select gen_random_uuid(), $1, 'L' || i, 'other', 'EUR', now(), now() from generate_series(1, 100) i", None, p.Id);
        Assert.Equal((HttpStatusCode.Conflict, "loan.too_many"), await CodeOf(p.Post("/api/loans", new { name = "Eins zu viel", kind = "private", currency = "EUR", amount = 1m, asOf = Ago(1) })));
        await app.Db.ExecAsync("insert into assets (id, user_id, kind, name, currency, created_at, updated_at) select gen_random_uuid(), $1, 'other', 'A' || i, 'EUR', now(), now() from generate_series(1, 500) i", None, p.Id);
        Assert.Equal((HttpStatusCode.Conflict, "asset.too_many"), await CodeOf(p.Post("/api/assets", new { name = "Eins zu viel", kind = "other", currency = "EUR" })));
    }

    private static async Task<(HttpStatusCode, string)> CodeOf(Task<(HttpStatusCode Status, JsonElement Body)> call)
    {
        var (status, body) = await call;
        return (status, body.GetProperty("error").GetString()!);
    }
}
