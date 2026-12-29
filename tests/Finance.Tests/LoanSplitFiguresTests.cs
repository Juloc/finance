using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Finance.Loans;

namespace Finance.Tests;

/// <summary>
/// A loan payment as interest and principal, on a real PostgreSQL (ARCHITECTURE 15.12): the switch "Kreditraten aufteilen" and its page, the details of the booking (always, also with the switch off, also for a reader of a shared
/// account), the analysis (the interest is spending in the booking's category, the principal is "Schulden abgebaut", off as before) and the month of Start. Invented loans and days only (SEC-06).
/// </summary>
public partial class LoanSplitFiguresTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly CultureInfo De = CultureScope.Named("de-DE");
    private const decimal Payment = 299.71m;

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("lsplit" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    private static async Task<HttpStatusCode> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return (await p.SendRawAsync(request)).StatusCode;
    }

    private static Task<HttpStatusCode> SwitchAsync(Person p, bool on) => PostAsync(p, "/settings/figures", on ? [("loans.split", "1")] : []);

    private static decimal Num(JsonElement total) => decimal.Parse(total.GetProperty("amount").GetString()!, CultureInfo.InvariantCulture);

    /// <summary>A loan of 10 000 at 5 % stated on <paramref name="asOf"/>, paid <see cref="Payment"/> a month from <paramref name="first"/>, with the contract that expects the payments (the loan is linked to it); the contract.</summary>
    private static async Task<(Guid Contract, LoanSplit Plan)> LoanAsync(Person p, DateOnly asOf, DateOnly first)
    {
        var contract = (await p.OkAsync(p.Post("/api/contracts", new { name = "Kredit Beispiel Bank", amount = Payment, currency = "EUR", cycle = "monthly", anchorOn = first.ToString("yyyy-MM-dd") }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Post("/api/loans", new
        {
            name = "Kredit Beispiel Bank", kind = "installment", currency = "EUR", amount = 10_000m, asOf = asOf.ToString("yyyy-MM-dd"), interestRate = 5m, payment = Payment, cycle = "monthly", firstPaymentOn = first.ToString("yyyy-MM-dd"), contractId = contract,
        }));
        return (contract, new LoanSplit([new LoanFigure(asOf, 10_000m)], new LoanPlan(5m, Payment, "monthly", 1, first)));
    }

    private static async Task<Guid> PaymentAsync(Person p, Guid account, string day, Guid contract, Guid? category = null)
    {
        var id = await p.BookingAsync(account, day, -Payment, "Kredit Beispiel Bank");
        await p.DoneAsync(p.Put($"/api/bookings/{id}/contract", new { contractId = contract }));
        if (category is not null) await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = category }));
        return id;
    }

    private static async Task<Dictionary<string, Guid>> TreeAsync(Person p) =>
        (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());

    private static string Shown(decimal v) => v.ToString("N2", De) + " €";

    [Fact]
    public async Task The_switch_is_on_by_default_is_a_person_setting_and_has_its_page()
    {
        FinanceApp.SkipIfMissing();
        var (a, b) = (await PersonAsync(), await PersonAsync());
        var page = await GetAsync(a, "/settings/figures");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Kreditraten aufteilen", page.Html);
        Assert.Matches("name=\"loans.split\"[^>]*checked|checked[^>]*name=\"loans.split\"", page.Html);          // on until the person turns it off
        Assert.Equal(HttpStatusCode.SeeOther, await SwitchAsync(a, false));
        Assert.DoesNotMatch("name=\"loans.split\"[^>]*checked|checked[^>]*name=\"loans.split\"", (await GetAsync(a, "/settings/figures")).Html);
        Assert.Matches("name=\"loans.split\"[^>]*checked|checked[^>]*name=\"loans.split\"", (await GetAsync(b, "/settings/figures")).Html);      // the other person's own switch is untouched
        Assert.Equal(HttpStatusCode.SeeOther, await SwitchAsync(a, true));
        Assert.Matches("name=\"loans.split\"[^>]*checked|checked[^>]*name=\"loans.split\"", (await GetAsync(a, "/settings/figures")).Html);
    }

    [Fact]
    public async Task The_page_of_the_switch_shows_on_the_payment_of_an_own_loan_what_it_does()
    {
        FinanceApp.SkipIfMissing();
        var (p, other) = (await PersonAsync(), await PersonAsync());
        var today = DateOnly.FromDateTime(DateTime.Now);
        var (_, plan) = await LoanAsync(p, today.AddMonths(-3), today.AddMonths(-2));
        var split = plan.Of(today, Payment)!;
        var on = (await GetAsync(p, "/settings/figures")).Html;
        Assert.Contains(Shown(split.Interest), on);
        Assert.Contains(Shown(split.Principal), on);
        Assert.Equal(HttpStatusCode.SeeOther, await SwitchAsync(p, false));
        var off = (await GetAsync(p, "/settings/figures")).Html;
        Assert.Contains(Shown(Payment), off);
        Assert.DoesNotContain(Shown(split.Principal), off);
        Assert.DoesNotContain("Kredit Beispiel Bank", (await GetAsync(other, "/settings/figures")).Html);      // a loan of someone else is never the example
    }

    [Fact]
    public async Task The_details_show_interest_and_principal_for_a_loan_payment_also_with_the_switch_off_and_nothing_for_other_bookings()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var (contract, plan) = await LoanAsync(p, D("2026-01-15"), D("2026-02-01"));
        var payment = await PaymentAsync(p, account, "2026-10-02", contract);
        var other = await p.BookingAsync(account, "2026-10-03", -12m, "Kiosk Beispiel");
        var split = plan.Of(D("2026-10-02"), -Payment)!;
        var text = Finance.Pages.PlanText.Together($"davon Zinsen {Shown(split.Interest)} · Tilgung {Shown(split.Principal)}");
        Assert.Equal(Payment, split.Interest + split.Principal);
        Assert.Contains(text, (await GetAsync(p, $"/bookings/{payment}")).Html);
        Assert.Contains(text, (await GetAsync(p, $"/bookings/{payment}/edit")).Html);
        Assert.DoesNotContain("davon Zinsen", (await GetAsync(p, $"/bookings/{other}")).Html);
        await SwitchAsync(p, false);
        Assert.Contains(text, (await GetAsync(p, $"/bookings/{payment}")).Html);          // the details always show it
    }

    [Fact]
    public async Task A_reader_of_a_shared_account_sees_the_same_split_and_no_loan()
    {
        FinanceApp.SkipIfMissing();
        var owner = await PersonAsync();
        var viewer = await PersonAsync();
        var account = await owner.AccountAsync("Gemeinsam");
        var (contract, plan) = await LoanAsync(owner, D("2026-01-15"), D("2026-02-01"));
        var payment = await PaymentAsync(owner, account, "2026-10-02", contract);
        await app.ShareAsync(owner, account, viewer, "viewer");
        var split = plan.Of(D("2026-10-02"), -Payment)!;
        var seen = await GetAsync(viewer, $"/bookings/{payment}");
        Assert.Equal(HttpStatusCode.OK, seen.Status);
        Assert.Contains(Finance.Pages.PlanText.Together($"davon Zinsen {Shown(split.Interest)} · Tilgung {Shown(split.Principal)}"), seen.Html);
        Assert.DoesNotContain("Kredit Beispiel Bank", (await GetAsync(viewer, "/wealth")).Html);            // the loan itself is the owner's
    }

    private async Task<(Person P, Guid Account, LoanSplit Plan, PaymentSplit October, PaymentSplit November, Dictionary<string, Guid> Tree)> AnalysisWorldAsync()
    {
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var tree = await TreeAsync(p);
        var (contract, plan) = await LoanAsync(p, D("2026-01-15"), D("2026-02-01"));
        await PaymentAsync(p, account, "2026-10-02", contract, tree["leisure"]);
        await PaymentAsync(p, account, "2026-11-02", contract, tree["leisure"]);
        var single = await p.BookingAsync(account, "2026-10-10", -100m, "Markt Beispiel");
        await p.OkAsync(p.Put($"/api/bookings/{single}/category", new { categoryId = tree["food"] }));
        await p.BookingAsync(account, "2026-11-15", 1000m, "Gehalt Beispiel");
        return (p, account, plan, plan.Of(D("2026-10-02"), -Payment)!, plan.Of(D("2026-11-02"), -Payment)!, tree);
    }

    private const string Range = "period=custom&from=2026-10-01&to=2026-11-30&compare=0";

    [Fact]
    public async Task The_analysis_counts_the_interest_as_spending_and_the_principal_as_debt_paid_down_and_the_switch_off_is_as_before()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, october, november, tree) = await AnalysisWorldAsync();
        var (interest, principal) = (october.Interest + november.Interest, october.Principal + november.Principal);
        var on = await p.OkAsync(p.Get($"/api/analysis?{Range}"));
        var figures = on.GetProperty("figures");
        Assert.Equal(100m + interest, Num(figures.GetProperty("spending")));
        Assert.Equal(principal, Num(figures.GetProperty("debt")));
        Assert.Equal(1000m - 100m - interest, Num(figures.GetProperty("saved")));                      // what is left over includes what paid the debt down
        var leisure = on.GetProperty("categories").EnumerateArray().Single(c => c.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.GetGuid() == tree["leisure"]);
        Assert.Equal(interest, Num(leisure.GetProperty("total")));                                      // the interest is spending in the booking's category
        var days = on.GetProperty("byMonth").EnumerateArray().ToDictionary(m => m.GetProperty("bucket").GetString()!, m => Num(m.GetProperty("spending")));      // two months: a bar for each day
        Assert.Equal(october.Interest, days["2026-10-02"]);
        Assert.Equal(november.Interest, days["2026-11-02"]);
        Assert.Equal(100m, days["2026-10-10"]);

        await SwitchAsync(p, false);
        var off = (await p.OkAsync(p.Get($"/api/analysis?{Range}"))).GetProperty("figures");
        Assert.Equal(100m + 2 * Payment, Num(off.GetProperty("spending")));
        Assert.True(!off.TryGetProperty("debt", out var debt) || debt.ValueKind == JsonValueKind.Null);
        Assert.Equal(1000m - 100m - 2 * Payment, Num(off.GetProperty("saved")));
    }

    [Fact]
    public async Task A_booking_with_no_loan_or_a_split_booking_is_counted_whole()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var contract = (await p.OkAsync(p.Post("/api/contracts", new { name = "Streaming Beispiel", amount = 10m, currency = "EUR", cycle = "monthly", anchorOn = "2026-10-05" }))).GetProperty("id").GetGuid();
        var id = await p.BookingAsync(account, "2026-10-05", -10m, "Streaming Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{id}/contract", new { contractId = contract }));
        var figures = (await p.OkAsync(p.Get($"/api/analysis?{Range}"))).GetProperty("figures");
        Assert.Equal(10m, Num(figures.GetProperty("spending")));
        Assert.True(!figures.TryGetProperty("debt", out var debt) || debt.ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task Start_counts_only_the_interest_as_out_and_the_principal_as_saved_this_month()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var today = DateOnly.FromDateTime(DateTime.Now);
        var first = new DateOnly(today.Year, today.Month, 1);
        var (contract, plan) = await LoanAsync(p, first.AddMonths(-4), first.AddMonths(-3));
        await PaymentAsync(p, account, first.ToString("yyyy-MM-dd"), contract);
        await p.BookingAsync(account, first.ToString("yyyy-MM-dd"), 2000m, "Gehalt Beispiel");
        var split = plan.Of(first, -Payment)!;

        var on = (await p.OkAsync(p.Get("/api/start"))).GetProperty("thisMonth").GetProperty("figures");
        Assert.Equal(split.Interest, Num(on.GetProperty("spending")));
        Assert.Equal(Math.Round((2000m - split.Interest) / 2000m, 4), decimal.Parse(on.GetProperty("savingsRate").GetString()!, CultureInfo.InvariantCulture));

        await SwitchAsync(p, false);
        var off = (await p.OkAsync(p.Get("/api/start"))).GetProperty("thisMonth").GetProperty("figures");
        Assert.Equal(Payment, Num(off.GetProperty("spending")));
        Assert.Equal(Math.Round((2000m - Payment) / 2000m, 4), decimal.Parse(off.GetProperty("savingsRate").GetString()!, CultureInfo.InvariantCulture));
    }

    [GeneratedRegex("href=\"(/overview\\?[^\"]*)\"")]
    private static partial Regex Listed();

    /// <summary>The "Summe" of an overview page, without its sign.</summary>
    private static async Task<decimal> TotalAsync(Person p, string url)
    {
        var (status, html) = await GetAsync(p, url);
        Assert.Equal(HttpStatusCode.OK, status);
        html = WebUtility.HtmlDecode(html);
        if (html.Contains("Zu dieser Auswahl gibt es keine Buchungen.")) return 0m;
        var at = html.IndexOf("Kennzahlen der Buchungen", StringComparison.Ordinal);
        var found = Regex.Match(html[at..], @"([\d.]+,\d\d)\s€");
        return decimal.Parse(found.Groups[1].Value, NumberStyles.Number, De);
    }

    private static JsonElement? Node(JsonElement nodes, string[] ids)
    {
        foreach (var n in nodes.EnumerateArray())
        {
            var id = n.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            if (ids.Contains(id)) return n;
            if (n.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array && Node(children, ids) is { } below) return below;
        }
        return null;
    }

    /// <summary>Every link of the analysis page leads to an overview whose total is the figure of the analysis it stands beside.</summary>
    private static async Task<int> LinksAgreeAsync(Person p, string segment, string query)
    {
        var analysis = await p.OkAsync(p.Get($"/api/analysis?{query}&compare=0"));
        var figures = analysis.GetProperty("figures");
        var html = (await GetAsync(p, "/analysis" + segment)).Html;
        var links = Listed().Matches(html).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Distinct().ToList();
        foreach (var link in links)
        {
            var parts = link[(link.IndexOf('?') + 1)..].Split('&').Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => Uri.UnescapeDataString(x[1]));
            var expected = parts["direction"] == "in" ? Num(figures.GetProperty("income"))
                : parts.ContainsKey("categoryIds") || parts.ContainsKey("uncategorised")
                    ? Num(Node(analysis.GetProperty("categories"), parts.TryGetValue("categoryIds", out var ids) ? ids.Split(',') : [""])!.Value.GetProperty("total"))
                    : Num(figures.GetProperty("spending"));
            Assert.True(expected == await TotalAsync(p, link), $"{link}: {await TotalAsync(p, link)} instead of {expected}");
        }
        return links.Count;
    }

    [Fact]
    public async Task The_total_of_every_link_of_the_analysis_is_the_figure_it_stands_beside_and_a_row_says_what_it_leaves_out()
    {
        FinanceApp.SkipIfMissing();
        var (p, other) = (await PersonAsync(), await PersonAsync());
        var today = DateOnly.FromDateTime(DateTime.Now);
        var month = new DateOnly(today.Year, today.Month, 1);
        var last = month.AddMonths(-1);
        var account = await p.AccountAsync("Giro");
        var tree = await TreeAsync(p);
        var (contract, plan) = await LoanAsync(p, month.AddMonths(-5), month.AddMonths(-4));
        foreach (var day in new[] { last, month }) await PaymentAsync(p, account, day.ToString("yyyy-MM-dd"), contract, tree["leisure"]);
        var single = await p.BookingAsync(account, month.ToString("yyyy-MM-dd"), -100m, "Markt Beispiel");
        await p.OkAsync(p.Put($"/api/bookings/{single}/category", new { categoryId = tree["food"] }));
        await p.BookingAsync(account, last.ToString("yyyy-MM-dd"), -40m, "Kiosk Beispiel");
        await p.BookingAsync(account, month.ToString("yyyy-MM-dd"), 2000m, "Gehalt Beispiel");
        // somebody else's loan and payments are theirs alone
        var theirs = await other.AccountAsync("Fremd");
        var (their, _) = await LoanAsync(other, month.AddMonths(-5), month.AddMonths(-4));
        await PaymentAsync(other, theirs, month.ToString("yyyy-MM-dd"), their);
        var split = plan.Of(month, -Payment)!;

        (string Segment, string Query)[] periods =
        [
            ("", "period=month"),
            ($"/p%3Dmonth%26at%3D{last:yyyy-MM-dd}", $"period=month&at={last:yyyy-MM-dd}"),
            ("/p%3Dyear", "period=year"),
        ];
        foreach (var on in new[] { true, false })
        {
            await SwitchAsync(p, on);
            foreach (var (segment, query) in periods) Assert.True(await LinksAgreeAsync(p, segment, query) >= 2);
            var spent = Num((await p.OkAsync(p.Get("/api/analysis?period=month&compare=0"))).GetProperty("figures").GetProperty("spending"));
            Assert.Equal(100m + (on ? split.Interest : Payment), spent);
            var url = $"/overview?direction=out&from={month:yyyy-MM-dd}&to={today:yyyy-MM-dd}&counted=1&notSavings=1";
            Assert.Equal(spent, await TotalAsync(p, url));
            var list = WebUtility.HtmlDecode((await GetAsync(p, url)).Html);
            var words = $"Nur Zinsen; {Shown(split.Principal)} Tilgung gelten als zurückgelegt";
            if (on) Assert.Contains(words, list); else Assert.DoesNotContain("Nur Zinsen", list);
            // the list without "counted" shows the payment whole
            Assert.DoesNotContain("Nur Zinsen", (await GetAsync(p, $"/overview?contractId={contract}")).Html);
        }
    }
}
