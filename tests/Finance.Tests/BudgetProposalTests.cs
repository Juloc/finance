using System.Net;
using Base.Data;
using Finance.Budgets;

namespace Finance.Tests;

/// <summary>
/// The budget proposals on Budgets: the pure choice (four of the last six closed months, what is left out, the order and the cap of six) and the page (a proposal shows, "Anlegen" makes the budget and the proposal is gone,
/// "Nein" hides it for that person only, a person without the write right gets nothing). Invented data only (SEC-06).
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

    [Fact]
    public void Four_months_of_six_are_enough_and_three_are_not()
    {
        var (four, three) = (Guid.NewGuid(), Guid.NewGuid());
        var picked = BudgetProposals.Pick([.. Every(four, "Vier", 100m, 0, 2, 3, 5), .. Every(three, "Drei", 100m, 1, 2, 4)], Now, None, None);
        var only = Assert.Single(picked);
        Assert.Equal((four, 4), (only.CategoryId, only.Months));
    }

    [Fact]
    public void A_tiny_monthly_amount_is_no_proposal()
    {
        var (tiny, real) = (Guid.NewGuid(), Guid.NewGuid());
        var picked = BudgetProposals.Pick([.. Every(tiny, "Klein", 2m, 0, 1, 2, 3, 4, 5), .. Every(real, "Echt", 15m, 0, 1, 2, 3, 4, 5)], Now, None, None);
        Assert.Equal(real, Assert.Single(picked).CategoryId);
    }

    [Fact]
    public void A_month_that_is_the_current_one_or_older_than_six_does_not_count()
    {
        var c = Guid.NewGuid();
        var rows = new[] { Spend(c, "Alt", 0, 50m), Spend(c, "Alt", 1, 50m), Spend(c, "Alt", 2, 50m), new CategorySpend(c, "Alt", "EUR", new DateOnly(2026, 12, 1), 50m), new CategorySpend(c, "Alt", "EUR", new DateOnly(2026, 5, 1), 50m) };
        Assert.Empty(BudgetProposals.Pick(rows, Now, None, None));
    }

    [Fact]
    public void The_amount_is_the_monthly_suggestion_with_the_outlier_damped_and_rounded_up()
    {
        var c = Guid.NewGuid();
        // 100 x5 and one month of 900: damped to twice the median (200), weights 1..6: (100*15 + 200*6) / 21 = 128.57, up to a step of 10
        var rows = new[] { Spend(c, "Essen", 0, 100m), Spend(c, "Essen", 1, 100m), Spend(c, "Essen", 2, 100m), Spend(c, "Essen", 3, 100m), Spend(c, "Essen", 4, 100m), Spend(c, "Essen", 5, 900m) };
        var only = Assert.Single(BudgetProposals.Pick(rows, Now, None, None));
        Assert.Equal(BudgetSuggestion.Propose([100m, 100m, 100m, 100m, 100m, 900m], "monthly").Suggested, only.Amount);
        Assert.Equal(130m, only.Amount);
    }

    [Fact]
    public void A_category_a_budget_counts_or_the_person_said_no_to_is_left_out_and_a_parent_budget_covers_its_children()
    {
        var (covered, dismissed, child, free) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var parent = Guid.NewGuid();
        var tree = new[] { (Parent: parent, Id: child) }.ToLookup(x => x.Parent, x => x.Id);
        var coveredSet = BudgetProposals.Covered([new ScopeCategory(covered, false), new ScopeCategory(parent, true)], tree);
        Assert.Contains(child, coveredSet);
        Assert.DoesNotContain(free, coveredSet);
        // a parent without "with subcategories" leaves the child open
        Assert.DoesNotContain(child, BudgetProposals.Covered([new ScopeCategory(parent, false)], tree));
        var rows = new[] { Every(covered, "A", 60m, 0, 1, 2, 3), Every(dismissed, "B", 60m, 0, 1, 2, 3), Every(child, "C", 60m, 0, 1, 2, 3), Every(free, "D", 60m, 0, 1, 2, 3) }.SelectMany(x => x);
        var picked = BudgetProposals.Pick(rows, Now, coveredSet, new HashSet<Guid> { dismissed });
        Assert.Equal([free], picked.Select(p => p.CategoryId));
    }

    [Fact]
    public void The_largest_amounts_come_first_and_there_are_at_most_six()
    {
        var ids = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        var rows = ids.SelectMany((id, i) => Every(id, "K" + i, 10m * (i + 1), 0, 1, 2, 3, 4, 5));
        var picked = BudgetProposals.Pick(rows, Now, None, None);
        Assert.Equal(6, picked.Count);
        Assert.Equal([80m, 70m, 60m, 50m, 40m, 30m], picked.Select(p => p.Amount));
        Assert.Equal(ids[7], picked[0].CategoryId);
    }

    [Fact]
    public void Two_currencies_of_one_category_are_two_sums_never_one()
    {
        var c = Guid.NewGuid();
        var rows = new[] { Every(c, "X", 40m, 0, 1, 2), Every(c, "X", 40m, 3, 4, 5).Select(r => r with { Currency = "USD" }) }.SelectMany(x => x);
        Assert.Empty(BudgetProposals.Pick(rows, Now, None, None));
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
        Assert.Contains("etwa 80 €", html);
        Assert.Contains(food.ToString("D"), html);
        Assert.DoesNotContain(WebUtility.HtmlEncode(otherName), html);
        Assert.DoesNotContain("etwa 30,00", html);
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
        Assert.Equal([(name, 80m, "EUR", "monthly", false)], row);
        var (_, html) = await GetAsync(p, "/budgets");
        Assert.DoesNotContain("etwa 80 €", html);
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
        Assert.DoesNotContain("etwa 80 €", (await GetAsync(p, "/budgets")).Html);
        Assert.Contains("etwa 80 €", (await GetAsync(stranger, "/budgets")).Html);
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
        Assert.DoesNotContain("etwa 80 €", (await GetAsync(p, "/budgets")).Html);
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
}
