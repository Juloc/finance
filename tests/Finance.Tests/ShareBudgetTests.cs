using System.Net;
using System.Text.Json;

namespace Finance.Tests;

/// <summary>ARCHITECTURE 17.4: a budget or a contract of the owner is shown to a guest in full only when everything it counts lies in accounts shared with him, in part (no figure) when some of it does, and not at all otherwise.</summary>
public class ShareBudgetTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    [Fact]
    public async Task Budgets_are_full_partial_or_nothing_and_a_full_one_shows_the_owners_own_figure()
    {
        FinanceApp.SkipIfMissing();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (anna, ben, carla, dan) = (await app.NewPersonAsync("bud-anna-" + tag), await app.NewPersonAsync("bud-ben-" + tag), await app.NewPersonAsync("bud-carla-" + tag), await app.NewPersonAsync("bud-dan-" + tag));
        var (a, b) = (await anna.AccountAsync("Geteilt"), await anna.AccountAsync("Privat"));
        var day = DateTime.Now.ToString("yyyy-MM-dd");
        await anna.BookingAsync(a, day, -30m, "Markt");
        await anna.BookingAsync(b, day, -70m, "Laden");
        async Task<Guid> Budget(string name, params Guid[] accounts) => (await anna.OkAsync(anna.Post("/api/budgets", new { name = name + tag, amount = 200m, currency = "EUR", period = "monthly", accounts }))).GetProperty("id").GetGuid();
        var (full, partial, all, hidden) = (await Budget("Voll", a), await Budget("Teil", a, b), await Budget("Alles"), await Budget("Nur privat", b));
        await app.ShareAsync(anna, a, ben, "viewer");
        await app.ShareAsync(anna, a, carla, "editor");

        var owners = (await anna.OkAsync(anna.Get("/api/budgets"))).GetProperty("items").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetGuid());
        foreach (var guest in new[] { ben, carla })
        {
            var list = await guest.OkAsync(guest.Get("/api/budgets"));
            Assert.Empty(list.GetProperty("items").EnumerateArray());                                                  // none of his own
            var shared = list.GetProperty("shared").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetGuid());
            Assert.Equal(new[] { full, partial }.Order(), shared.Keys.Order());                                          // a budget over everything, and one of the private account, are not there at all
            var f = shared[full];
            Assert.Equal("full", f.GetProperty("visibility").GetString());
            var mine = owners[full];
            foreach (var key in new[] { "amount", "spent", "left", "effective", "percent", "periodStart", "periodEnd", "state", "daysLeft" })
                Assert.Equal(mine.GetProperty(key).GetRawText(), f.GetProperty(key).GetRawText());                       // the same figure the owner sees
            Assert.Equal("30", f.GetProperty("spent").GetString());                                                    // only the shared account's spending
            var p = shared[partial];
            Assert.Equal("partial", p.GetProperty("visibility").GetString());
            Assert.Equal(new[] { "id", "name", "owner", "period", "visibility" }.Order(), p.EnumerateObject().Select(x => x.Name).Order());   // a name, a period, no figure
            Assert.DoesNotContain("accounts", list.GetRawText());
            // a budget cannot be read or changed any other way
            Assert.Equal(HttpStatusCode.NotFound, (await guest.Get($"/api/budgets/{full}")).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.Delete($"/api/budgets/{full}")).Status);
        }
        Assert.Empty((await dan.OkAsync(dan.Get("/api/budgets"))).GetProperty("shared").EnumerateArray());
        // when the second account is shared, too, the partial one is full
        await app.ShareAsync(anna, b, ben, "viewer");
        var now = (await ben.OkAsync(ben.Get("/api/budgets"))).GetProperty("shared").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetGuid());
        Assert.Equal("full", now[partial].GetProperty("visibility").GetString());
        Assert.Equal("100", now[partial].GetProperty("spent").GetString());
        Assert.Contains(hidden, now.Keys);
        // revoked: gone at once
        await anna.DoneAsync(anna.Delete($"/api/accounts/{a}/shares/{carla.Id}"));
        Assert.Empty((await carla.OkAsync(carla.Get("/api/budgets"))).GetProperty("shared").EnumerateArray());
    }

    [Fact]
    public async Task Contracts_are_full_partial_or_nothing_by_the_accounts_of_their_payments_and_never_show_what_is_private_to_them()
    {
        FinanceApp.SkipIfMissing();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (anna, ben, dan) = (await app.NewPersonAsync("con-anna-" + tag), await app.NewPersonAsync("con-ben-" + tag), await app.NewPersonAsync("con-dan-" + tag));
        var (a, b) = (await anna.AccountAsync("Geteilt"), await anna.AccountAsync("Privat"));
        var day = DateTime.Now.AddDays(-20).ToString("yyyy-MM-dd");
        async Task<Guid> Contract(string name, params (Guid Account, decimal Amount)[] payments)
        {
            var id = (await anna.OkAsync(anna.Post("/api/contracts", new { name = name + tag, amount = 10m, currency = "EUR", cycle = "monthly", anchorOn = day, customerNumber = "KN-" + tag, contact = "Kontakt-" + tag, note = "Notiz-" + tag }))).GetProperty("id").GetGuid();
            foreach (var (account, amount) in payments)
            {
                var booking = await anna.BookingAsync(account, day, amount, name + tag);
                await anna.DoneAsync(anna.Put($"/api/bookings/{booking}/contract", new { contractId = id }));
            }
            return id;
        }
        var (full, partial, hidden, empty) = (await Contract("Voll", (a, -10m)), await Contract("Teil", (a, -10m), (b, -11m)), await Contract("Privat", (b, -12m)), await Contract("Leer"));
        await app.ShareAsync(anna, a, ben, "viewer");
        var list = await ben.OkAsync(ben.Get("/api/contracts"));
        Assert.Empty(list.GetProperty("items").EnumerateArray());
        var shared = list.GetProperty("shared").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetGuid());
        Assert.Equal(new[] { full, partial }.Order(), shared.Keys.Order());
        Assert.DoesNotContain(hidden, shared.Keys);
        Assert.Equal("full", shared[full].GetProperty("visibility").GetString());
        Assert.Equal("10", shared[full].GetProperty("amount").GetString());
        Assert.Equal("partial", shared[partial].GetProperty("visibility").GetString());
        Assert.Equal(new[] { "cycle", "id", "interval", "name", "owner", "visibility" }.Order(), shared[partial].EnumerateObject().Select(x => x.Name).Order());
        foreach (var secret in new[] { "KN-" + tag, "Kontakt-" + tag, "Notiz-" + tag, "customerNumber", "matchText" }) Assert.DoesNotContain(secret, list.GetRawText());
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Get($"/api/contracts/{full}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Put($"/api/contracts/{full}", new { name = "x", amount = 1m, currency = "EUR", cycle = "monthly", anchorOn = day })).Status);
        Assert.Empty((await dan.OkAsync(dan.Get("/api/contracts"))).GetProperty("shared").EnumerateArray());
        Assert.DoesNotContain(empty.ToString(), list.GetRawText());
    }
}
