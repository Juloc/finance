using System.Globalization;
using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Banks;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The instalment purchases of a card on the database and on the pages (ARCHITECTURE 14.15): read in any order, taken back, expected on the account the bank collects from, and only their owner's. Every value is invented.</summary>
public class CardPlaceTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now), End = Today.AddDays(-5), Debit = Today.AddDays(3);

    private Task<Person> PersonAsync() => app.NewPersonAsync("plans-" + Guid.NewGuid().ToString("N")[..8]);

    /// <summary>The statement that ends <paramref name="back"/> months before the newest one. The purchase of 240 is turned into three instalments on the oldest (back = 2).</summary>
    private static string Statement(int back)
    {
        var (to, paid) = (End.AddMonths(-back), 3 - back);
        return back == 2
            ? CardSample.Of(to.AddMonths(-1).AddDays(1), to, -1000m, -1240m, null, [CardSample.Row(to.AddDays(-4), "MOEBELHAUS BEISPIEL MUSTERSTADT DE", -240m)],
                [CardSample.Row(to.AddDays(-1), "RATENKAUF, 003 MONATE - MOEBELHAUS BEISPI", -240m), Rate("MOEBELHAUS BEISPIEL M", 80m, paid, 3, to), Rate("KUECHENSTUDIO BEISPIEL", 50m, 14 + paid, 48, to)], (Debit.AddMonths(-back), 130m))
            : CardSample.Of(to.AddMonths(-1).AddDays(1), to, back == 1 ? -1240m : -1110m, back == 1 ? -1110m : -980m, [CardSample.Paid(Debit.AddMonths(-back - 1), 130m)], null,
                [Rate("MOEBELHAUS BEISPIEL M", 80m, paid, 3, to), Rate("KUECHENSTUDIO BEISPIEL", 50m, 14 + paid, 48, to)], (Debit.AddMonths(-back), 130m));
    }

    private static string Rate(string merchant, decimal amount, int n, int of, DateOnly day) => CardSample.Row(day, $"RATE {merchant} ({n:000}/{of:000})", amount, sign: false);

    private async Task<List<string>> PlansAsync(Person p) => await app.Db.QueryAsync(
        "select p.merchant || ' ' || p.paid || '/' || p.months || ' ' || p.is_open || ' ' || (b.day is not null) from card_plans p left join bookings b on b.id = p.booking_id where p.user_id = $1 order by p.merchant", r => r.GetString(0), None, p.Id);

    private async Task<Guid> CardAsync(Person p) => await app.Db.ScalarAsync<Guid>("select id from accounts where user_id = $1 and kind = 'credit_card'", None, p.Id);

    private async Task<Guid> CurrentAsync(Person p)
    {
        var current = await p.AccountAsync("Girokonto");
        await app.Db.ExecAsync("update accounts set iban_token = $2, iban_last4 = '3000' where id = $1", None, current, Convert.FromHexString(app.Services.GetRequiredService<IbanToken>().Of(CardSample.Iban)));
        await p.OkAsync(p.Post($"/api/accounts/{current}/balances", new { amount = 1000m, currency = "EUR", asOf = Today.ToString("yyyy-MM-dd") }));
        return current;
    }

    private static async Task<string> HtmlAsync(Person p, string url) => await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(None);

    [Theory]
    [InlineData(2, 1, 0)]
    [InlineData(0, 2, 1)]
    public async Task The_order_makes_no_difference_and_a_statement_taken_back_goes_with_what_it_said(int a, int b, int c)
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        foreach (var back in new[] { a, b, c }) await CardImportTests.ReadAsync(p, Statement(back));
        await CardImportTests.ReadAsync(p, Statement(c));

        Assert.Equal(["KUECHENSTUDIO BEISPIEL 17/48 true false", "MOEBELHAUS BEISPIEL M 3/3 false true"], await PlansAsync(p));
        var newest = await app.Db.ScalarAsync<Guid>("select import_run_id from card_statements where user_id = $1 order by ends_on desc limit 1", None, p.Id);
        await p.OkAsync(p.Post($"/api/imports/{newest}/rollback", new { }));
        Assert.Equal(["KUECHENSTUDIO BEISPIEL 16/48 true false", "MOEBELHAUS BEISPIEL M 2/3 true true"], await PlansAsync(p));
    }

    [Fact]
    public async Task A_restore_brings_the_statements_and_the_plans_are_there_again()
    {
        FinanceApp.SkipIfMissing();
        var (p, other) = (await PersonAsync(), await PersonAsync());
        await CardImportTests.ReadAsync(p, Statement(2));
        await CardImportTests.ReadAsync(p, Statement(1));
        var (file, before) = (await app.ExportAsync(p), await PlansAsync(p));

        await app.EraseAsync(p.Id);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from card_statements where user_id = $1", None, p.Id));
        await app.ApplyAsync(other, file);

        Assert.Equal(before, await PlansAsync(other));
        Assert.Equal(2, before.Count);
    }

    [Fact]
    public async Task The_next_debit_is_expected_on_the_account_it_is_taken_from_until_the_real_one_is_there()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var current = await CurrentAsync(p);
        await CardImportTests.ReadAsync(p, Statement(1));

        // the statement before the newest: its debit is over, so the instalments still due are what is known of the next one
        async Task<decimal> LastAsync() => decimal.Parse((await p.OkAsync(p.Get($"/api/forecast?accounts={current}&to={Debit.AddDays(20):yyyy-MM-dd}"))).GetProperty("points").EnumerateArray().Last().GetProperty("plan").GetString()!, CultureInfo.InvariantCulture);
        Assert.Equal(1000m - 130m, await LastAsync());
        await CardImportTests.ReadAsync(p, Statement(0));
        Assert.Equal(1000m - 130m, await LastAsync());

        var move = (await p.OkAsync(p.Get($"/api/forecast/day?day={Debit:yyyy-MM-dd}&accounts={current}"))).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(("card", "-130.00"), (move.GetProperty("source").GetString(), move.GetProperty("amount").GetString()));

        // the bank collects early: the row goes, and the money is not counted a second time
        await p.BookingAsync(current, Today.ToString("yyyy-MM-dd"), -130m, "Ikano Bank");
        Assert.Equal(0, (await p.OkAsync(p.Get($"/api/forecast/day?day={Debit:yyyy-MM-dd}&accounts={current}"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task The_page_of_the_card_and_of_the_purchase_say_what_is_left_and_nobody_else_sees_it()
    {
        FinanceApp.SkipIfMissing();
        var (p, guest) = (await PersonAsync(), await PersonAsync());
        await CurrentAsync(p);
        await CardImportTests.ReadAsync(p, Statement(2));
        await CardImportTests.ReadAsync(p, Statement(1));
        var card = await CardAsync(p);
        var url = $"/accounts/{card}/details?part=rates";

        var html = await HtmlAsync(p, url);
        Assert.Contains("cr-rows", html);
        Assert.Contains("2 von 3", html);
        Assert.Contains("noch 80,00", html);
        Assert.Contains("noch etwa 1.600,00", html);
        var sale = await app.Db.ScalarAsync<Guid>("select booking_id from card_plans where user_id = $1 and booking_id is not null", None, p.Id);
        Assert.Contains("In 3 Raten, noch 80,00", await HtmlAsync(p, $"/bookings/{sale}"));

        await app.ShareAsync(p, card, guest, "viewer");
        Assert.DoesNotContain("2 von 3", await HtmlAsync(guest, url));
        Assert.DoesNotContain("In 3 Raten", await HtmlAsync(guest, $"/bookings/{sale}"));
        Assert.Equal(HttpStatusCode.NotFound, (await (await PersonAsync()).RawGetAsync(url, withCookie: true)).StatusCode);
    }

    [Fact]
    public async Task Only_an_administrator_chooses_the_version_of_the_part_and_it_is_remembered()
    {
        FinanceApp.SkipIfMissing();
        var member = await PersonAsync();
        foreach (var p in new[] { app.Anna, member }) await CardImportTests.ReadAsync(p, Statement(1));

        async Task<string> ChooseAsync(Person p)
        {
            var url = $"/accounts/{await CardAsync(p)}/details?part=rates";
            var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
            request.Content = new FormUrlEncodedContent([new("rates", "2"), new("_", "1")]);
            await p.SendRawAsync(request);
            return await HtmlAsync(p, url);
        }
        var (hers, theirs) = (await ChooseAsync(app.Anna), await ChooseAsync(member));
        Assert.Contains("cr-cards", hers);
        Assert.Contains("name=\"rates\"", hers);
        Assert.Contains("cr-rows", theirs);
        Assert.DoesNotContain("name=\"rates\"", theirs);
    }

    [Fact]
    public async Task The_dry_run_says_what_is_missing_what_was_read_before_and_what_could_count_twice()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await CardImportTests.ReadAsync(p, Statement(2));
        await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Rate Ikano Beispiel", amount = 80m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Debit.ToString("yyyy-MM-dd") }));

        async Task<JsonElement> DryAsync(int back) => (await p.OkAsync(p.UploadAsync("abrechnung.pdf", CardSample.Pdf(Statement(back))))).GetProperty("accounts")[0].GetProperty("card");
        var (newest, again) = (await DryAsync(0), await DryAsync(2));

        Assert.False(newest.GetProperty("known").GetBoolean());
        Assert.Equal((End.AddMonths(-2).ToString("yyyy-MM-dd"), "contract", "Rate Ikano Beispiel"), (newest.GetProperty("gaps")[0].GetProperty("after").GetString(),
            newest.GetProperty("doubles")[0].GetProperty("kind").GetString(), newest.GetProperty("doubles")[0].GetProperty("name").GetString()));
        Assert.True(again.GetProperty("known").GetBoolean());
        Assert.Equal(0, again.GetProperty("gaps").GetArrayLength());
    }
}
