using System.Net;
using System.Text.Json;

namespace Finance.Tests;

/// <summary>The confirmed findings of the review 2026-12-13 on Planung and Vermögen (PW-1 to PW-6, PW-11, POST-4), each as the person meets it. Invented figures only (SEC-06).</summary>
public class PlanReviewFixTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);
    private static string Ago(int days) => Today.AddDays(-days).ToString("yyyy-MM-dd");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("pf" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private static object Loan(string name = "Kredit Beispiel") =>
        new { name, kind = "installment", currency = "EUR", amount = 1000m, asOf = "2026-01-15", interestRate = 12m, payment = 100m, cycle = "monthly", firstPaymentOn = "2026-02-01" };

    [Fact]
    public async Task Saving_the_loans_form_keeps_its_contract_and_the_contract_is_not_made_twice()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var id = (await p.OkAsync(p.Post("/api/loans", Loan()))).GetProperty("id").GetGuid();
        var contract = (await p.OkAsync(p.Post($"/api/loans/{id}/contract"))).GetProperty("contractId").GetGuid();

        // the form of the page posts no contract: that is "keep", never "remove" (PW-1)
        var saved = await PostAsync(p, $"/wealth/loans/{id}", ("name", "Kredit Beispiel"), ("kind", "installment"), ("currency", "EUR"), ("interestRate", "12"), ("payment", "100"), ("cycle", "monthly"), ("firstPaymentOn", "2026-02-01"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal(contract, (await p.OkAsync(p.Get($"/api/loans/{id}"))).GetProperty("contractId").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await p.Post($"/api/loans/{id}/contract")).Status);
    }

    [Fact]
    public async Task The_contract_of_a_loan_with_no_end_of_its_own_ends_with_the_plan()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var id = (await p.OkAsync(p.Post("/api/loans", Loan()))).GetProperty("id").GetGuid();
        var payoff = (await p.OkAsync(p.Get($"/api/loans/{id}/schedule"))).GetProperty("payoffOn").GetString();
        Assert.NotNull(payoff);
        var contract = (await p.OkAsync(p.Post($"/api/loans/{id}/contract"))).GetProperty("contractId").GetGuid();
        Assert.Equal(payoff, (await p.OkAsync(p.Get($"/api/contracts/{contract}"))).GetProperty("endsOn").GetString());      // PW-5

        // the lender's own day wins over the plan's
        var lender = (await p.OkAsync(p.Post("/api/loans", new { name = "Kredit Zwei", kind = "installment", currency = "EUR", amount = 1000m, asOf = "2026-01-15", interestRate = 12m, payment = 100m, cycle = "monthly", firstPaymentOn = "2026-02-01", endsOn = "2026-09-01" }))).GetProperty("id").GetGuid();
        var second = (await p.OkAsync(p.Post($"/api/loans/{lender}/contract"))).GetProperty("contractId").GetGuid();
        Assert.Equal("2026-09-01", (await p.OkAsync(p.Get($"/api/contracts/{second}"))).GetProperty("endsOn").GetString());
    }

    [Fact]
    public async Task A_carry_from_this_period_carries_in_every_later_period()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var id = (await p.OkAsync(p.Post("/api/budgets", new { name = "Carry Beispiel", amount = 300m, currency = "EUR", period = "monthly", carry = "full", carryStart = "this_period" }))).GetProperty("id").GetGuid();
        // PW-2: the period after the one the choice was saved in has the whole of the earlier one to carry; before the fix it was 0 for ever
        var next = new DateOnly(Today.Year, Today.Month, 15).AddMonths(1).ToString("yyyy-MM-dd");
        Assert.Equal("300", (await p.OkAsync(p.Get($"/api/budgets/{id}?at={next}"))).GetProperty("carriedIn").GetString());
        // saving the budget again does not move the start
        Assert.Equal(HttpStatusCode.OK, (await p.Put($"/api/budgets/{id}", new { name = "Carry Beispiel", amount = 300m, currency = "EUR", period = "monthly", carry = "full", carryStart = "this_period" })).Status);
        Assert.Equal("300", (await p.OkAsync(p.Get($"/api/budgets/{id}?at={next}"))).GetProperty("carriedIn").GetString());
        Assert.Equal("0", (await p.OkAsync(p.Get($"/api/budgets/{id}"))).GetProperty("carriedIn").GetString());
    }

    [Fact]
    public async Task A_rate_a_share_and_a_number_fact_with_three_decimals_are_stored_as_typed()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var made = await PostAsync(p, "/wealth/loans/new", ("name", "Rate Beispiel"), ("kind", "installment"), ("currency", "EUR"), ("amount", "1000"), ("asOf", Ago(30)), ("interestRate", "3,125"), ("payment", "100"), ("cycle", "monthly"), ("firstPaymentOn", Ago(10)));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        var loan = (await p.OkAsync(p.Get("/api/loans"))).GetProperty("items").EnumerateArray().Single();
        Assert.Equal("3.125", loan.GetProperty("rate").GetString());                                                          // PW-3, was refused as out of range
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync(p, "/wealth/loans/new", ("name", "Rate Zwei"), ("kind", "installment"), ("currency", "EUR"), ("amount", "1000"), ("asOf", Ago(30)), ("interestRate", "abc"), ("payment", "100"), ("cycle", "monthly"), ("firstPaymentOn", Ago(10)))).Status);

        var asset = await PostAsync(p, "/wealth/assets/new", ("kind", "precious_metal"), ("name", "Barren Beispiel"), ("currency", "EUR"), ("sharePercent", "33,333"), ("fact_metal", "gold"), ("fact_weightGrams", "31,103"), ("amount", "1500"), ("valuedOn", Ago(5)), ("method", "manual"));
        Assert.Equal(HttpStatusCode.SeeOther, asset.Status);
        var item = (await p.OkAsync(p.Get("/api/assets"))).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(31.103m, item.GetProperty("facts").GetProperty("weightGrams").GetDecimal());                             // was stored as 31103 without a word
        Assert.Equal("33.333", item.GetProperty("sharePercent").GetString());
        var wrong = await PostAsync(p, "/wealth/assets/new", ("kind", "precious_metal"), ("name", "Barren Zwei"), ("currency", "EUR"), ("fact_weightGrams", "1.25"), ("amount", "1"), ("valuedOn", Ago(5)), ("method", "manual"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
    }

    [Fact]
    public async Task The_one_off_payment_form_keeps_the_scenario_after_a_wrong_field()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var wrong = await PostAsync(p, "/forecast/choose/once", ("q", "h=30"), ("day", ""), ("amount", "5"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
        Assert.Contains("name=\"q\" value=\"h=30\"", wrong.Html);                                                              // PW-4: it was the empty address's
    }

    [Fact]
    public async Task A_notice_or_an_interval_that_is_no_number_is_a_wrong_field_and_nothing_is_saved()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        (string, string)[] Form(string interval, string notice) => [("name", "Zahl Beispiel"), ("amount", "5"), ("currency", "EUR"), ("direction", "expense"), ("cycle", "monthly"), ("interval", interval), ("noticeValue", notice), ("noticeUnit", "months"), ("anchorOn", Ago(5)), ("cancelState", "none")];
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync(p, "/contracts/new", Form("abc", ""))).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync(p, "/contracts/new", Form("1", "x3"))).Status);
        Assert.Equal(0, (await p.OkAsync(p.Get("/api/contracts"))).GetProperty("items").GetArrayLength());                   // PW-11
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/contracts/new", Form("", ""))).Status);                   // empty is "1" and "none", as before
    }

    [Fact]
    public async Task The_fixed_costs_of_the_strip_are_written_in_the_language_of_the_page()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await p.OkAsync(p.Post("/api/contracts", new { name = "Miete Beispiel", amount = 1234.5m, currency = "EUR", cycle = "monthly", anchorOn = Ago(5) }));
        var html = await (await p.RawGetAsync("/contracts", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("1.234,50 €", html);                                                                                   // PW-6: was "1234.50 €"
    }

    [Fact]
    public async Task A_bulk_question_that_comes_back_with_a_wrong_field_still_has_the_collections()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await p.OkAsync(p.Post("/api/collections", new { name = "Urlaub Beispiel" }));
        var again = await PostAsync(p, "/bookings/bulk", ("do", "collection"), ("confirm", "1"), ("ids", Guid.NewGuid().ToString()));
        Assert.Contains("Urlaub Beispiel", again.Html);                                                                        // POST-4: it said there were none
    }
}
