using System.Net;
using Base.Data;
using Finance.Pages;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>The page of one bank as the browser gets it: the balances that add up, the fetches of the last days with the dialog of one of them, the switch that fetches by itself, and that nobody sees another person's bank.</summary>
public class BankPlaceTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Switch = "name=\"bank.auto_sync\"[^>]* checked";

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

    [Theory]
    [InlineData("50,50", "50,50")]
    [InlineData("1,1,1", "34,33,33")]              // what rounding leaves goes to the largest remainders, the first among equals
    [InlineData("2431.18,-312.45,10250", "19,0,81")]    // a card's debt has no share
    [InlineData("999999,1", "100,0")]
    [InlineData("7470", "100")]
    [InlineData("-5,0", null)]                     // nothing there: no shares
    public void The_shares_of_the_accounts_are_whole_percent_that_add_up_to_a_hundred(string amounts, string? shares)
    {
        var got = BankShares.Percent([.. amounts.Split(',').Select(a => decimal.Parse(a, System.Globalization.CultureInfo.InvariantCulture))]);
        Assert.Equal(shares, got is null ? null : string.Join(',', got));
        if (got is not null) Assert.Equal(100, got.Sum());
    }

    [Fact]
    public async Task The_page_shows_the_balance_the_account_and_the_fetch_whose_dialog_says_what_was_new_where()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        app.Bank.Balances[Uid] = BalanceList("987.65");
        await SyncAsync(app, link);
        var page = $"/accounts/banks/{link.ConnectionId}";

        var (status, html) = await GetAsync(link.Person, page);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("987,65", html);
        Assert.Contains("1 neue Buchung", html);
        Assert.Contains($"href=\"/accounts/{link.AccountId}/details\"", html);                  // the gear of the account
        Assert.Contains($"href=\"/settings/banks/{link.ConnectionId}/remove\"", html);          // removing is the question the app has
        Assert.Contains(page, (await GetAsync(link.Person, "/settings/banks")).Html);            // Bankverbindungen leads here

        var run = await app.Db.ScalarAsync<Guid>("select id from bank_sync_runs where connection_id = $1 order by started_at desc limit 1", None, link.ConnectionId);
        Assert.Contains($"{page}/runs/{run}", html);
        var (_, dialog) = await GetAsync(link.Person, $"{page}/runs/{run}");
        Assert.Contains("von Hand", dialog);
        Assert.Contains("1 neue Buchung", dialog);
        Assert.Contains("−12,50", dialog);

        var stranger = await app.NewPersonAsync("s" + Guid.NewGuid().ToString("N")[..8]);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(stranger, page)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(stranger, $"{page}/runs/{run}")).Status);
        var other = await LinkedAsync(app);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(other.Person, $"/accounts/banks/{other.ConnectionId}/runs/{run}")).Status);    // a run of another connection
    }

    [Fact]
    public async Task Only_errors_shows_the_fetches_that_went_wrong_and_a_text_of_the_bank_is_written_escaped()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        var page = $"/accounts/banks/{link.ConnectionId}";
        Assert.Contains("Keine Fehler in den letzten 14 Tagen.", (await GetAsync(link.Person, page + "?runs=errors")).Html);
        var bad = Guid.NewGuid();
        await app.Db.ExecAsync("insert into bank_sync_runs (id, user_id, connection_id, trigger, started_at, finished_at, result, error_code, provider_code) values ($1, $2, $3, 'auto', now() - interval '3 days', now() - interval '3 days', 'failed', 'bank.provider_unavailable', '<b>9050</b>')", None, bad, link.Person.Id, link.ConnectionId);
        await app.Db.ExecAsync("insert into bank_sync_runs (id, user_id, connection_id, trigger, started_at, finished_at, result) values ($1, $2, $3, 'auto', now() - interval '2 days', now() - interval '2 days', 'success'), ($4, $2, $3, 'auto', now() - interval '20 days', now() - interval '20 days', 'failed')", None, Guid.NewGuid(), link.Person.Id, link.ConnectionId, Guid.NewGuid());

        var all = (await GetAsync(link.Person, page)).Html;
        Assert.Contains("Nichts Neues", all);
        Assert.Contains("Die Bank hat nicht geantwortet", all);
        Assert.DoesNotContain("Abruf fehlgeschlagen", all);                                      // older than 14 days
        var errors = (await GetAsync(link.Person, page + "?runs=errors")).Html;
        Assert.Contains("Die Bank hat nicht geantwortet", errors);
        Assert.DoesNotContain("Nichts Neues", errors);

        var dialog = (await GetAsync(link.Person, $"{page}/runs/{bad}")).Html;
        Assert.Contains("Du musst nichts tun, der nächste Abruf versucht es wieder.", dialog);
        Assert.Contains("&lt;b&gt;9050", dialog);
        Assert.DoesNotContain("<b>9050", dialog);
    }

    [Fact]
    public async Task The_key_does_first_what_the_bank_needs_and_the_switch_is_the_persons_own_setting()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        var page = $"/accounts/banks/{link.ConnectionId}";
        Assert.Contains("Jetzt abrufen", (await GetAsync(link.Person, page)).Html);
        await app.Db.ExecAsync("update bank_connections set state = 'consent_ended' where id = $1", None, link.ConnectionId);
        var ended = (await GetAsync(link.Person, page)).Html;
        Assert.Contains("Neu verbinden", ended);
        Assert.DoesNotContain("Jetzt abrufen", ended);
        await app.Db.ExecAsync("update bank_connections set state = 'tan_needed' where id = $1", None, link.ConnectionId);
        Assert.Contains($"href=\"/settings/banks/{link.ConnectionId}/tan\"", (await GetAsync(link.Person, page)).Html);

        await app.Db.ExecAsync("update bank_connections set state = 'active' where id = $1", None, link.ConnectionId);
        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(link.Person, page));                // the switch is off
        Assert.Contains("<b>Aus</b>", (await GetAsync(link.Person, $"/accounts/{link.AccountId}/details?part=fetch")).Html);
        Assert.DoesNotMatch(Switch, (await GetAsync(link.Person, page)).Html);
        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(link.Person, page, ("bank.auto_sync", "1")));
        Assert.Matches(Switch, (await GetAsync(link.Person, page)).Html);
    }
}
