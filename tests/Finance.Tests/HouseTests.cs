using System.Globalization;
using System.Net;
using System.Text.Json;
using Base.Data;

namespace Finance.Tests;

/// <summary>The contracts of a property and its page on a real PostgreSQL (ARCHITECTURE 15.13). Invented names and amounts only.</summary>
public class HouseTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly CultureInfo De = CultureScope.Named("de-DE");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("house" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, (await r.Content.ReadAsStringAsync(None)).Replace('\u00a0', ' '));
    }

    private static async Task<HttpStatusCode> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return (await p.SendRawAsync(request)).StatusCode;
    }

    private static string Shown(decimal v) => v.ToString("N2", De) + " €";

    private static DateOnly Month(int back, int day = 5) { var t = DateOnly.FromDateTime(DateTime.Now); return new DateOnly(t.Year, t.Month, day).AddMonths(-back); }

    private static async Task<Guid> FlatAsync(Person p, string kind = "real_estate") =>
        (await p.OkAsync(p.Post("/api/assets", new { name = "Wohnung Beispiel", kind, currency = "EUR", amount = 250_000m, valuedOn = Month(30).ToString("yyyy-MM-dd"), purchasePrice = 200_000m,
            facts = kind == "real_estate" ? (object)new { areaM2 = 80m, usage = "let", purchaseCosts = 20_000m } : new { } }))).GetProperty("id").GetGuid();

    private static async Task<Guid> ContractAsync(Person p, string name, decimal amount, string direction = "expense") =>
        (await p.OkAsync(p.Post("/api/contracts", new { name, amount, currency = "EUR", cycle = "monthly", anchorOn = Month(14).ToString("yyyy-MM-dd"), direction }))).GetProperty("id").GetGuid();

    private static async Task<Guid> PaidAsync(Person p, Guid account, Guid contract, DateOnly day, decimal amount, string name)
    {
        var id = await p.BookingAsync(account, day.ToString("yyyy-MM-dd"), amount, name);
        await p.DoneAsync(p.Put($"/api/bookings/{id}/contract", new { contractId = contract }));
        return id;
    }

    [Fact]
    public async Task The_sums_of_the_page_are_those_of_the_pages_they_lead_to_with_a_refund_a_split_and_without_another_currency()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro Beispiel");
        var flat = await FlatAsync(p);
        var cost = await ContractAsync(p, "Hausgeld Beispiel", 200m);
        var rent = await ContractAsync(p, "Miete Beispiel", 900m, "income");
        Guid first = default;
        for (var m = 1; m <= 13; m++)
        {
            var paid = await PaidAsync(p, account, cost, Month(m), -200m, "Hausgeld Beispiel");
            await PaidAsync(p, account, rent, Month(m), 900m, "Miete Beispiel");
            if (m == 2) first = paid;
        }
        var refund = await p.BookingAsync(account, Month(2, 20).ToString("yyyy-MM-dd"), 50m, "Hausgeld Beispiel");     // a refund belongs to the contract through what it refunds
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = first }));
        await p.DoneAsync(p.Put($"/api/bookings/{first}/lines", new { lines = new object[] { new { amount = -120m, note = "" }, new { amount = -80m, note = "" } } }));
        Assert.Equal(HttpStatusCode.OK, (await p.Put($"/api/assets/{flat}/contracts", new { contracts = new[] { cost, rent } })).Status);

        var page = (await GetAsync(p, $"/wealth/assets/{flat}")).Html;
        Assert.Contains(Shown(2350m), page);                       // 12 × 200, the refund of 50 taken off
        Assert.Contains(Shown(10_800m), page);                     // 12 × 900
        Assert.Contains("4,91 %", page);                           // 10 800 of 220 000
        Assert.Contains("3,84 %", page);                           // (10 800 − 2 350) of 220 000
        Assert.Contains("href=\"/contracts/" + cost + "\"", page);
        Assert.DoesNotContain("contractId=" + cost, page);        // with a refund in it there is no address of exactly these bookings
        var link = System.Text.RegularExpressions.Regex.Match(page, "href=\"(/overview\\?[^\"]*contractId=" + rent + "[^\"]*)\"").Groups[1].Value;
        Assert.NotEqual("", link);
        var overview = (await GetAsync(p, WebUtility.HtmlDecode(link))).Html;
        Assert.Contains("10.800,00", overview);
        // an account left out of the spending: its bookings are still the property's, here and behind the link
        await app.Db.ExecAsync("update accounts set in_spending = false where id = $1", None, account);
        var apart = (await GetAsync(p, $"/wealth/assets/{flat}")).Html;
        Assert.Contains(Shown(2350m), apart);
        Assert.Contains(Shown(10_800m), apart);
        Assert.Contains("10.800,00", (await GetAsync(p, WebUtility.HtmlDecode(link))).Html);
        await app.Db.ExecAsync("update accounts set in_spending = true where id = $1", None, account);

        // the loan of a contract is no running cost of its own
        var rate = await ContractAsync(p, "Rate Beispiel", 500m);
        var loan = (await p.OkAsync(p.Post("/api/loans", new { name = "Baudarlehen Beispiel", kind = "mortgage", currency = "EUR", amount = 100_000m, asOf = Month(14).ToString("yyyy-MM-dd"), interestRate = 3m, payment = 500m, cycle = "monthly", firstPaymentOn = Month(13).ToString("yyyy-MM-dd"), contractId = rate }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Put($"/api/assets/{flat}/debts", new { debts = new[] { new { loanId = loan, allocationPercent = 100m } } }));
        for (var m = 1; m <= 13; m++) await PaidAsync(p, account, rate, Month(m), -500m, "Rate Beispiel");
        var (status, refused) = await p.Put($"/api/assets/{flat}/contracts", new { contracts = new[] { cost, rent, rate } });
        Assert.Equal((HttpStatusCode.BadRequest, "asset.loan_contract"), (status, refused.GetProperty("error").GetString()));
        var with = (await GetAsync(p, $"/wealth/assets/{flat}")).Html;
        Assert.Contains("Zinsen Baudarlehen Beispiel", with);
        Assert.Contains("In dein Eigentum geflossen", with);
        Assert.DoesNotContain("Rate Beispiel</span>", with);
        Assert.Contains("contractId=" + rate, with);

        // a contract in another currency is left out and said
        var usd = await p.AccountAsync("Dollar Beispiel", "USD");
        var dollar = (await p.OkAsync(p.Post("/api/contracts", new { name = "Dollar Beispiel", amount = 77m, currency = "USD", cycle = "monthly", anchorOn = Month(14).ToString("yyyy-MM-dd") }))).GetProperty("id").GetGuid();
        var paidDollar = (await p.OkAsync(p.Post("/api/bookings", new { accountId = usd, day = Month(3, 9).ToString("yyyy-MM-dd"), amount = -77m, currency = "USD", counterparty = "Dollar Beispiel" }))).GetProperty("id").GetGuid();
        await p.DoneAsync(p.Put($"/api/bookings/{paidDollar}/contract", new { contractId = dollar }));
        await p.OkAsync(p.Put($"/api/assets/{flat}/contracts", new { contracts = new[] { cost, rent, dollar } }));
        var foreign = (await GetAsync(p, $"/wealth/assets/{flat}")).Html;
        Assert.Contains("andere Währung nicht mitgezählt", foreign);
        Assert.DoesNotContain("77,00", foreign);
    }

    [Fact]
    public async Task Another_persons_asset_contract_or_loan_is_refused_and_deleting_a_contract_or_the_asset_takes_the_links()
    {
        FinanceApp.SkipIfMissing();
        var (p, other) = (await PersonAsync(), await PersonAsync());
        var (flat, theirs) = (await FlatAsync(p), await FlatAsync(other));
        var (mine, foreign) = (await ContractAsync(p, "Hausgeld Beispiel", 200m), await ContractAsync(other, "Fremd Beispiel", 10m));
        Assert.Equal(HttpStatusCode.NotFound, (await p.Put($"/api/assets/{flat}/contracts", new { contracts = new[] { foreign } })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await p.Put($"/api/assets/{theirs}/contracts", new { contracts = new[] { mine } })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, $"/wealth/assets/{theirs}/contracts")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, $"/wealth/assets/{theirs}")).Status);
        var loan = (await other.OkAsync(other.Post("/api/loans", new { name = "Fremd", kind = "private", currency = "EUR", amount = 1m, asOf = "2026-01-01" }))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await p.Put($"/api/assets/{flat}/debts", new { debts = new[] { new { loanId = loan, allocationPercent = 100m } } })).Status);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from asset_contracts where user_id = $1", None, p.Id));

        // the window saves what is ticked
        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(p, $"/wealth/assets/{flat}/contracts", ("costs", mine.ToString("D"))));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from asset_contracts where user_id = $1", None, p.Id));
        await p.DoneAsync(p.SendAsync(HttpMethod.Delete, $"/api/contracts/{mine}"));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from asset_contracts where user_id = $1", None, p.Id));
        var second = await ContractAsync(p, "Strom Beispiel", 20m);
        await p.OkAsync(p.Put($"/api/assets/{flat}/contracts", new { contracts = new[] { second } }));
        await p.DoneAsync(p.SendAsync(HttpMethod.Delete, $"/api/assets/{flat}"));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from asset_contracts where user_id = $1", None, p.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from contracts where id = $1", None, second));
    }

    [Fact]
    public async Task A_merge_keeps_the_contract_of_the_property_and_the_usage_written_before_is_kept()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var flat = await FlatAsync(p);
        var (a, b) = (await ContractAsync(p, "Hausgeld Beispiel", 200m), await ContractAsync(p, "Hausgeld neu Beispiel", 210m));
        await p.OkAsync(p.Put($"/api/assets/{flat}/contracts", new { contracts = new[] { a } }));
        await app.Db.ExecAsync("update assets set facts = '{\"usage\": \"Ferienwohnung\"}' where id = $1", None, flat);
        var form = (await GetAsync(p, $"/wealth/assets/{flat}/edit")).Html;
        Assert.Matches("<option[^>]*value=\"Ferienwohnung\"[^>]*selected|<option[^>]*selected[^>]*value=\"Ferienwohnung\"", form);
        // saving the form keeps the old word and reads the side costs as an amount
        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(p, $"/wealth/assets/{flat}/edit", ("kind", "real_estate"), ("name", "Wohnung Beispiel"), ("currency", "EUR"), ("sharePercent", "100"), ("fact_usage", "Ferienwohnung"),
            ("fact_rooms", "2,5"), ("fact_purchaseCosts", "21.000,50")));
        var facts = await app.Db.ScalarAsync<string>("select facts::text from assets where id = $1", None, flat);
        Assert.Contains("\"usage\": \"Ferienwohnung\"", facts);
        Assert.Contains("\"purchaseCosts\": 21000.5", facts);
        Assert.Contains("\"rooms\": 2.5", facts);
        var merged = await p.OkAsync(p.Post("/api/contracts/merge", new { survivorId = b, absorbedIds = new[] { a }, preview = false }));
        Assert.Equal(b, await app.Db.ScalarAsync<Guid>("select contract_id from asset_contracts where user_id = $1", None, p.Id));
        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(p, $"/contracts/{b}?undo=merge&id={merged.GetProperty("mergeId").GetGuid()}"));
        Assert.Equal(a, await app.Db.ScalarAsync<Guid>("select contract_id from asset_contracts where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task Other_kinds_have_no_contracts_and_none_of_the_new_parts()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var car = await FlatAsync(p, "vehicle");
        var page = (await GetAsync(p, $"/wealth/assets/{car}")).Html;
        Assert.DoesNotContain("Was sie kostet", page);
        Assert.DoesNotContain("Was dir gehört", page);
        Assert.DoesNotContain($"/wealth/assets/{car}/contracts", page);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, $"/wealth/assets/{car}/contracts")).Status);
        var contract = await ContractAsync(p, "Kfz Beispiel", 10m);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Put($"/api/assets/{car}/contracts", new { contracts = new[] { contract } })).Status);
    }
}
