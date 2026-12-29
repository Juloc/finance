using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Service;
using Finance.Services;
using Finance.Tips;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>Spartipps against the database (invented data): what is counted and what is left out, nobody else's rows, the same sums on the linked pages, hiding and bringing back.</summary>
public partial class TipsTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private static readonly DateOnly Window = new DateOnly(Today.Year, Today.Month, 1).AddMonths(-3);

    [GeneratedRegex("href=\"(/(?:overview|contracts)\\?[^\"]*)\"")]
    private static partial Regex Ways();

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<TipsView> TipsAsync(Person p)
    {
        await using var services = app.Services.CreateAsyncScope();
        var scope = services.ServiceProvider.GetRequiredService<RequestScope>();
        await scope.ResolveCallerAsync(p.Cookie[(p.Cookie.IndexOf('=') + 1)..], None);
        var result = await scope.Run(services.ServiceProvider.GetRequiredService<ReadTips>(), new TipsAsk(), None);
        Assert.True(result.Ok, result.Error?.Code);
        return result.Value;
    }

    private async Task<Guid> CategoryAsync(Person p, string key, string? parent = null)
    {
        var parentId = parent is null ? (Guid?)null : await CategoryAsync(p, parent);
        var found = await app.Db.ScalarAsync<object?>("select id from categories where user_id = $1 and key = $2", None, p.Id, key);
        if (found is Guid id) return id;
        id = Guid.CreateVersion7();
        await app.Db.ExecAsync("insert into categories (id, user_id, key, name, parent_id, sort, is_default, created_at, updated_at) values ($1, $2, $3, $3, $4, 1, true, now(), now())", None, id, p.Id, key, parentId);
        return id;
    }

    private async Task<Guid> BookingAsync(Person p, Guid account, DateOnly day, decimal amount, string who, Guid? category = null)
    {
        var id = await p.BookingAsync(account, Iso(day), amount, who);
        if (category is not null) await app.Db.ExecAsync("update bookings set category_id = $2, category_source = 'manual' where id = $1", None, id, category);
        return id;
    }

    private async Task<Guid> ContractAsync(Person p, string name, decimal amount, string cycle, Guid? category = null) =>
        (await p.OkAsync(p.Post("/api/contracts", new { name, amount, currency = "EUR", cycle, anchorOn = Iso(Today.AddMonths(-14)), categoryId = category }))).GetProperty("id").GetGuid();

    private sealed record World(Person Person, Guid Contract, Guid Streaming, Guid Fees);

    /// <summary>One tip of every kind, and rows that must count nowhere.</summary>
    private async Task<World> WorldAsync(string name)
    {
        var p = await app.NewPersonAsync(name);
        await p.OkAsync(p.Get("/api/categories"));      // the default set is made now, with the keys the tips look for
        var giro = await p.AccountAsync("Girokonto", "EUR");
        var aside = await p.AccountAsync("Beiseite", "EUR");
        var franc = await p.AccountAsync("Franken", "CHF");
        var (fees, streaming, groceries) = (await CategoryAsync(p, "fees"), await CategoryAsync(p, "subscriptions.streaming", "subscriptions"), await CategoryAsync(p, "food.groceries", "food"));

        // dearer: ten a month, twelve for the last two
        var contract = await ContractAsync(p, "Fitnesshaus Beispiel", 12m, "monthly");
        for (var i = 0; i < 14; i++)
        {
            var paid = await BookingAsync(p, giro, Today.AddDays(-3).AddMonths(-i), i < 2 ? -12m : -10m, "Fitnesshaus Beispiel");
            await app.Db.ExecAsync("update bookings set contract_id = $2, contract_source = 'manual' where id = $1", None, paid, contract);
        }
        await ContractAsync(p, "Filmkiste Beispiel", 9.99m, "monthly", streaming);
        await ContractAsync(p, "Serienturm Beispiel", 60m, "yearly", streaming);

        // fees: 30 and 12, a refund of 4; a split booking of which one line is a fee of 5; a transfer, an account outside the spending and another currency count nowhere
        await BookingAsync(p, giro, Today.AddDays(-20), -30m, "Musterbank", fees);
        var card = await BookingAsync(p, giro, Today.AddDays(-40), -12m, "Kartenhaus Beispiel", fees);
        var back = await BookingAsync(p, giro, Today.AddDays(-30), 4m, "Kartenhaus Beispiel");
        await app.Db.ExecAsync("update bookings set refund_of_id = $2 where id = $1", None, back, card);
        var split = await BookingAsync(p, giro, Today.AddDays(-25), -50m, "Musterbank");
        await app.Db.ExecAsync("insert into booking_lines (id, user_id, booking_id, amount, category_id, sort) values ($1, $2, $3, -5, $4, 0), ($5, $2, $3, -45, null, 1)", None, Guid.CreateVersion7(), p.Id, split, fees, Guid.CreateVersion7());
        var moved = await BookingAsync(p, giro, Today.AddDays(-10), -200m, "Umbuchung Beispiel", fees);
        await app.Db.ExecAsync("update bookings set is_transfer = true, transfer_source = 'manual' where id = $1", None, moved);
        await BookingAsync(p, aside, Today.AddDays(-10), -300m, "Beiseite Beispiel", fees);
        var francs = await BookingAsync(p, franc, Today.AddDays(-10), -400m, "Franken Beispiel", fees);
        await app.Db.ExecAsync("update bookings set currency = 'CHF' where id = $1", None, francs);
        await app.Db.ExecAsync("update accounts set in_spending = false where id = $1", None, aside);

        // small: seven coffees a month for three months; as often at the grocer, which is never one
        await BookingAsync(p, giro, Window, -1.5m, "Kaffeebude Beispiel");
        for (var m = 0; m < 3; m++)
            for (var d = 1; d <= 7; d++)
            {
                if (m > 0 || d > 1) await BookingAsync(p, giro, Window.AddMonths(m).AddDays(d), -1.5m, "Kaffeebude Beispiel");
                await BookingAsync(p, giro, Window.AddMonths(m).AddDays(d), -8m, "Kramladen Beispiel", groceries);
            }
        return new World(p, contract, streaming, fees);
    }

    private static async Task<string> PageAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        Assert.True(r.StatusCode == HttpStatusCode.OK, url + " " + r.StatusCode);
        return WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(None)).Replace('\u00a0', ' ');
    }

    private static async Task PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        Assert.True(r.StatusCode is HttpStatusCode.SeeOther or HttpStatusCode.Redirect, url + " " + r.StatusCode);
    }

    [Fact]
    public async Task Every_kind_is_found_in_the_persons_own_counted_rows_and_the_linked_pages_show_the_same_sums()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync("tipsone");
        var view = await TipsAsync(w.Person);
        Assert.Equal([TipKind.Similar, TipKind.Small, TipKind.Fees, TipKind.Dearer], view.Tips.Select(t => t.Kind));      // 179.88, 126, 43, 24
        Assert.Equal([179.88m, 126m, 43m, 24m], view.Tips.Select(t => t.PerYear));      // fees: 30 + 12 - 4 + 5
        Assert.Equal(["CHF"], view.LeftOut);

        var page = await PageAsync(w.Person, "/tips");
        Assert.Contains("Fitnesshaus Beispiel", page);
        Assert.DoesNotContain("Kramladen", page);
        var ways = Ways().Matches(page).Select(m => m.Groups[1].Value).ToList();
        var fees = await PageAsync(w.Person, Assert.Single(ways, x => x.StartsWith("/overview?direction=", StringComparison.Ordinal) && x.Contains(w.Fees.ToString("D"), StringComparison.Ordinal)));
        Assert.Contains("43,00", fees);
        var contracts = await PageAsync(w.Person, Assert.Single(ways, x => x.StartsWith("/contracts?", StringComparison.Ordinal)));
        Assert.Contains("179,88", page);
        Assert.Contains("179,88", contracts);

        Assert.Contains("Fitnesshaus Beispiel", await PageAsync(w.Person, "/tips?look=b&at=4"));
        Assert.Contains("Kaffeebude", await PageAsync(w.Person, "/tips?look=c&group=small"));
        Assert.DoesNotContain("Kaffeebude", await PageAsync(w.Person, "/tips?look=c"));
        Assert.Contains("href=\"/tips\"", await PageAsync(w.Person, "/contracts/" + w.Contract));
        Assert.Contains("href=\"/tips\"", await PageAsync(w.Person, "/analysis"));

        // another person sees nothing of it
        var other = await app.NewPersonAsync("tipsother");
        Assert.Empty((await TipsAsync(other)).Tips);
        var empty = await PageAsync(other, "/tips");
        foreach (var word in new[] { "Fitnesshaus", "Filmkiste", "Kaffeebude", "Musterbank" }) Assert.DoesNotContain(word, empty);
    }

    [Fact]
    public async Task Passt_so_hides_a_tip_until_it_is_taken_back_or_the_price_rises_again_and_is_exported()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync("tipshide");
        var dearer = (await TipsAsync(w.Person)).Tips.Single(t => t.Kind == TipKind.Dearer);
        await PostAsync(w.Person, "/tips?look=a", ("do", "hide"), ("key", dearer.Key));
        var view = await TipsAsync(w.Person);
        Assert.DoesNotContain(view.Tips, t => t.Key == dearer.Key);
        Assert.Equal(dearer.Key, Assert.Single(view.Hidden).Key);
        Assert.Contains("Wieder zeigen", await PageAsync(w.Person, "/tips"));
        Assert.DoesNotContain("href=\"/tips\"", await PageAsync(w.Person, "/contracts/" + w.Contract));

        var zip = await app.ExportAsync(w.Person);
        var copy = await app.NewPersonAsync("tipscopy");
        await app.ApplyAsync(copy, zip);
        Assert.Contains(dearer.Key, await app.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'tips.hidden'", None, copy.Id));

        // the undo of the message is a post to an address
        await PostAsync(w.Person, "/tips?look=a&do=show&key=" + Uri.EscapeDataString(dearer.Key));
        Assert.Contains((await TipsAsync(w.Person)).Tips, t => t.Key == dearer.Key);

        await PostAsync(w.Person, "/tips?look=a", ("do", "hide"), ("key", dearer.Key));
        await app.Db.ExecAsync("update bookings set amount = -15 where user_id = $1 and contract_id = $2 and day > $3", None, w.Person.Id, w.Contract, Today.AddMonths(-2));
        await app.Db.ExecAsync("update contracts set amount = 15 where id = $1", None, w.Contract);
        var risen = (await TipsAsync(w.Person)).Tips.Single(t => t.Kind == TipKind.Dearer);
        Assert.Equal(60m, risen.PerYear);
        // "Wieder zeigen" of the folded list posts the same fields as the key
        await PostAsync(w.Person, "/tips?look=a", ("do", "hide"), ("key", risen.Key));
        await PostAsync(w.Person, "/tips?look=a", ("do", "show"), ("key", risen.Key));
        Assert.Contains((await TipsAsync(w.Person)).Tips, t => t.Key == risen.Key);
        // the payments of an account outside the spending say nothing, and its contract is not looked at
        await app.Db.ExecAsync("update accounts set in_spending = false where user_id = $1 and name = 'Girokonto'", None, w.Person.Id);
        Assert.DoesNotContain((await TipsAsync(w.Person)).Tips, t => t.Kind != TipKind.Similar);
    }

    [Fact]
    public async Task The_rows_of_the_walkthrough_show_every_kind_and_the_default_categories_still_come()
    {
        FinanceApp.SkipIfMissing();
        await using (var seed = app.Db.CreateCommand(await File.ReadAllTextAsync(Path.Combine(Repository.Root, "scripts", "walkthrough-seed.sql"), None))) await seed.ExecuteNonQueryAsync(None);
        var tips = (await TipsAsync(app.Anna)).Tips;
        Assert.Equal([TipKind.Dearer, TipKind.Similar, TipKind.Fees, TipKind.Small], tips.Select(t => t.Kind).Distinct().Order());
        // the default set is made on the first read, beside the rows the seed made with its keys
        await app.Anna.OkAsync(app.Anna.Get("/api/categories"));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from categories where user_id = $1 and key = 'leisure' and name in ('Leisure', 'Freizeit')", None, app.Anna.Id));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from categories c join categories p on p.id = c.parent_id where c.user_id = $1 and c.key = 'subscriptions.software' and p.key = 'subscriptions'", None, app.Anna.Id));
    }
}
