using System.Net;
using System.Text.RegularExpressions;
using Base.Data;

namespace Finance.Tests;

/// <summary>
/// The window of a budget with its categories and accounts, the accounts a new one starts with and the accounts of several budgets at once: saving keeps what the window does not say, another person's or an account not in use
/// is refused, and many at once can be taken back. Invented data only.
/// </summary>
public partial class BudgetWindowTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("bw" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<string> PageAsync(Person p, string url) => await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(None);

    private static async Task<(HttpStatusCode Status, string? Location, string Html)> SendAsync(Person p, string url, IEnumerable<(string, string)> fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, r.Headers.Location?.OriginalString, await r.Content.ReadAsStringAsync(None));
    }

    [GeneratedRegex("<input[^>]*name=\"(categories|accounts|budgets)\" value=\"([^\"]+)\"[^>]*>")]
    private static partial Regex Box();

    /// <summary>What the form of a page would send of its boxes, untouched.</summary>
    private static List<(string, string)> Ticked(string html) => [.. Box().Matches(html).Where(m => m.Value.Contains(" checked")).Select(m => (m.Groups[1].Value, m.Groups[2].Value))];

    private static (string, string)[] Fields(string name, params (string, string)[] more) =>
        [("name", name), ("amount", "100"), ("currency", "EUR"), ("kind", "monthly"), ("rest", "none"), ("carryStart", "first"), ("isActive", "on"), .. more];

    private static async Task<Guid> BudgetAsync(Person p, string name, object[]? categories = null, Guid[]? accounts = null, Guid[]? merchants = null, Guid[]? collections = null) =>
        (await p.OkAsync(p.Post("/api/budgets", new { name, amount = 100m, currency = "EUR", period = "monthly", carry = "off", categories, accounts, merchants, collections }))).GetProperty("id").GetGuid();

    private Task<List<(Guid, bool)>> CategoriesAsync(Person p, Guid budget) =>
        app.Db.QueryAsync("select category_id, include_children from budget_categories where user_id = $1 and budget_id = $2 order by category_id", r => (r.GetGuid(0), r.GetBoolean(1)), None, p.Id, budget);

    private Task<List<Guid>> ScopeAsync(Person p, Guid budget, string table, string column) =>
        app.Db.QueryAsync($"select {column} from {table} where user_id = $1 and budget_id = $2 order by {column}", r => r.GetGuid(0), None, p.Id, budget);

    private Task<List<Guid>> AccountsAsync(Person p, Guid budget) => ScopeAsync(p, budget, "budget_accounts", "account_id");

    private async Task<(Guid Parent, Guid[] Children)> TreeAsync(Person p)
    {
        var all = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToList();
        var food = all.Single(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        var children = all.Where(c => c.TryGetProperty("parentId", out var up) && up.ValueKind == System.Text.Json.JsonValueKind.String && up.GetGuid() == food).Select(c => c.GetProperty("id").GetGuid()).ToArray();
        Assert.True(children.Length > 1);
        return (food, children);
    }

    [Fact]
    public async Task Saving_the_window_untouched_keeps_everything_the_budget_counts()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (food, children) = await TreeAsync(p);
        var account = await p.AccountAsync("Haus Beispiel");
        var merchant = (await p.OkAsync(p.Post("/api/merchants", new { name = "Laden Beispiel" }))).GetProperty("merchant").GetProperty("id").GetGuid();
        var collection = (await p.OkAsync(p.Post("/api/collections", new { name = "Reise Beispiel" }))).GetProperty("id").GetGuid();
        // a parent that counts alone, one that counts alone beside one of its own, a parent with all under it
        object[][] shapes = [[new { id = food, includeChildren = false }], [new { id = food, includeChildren = false }, new { id = children[0], includeChildren = false }], [new { id = food, includeChildren = true }]];
        foreach (var categories in shapes)
        {
            var id = await BudgetAsync(p, "Alles Beispiel " + Guid.NewGuid().ToString("N")[..4], categories, [account], [merchant], [collection]);
            var before = await CategoriesAsync(p, id);
            var html = await PageAsync(p, $"/budgets/{id}/edit");
            var sent = await SendAsync(p, $"/budgets/{id}/edit", Fields("Alles Beispiel", [.. Ticked(html)]));
            Assert.Equal(HttpStatusCode.SeeOther, sent.Status);
            Assert.Equal(before, await CategoriesAsync(p, id));
            Assert.Equal([account], await AccountsAsync(p, id));
            Assert.Equal([merchant], await ScopeAsync(p, id, "budget_merchants", "merchant_id"));
            Assert.Equal([collection], await ScopeAsync(p, id, "budget_collections", "collection_id"));
        }
    }

    [Fact]
    public async Task A_parent_counts_its_children_only_while_all_of_it_is_ticked()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (food, children) = await TreeAsync(p);
        var id = await BudgetAsync(p, "Essen Beispiel");
        Task<(HttpStatusCode, string?, string)> Save(IEnumerable<Guid> ticked) => SendAsync(p, $"/budgets/{id}/edit", Fields("Essen Beispiel", [.. ticked.Select(t => ("categories", t.ToString()))]));

        // the box of the parent ticks everything under it
        await Save([food, .. children]);
        Assert.Equal([(food, true)], await CategoriesAsync(p, id));
        // one is taken off: the others count, the parent's box is only partly ticked
        await Save([food, .. children[1..]]);
        Assert.Equal(children[1..].Order(), (await CategoriesAsync(p, id)).Select(c => c.Item1).Order());
        // one child alone
        await Save([food, children[0]]);
        Assert.Equal([(children[0], true)], await CategoriesAsync(p, id));
        await Save([]);
        Assert.Empty(await CategoriesAsync(p, id));
    }

    [Fact]
    public async Task The_window_takes_none_one_or_several_accounts_and_refuses_one_that_is_not_the_persons_or_not_in_use()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var other = await PersonAsync();
        var (a, b, old) = (await p.AccountAsync("Eins Beispiel"), await p.AccountAsync("Zwei Beispiel"), await p.AccountAsync("Alt Beispiel"));
        var foreign = await other.AccountAsync("Fremd Beispiel");
        await app.Db.ExecAsync("update accounts set is_active = false where user_id = $1 and id = $2", None, p.Id, old);
        var id = await BudgetAsync(p, "Konten Beispiel");
        Task<(HttpStatusCode Status, string?, string)> Save(params Guid[] accounts) => SendAsync(p, $"/budgets/{id}/edit", Fields("Konten Beispiel", [.. accounts.Select(x => ("accounts", x.ToString()))]));

        Assert.Equal(HttpStatusCode.SeeOther, (await Save(a)).Status);
        Assert.Equal([a], await AccountsAsync(p, id));
        Assert.Equal(HttpStatusCode.SeeOther, (await Save(a, b)).Status);
        Assert.Equal(new[] { a, b }.Order(), (await AccountsAsync(p, id)).Order());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Save(a, old)).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Save(foreign)).Status);
        Assert.Equal(new[] { a, b }.Order(), (await AccountsAsync(p, id)).Order());
        Assert.Equal(HttpStatusCode.SeeOther, (await Save()).Status);
        Assert.Empty(await AccountsAsync(p, id));
        // the page of its accounts has the same field
        Assert.Equal(HttpStatusCode.SeeOther, (await SendAsync(p, $"/budgets/{id}/scope/accounts", [("accounts", b.ToString())])).Status);
        Assert.Equal([b], await AccountsAsync(p, id));
    }

    [Fact]
    public async Task The_category_field_makes_a_new_one_and_the_other_windows_of_accounts_tick_them_right_there()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Fenster Beispiel");
        var (food, _) = await TreeAsync(p);

        var budget = await PageAsync(p, "/budgets/new");
        Assert.Contains("data-pf-source=\"/categories/pick?many=1\"", budget);
        Assert.Contains("data-pf-card=\"/categories/new\"", budget);
        var rows = await PageAsync(p, "/categories/pick?many=1");
        Assert.Contains("class=\"ck-list\"", rows);
        Assert.Contains($"name=\"category\" value=\"{food}\"", rows);

        foreach (var (url, name) in new[] { ("/forecast/choose/accounts", "acc"), ("/analysis/choose/period", "accounts") })
        {
            var html = await PageAsync(p, url);
            Assert.Contains("class=\"ck-list\"", html);
            Assert.Contains($"name=\"{name}\" value=\"{account}\"", html);
            Assert.DoesNotContain("data-pf-open", html[html.IndexOf("class=\"ck-list\"", StringComparison.Ordinal)..]);
            Assert.DoesNotContain("data-pf-many", html);
            Assert.Contains("Ohne Kreuz", html);
        }
    }

    [Fact]
    public async Task A_new_budget_starts_with_the_accounts_most_active_budgets_have()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (a, b) = (await p.AccountAsync("Mehrheit Beispiel"), await p.AccountAsync("Selten Beispiel"));
        async Task<List<(string, string)>> New() => [.. Ticked(await PageAsync(p, "/budgets/new")).Where(t => t.Item1 == "accounts")];

        Assert.Empty(await New());
        await BudgetAsync(p, "Erstes", accounts: [a]);
        await BudgetAsync(p, "Zweites", accounts: [a, b]);
        await BudgetAsync(p, "Drittes");
        Assert.Equal([("accounts", a.ToString())], await New());
        // half is no majority
        await BudgetAsync(p, "Viertes");
        Assert.Empty(await New());
    }

    [Fact]
    public async Task Several_budgets_get_the_same_accounts_at_once_and_the_message_takes_it_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var other = await PersonAsync();
        var (a, b) = (await p.AccountAsync("Neu Beispiel"), await p.AccountAsync("Vorher Beispiel"));
        var (one, two, three) = (await BudgetAsync(p, "Eins", accounts: [b]), await BudgetAsync(p, "Zwei"), await BudgetAsync(p, "Drei", accounts: [b]));
        var foreign = await BudgetAsync(other, "Fremd");

        // none is ticked at the start; every row says in its second line which accounts it has
        var html = await PageAsync(p, "/budgets/accounts");
        Assert.DoesNotContain(Ticked(html), t => t.Item1 == "budgets");
        Assert.Equal(3, Regex.Matches(html, "class=\"check ck-row\"[^>]*><input[^>]*name=\"budgets\"").Count);
        Assert.Contains("<span>Eins</span><span class=\"pf-sub\">Vorher Beispiel</span>", html);
        Assert.Contains("<span>Zwei</span><span class=\"pf-sub\">Alle Konten</span>", html);
        // without a ticked budget it says so and nothing changes
        var none = await SendAsync(p, "/budgets/accounts", [("accounts", a.ToString())]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.Status);
        Assert.Contains("Kreuze mindestens ein Budget an. Es wurde nichts geändert.", WebUtility.HtmlDecode(none.Html));
        Assert.Equal([b], await AccountsAsync(p, one));
        Assert.Empty(await AccountsAsync(p, two));
        var refused = await SendAsync(p, "/budgets/accounts", [("budgets", one.ToString()), ("budgets", foreign.ToString()), ("accounts", a.ToString())]);
        Assert.Equal(HttpStatusCode.NotFound, refused.Status);
        Assert.Equal([b], await AccountsAsync(p, one));
        Assert.Empty(await AccountsAsync(other, foreign));

        var saved = await SendAsync(p, "/budgets/accounts", [("budgets", one.ToString()), ("budgets", two.ToString()), ("accounts", a.ToString())]);
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal([a], await AccountsAsync(p, one));
        Assert.Equal([a], await AccountsAsync(p, two));
        Assert.Equal([b], await AccountsAsync(p, three));

        var stamp = await app.Db.QueryAsync("select value->>'At' from user_settings where user_id = $1 and key = 'budget.accounts_before'", r => r.GetString(0), None, p.Id);
        // a budget changed since stays as it is
        await p.OkAsync(p.Put($"/api/budgets/{two}", new { name = "Zwei neu", amount = 100m, currency = "EUR", period = "monthly", carry = "off", accounts = new[] { a } }));
        Assert.Equal(HttpStatusCode.SeeOther, (await SendAsync(p, "/budgets/accounts?undo=" + stamp.Single(), [])).Status);
        Assert.Equal([b], await AccountsAsync(p, one));
        Assert.Equal([a], await AccountsAsync(p, two));
    }
}
