using System.Globalization;
using System.Text.Json;
using Base.Data;

namespace Finance.Tests;

/// <summary>The net worth before the first entry of a loan and of a thing: both count from their beginning (PostgreSQL). Invented figures only (SEC-06).</summary>
public class WealthPastTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static string Ago(int days) => DateOnly.FromDateTime(DateTime.Now).AddDays(-days).ToString("yyyy-MM-dd");
    private static decimal Amount(JsonElement e) => decimal.Parse(e.GetString()!, CultureInfo.InvariantCulture);
    private static readonly string Bought = Ago(200), FirstRate = Ago(170);

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<Guid> IdAsync(Task<JsonElement> made) => (await made).GetProperty("id").GetGuid();

    private static async Task<Dictionary<string, JsonElement>> HistoryAsync(Person p) =>
        (await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(230)}&step=day&parts=true"))).GetProperty("points").EnumerateArray().ToDictionary(x => x.GetProperty("day").GetString()!);

    [Fact]
    public async Task A_home_and_its_two_loans_begin_together_and_today_stays_as_it_was()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var flat = await IdAsync(p.OkAsync(p.Post("/api/assets", new { name = "Wohnung Beispiel", kind = "real_estate", currency = "EUR", acquiredOn = Bought, purchasePrice = 300000m, amount = 320000m, valuedOn = Ago(5) })));
        var bank = await IdAsync(p.OkAsync(p.Post("/api/loans", new { name = "Bankkredit", kind = "mortgage", currency = "EUR", amount = 240000m, asOf = Ago(10), interestRate = 2m, payment = 1000m, cycle = "monthly", firstPaymentOn = FirstRate })));
        var kin = await IdAsync(p.OkAsync(p.Post("/api/loans", new { name = "Privatkredit", kind = "private", currency = "EUR", amount = 10000m, asOf = Ago(10) })));
        await p.OkAsync(p.Put($"/api/assets/{flat}/debts", new { debts = new[] { new { loanId = bank, allocationPercent = 100m, relation = "mortgage" }, new { loanId = kin, allocationPercent = 100m, relation = "other" } } }));
        await p.OkAsync(p.Post($"/api/loans/{bank}/contract"));
        var today = (await p.OkAsync(p.Get("/api/wealth"))).GetProperty("total").GetProperty("amount").GetString();

        var points = await HistoryAsync(p);
        Assert.DoesNotContain(Ago(201), points.Keys);      // nothing was there before the purchase
        var first = points[Bought];
        Assert.False(first.GetProperty("measured").GetBoolean());
        Assert.Equal(300000m, Amount(first.GetProperty("parts").GetProperty("assets")));
        var debts = -Amount(first.GetProperty("parts").GetProperty("debts"));
        Assert.InRange(debts, 250001m, 260000m);      // 240 000 today, five or six payments back, and the private 10 000
        Assert.Equal(300000m - debts, Amount(first.GetProperty("total")));
        Assert.Equal(first.GetProperty("parts").GetProperty("debts").GetString(), points[Ago(175)].GetProperty("parts").GetProperty("debts").GetString());      // level before the first payment
        Assert.Equal(today, points[Ago(0)].GetProperty("total").GetString());

        var loan = await p.OkAsync(p.Get($"/api/loans/{bank}"));
        Assert.Equal((Bought, "asset"), (loan.GetProperty("beganOn").GetString(), loan.GetProperty("beganFrom").GetString()));
        var computed = (await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(230)}&step=day"))).GetProperty("computed");
        Assert.Equal(3, computed.GetArrayLength());

        // a day that was measured stays what was measured
        await app.Db.ExecAsync("insert into net_worth_parts (user_id, day, kind, loan_id, currency, amount, captured_at) values ($1, $2, 'loan', $3, 'EUR', -5, now())", None, p.Id, DateOnly.Parse(Ago(100)), bank);
        Assert.Equal(10005m, -Amount((await HistoryAsync(p))[Ago(100)].GetProperty("parts").GetProperty("debts")));
    }

    [Fact]
    public async Task The_entered_beginning_wins_is_kept_and_an_older_version_reads_and_writes_the_table()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var id = await IdAsync(p.OkAsync(p.Post("/api/loans", new { name = "Privat", kind = "private", currency = "EUR", amount = 500m, asOf = Ago(10) })));
        var unknown = await p.OkAsync(p.Get($"/api/loans/{id}"));
        Assert.False(unknown.TryGetProperty("beganOn", out var none) && none.ValueKind != JsonValueKind.Null);
        Assert.Equal(-500m, Amount((await HistoryAsync(p))[Ago(10)].GetProperty("total")));

        var entered = await p.OkAsync(p.Put($"/api/loans/{id}", new { name = "Privat", kind = "private", currency = "EUR", startOn = Ago(60), originalAmount = 400m }));
        Assert.Equal((Ago(60), "entered", "400"), (entered.GetProperty("beganOn").GetString(), entered.GetProperty("beganFrom").GetString(), entered.GetProperty("originalAmount").GetString()));
        var points = await HistoryAsync(p);
        Assert.DoesNotContain(Ago(61), points.Keys);
        Assert.Equal(-400m, Amount(points[Ago(60)].GetProperty("total")));      // never above the original amount
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await p.Put($"/api/loans/{id}", new { name = "Privat", kind = "private", currency = "EUR", startOn = "2999-01-01" })).Status);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await p.Put($"/api/loans/{id}", new { name = "Privat", kind = "private", currency = "EUR", originalAmount = 0m })).Status);

        // the way back: the statements of the version before this one on the changed table
        var name = await app.Db.QueryAsync("select id, name, kind, currency, account_id, contract_id, in_net_worth, interest_rate, payment, cycle, interval, first_payment_on, ends_on, fees, is_active, note from loans where user_id = $1", r => r.GetString(1), None, p.Id);
        Assert.Equal(["Privat"], name);
        await app.Db.ExecAsync(
            "insert into loans (id, user_id, name, kind, currency, account_id, contract_id, in_net_worth, interest_rate, payment, cycle, interval, first_payment_on, ends_on, fees, is_active, note, created_at, updated_at) values (gen_random_uuid(), $1, 'Alt', 'other', 'EUR', null, null, true, null, null, null, 1, null, null, 0, true, '', now(), now())",
            None, p.Id);
        Assert.Equal(2, (await p.OkAsync(p.Get("/api/loans"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task A_card_counts_single_things_never_twice_with_their_group_and_refuses_another_persons()
    {
        FinanceApp.SkipIfMissing();
        var anna = await PersonAsync();
        var ben = await PersonAsync();
        var mine = await IdAsync(anna.OkAsync(anna.Post("/api/assets", new { name = "Wohnung Beispiel", kind = "real_estate", currency = "EUR", amount = 1000m, valuedOn = Ago(5) })));
        var theirs = await IdAsync(ben.OkAsync(ben.Post("/api/assets", new { name = "Haus Fremd", kind = "real_estate", currency = "EUR", amount = 7m, valuedOn = Ago(5) })));
        object Card(params string[] ids) => new { @do = "put", device = "pc", settings = new { what = "worth", how = "number", ids = string.Join(',', ids) } };
        await anna.OkAsync(anna.Post("/api/start/layout", Card(mine.ToString("D"), "debts")));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await anna.Post("/api/start/layout", Card(theirs.ToString("D")))).Status);
    }
}
