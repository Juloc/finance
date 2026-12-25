using System.Globalization;
using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Start;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// What each source of an own card answers, on a real PostgreSQL: today's figures and the months of them, and nothing of another person's, whatever ids are asked for. Days relative to the clock of the run; invented data only (SEC-06).
/// The months are counted from the end: 11 is the running one.
/// </summary>
public class StartOwnFiguresTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);
    private static DateOnly Month => new(Today.Year, Today.Month, 1);
    private static string Text(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed record Made(Person Person, Guid Account, Guid Food, Guid Budget, Guid Goal, Guid Depot);

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("own" + Guid.NewGuid().ToString("N")[..8]);

    // 1000 on the account today; this month 2000 in and 50 for food, the month before 30 and two months before 40 for food; a budget of 100 on food, a contract of 10 a month paid in the month before,
    // a goal of 300 of 1200 and a depot of 10 pieces at 120.5
    private async Task<Made> FilledAsync()
    {
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro Eigen");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 1000m, currency = "EUR", asOf = Text(Today) }));
        var food = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        var budget = (await p.OkAsync(p.Post("/api/budgets", new { name = "Essen Eigen", amount = 100m, currency = "EUR", period = "monthly", carry = "off", categories = new[] { new { id = food, includeChildren = true } } }))).GetProperty("id").GetGuid();
        var contract = (await p.OkAsync(p.Post("/api/contracts", new { name = "Kiste Beispiel", amount = 10m, currency = "EUR", cycle = "monthly", anchorOn = Text(Month.AddMonths(-1)), accountId = account, categoryId = food }))).GetProperty("id").GetGuid();
        await p.BookingAsync(account, Text(Today), 2000m, "Lohn Beispiel");
        foreach (var (day, amount) in new[] { (Today, -50m), (Month.AddMonths(-1), -30m), (Month.AddMonths(-2), -40m) })
        {
            var id = await p.BookingAsync(account, Text(day), amount, "Markt Beispiel");
            await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = food }));
            if (day == Month.AddMonths(-1)) await app.Db.ExecAsync("update bookings set contract_id = $2 where id = $1", None, id, contract);
        }
        var goal = Guid.NewGuid();
        await app.Db.ExecAsync("insert into savings_goals (id, user_id, name, target, currency, saved, created_at, updated_at) values ($1, $2, 'Reise Beispiel', 1200, 'EUR', 300, now(), now())", None, goal, p.Id);
        await app.Db.ExecAsync("insert into savings_goal_steps (id, user_id, goal_id, at, saved) values ($1, $2, $3, $4, 100), ($5, $2, $3, now(), 300)", None, Guid.NewGuid(), p.Id, goal, DateTime.UtcNow.AddMonths(-3), Guid.NewGuid());
        var depot = (await p.OkAsync(p.Post("/api/accounts", new { name = "Depot Eigen", kind = "depot", currency = "EUR" }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", new { type = "buy", day = Text(Month.AddMonths(-2)), quantity = 10m, amount = 1000m, currency = "EUR", isin = "XS0000000017" }));
        var security = (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        foreach (var day in new[] { Month.AddMonths(-2), Month.AddMonths(-1).AddDays(-1), Month.AddDays(-1), Today }.Distinct())
            await p.DoneAsync(p.Post($"/api/securities/{security}/prices", new { day = Text(day), price = 120.5m, currency = "EUR" }));
        return new(p, account, food, budget, goal, depot);
    }

    private async Task<OwnData> ReadAsync(Person p, string what, params string[] ids)
    {
        var card = new OwnCard(what, "number", false, ids, 12, "month", null, null);
        return (await app.Services.GetRequiredService<StartService>().OwnAsync(p.Id, card, None)).Data!;
    }

    [Fact]
    public async Task Each_source_gives_the_figures_of_its_own_pages_and_their_months()
    {
        FinanceApp.SkipIfMissing();
        var m = await FilledAsync();
        var p = m.Person;

        // an account nobody has said a figure of adds nothing and takes nothing from the sum
        await p.AccountAsync("Leer Eigen");
        var both = await ReadAsync(p, OwnCard.Accounts);
        Assert.Equal((2, false, 1000m), (both.Parts.Count, both.Incomplete, OwnView.Of(new(OwnCard.Accounts, "number", false, [], 12, "none", null, null), both).Sum));
        var account = both.Parts.Single(x => !x.Empty);
        Assert.Equal(("Giro Eigen", 1000m), (account.Name, account.Value));
        // walked back from today's figure over the booked rows
        Assert.Equal(1000m - 1950m, account.Months[10]);
        Assert.Equal(account.Months[10], account.ThenMonth);

        var worth = await ReadAsync(p, OwnCard.Worth);
        Assert.Contains(worth.Parts, x => x.Id == "accounts" && x.Value == 1000m && x.Months[10] == -950m);
        Assert.Contains(worth.Parts, x => x.Id == "depots" && x.Value == 1205m);

        var inout = await ReadAsync(p, OwnCard.InOut);
        Assert.Equal([2000m, 50m], inout.Parts.Select(x => x.Value!.Value));
        Assert.Equal((30m, 40m), (inout.Parts[1].Months[10], inout.Parts[1].Months[9]));
        Assert.Equal(30m, inout.Parts[1].ThenMonth);
        Assert.Null(inout.Parts[1].Months[8]);      // before the first booking nothing is known

        var spending = (await ReadAsync(p, OwnCard.Spending)).Parts.Single();
        Assert.Equal((m.Food.ToString("D"), 50m, 30m), (spending.Id, spending.Value, spending.Months[10]));
        var income = (await ReadAsync(p, OwnCard.Income)).Parts.Single();
        Assert.Equal(("none", "start.cat_without", 2000m), (income.Id, income.NameKey, income.Value));

        var budget = (await ReadAsync(p, OwnCard.Budgets)).Parts.Single();
        Assert.Equal((m.Budget.ToString("D"), 50m, 100m, 30m), (budget.Id, budget.Value, budget.Reach, budget.Months[10]));

        var contracts = (await ReadAsync(p, OwnCard.Contracts)).Parts.Single();
        Assert.Equal((m.Food.ToString("D"), 10m, 30m, 0m), (contracts.Id, contracts.Value, contracts.Months[10], contracts.Months[11]));

        var goal = (await ReadAsync(p, OwnCard.Goals)).Parts.Single();
        Assert.Equal((m.Goal.ToString("D"), 300m, 1200m, 100m), (goal.Id, goal.Value, goal.Reach, goal.Months[10]));
        Assert.Null(goal.Months[7]);        // before its first step

        var depot = (await ReadAsync(p, OwnCard.Depot)).Parts.Single();
        Assert.Equal(1205m, depot.Value);
        Assert.Null(depot.Months[8]);       // before the first trade there was no depot
    }

    [Fact]
    public async Task Another_persons_ids_give_nothing_and_a_person_with_nothing_has_no_parts()
    {
        FinanceApp.SkipIfMissing();
        var theirs = await FilledAsync();
        var p = await PersonAsync();
        await p.AccountAsync("Leer");
        foreach (var (what, _) in OwnCard.Goes)
        {
            var all = await ReadAsync(theirs.Person, what);
            var ids = all.Parts.Select(x => x.Id).Where(x => Guid.TryParse(x, out var _)).ToArray();
            var data = await ReadAsync(p, what, ids);
            var view = OwnView.Of(new(what, "number", false, ids, 12, "none", null, null), data);
            if (ids.Length > 0) Assert.Empty(view.Parts);
            Assert.DoesNotContain(data.Parts, x => ids.Contains(x.Id) || x.Name is "Giro Eigen" or "Essen Eigen" or "Reise Beispiel");
        }
    }

    [Fact]
    public async Task The_page_with_a_card_of_every_source_makes_at_most_ten_trips()
    {
        FinanceApp.SkipIfMissing();
        var m = await FilledAsync();
        var p = m.Person;
        foreach (var (what, _) in OwnCard.Goes)
            await p.OkAsync(p.Post("/api/start/layout", new { @do = "add", kind = "own", settings = new { what, how = "number" } }));
        // one that is not valid is refused
        var bad = await p.Post("/api/start/layout", new { @do = "add", kind = "own", settings = new { what = "budgets", how = "line" } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
        var response = await p.RawGetAsync("/", withCookie: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(None));
        Assert.Contains("gespart von 1.200", html);
        Assert.DoesNotContain("Gerade nicht verfügbar", html);
        var counts = response.Headers.GetValues("X-Base-Counts").Single();
        var trips = PageBudgetTests.TripsOf(counts);
        Assert.True(trips <= 10, $"/ made {trips} trips to the database: {counts}");
    }

    // every what with every how, together and apart, with a comparison, a target and a colour: the page draws each, and with the amounts hidden no amount is in it
    [Fact]
    public async Task Every_picture_is_drawn_and_hides_its_amounts()
    {
        FinanceApp.SkipIfMissing();
        var m = await FilledAsync();
        var p = m.Person;
        var cards = OwnCard.Goes.SelectMany(g => g.How.SelectMany(how => new[] { false, true }.Select(apart => new OwnCard(g.What, how, apart, [], apart ? 3 : 12, apart ? "year" : "month", 40m, apart ? null : 3)))).ToList();
        foreach (var chunk in cards.Chunk(BoardLayout.MaxCards))
        {
            var board = chunk.Select((c, i) => new BoardItem("own-" + i, OwnCard.Kind, 1 + i % 4, null, c.Settings())).ToList();
            var stored = new BoardLayout(board, []).Write();
            await app.Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'start.board', $2::text::jsonb) on conflict (user_id, key) do update set value = excluded.value", None, p.Id, stored);
            foreach (var hidden in new[] { false, true })
            {
                var answer = hidden ? await p.RawGetAsync("/", "fin_hide=1") : await p.RawGetAsync("/", withCookie: true);
                var html = WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(None));
                Assert.Contains("sp-own", html);
                Assert.DoesNotContain("Gerade nicht verfügbar", html);
                Assert.DoesNotContain("NaN", html);
                if (hidden) Assert.DoesNotMatch("[0-9]\\s*€", html);
            }
        }
    }

    [Fact]
    public async Task The_pages_own_request_adds_a_card_with_its_choice()
    {
        FinanceApp.SkipIfMissing();
        var p = (await FilledAsync()).Person;
        async Task<HttpStatusCode> PostAsync(params (string Name, string Value)[] fields)
        {
            var request = Person.Request(HttpMethod.Post, "/", null, p.Cookie);
            request.Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Name, f.Value)));
            return (await p.SendRawAsync(request)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(("do", "add"), ("device", "pc"), ("card", "own"), ("title", "Mein Kuchen"), ("s.what", "accounts"), ("s.how", "pie")));
        Assert.NotEqual(HttpStatusCode.SeeOther, await PostAsync(("do", "add"), ("device", "pc"), ("card", "own"), ("s.what", "budgets"), ("s.how", "line")));
        var html = WebUtility.HtmlDecode(await (await p.RawGetAsync("/", withCookie: true)).Content.ReadAsStringAsync(None));
        Assert.Contains("Mein Kuchen", html);
        var board = await app.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'start.board'", None, p.Id);
        Assert.DoesNotContain("\"line\"", board);
    }
}
