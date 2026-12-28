using System.Net;
using Base.Data;
using Finance.Budgets;

namespace Finance.Tests;

/// <summary>
/// The budget proposals: the pure choice (what is offered, how much, what stays out) and the pages: Budgets shows a few ("Anlegen", "Nein" for that person only, nothing without the write right), Budget-Vorschläge all of them,
/// made with one press and taken back with one. Invented data only (SEC-06).
/// </summary>
public partial class BudgetProposalTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly DateOnly Now = new(2026, 12, 16);               // the closed months are June to November 2026
    private static readonly DateOnly[] Months = BudgetProposals.ClosedMonths(Now);
    private static readonly IReadOnlySet<Guid> None = new HashSet<Guid>();

    private static CategorySpend Spend(Guid category, string name, int monthIndex, decimal spent, string currency = "EUR") => new(category, name, currency, Months[monthIndex], spent);

    private static IEnumerable<CategorySpend> Every(Guid category, string name, decimal spent, params int[] months) => months.Select(m => Spend(category, name, m, spent));

    // ---- the choice

    [Fact]
    public void The_closed_months_are_the_six_before_the_current_one_oldest_first()
    {
        Assert.Equal([new DateOnly(2026, 6, 1), new(2026, 7, 1), new(2026, 8, 1), new(2026, 9, 1), new(2026, 10, 1), new(2026, 11, 1)], Months);
        Assert.Equal(new DateOnly(2025, 12, 1), BudgetProposals.ClosedMonths(new DateOnly(2026, 6, 30))[0]);
    }

    /// <summary>The offers for rows whose categories are all at the top, or below the parents named.</summary>
    private static List<BudgetOffer> Offers(IReadOnlyList<CategorySpend> rows, IReadOnlySet<Guid>? covered = null, IReadOnlySet<Guid>? dismissed = null, int less = BudgetProposals.Less, params (Guid Child, Guid Parent)[] below) =>
        BudgetProposals.All(rows, [.. rows.Select(r => (r.CategoryId, r.Name)).Distinct().Select(c => new CategoryNode(c.CategoryId, c.Name, below.Where(b => b.Child == c.CategoryId).Select(b => (Guid?)b.Parent).FirstOrDefault())),
            .. below.Select(b => b.Parent).Distinct().Where(p => rows.All(r => r.CategoryId != p)).Select(p => new CategoryNode(p, "Oben", null))], Now, covered ?? None, dismissed ?? None, less);

    [Fact]
    public void Every_category_with_spending_is_offered_and_four_months_of_six_make_a_regular_one()
    {
        var (four, three) = (Guid.NewGuid(), Guid.NewGuid());
        var offers = Offers([.. Every(four, "Vier", 100m, 0, 2, 3, 5), .. Every(three, "Drei", 100m, 1, 2, 4)]);
        Assert.Equal([(four, 4, true), (three, 3, false)], offers.Select(o => (o.CategoryId, o.Months, o.Regular)));
        Assert.Equal(four, Assert.Single(BudgetProposals.First(offers)).CategoryId);
    }

    [Fact]
    public void A_tiny_monthly_amount_is_no_proposal()
    {
        var (tiny, real) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(real, Assert.Single(Offers([.. Every(tiny, "Klein", 2m, 0, 1, 2, 3, 4, 5), .. Every(real, "Echt", 15m, 0, 1, 2, 3, 4, 5)])).CategoryId);
    }

    [Fact]
    public void A_month_that_is_the_current_one_or_older_than_six_does_not_count()
    {
        var c = Guid.NewGuid();
        Assert.Empty(Offers([new(c, "Alt", "EUR", new DateOnly(2026, 12, 1), 50m), new(c, "Alt", "EUR", new DateOnly(2026, 5, 1), 50m)]));
    }

    [Theory]
    [InlineData(80, 0, 10, 70)]            // 72, down to a step of 5
    [InlineData(412, 0, 10, 370)]          // 370.80, down to a step of 10
    [InlineData(412, 0, 0, 410)]           // the same as usual, never more
    [InlineData(1000, 900, 20, 950)]       // only the 100 that no contract takes can be less: 980, down to a step of 50
    [InlineData(910, 905, 10, 950)]        // down would lie under the contracts, so up
    [InlineData(0, 0, 10, 0)]
    public void The_amount_is_a_little_less_than_usual_and_never_below_what_contracts_take(int usual, int bound, int percent, int amount) =>
        Assert.Equal(amount, BudgetSuggestion.Less(usual, bound, percent));

    [Fact]
    public void What_is_usual_is_the_damped_average_and_contracts_are_in_it_once()
    {
        var c = Guid.NewGuid();
        // 100 x5 and one month of 900: damped to twice the median (200), weights 1..6: (100*15 + 200*6) / 21 = 128.57
        CategorySpend[] rows = [.. Every(c, "Essen", 100m, 0, 1, 2, 3, 4), Spend(c, "Essen", 5, 900m)];
        var only = Assert.Single(Offers(rows));
        Assert.Equal((128.57m, 0m, 110m), (only.Usual, only.Fixed, only.Amount));
        // with a contract of 50 each month on top: usual is 178.57, and only the free part is cut (50 + 115.71)
        only = Assert.Single(Offers([.. rows.Select(r => r with { Spent = r.Spent + 50m, Fixed = 50m })]));
        Assert.Equal((178.57m, 50m, 160m), (only.Usual, only.Fixed, only.Amount));
        // contracts alone are no budget
        Assert.Empty(Offers([.. Every(c, "Miete", 700m, 0, 1, 2, 3, 4, 5).Select(r => r with { Fixed = 700m })]));
    }

    [Fact]
    public void A_category_is_offered_with_its_subcategories_and_these_are_its_parts()
    {
        var (top, child, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        CategorySpend[] rows = [.. Every(top, "Freizeit", 20m, 0, 1, 2, 3, 4, 5), .. Every(child, "Kino", 30m, 0, 1, 2, 3, 4, 5), .. Every(other, "Essen gehen", 50m, 0, 1, 2, 3, 4, 5)];
        var offer = Assert.Single(Offers(rows, below: [(child, top), (other, top)]));
        Assert.Equal((top, true, 100m), (offer.CategoryId, offer.Whole, offer.Usual));
        Assert.Equal([(other, true, 50m), (child, true, 30m), (top, false, 20m)], offer.Parts.Select(p => (p.CategoryId, p.Whole, p.Usual)));
        Assert.Equal(offer.Usual, offer.Parts.Sum(p => p.Usual));
        // one part alone is the category itself
        Assert.Empty(Assert.Single(Offers([.. Every(child, "Kino", 30m, 0, 1, 2, 3)], below: [(child, top)])).Parts);
    }

    [Fact]
    public void Money_a_budget_counts_already_is_never_offered_again()
    {
        var (top, child, other, free, no) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var tree = new[] { (Parent: top, Id: child), (Parent: top, Id: other) }.ToLookup(x => x.Parent, x => x.Id);
        CategorySpend[] rows = [.. Every(top, "Freizeit", 40m, 0, 1, 2, 3), .. Every(child, "Kino", 30m, 0, 1, 2, 3), .. Every(other, "Essen gehen", 50m, 0, 1, 2, 3), .. Every(free, "Frei", 60m, 0, 1, 2, 3), .. Every(no, "Nein", 70m, 0, 1, 2, 3)];
        (Guid, Guid)[] below = [(child, top), (other, top)];
        // the whole tree is in a budget
        Assert.DoesNotContain(Offers(rows, BudgetProposals.Covered([new ScopeCategory(top, true)], tree), below: below), o => o.CategoryId == top || o.CategoryId == child || o.CategoryId == other);
        // one part of it is: the others one by one
        Assert.Equal([(free, true), (other, true), (top, false)], Offers([.. rows.Where(r => r.CategoryId != no)], BudgetProposals.Covered([new ScopeCategory(child, true)], tree), below: below).Select(o => (o.CategoryId, o.Whole)));
        // said no: still there to choose, never proposed by itself
        var offers = Offers(rows, dismissed: new HashSet<Guid> { no }, below: below);
        Assert.False(offers.Single(o => o.CategoryId == no).Regular);
        Assert.DoesNotContain(BudgetProposals.First(offers), o => o.CategoryId == no);
    }

    [Fact]
    public void The_largest_come_first_and_Budgets_shows_three()
    {
        var ids = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        var offers = Offers([.. ids.SelectMany((id, i) => Every(id, "K" + i, 10m * (i + 1), 0, 1, 2, 3, 4, 5))]);
        Assert.Equal(ids.Reverse(), offers.Select(o => o.CategoryId));
        Assert.Equal(ids.Reverse().Take(3), BudgetProposals.First(offers).Select(o => o.CategoryId));
    }

    [Fact]
    public void Two_currencies_of_one_category_are_two_sums_never_one()
    {
        var c = Guid.NewGuid();
        var offers = Offers([.. Every(c, "X", 40m, 0, 1, 2), .. Every(c, "X", 40m, 3, 4, 5).Select(r => r with { Currency = "USD" })]);
        Assert.Equal(["EUR", "USD"], offers.Select(o => o.Currency).Order());
        Assert.All(offers, o => Assert.Equal((3, false), (o.Months, o.Regular)));
        Assert.Equal(2, offers.Select(o => o.Key).Distinct().Count());
    }

    // ---- the page

    private static string Ago(int months, int day = 5) => new DateOnly(DateTime.Now.Year, DateTime.Now.Month, 1).AddMonths(-months).AddDays(day - 1).ToString("yyyy-MM-dd");

    private async Task<(Person Person, Guid Food, string FoodName, Guid Other, string OtherName)> SetupAsync(int foodMonths = 5, bool contract = false)
    {
        var p = await app.NewPersonAsync("prop" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Vorschlag Konto");
        var items = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Where(c => !c.TryGetProperty("parentId", out var parent) || parent.ValueKind == System.Text.Json.JsonValueKind.Null).ToList();
        var (food, other) = (items[0], items[1]);
        var (foodId, otherId) = (food.GetProperty("id").GetGuid(), other.GetProperty("id").GetGuid());
        for (var m = 1; m <= foodMonths; m++) await SetCategoryAsync(await p.BookingAsync(account, Ago(m), -80m, "Laden Beispiel"), foodId);
        // the other category: spending in three months only, so it is no proposal
        for (var m = 1; m <= 3; m++) await SetCategoryAsync(await p.BookingAsync(account, Ago(m), -30m, "Kiosk Beispiel"), otherId);
        if (contract)
        {
            var id = (await p.OkAsync(p.Post("/api/contracts", new { name = "Miete Beispiel", amount = 80m, currency = "EUR", cycle = "monthly", anchorOn = Ago(1) }))).GetProperty("id").GetGuid();
            await app.Db.ExecAsync("update bookings set contract_id = $2, contract_source = 'manual' where user_id = $1 and category_id = $3", CancellationToken.None, p.Id, id, foodId);
        }
        return (p, foodId, food.GetProperty("name").GetString()!, otherId, other.GetProperty("name").GetString()!);
    }

    private Task SetCategoryAsync(Guid booking, Guid category) => app.Db.ExecAsync("update bookings set category_id = $2, category_source = 'manual' where id = $1", CancellationToken.None, booking, category);

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync());
    }

    private static async Task<(HttpStatusCode Status, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, r.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task A_category_with_regular_spending_is_offered_at_the_top_and_one_with_less_is_not()
    {
        FinanceApp.SkipIfMissing();
        var (p, food, name, _, otherName) = await SetupAsync();
        var (status, html) = await GetAsync(p, "/budgets");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(">Vorschlag<", html);
        Assert.Contains(WebUtility.HtmlEncode(name), html);
        Assert.Contains("65 € im Monat", html);
        Assert.Contains(food.ToString("D"), html);
        Assert.DoesNotContain(WebUtility.HtmlEncode(otherName), html);
        
    }

    [Fact]
    public async Task Anlegen_makes_a_monthly_budget_for_the_category_and_the_proposal_is_gone()
    {
        FinanceApp.SkipIfMissing();
        var (p, food, name, _, _) = await SetupAsync();
        var made = await PostAsync(p, "/budgets", ("do", "accept"), ("categoryId", food.ToString("D")));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        var row = await app.Db.QueryAsync("select b.name, b.amount, b.currency, b.period, c.include_children from budgets b join budget_categories c on c.budget_id = b.id where b.user_id = $1 and c.category_id = $2",
            r => (r.GetString(0), r.GetDecimal(1), r.GetString(2), r.GetString(3), r.GetBoolean(4)), CancellationToken.None, p.Id, food);
        Assert.Equal([(name, 65m, "EUR", "monthly", true)], row);
        var (_, html) = await GetAsync(p, "/budgets");
        Assert.DoesNotContain("65 € im Monat", html);
        Assert.DoesNotContain(">Vorschlag<", html);
        // the same answer again: the proposal is not there any more, nothing is made twice
        var again = await PostAsync(p, "/budgets", ("do", "accept"), ("categoryId", food.ToString("D")));
        Assert.Equal(HttpStatusCode.SeeOther, again.Status);
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from budgets where user_id = $1", CancellationToken.None, p.Id));
    }

    [Fact]
    public async Task Nein_hides_the_proposal_for_that_person_only()
    {
        FinanceApp.SkipIfMissing();
        var (p, food, _, _, _) = await SetupAsync();
        var (stranger, _, _, _, _) = await SetupAsync();
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/budgets", ("do", "dismiss"), ("categoryId", food.ToString("D")))).Status);
        Assert.DoesNotContain("65 € im Monat", (await GetAsync(p, "/budgets")).Html);
        Assert.Contains("65 € im Monat", (await GetAsync(stranger, "/budgets")).Html);
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from budget_proposal_dismissals where user_id = $1", CancellationToken.None, p.Id));
        // a category of somebody else cannot be dismissed into this person's table
        var foreign = await PostAsync(stranger, "/budgets", ("do", "dismiss"), ("categoryId", Guid.NewGuid().ToString("D")));
        Assert.NotEqual(HttpStatusCode.SeeOther, foreign.Status);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from budget_proposal_dismissals where user_id = $1", CancellationToken.None, stranger.Id));
    }

    [Fact]
    public async Task Bookings_linked_to_a_contract_do_not_make_a_proposal()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, _, _) = await SetupAsync(contract: true);
        Assert.DoesNotContain("65 € im Monat", (await GetAsync(p, "/budgets")).Html);
    }

    [Fact]
    public async Task A_person_without_the_write_right_sees_no_proposals_and_cannot_answer_them()
    {
        FinanceApp.SkipIfMissing();
        var (_, food, _, _, _) = await SetupAsync();
        var nobody = await app.NewPersonWithoutRightsAsync("noprop" + Guid.NewGuid().ToString("N")[..8]);
        Assert.NotEqual(HttpStatusCode.OK, (await GetAsync(nobody, "/budgets")).Status);
        var accept = await PostAsync(nobody, "/budgets", ("do", "accept"), ("categoryId", food.ToString("D")));
        Assert.NotEqual(HttpStatusCode.SeeOther, accept.Status);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from budgets where user_id = $1", CancellationToken.None, nobody.Id));
    }

    // ---- the page of all of them

    private static string Key(Guid category, char how = 'w') => category.ToString("N") + how + "EUR";

    private Task<List<(string Name, decimal Amount)>> BudgetsAsync(Person p) => app.Db.QueryAsync("select name, amount from budgets where user_id = $1 order by amount desc", r => (r.GetString(0), r.GetDecimal(1)), CancellationToken.None, p.Id);

    [Fact]
    public async Task Several_budgets_are_made_at_once_with_the_typed_amounts_and_taken_back_at_once()
    {
        FinanceApp.SkipIfMissing();
        var (p, food, name, other, otherName) = await SetupAsync();
        Assert.Contains(Key(other), (await GetAsync(p, "/budgets/offers")).Html);
        var made = await PostAsync(p, "/budgets/offers", ("take", Key(food)), ("take", Key(other)), ("take", Key(Guid.NewGuid())), ("amount-" + Key(food), "72,50"), ("amount-" + Key(other), "10"));
        Assert.Equal((HttpStatusCode.SeeOther, "/budgets"), made);
        Assert.Equal([(name, 72.50m), (otherName, 10m)], await BudgetsAsync(p));
        var at = await app.Db.ScalarAsync<long>("select (extract(epoch from created_at) * 1000000)::bigint from budgets where user_id = $1 limit 1", CancellationToken.None, p.Id);
        // one that was changed meanwhile stays, and nobody else can take them back
        await app.Db.ExecAsync("update budgets set updated_at = now() + interval '1 second' where user_id = $1 and name = $2", CancellationToken.None, p.Id, name);
        var (stranger, _, _, _, _) = await SetupAsync();
        await PostAsync(stranger, "/budgets/offers?undo=" + at);
        Assert.Equal(2, (await BudgetsAsync(p)).Count);
        await PostAsync(p, "/budgets/offers?undo=" + at);
        Assert.Equal([(name, 72.50m)], await BudgetsAsync(p));
    }

    [Fact]
    public async Task A_wrong_amount_makes_nothing_and_keeps_what_was_typed()
    {
        FinanceApp.SkipIfMissing();
        var (p, food, _, other, _) = await SetupAsync();
        foreach (var wrong in new[] { "abc", "", "0", "-5" })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync(p, "/budgets/offers", ("take", Key(food)), ("take", Key(other)), ("amount-" + Key(food), "72,50"), ("amount-" + Key(other), wrong))).Status);
        Assert.Empty(await BudgetsAsync(p));
        // nothing ticked is no error, only a word about it
        Assert.Equal((HttpStatusCode.SeeOther, "/budgets/offers"), await PostAsync(p, "/budgets/offers", ("amount-" + Key(food), "72,50")));
    }

    [Fact]
    public async Task Subcategories_stand_for_their_category_so_no_money_is_in_two_budgets()
    {
        FinanceApp.SkipIfMissing();
        var (p, food, name, other, otherName) = await SetupAsync();
        await app.Db.ExecAsync("update categories set parent_id = $2 where user_id = $1 and id = $3", CancellationToken.None, p.Id, food, other);
        Assert.Contains("Übrige", WebUtility.HtmlDecode((await GetAsync(p, "/budgets/offers")).Html));
        var made = await PostAsync(p, "/budgets/offers", ("take", Key(food)), ("take", Key(other)), ("take", Key(food, 'a')), ("amount-" + Key(food), "90"), ("amount-" + Key(other), "20"), ("amount-" + Key(food, 'a'), "70"));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        Assert.Equal([(name, 70m), (otherName, 20m)], await BudgetsAsync(p));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from budget_categories where user_id = $1 and category_id = $2 and not include_children", CancellationToken.None, p.Id, food));
    }
}
