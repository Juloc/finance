using System.Net;
using System.Text.Json;

namespace Finance.Tests;

/// <summary>The three looks of the loan, Vermögen and the accounts (this branch): each answers with the same figures, links keep the look, and the page to choose from opens them. Invented data (SEC-06).</summary>
public class LookTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly string[] All = ["a", "b", "c"];
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");

    private Task<Person> NewAsync() => app.NewPersonAsync("lk" + Guid.NewGuid().ToString("N")[..8]);
    private static async Task<Guid> IdAsync(Task<JsonElement> made) => (await made).GetProperty("id").GetGuid();

    private static async Task<string> HtmlAsync(Person p, string url)
    {
        var answer = await p.RawGetAsync(url, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        return WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(None)).Replace('\u00a0', ' ');
    }

    private static Task<Guid> LoanAsync(Person p) => IdAsync(p.OkAsync(p.Post("/api/loans", new
    {
        name = "Ratenkredit Beispiel", kind = "installment", currency = "EUR", amount = 1000m, asOf = Iso(Today), originalAmount = 1200m, interestRate = 12m, payment = 100m, cycle = "monthly",
        firstPaymentOn = Iso(new DateOnly(Today.Year, Today.Month, 1).AddMonths(1)),
    })));

    [Fact]
    public async Task Each_look_of_a_loan_says_the_same_and_keeps_itself()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        Assert.Contains("Noch kein Kredit", await HtmlAsync(p, "/looks"));
        var id = await LoanAsync(p);
        var choose = await HtmlAsync(p, "/looks");
        foreach (var look in All)
        {
            Assert.Contains($"/wealth/loans/{id}?look={look}", choose);
            var page = await HtmlAsync(p, $"/wealth/loans/{id}?look={look}");
            foreach (var figure in new[] { "1.000 € offen", "200 € von 1.200 € getilgt", "Auswahl", $"/wealth/loans/{id}/edit?look={look}" }) Assert.Contains(figure, page);
            // 500 once today: the same answer in every look
            Assert.Contains("5 Monate früher fertig, 43,43 € weniger Zinsen", await HtmlAsync(p, $"/wealth/loans/{id}?look={look}&extra=500&on={Iso(Today)}"));
        }
        // 400 more with every payment: three payments instead of eleven, 15,25 of interest instead of 58,98
        Assert.Contains("8 Monate früher fertig, 43,73 € weniger Zinsen", await HtmlAsync(p, $"/wealth/loans/{id}?look=c&how=every&extra=400&on={Iso(Today)}"));

        // the switch posts to the look and comes back to it
        var request = Person.Request(HttpMethod.Post, $"/wealth/loans/{id}?look=b", null, p.Cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["active"] = "0", ["_"] = "1" });
        Assert.Equal($"/wealth/loans/{id}?look=b", (await p.SendRawAsync(request)).Headers.Location?.OriginalString);

        var overdraft = await IdAsync(p.OkAsync(p.Post("/api/loans", new { name = "Dispo Beispiel mit einem sehr langen Namen", kind = "overdraft", currency = "EUR", amount = 1200m, asOf = Iso(Today), interestRate = 10m })));
        foreach (var look in All) Assert.Contains("1.200 € offen", await HtmlAsync(p, $"/wealth/loans/{overdraft}?look={look}"));
    }

    [Fact]
    public async Task Each_look_of_the_wealth_and_of_the_accounts_has_the_same_figures()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        foreach (var url in new[] { "/wealth", "/accounts" })
            foreach (var look in All) await HtmlAsync(p, $"{url}?look={look}");      // no data: the empty page, not an error

        var giro = await IdAsync(p.OkAsync(p.Post("/api/accounts", new { name = "Giro Beispiel", kind = "current", institution = "Beispielbank", currency = "EUR" })));
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = -250m, currency = "EUR", asOf = Iso(Today) }));
        var save = await IdAsync(p.OkAsync(p.Post("/api/accounts", new { name = "Tagesgeld Beispiel", kind = "savings", institution = "Musterbank", currency = "EUR" })));
        await p.OkAsync(p.Post($"/api/accounts/{save}/balances", new { amount = 5250m, currency = "EUR", asOf = Iso(Today) }));
        await LoanAsync(p);
        foreach (var look in All)
        {
            var wealth = await HtmlAsync(p, $"/wealth?look={look}");
            // 5.000 on the accounts less 1.000 owed
            foreach (var figure in new[] { "4.000 €", "5.250 €", $"look={look}" }) Assert.Contains(figure, wealth);
            // C has the things in one tray and no sums of the groups
            if (look != "c") Assert.Contains("5.000 €", wealth);
            var accounts = await HtmlAsync(p, $"/accounts?look={look}");
            // the savings account does not count toward the figure of the accounts until it is ticked
            foreach (var figure in new[] { "−250,00 €", "5.250,00 €", "Giro Beispiel", "Tagesgeld Beispiel", $"action=\"/accounts?look={look}\"" }) Assert.Contains(figure, accounts);
        }
        var parts = await HtmlAsync(p, "/wealth?look=b&off=debts");
        Assert.Contains("4.000 €", parts);

        // a tick in a look comes back to it
        var request = Person.Request(HttpMethod.Post, "/accounts?look=c", null, p.Cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["do"] = "count", ["id"] = giro.ToString(), ["_"] = "1" });
        Assert.Equal("/accounts?look=c", (await p.SendRawAsync(request)).Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Each_look_of_the_bookings_keeps_itself_and_says_the_money_of_the_accounts_shown()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        foreach (var look in All) await HtmlAsync(p, $"/bookings?look={look}");      // no data: the empty list, not an error
        var giro = await IdAsync(p.OkAsync(p.Post("/api/accounts", new { name = "Giro mit einem sehr langen Namen Beispiel", kind = "current", institution = "Beispielbank", currency = "EUR" })));
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = 250m, currency = "EUR", asOf = Iso(Today) }));
        await p.BookingAsync(giro, Iso(Today), -12m, "Laden Kopf");
        for (var i = 0; i < 14; i++)
        {
            var more = await p.AccountAsync("Konto " + i);
            await p.OkAsync(p.Post($"/api/accounts/{more}/balances", new { amount = 100m, currency = "EUR", asOf = Iso(Today) }));
        }
        var choose = await HtmlAsync(p, "/looks");
        foreach (var look in All)
        {
            Assert.Contains($"/bookings?look={look}", choose);
            var all = await HtmlAsync(p, $"/bookings?look={look}");
            foreach (var part in new[] { $"fin-head fin-{look}", "Laden Kopf", $"at=%2Fbookings&look={look}" }) Assert.Contains(part, all);
            var one = await HtmlAsync(p, $"/accounts/{giro}?look={look}");
            foreach (var part in new[] { $"fin-head fin-{look}", "Giro mit einem sehr langen Namen Beispiel", "Laden Kopf" }) Assert.Contains(part, one);
            Assert.Contains(look == "b" ? "reicht bis" : "Reicht bis", one);
            // the account's own page has no look
            Assert.DoesNotContain("fin-head", await HtmlAsync(p, $"/accounts/{giro}/details?look={look}"));
            // a search is the list's own page, in the same look, with the way out of it
            var searched = await HtmlAsync(p, $"/bookings?q=Kopf&look={look}");
            foreach (var part in new[] { "fin-searching", "value=\"Kopf\"", $"href=\"/bookings?look={look}\"" }) Assert.Contains(part, searched);
        }
        Assert.Contains("15 Konten", await HtmlAsync(p, "/bookings?look=b"));
        // B: the choice of accounts sends the list of that account
        var chosen = await HtmlAsync(p, $"/bookings?look=b&accountId={giro}");
        Assert.Contains("id=\"fin-accounts\"", chosen);
        Assert.Contains($"value=\"{giro}\" checked", chosen);
        // C: an account's own list leads back to all from its filter
        Assert.Contains("Alle Konten", await HtmlAsync(p, $"/bookings/filter?at=/accounts/{giro}&look=c"));
        // A: a key for all and one for each account, each keeping the look
        var keys = await HtmlAsync(p, "/bookings?look=a");
        Assert.Contains($"/bookings?accountId={giro}&look=a", keys);
        Assert.Contains("1.650,00 €", await HtmlAsync(p, "/bookings?look=b"));
        // C: the month before is the list of that month, and keeps the look
        var first = new DateOnly(Today.Year, Today.Month, 1).AddMonths(-1);
        var month = $"/bookings?from={Iso(first)}&to={Iso(first.AddMonths(1).AddDays(-1))}&look=c";
        Assert.Contains($"href=\"{month}\"", await HtmlAsync(p, "/bookings?look=c"));
        Assert.DoesNotContain("Laden Kopf", await HtmlAsync(p, month));
    }
}
