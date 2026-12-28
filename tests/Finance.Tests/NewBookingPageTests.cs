using System.Net;
using Base.Data;

namespace Finance.Tests;

/// <summary>"Buchung von Hand" (PAGES.md): the kind gives the amount its direction, a category goes with it, and a transfer books only the legs of accounts that are kept by hand, so a bank's own booking never stands twice.</summary>
public class NewBookingPageTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(HttpStatusCode Status, string Html)> PostAsync(Person p, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, "/bookings/new", null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("day", "2026-11-12"), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    private Task<List<(Guid Account, decimal Amount, string Who, bool Moves, Guid? Pair)>> RowsAsync(Person p) =>
        app.Db.QueryAsync("select account_id, amount, counterparty, is_transfer, transfer_id from bookings where user_id = $1 order by amount",
            r => (r.GetGuid(0), r.GetDecimal(1), r.GetString(2), r.GetBoolean(3), r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4)), None, p.Id);

    [Fact]
    public async Task The_kind_gives_the_amount_its_direction_and_the_category_goes_with_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("art" + Guid.NewGuid().ToString("N")[..6]);
        var account = (await p.AccountAsync("Bargeld Beispiel")).ToString();
        var food = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().First().GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, ("kind", "expense"), ("amount", "12,50"), ("accountId", account), ("counterparty", "Ohne Minus"), ("categoryId", food.ToString()))).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, ("kind", "expense"), ("amount", "-3,10"), ("accountId", account), ("counterparty", "Mit Minus"))).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, ("kind", "income"), ("amount", "40"), ("accountId", account), ("counterparty", "Kommt rein"))).Status);
        Assert.Equal([-12.50m, -3.10m, 40m], (await RowsAsync(p)).Select(x => x.Amount));
        Assert.Equal((food, "manual"), (await app.Db.QueryAsync("select category_id, category_source from bookings where user_id = $1 and counterparty = 'Ohne Minus'", r => (r.GetGuid(0), r.GetString(1)), None, p.Id)).Single());
        // an income with a minus is a slip, not an expense
        var slip = await PostAsync(p, ("kind", "income"), ("amount", "-40"), ("accountId", account), ("counterparty", "Vertippt"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, slip.Status);
        Assert.Contains("f-amount-error", slip.Html);
        // a category of somebody else is no category here, and nothing is booked
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync(p, ("kind", "expense"), ("amount", "1"), ("accountId", account), ("categoryId", Guid.NewGuid().ToString()))).Status);
        Assert.Equal(3, (await RowsAsync(p)).Count);
    }

    [Fact]
    public async Task A_transfer_books_the_legs_of_the_manual_accounts_and_links_them()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("umb" + Guid.NewGuid().ToString("N")[..6]);
        var (cash, box, bank, second) = (await p.AccountAsync("Bargeld Beispiel"), await p.AccountAsync("Möbelhaus Beispiel"), await p.AccountAsync("Bankkonto Beispiel"), await p.AccountAsync("Zweite Bank"));
        await app.Db.ExecAsync("update accounts set source = 'file' where id = any($1)", None, new[] { bank, second });
        (string, string)[] Move(Guid from, Guid to, string amount) => [("kind", "transfer"), ("fromId", from.ToString()), ("toId", to.ToString()), ("amount", amount)];

        // two manual accounts: both legs, one transfer
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, Move(cash, box, "25"))).Status);
        var rows = await RowsAsync(p);
        Assert.Equal([(cash, -25m, "Möbelhaus Beispiel"), (box, 25m, "Bargeld Beispiel")], rows.Select(x => (x.Account, x.Amount, x.Who)));
        Assert.All(rows, x => Assert.True(x.Moves));
        Assert.NotNull(rows[0].Pair);
        Assert.Equal(rows[0].Pair, rows[1].Pair);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and category_id is not null", None, p.Id));      // also when the name of the account looks like a shop

        // from a bank's account: only the manual leg, marked as a transfer; the bank's booking of the same amount is not linked on the amount alone, it could be a purchase
        await app.Db.ExecAsync("update accounts set source = 'manual' where id = $1", None, bank);
        await p.BookingAsync(bank, "2026-11-12", -60m, "Automat Beispiel");
        await app.Db.ExecAsync("update accounts set source = 'file' where id = $1", None, bank);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, Move(bank, cash, "60"))).Status);
        rows = [.. (await RowsAsync(p)).Where(x => Math.Abs(x.Amount) == 60m)];
        Assert.Equal([(bank, -60m, false), (cash, 60m, true)], rows.Select(x => (x.Account, x.Amount, x.Moves)));
        Assert.All(rows, x => Assert.Null(x.Pair));

        // nothing to book: the same account, two accounts of banks, another currency without what arrives there, an amount below zero, somebody else's account
        var franc = await p.AccountAsync("Franken Beispiel", "CHF");
        var other = await (await app.NewPersonAsync("fremd" + Guid.NewGuid().ToString("N")[..6])).AccountAsync("Fremdes Konto");
        foreach (var (from, to, amount) in new[] { (cash, cash, "5"), (bank, second, "5"), (cash, franc, "5"), (cash, box, "-5"), (cash, box, "0") })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync(p, Move(from, to, amount))).Status);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await PostAsync(p, Move(cash, other, "5"))).Status);
        Assert.Equal(4, (await RowsAsync(p)).Count);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1", None, other));

        // into another currency the person says both amounts: each leg stands in the currency of its account, and the two are one transfer
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, [.. Move(cash, franc, "50"), ("arrived", "46,75")])).Status);
        rows = [.. (await RowsAsync(p)).Where(x => x.Amount is -50m or 46.75m)];
        Assert.Equal([(cash, -50m), (franc, 46.75m)], rows.Select(x => (x.Account, x.Amount)));
        Assert.NotNull(rows[0].Pair);
        Assert.Equal(rows[0].Pair, rows[1].Pair);
        Assert.Equal("CHF", await app.Db.ScalarAsync<string>("select currency from bookings where account_id = $1", None, franc));
        // in one currency nothing else can arrive, and what is typed there counts for nothing
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, [.. Move(cash, box, "7"), ("arrived", "6")])).Status);
        Assert.Equal([-7m, 7m], (await RowsAsync(p)).Where(x => Math.Abs(x.Amount) == 7m).Select(x => x.Amount));
    }
}
