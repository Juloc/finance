using System.Net;
using System.Text.RegularExpressions;
using Finance.Loans;

namespace Finance.Tests;

/// <summary>
/// A loan from a contract ("Ist ein Kredit"): the plan's exact figures (an annuity, 0 % financing, a special repayment) and the pages as the browser gets them (the form prefilled from the contract, the link between loan and contract, the
/// contract's line with the remaining debt, the loan page's figures and what-if). Invented numbers only (SEC-06).
/// </summary>
public class LoanContractTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static string Ago(int days) => Today.AddDays(-days).ToString("yyyy-MM-dd");

    // ---- the plan (pure)

    /// <summary>The same rule as the schedule, written again on its own: the interest of a period is the balance times the rate over twelve, to the cent, half away from zero; the last payment is the balance and its interest.</summary>
    private static (int Payments, decimal Interest, decimal Last) Reference(decimal balance, decimal ratePercent, decimal payment)
    {
        (var n, var interest, var last) = (0, 0m, 0m);
        while (balance > 0)
        {
            var i = Math.Round(balance * ratePercent / 100m / 12m, 2, MidpointRounding.AwayFromZero);
            var paid = Math.Min(payment, balance + i);
            balance -= paid - i;
            (n, interest, last) = (n + 1, interest + i, paid);
        }
        return (n, interest, last);
    }

    [Fact]
    public void An_annuity_of_10000_at_5_percent_over_36_months_has_the_known_total_interest()
    {
        var plan = new LoanPlan(5m, 299.71m, "monthly", 1, D("2026-02-01"));      // the annuity payment of 10 000 at 5 % over 36 months, to the cent
        var schedule = Amortization.Build(10_000m, D("2026-01-15"), plan).Value;
        Assert.Equal(36, schedule.Rows.Count);
        Assert.Equal(789.54m, schedule.TotalInterest);
        Assert.Equal(299.69m, schedule.Rows[^1].Payment);                          // the last payment is the balance plus its interest
        Assert.Equal(D("2029-01-01"), schedule.PayoffOn);
        Assert.Equal(41.67m, schedule.Rows[0].Interest);                           // 10 000 x 5 % / 12 = 41.666..
        Assert.Equal((36, 789.54m, 299.69m), Reference(10_000m, 5m, 299.71m));
        // paid back is exactly what was borrowed
        Assert.Equal(10_000m, schedule.Rows.Sum(r => r.Principal));
        var overview = new LoanOverview([new LoanFigure(D("2026-01-15"), 10_000m)], plan, 0m, D("2027-01-02"));
        Assert.Equal((789.54m, 24), (overview.InterestPaid + overview.InterestLeft, overview.PaymentsLeft));
        Assert.Equal(6831.54m, overview.DebtToday);
        Assert.Equal(overview.InterestPaid + overview.InterestLeft, overview.TotalCost);
    }

    [Fact]
    public void A_zero_percent_financing_pays_only_principal()
    {
        var plan = new LoanPlan(0m, 100m, "monthly", 1, D("2026-02-01"));
        var schedule = Amortization.Build(1_200m, D("2026-01-15"), plan).Value;
        Assert.Equal(12, schedule.Rows.Count);
        Assert.Equal(0m, schedule.TotalInterest);
        Assert.All(schedule.Rows, r => Assert.Equal(r.Payment, r.Principal));
        Assert.Equal(D("2027-01-01"), schedule.PayoffOn);
        var overview = new LoanOverview([new LoanFigure(D("2026-01-15"), 1_200m)], plan, 15m, D("2026-06-10"));
        Assert.Equal((0m, 0m, 15m), (overview.InterestPaid, overview.InterestLeft, overview.TotalCost));      // the fees are the whole cost
        Assert.Equal(700m, overview.DebtToday);
    }

    [Fact]
    public void A_special_repayment_shortens_the_plan_and_lowers_the_interest()
    {
        var plan = new LoanPlan(5m, 299.71m, "monthly", 1, D("2026-02-01"));
        var overview = new LoanOverview([new LoanFigure(D("2026-01-15"), 10_000m)], plan, 0m, D("2027-01-02"));
        var effect = overview.WithExtra(2_000m, D("2027-01-02"))!;
        Assert.Equal(D("2029-01-01"), effect.OldPayoffOn);
        Assert.Equal(D("2028-06-01"), effect.NewPayoffOn);                         // 17 payments from 4 831.54, each on the 1st
        Assert.Equal(4831.54m, effect.DebtAfter);
        Assert.Equal(7, effect.PaymentsSaved);
        Assert.Equal(361.48m - 180.46m, effect.InterestSaved);                    // 789.54 - 428.06 still to pay, against the interest of the shorter plan
        Assert.Equal((17, 180.46m), (Reference(4_831.54m, 5m, 299.71m).Payments, Reference(4_831.54m, 5m, 299.71m).Interest));
        // paying it all at once saves all the interest still to come and ends the loan that day
        var all = overview.WithExtra(7_000m, D("2027-01-02"))!;
        Assert.Equal((D("2027-01-02"), 0m, 361.48m), (all.NewPayoffOn, all.DebtAfter, all.InterestSaved));
        Assert.Null(overview.WithExtra(0m, D("2027-01-02")));
    }

    [Fact]
    public void A_new_stated_figure_rebases_the_interest_paid_and_the_chart_keeps_the_stated_points()
    {
        var plan = new LoanPlan(5m, 299.71m, "monthly", 1, D("2026-02-01"));
        var overview = new LoanOverview([new LoanFigure(D("2026-01-15"), 10_000m), new LoanFigure(D("2026-06-20"), 7_000m)], plan, 0m, D("2026-09-10"));
        Assert.Equal(D("2026-01-15"), overview.SinceOn);
        Assert.Equal(2, overview.Points.Count(p => p.Stated));
        Assert.Contains(overview.ChartPoints(5), p => p.Stated && p.Amount == 7_000m);
        // the payments of the first stretch end at the second figure; the second stretch carries on from 7 000
        Assert.Equal(5, overview.Payments.Count(p => p.Row.Day <= D("2026-06-20")));
        Assert.True(overview.Payments.Where(p => p.Row.Day > D("2026-06-20")).First().Row.Interest == Math.Round(7_000m * 5m / 100m / 12m, 2, MidpointRounding.AwayFromZero));
    }

    // ---- the pages

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("loanc" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private static async Task<Guid> ContractAsync(Person p, string name = "Kredit Beispiel Bank") =>
        (await p.OkAsync(p.Post("/api/contracts", new { name, amount = 299.71m, currency = "EUR", cycle = "monthly", anchorOn = Ago(60) }))).GetProperty("id").GetGuid();

    [Fact]
    public async Task Ist_ein_Kredit_prefills_the_form_from_the_contract_and_saving_links_loan_and_contract()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var contract = await ContractAsync(p);

        // the entries: the contract's page and its row in the list
        Assert.Contains($"/wealth/loans/new?contract={contract:D}", (await GetAsync(p, $"/contracts/{contract}")).Html);
        Assert.Contains($"/wealth/loans/new?contract={contract:D}", (await GetAsync(p, "/contracts")).Html);

        // the form: name, payment and first day from the contract, the contract carried along, both ways to state the debt, and a plain word that one is needed
        var form = await GetAsync(p, $"/wealth/loans/new?contract={contract}");
        Assert.Equal(HttpStatusCode.OK, form.Status);
        Assert.Contains("Kredit Beispiel Bank", form.Html);
        Assert.Contains("299,71", form.Html);
        Assert.Matches("name=\"contractId\"[^>]*" + contract.ToString("D") + "|" + contract.ToString("D") + "[^>]*name=\"contractId\"", form.Html);
        Assert.Contains(Ago(60), form.Html);
        Assert.Contains("name=\"originalAmount\"", form.Html);
        Assert.Contains("Ohne eines von beiden kann der Plan nicht rechnen", form.Html);

        // neither the remaining debt nor the original amount: refused, with the field named
        var none = await PostAsync(p, "/wealth/loans/new", ("name", "Kredit Beispiel Bank"), ("kind", "installment"), ("currency", "EUR"), ("contractId", contract.ToString("D")), ("interestRate", "5"), ("payment", "299,71"), ("cycle", "monthly"), ("interval", "1"), ("firstPaymentOn", Ago(60)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.Status);
        Assert.Equal(0, (await p.OkAsync(p.Get("/api/loans"))).GetProperty("items").GetArrayLength());

        // the original amount and the start day: the plan rolls from the start to today
        var saved = await PostAsync(p, "/wealth/loans/new", ("name", "Kredit Beispiel Bank"), ("kind", "installment"), ("currency", "EUR"), ("contractId", contract.ToString("D")), ("interestRate", "5"), ("payment", "299,71"), ("cycle", "monthly"), ("interval", "1"),
            ("firstPaymentOn", Ago(60)), ("originalAmount", "10000"), ("startOn", Ago(90)));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        var loan = (await p.OkAsync(p.Get("/api/loans"))).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(contract, loan.GetProperty("contractId").GetGuid());
        Assert.Equal("installment", loan.GetProperty("kind").GetString());
        var debt = decimal.Parse(loan.GetProperty("debt").GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(debt, 9_000m, 9_999m);                                      // some payments are behind us, so less than the original

        // the contract's page says what is left and leads to the loan; no second loan for the same contract
        var page = (await GetAsync(p, $"/contracts/{contract}")).Html;
        Assert.Contains("Kredit: Restschuld", page);
        Assert.Contains($"href=\"/wealth/loans/{loan.GetProperty("id").GetGuid():D}\"", page);
        Assert.Contains("abbezahlt am", page);
        Assert.DoesNotContain("loans/new?contract", page);
        Assert.Equal(HttpStatusCode.Conflict, (await GetAsync(p, $"/wealth/loans/new?contract={contract}")).Status);

        // it counts as a debt under Vermögen
        var worth = (await GetAsync(p, "/wealth")).Html;
        Assert.Contains("Kredit Beispiel Bank", worth);
    }

    [Fact]
    public async Task The_loan_page_shows_the_chart_the_figures_the_split_per_payment_and_the_special_repayment_without_storing_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var id = (await p.OkAsync(p.Post("/api/loans", new { name = "Haus Beispiel", kind = "mortgage", currency = "EUR", amount = 100_000m, asOf = Ago(30), interestRate = 3.5m, payment = 600m, cycle = "monthly", firstPaymentOn = Ago(10) }))).GetProperty("id").GetGuid();
        var page = await GetAsync(p, $"/wealth/loans/{id}");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("plan-chart", page.Html);
        Assert.Contains("Zinsen bisher", page.Html);
        Assert.Contains("Zinsen noch", page.Html);
        Assert.Contains("Gesamtkosten", page.Html);
        Assert.Contains("Raten übrig", page.Html);
        Assert.Contains("Zinsen ", page.Html);
        Assert.Contains("Mehr Raten", page.Html);                                   // a mortgage has hundreds of payments: the list is paged
        var more = await GetAsync(p, $"/wealth/loans/{id}?rows=36");
        Assert.True(Regex.Matches(more.Html, "Tilgung").Count > Regex.Matches(page.Html, "Tilgung").Count);

        var extra = await GetAsync(p, $"/wealth/loans/{id}?extra=10000&on={Today:yyyy-MM-dd}");
        Assert.Contains("Zinsen gespart", extra.Html);
        Assert.Contains("Nur gerechnet, nichts gespeichert", extra.Html);
        var wrong = await GetAsync(p, $"/wealth/loans/{id}?extra=abc");
        Assert.Contains("Betrag oder Tag stimmen nicht", wrong.Html);
        // nothing was stored: still one figure
        Assert.Equal(1, (await p.OkAsync(p.Get($"/api/loans/{id}"))).GetProperty("figures").GetArrayLength());
    }

    [Fact]
    public async Task An_overdraft_and_a_zero_percent_loan_are_kinds_of_their_own()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        // an overdraft: a rate and a balance, no plan; its page shows the interest on the balance
        var dispo = (await p.OkAsync(p.Post("/api/loans", new { name = "Dispo Beispiel", kind = "overdraft", currency = "EUR", amount = 1200m, asOf = Ago(1), interestRate = 12m }))).GetProperty("id").GetGuid();
        var page = (await GetAsync(p, $"/wealth/loans/{dispo}")).Html;
        Assert.Contains("Zinsen im Monat", page);
        Assert.Contains("12,00 €", page);                                           // 1 200 x 12 % / 12
        Assert.Contains("144,00 €", page);                                          // a year
        // a payment without a rate is still no plan
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/loans", new { name = "Halb", kind = "installment", currency = "EUR", amount = 100m, asOf = Ago(1), interestRate = 5m })).Status);
        // 0 %: no rate to enter, the whole payment is principal
        var zero = (await p.OkAsync(p.Post("/api/loans", new { name = "Sofa Beispiel", kind = "zero", currency = "EUR", amount = 1200m, asOf = Ago(1), payment = 100m, cycle = "monthly", firstPaymentOn = Ago(-5) }))).GetProperty("id").GetGuid();
        var row = await p.OkAsync(p.Get($"/api/loans/{zero}"));
        Assert.Equal("0", row.GetProperty("rate").GetString()!.TrimEnd('0', '.').PadLeft(1, '0'));
        Assert.Equal("0", row.GetProperty("interestLeft").GetString()!.TrimEnd('0', '.').PadLeft(1, '0'));
    }
}
