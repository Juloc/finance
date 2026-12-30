using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Finance.Accounts;

namespace Finance.Tests;

/// <summary>The bank's sign wherever an account is shown (<c>AccountMark</c>), and Konten as a list grouped by bank.</summary>
public partial class AccountMarkTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<string> PageAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(None));
    }

    private static async Task<HttpStatusCode> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return (await p.SendRawAsync(request)).StatusCode;
    }

    private Task<Person> NewAsync(string name) => app.NewPersonAsync(name + Guid.NewGuid().ToString("N")[..6]);

    private async Task<Guid> AtAsync(Person p, string name, string bank, decimal? balance = null)
    {
        var id = await p.AccountAsync(name);
        await app.Db.ExecAsync("update accounts set institution = $2 where id = $1", None, id, bank);
        if (balance is { } amount) await p.OkAsync(p.Post($"/api/accounts/{id}/balances", new { amount, currency = "EUR", asOf = "2026-11-10" }));
        return id;
    }

    [Fact]
    public void Two_accounts_look_alike_only_with_the_same_name_at_the_same_bank()
    {
        var (a, b, c, d) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var faces = AccountFaces.Of([(a, new AccountFace("Giro …1111", "Nordbank", "current", "1111")), (b, new AccountFace("giro", "nordbank ", "current", "2222")),
            (c, new AccountFace("Giro", "Südbank", "current", "3333")), (d, new AccountFace("Spar", "Nordbank", "savings", null))]);
        Assert.Equal([true, true, false, false], new[] { a, b, c, d }.Select(id => faces[id].Twin));
        Assert.Equal("Giro", faces[a].Name);
    }

    [Fact]
    public async Task A_row_of_a_booking_says_the_bank_only_over_more_than_one_account_and_a_name_is_never_markup()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync("zeichen");
        var first = await AtAsync(p, "<b>Haupt</b>", "Nordbank \"Beispiel\"");
        await p.BookingAsync(first, "2026-11-09", -7m, "Eins Zeichen");
        Assert.DoesNotContain("Nordbank", await PageAsync(p, "/bookings"));     // one account only: nothing to tell apart

        var second = await AtAsync(p, "Zweitkonto", "");
        await p.BookingAsync(second, "2026-11-09", -8m, "Zwei Zeichen");
        var raw = await (await p.RawGetAsync("/bookings", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.DoesNotContain("<b>Haupt</b>", raw);
        var html = WebUtility.HtmlDecode(raw);
        Assert.Contains("title=\"Nordbank \"Beispiel\"\"", html);                  // the tooltip of the sign and name
        Assert.Contains("<span class=\"sr-only\">, Nordbank \"Beispiel\"</span>", html);   // and a screen reader
        Assert.Matches("<span class=\"day-sub-low\"><span class=\"avatar[^>]*title=\"Nordbank", html);    // a phone says the account in the second line: its sign, then the name as text of the line
        // the list of one account says it at its head, not on each row
        Assert.DoesNotContain("title=\"Zweitkonto\"", await PageAsync(p, $"/accounts/{second}"));
        Assert.DoesNotContain("Haupt", await PageAsync(await NewAsync("fremd"), "/bookings"));
    }

    [Fact]
    public async Task Contracts_grouped_by_account_have_the_sign_in_the_head_of_the_group()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync("gruppe");
        var account = await AtAsync(p, "Fixkonto", "Nordbank Beispiel");
        await p.OkAsync(p.Post("/api/contracts", new { name = "Strom Beispiel", amount = 40m, currency = "EUR", cycle = "monthly", anchorOn = "2027-01-02", accountId = account }));
        var html = await PageAsync(p, "/contracts?group=account");
        Assert.Matches(HeadWithSign(), html);
        // the row of a phone: the rhythm, then the account by its sign and name, and no bank as words
        Assert.Matches(PhoneRow(), await PageAsync(p, "/contracts"));
    }

    [GeneratedRegex("<h2 class=\"vt-ct\"><span class=\"sign-name\" title=\"Nordbank Beispiel\">")]
    private static partial Regex HeadWithSign();

    [GeneratedRegex("<div class=\"fold-extra\"><b>300,30")]
    private static partial Regex BankHead();

    [GeneratedRegex("<span class=\"vt-rm vt-narrow\">monatlich · <span class=\"sign-name\" title=\"Nordbank Beispiel\">")]
    private static partial Regex PhoneRow();

    [Fact]
    public async Task A_bank_without_a_picture_shows_its_short_name_in_its_own_colour()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync("kurz");
        await AtAsync(p, "Extra Beispiel", "DKB", 5m);
        var html = await PageAsync(p, "/accounts/counting");
        Assert.Contains("av-own bank-dkb", html);
        Assert.Contains("<span class=\"av-letters three\">DKB</span>", html);
    }

    [Fact]
    public async Task The_list_is_kept_and_its_bank_sums_add_up_to_the_figure_on_top()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync("liste");
        await AtAsync(p, "Nord eins", "Nordbank Beispiel", 100.10m);
        await AtAsync(p, "Nord zwei", "Nordbank Beispiel", 200.20m);
        await AtAsync(p, "Sued eins", "Suedbank Beispiel", 1000m);
        var out_ = await AtAsync(p, "Sued ohne", "Suedbank Beispiel", 5000m);
        await AtAsync(p, "Bar Beispiel", "", 3m);
        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(p, "/accounts", ("do", "count"), ("id", out_.ToString()), ("done", "false")));
        Assert.Contains("ak-card", await PageAsync(p, "/accounts"));       // cards are the default

        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(p, "/accounts", ("do", "view"), ("view", "list")));
        var html = await PageAsync(p, "/accounts");
        Assert.DoesNotContain("ak-card", html);
        Assert.Contains("1.303,30", html);                                  // the figure on top
        Assert.Contains("300,30", html);                                    // Nordbank
        Assert.Contains("1.000,00", html);                                  // Suedbank without the account that does not count
        Assert.DoesNotContain("6.000,00", html);
        // one row: the name is the link over it, the tick at the end, no arrow; the sum of a bank stands at the right of its head
        Assert.Contains("class=\"ak-over\"", html);
        Assert.Contains("class=\"ak-key\"", html);
        Assert.DoesNotContain("icon-only\" href=\"/accounts/", html);
        Assert.Matches(BankHead(), html);
        Assert.Contains("Ohne Bank", html);

        var other = await NewAsync("andere");
        await AtAsync(other, "Eigenes", "Westbank Beispiel");
        Assert.Contains("ak-card", await PageAsync(other, "/accounts"));    // the choice is each person's own
        Assert.DoesNotContain("Nord eins", await PageAsync(other, "/accounts"));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(p, "/accounts", ("do", "view"), ("view", "table")));
    }
}
