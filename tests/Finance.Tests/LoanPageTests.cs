using Base.Data;
using System.Net;
using System.Text.Json;
using Finance.Loans;
using Finance.Pages;

namespace Finance.Tests;

/// <summary>The page of one loan: the head, the plan by years, "Mehr zahlen" and what an overdraft or a loan paid off shows. All figures are invented and worked out by hand (SEC-06).</summary>
public class LoanPageTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");

    private Task<Person> NewAsync() => app.NewPersonAsync("lp" + Guid.NewGuid().ToString("N")[..8]);
    private static async Task<Guid> IdAsync(Task<JsonElement> made) => (await made).GetProperty("id").GetGuid();

    private static async Task<string> HtmlAsync(Person p, string url) =>
        WebUtility.HtmlDecode(await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(None)).Replace('\u00a0', ' ');

    // 1 000 at 12 % (1 % a month), 100 a month from the first of next month: eleven payments, 58,98 of interest in all
    private static Task<Guid> NormalAsync(Person p) => IdAsync(p.OkAsync(p.Post("/api/loans", new
    {
        name = "Ratenkredit Beispiel", kind = "installment", currency = "EUR", amount = 1000m, asOf = Iso(Today), originalAmount = 1200m, interestRate = 12m, payment = 100m, cycle = "monthly",
        firstPaymentOn = Iso(new DateOnly(Today.Year, Today.Month, 1).AddMonths(1)),
    })));

    [Fact]
    public async Task A_loan_says_what_is_open_what_is_paid_off_and_what_paying_more_brings()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var id = await NormalAsync(p);
        var page = await HtmlAsync(p, $"/wealth/loans/{id}");
        Assert.Contains("1.000 € offen", page);
        Assert.Contains("200 € von 1.200 € getilgt", page);
        Assert.Matches("Raten übrig</dt><dd>11<", page);
        Assert.Contains("Schuldenfrei im", page);
        Assert.Contains("id=\"plan\"", page);
        Assert.Contains("loan-years", page);

        // 500 today: six payments instead of eleven and 15,55 of interest instead of 58,98
        var more = await HtmlAsync(p, $"/wealth/loans/{id}?extra=500&on={Iso(Today)}");
        Assert.Contains("5 Monate früher fertig, 43,43 € weniger Zinsen", more);

        var request = Person.Request(HttpMethod.Post, $"/wealth/loans/{id}", null, p.Cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["do"] = "plan", ["name"] = "Sondertilgung Ratenkredit Beispiel", ["amount"] = "500,00", ["day"] = Iso(Today), ["_"] = "1" });
        Assert.Equal(HttpStatusCode.SeeOther, (await p.SendRawAsync(request)).StatusCode);
        Assert.Equal(500m, await app.Db.ScalarAsync<decimal>("select amount from planned_payments where user_id = $1", None, p.Id));

        var old = await p.RawGetAsync($"/wealth/loans/{id}/schedule", withCookie: true);
        Assert.Equal($"/wealth/loans/{id}#plan", old.Headers.Location?.OriginalString);
    }

    [Fact]
    public void The_plan_by_years_adds_up_to_the_cent()
    {
        var plan = new LoanPlan(12m, 100m, "monthly", 1, new DateOnly(2026, 8, 1));
        var overview = new LoanOverview([new LoanFigure(new DateOnly(2026, 7, 15), 1000m)], plan, 0m, new DateOnly(2026, 9, 10));
        var years = LoanParts.Years(overview);
        // August to December, then January to June of the next year
        Assert.Equal([2026, 2027], years.Select(y => y.Year));
        Assert.Equal((40.91m, 459.09m, 540.91m), (years[0].Interest, years[0].Principal, years[0].Left));
        Assert.Equal((18.07m, 540.91m, 0m), (years[1].Interest, years[1].Principal, years[1].Left));
        Assert.Equal((58.98m, 1000m), (years.Sum(y => y.Interest), years.Sum(y => y.Principal)));
        Assert.Equal((5, 6), (years[0].Months.Count, years[1].Months.Count));
    }

    [Fact]
    public async Task An_overdraft_and_a_loan_paid_off_show_only_what_applies()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var overdraft = await IdAsync(p.OkAsync(p.Post("/api/loans", new { name = "Dispo Beispiel", kind = "overdraft", currency = "EUR", amount = 1200m, asOf = Iso(Today), interestRate = 10m })));
        var page = await HtmlAsync(p, $"/wealth/loans/{overdraft}");
        Assert.Contains("1.200 € offen", page);
        Assert.Contains("Zinsen im Monat 10,00 € · im Jahr 120,00 €", page);
        foreach (var absent in new[] { "Schuldenfrei", "getilgt", "loan-years", "Mehr zahlen", "id=\"plan\"", "Was er kostet" }) Assert.DoesNotContain(absent, page);

        var paid = await NormalAsync(p);
        await p.OkAsync(p.Post($"/api/loans/{paid}/balances", new { amount = 0m, asOf = Iso(Today) }));
        page = await HtmlAsync(p, $"/wealth/loans/{paid}");
        Assert.Contains("0 € offen", page);
        Assert.Contains("abbezahlt", page);
        Assert.Contains("1.200 € von 1.200 € getilgt", page);
        foreach (var absent in new[] { "Nächste Rate", "Mehr zahlen", "Schuldenfrei" }) Assert.DoesNotContain(absent, page);
    }

    // 30 years of payments from last year on: a year before, the running one, four next and the rest
    [Fact]
    public async Task A_long_plan_folds_the_years_far_off_under_one_row_that_opens_in_place_and_the_switch_stands_above_the_details()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var first = new DateOnly(Today.Year - 1, 1, 1);
        var id = await IdAsync(p.OkAsync(p.Post("/api/loans", new
        {
            name = "Baukredit Beispiel", kind = "mortgage", currency = "EUR", amount = 80000m, asOf = Iso(first.AddDays(-1)), interestRate = 3.5m, payment = 480m, cycle = "monthly", firstPaymentOn = Iso(first),
        })));
        var page = await HtmlAsync(p, $"/wealth/loans/{id}");
        Assert.Contains("1 früheres Jahr", page);
        Assert.Matches(@"\d+ weitere Jahre", page);
        Assert.Contains("Rest 0 €", page);
        Assert.DoesNotContain("?year=" + Today.Year, page);                                                          // the running year is open, its months are there
        Assert.Contains("?year=" + (Today.Year + 1) + "#plan", page);
        Assert.Matches(@"Zinsen \d\.\d{3} € · Tilgung \d\.\d{3} €", page);                                          // a year in whole money
        Assert.Matches(@"Zinsen \d+,\d{2} € · Tilgung \d+,\d{2} €", page);                                              // a month to the cent
        var later = await HtmlAsync(p, $"/wealth/loans/{id}?year={Today.Year + 10}");
        Assert.Contains($".{Today.Year + 10}", later);

        // the switch is a row of its own before the folded details, which do not say it again
        var (row, details) = (page.IndexOf("role=\"switch\"", StringComparison.Ordinal), page.IndexOf(">Angaben<", StringComparison.Ordinal));
        Assert.True(row > 0 && details > row);
        Assert.DoesNotContain("zählt zum Vermögen", page);
    }
}
