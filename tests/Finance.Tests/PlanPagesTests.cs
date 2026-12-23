using System.Net;
using System.Text.RegularExpressions;
using Base.Data;

namespace Finance.Tests;

/// <summary>
/// The pages of Planung as the browser gets them (M5): the HTML the server writes with no script. Verträge (the list, its proposals and price changes, a contract's page and its forms, a merge, the delete question), Budgets (the groups, the tiles with their
/// meter, a budget's page and the page of its scope and of its suggestion), Prognose (the chart, the day, a scenario in the address, the choices) and the future in Buchungen (what contracts and budgets expect, "voraussichtlich", replaced by the real booking).
/// The rules under the pages are held by the tests of the services; this holds what only a page can get wrong.
/// </summary>
public partial class PlanPagesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);

    private static string Ago(int days) => Today.AddDays(-days).ToString("yyyy-MM-dd");
    private static string Ahead(int days) => Today.AddDays(days).ToString("yyyy-MM-dd");

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("plan" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<Guid> ContractAsync(Person p, string name, decimal amount = 9.99m, string? anchorOn = null, object? more = null) =>
        (await p.OkAsync(p.Post("/api/contracts", more ?? new { name, amount, currency = "EUR", cycle = "monthly", anchorOn = anchorOn ?? Ahead(2) }))).GetProperty("id").GetGuid();

    [GeneratedRegex(@"day-expected")]
    private static partial Regex Expected();

    [Fact]
    public async Task Vertraege_lists_the_contracts_with_their_marks_the_numbers_and_the_capsule_and_a_stranger_finds_nothing()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var stranger = await PersonAsync();
        var id = await ContractAsync(p, "Streaming Seite", 9.99m, Ahead(3));
        await ContractAsync(p, "Alt Seite", 5m, Ago(40), new { name = "Alt Seite", amount = 5m, currency = "EUR", cycle = "monthly", anchorOn = Ago(40), isActive = false });
        var (status, html) = await GetAsync(p, "/contracts");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Streaming Seite", html);
        Assert.Contains($"href=\"/contracts/{id}\"", html);
        Assert.Contains("class=\"capsule", html);
        Assert.Contains("href=\"/budgets\"", html);
        Assert.Contains("href=\"/forecast\"", html);
        Assert.Contains("class=\"trio", html);                                // the number strip of the base: the fixed costs per month and per year
        Assert.Contains("beendet", html);                                   // the mark of the one that is ended
        Assert.DoesNotContain("Streaming Seite", (await GetAsync(stranger, "/contracts")).Html);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(stranger, $"/contracts/{id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(stranger, $"/contracts/{id}/delete")).Status);
        var filtered = await GetAsync(p, "/contracts?state=ended");
        Assert.Contains("Alt Seite", filtered.Html);
        Assert.DoesNotContain("Streaming Seite", filtered.Html);
    }

    [Fact]
    public async Task Vertraege_keeps_ended_contracts_in_a_closed_fold_and_the_numbers_ignore_them()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await ContractAsync(p, "Laufend Seite", 10m, Ahead(3));
        await ContractAsync(p, "Vorbei Seite", 777m, Ago(40), new { name = "Vorbei Seite", amount = 777m, currency = "EUR", cycle = "monthly", anchorOn = Ago(40), isActive = false });
        var all = (await GetAsync(p, "/contracts")).Html;
        var fold = all.IndexOf("fold-card", StringComparison.Ordinal);
        Assert.True(fold > 0);
        Assert.True(all.IndexOf("Laufend Seite", StringComparison.Ordinal) is > 0 and var running && running < fold);       // the running one is in the list above the fold
        Assert.True(all.IndexOf("Vorbei Seite", StringComparison.Ordinal) > fold);                                          // the ended one only inside it
        Assert.Contains("Beendet (1)", all);
        Assert.DoesNotMatch(@"<details[^>]*fold-card[^>]*\bopen\b", all[fold..]);
        var numbers = all[all.IndexOf(">Fixkosten<", StringComparison.Ordinal)..];                                           // the fixed costs stand in the last column
        Assert.DoesNotContain("777,00", numbers);                                                                           // the numbers strip does not count it (with the comma: a random name may hold 777)
        Assert.Contains("120,00", numbers);                                                                                  // 10 a month, 120 a year: the running one only
        var ended = (await GetAsync(p, "/contracts?state=ended")).Html;
        Assert.Contains("Vorbei Seite", ended);
        Assert.DoesNotContain("Laufend Seite", ended);
        Assert.DoesNotContain("Beendet (", ended);
    }

    [Fact]
    public async Task A_proposal_is_made_a_contract_with_one_click_and_a_no_is_remembered()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Vorschlag Seite");
        foreach (var d in new[] { 95, 65, 34, 4 }) await p.BookingAsync(account, Ago(d), -9.99m, "Musik Dienst Seite GmbH");
        foreach (var d in new[] { 90, 60, 30, 1 }) await p.BookingAsync(account, Ago(d), -12m, "Zeitung Seite GmbH");
        var (_, html) = await GetAsync(p, "/contracts");
        Assert.Contains("Musik Dienst Seite", html);
        Assert.Contains("contract.proposal_yes".Length > 0 ? "Anlegen" : "", html);
        var form = Regex.Matches(html, @"<form[^>]*action=""/contracts""[^>]*>(.*?)</form>", RegexOptions.Singleline).Select(m => m.Groups[1].Value).First(f => f.Contains("value=\"accept\"") && Regex.IsMatch(f, "musik", RegexOptions.IgnoreCase));
        string Field(string name) => Regex.Match(form, $"name=\"{name}\" value=\"([^\"]*)\"").Groups[1].Value;
        var made = await PostAsync(p, "/contracts", ("do", "accept"), ("providerKey", Field("providerKey")), ("currency", Field("currency")), ("direction", Field("direction")), ("cycle", Field("cycle")), ("interval", Field("interval")), ("amount", Field("amount")));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        Assert.Equal("/contracts", made.Location?.Split('?')[0]);      // it stays in the list: the next proposal is right there (DECISIONS)
        var (_, after) = await GetAsync(p, "/contracts");
        Assert.DoesNotContain("Musik Dienst Seite GmbH</span>", after.Split("Zeitung")[0]);       // it is a contract now, no more a proposal
        var dismissed = await PostAsync(p, "/contracts", ("do", "dismiss"), ("providerKey", Regex.Match(after, "name=\"providerKey\" value=\"([^\"]*)\"").Groups[1].Value), ("currency", "EUR"));
        Assert.Equal(HttpStatusCode.SeeOther, dismissed.Status);
        Assert.DoesNotContain("name=\"providerKey\"", (await GetAsync(p, "/contracts")).Html);
    }

    [Fact]
    public async Task A_contract_page_changes_the_contract_ends_it_takes_it_up_again_and_asks_before_it_deletes()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var id = await ContractAsync(p, "Fitness Seite", 29.9m, Ago(10));
        var (status, page) = await GetAsync(p, $"/contracts/{id}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Fitness Seite", page);
        Assert.Contains("name=\"matchText\"", (await GetAsync(p, $"/contracts/{id}/edit")).Html);     // "Text im Kontoauszug"
        var wrong = await PostAsync(p, $"/contracts/{id}/edit", ("name", ""), ("amount", "abc"), ("currency", "EUR"), ("direction", "expense"), ("cycle", "monthly"), ("interval", "1"), ("anchorOn", Ago(10)), ("cancelState", "none"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
        Assert.Contains("f-name-error", wrong.Html);
        Assert.Contains("f-amount-error", wrong.Html);
        var saved = await PostAsync(p, $"/contracts/{id}/edit", ("name", "Fitness Neu Seite"), ("amount", "31,5"), ("currency", "EUR"), ("direction", "expense"), ("cycle", "yearly"), ("interval", "1"), ("anchorOn", Ago(10)), ("cancelState", "none"), ("countsAsFixedCost", "on"), ("noticeValue", "3"), ("noticeUnit", "months"), ("minTermEndsOn", Ahead(200)));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        var (_, changed) = await GetAsync(p, $"/contracts/{id}");
        Assert.Contains("Fitness Neu Seite", changed);
        Assert.Contains("Zu kündigen bis", changed);                         // computed from the term and the notice
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts/{id}", ("do", "end"))).Status);
        Assert.Contains("beendet", (await GetAsync(p, "/contracts")).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts/{id}", ("do", "reactivate"))).Status);
        Assert.DoesNotContain("beendet", (await GetAsync(p, "/contracts")).Html);
        var ask = await GetAsync(p, $"/contracts/{id}/delete");
        Assert.Equal(HttpStatusCode.OK, ask.Status);
        Assert.Contains("Fitness Neu Seite", ask.Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts/{id}/delete")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, $"/contracts/{id}")).Status);
    }

    [Fact]
    public async Task A_new_contract_comes_from_its_form_and_a_merge_asks_how_many_payments_move_before_it_does()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Zusammen Seite");
        var made = await PostAsync(p, "/contracts/new", ("name", "Telefon Seite"), ("amount", "19,99"), ("currency", "EUR"), ("direction", "expense"), ("cycle", "monthly"), ("interval", "1"), ("anchorOn", Ago(5)), ("cancelState", "none"), ("countsAsFixedCost", "on"));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        var keep = Guid.Parse(made.Location!.Split('/')[^1]);
        var other = await ContractAsync(p, "Telefon Zwei Seite", 19.99m, Ago(5), new { name = "Telefon Zwei Seite", amount = 19.99m, currency = "EUR", cycle = "monthly", anchorOn = Ago(5), matchText = "Mobilfunk Zwei" });
        await p.BookingAsync(account, Ago(3), -19.99m, "Mobilfunk Zwei");
        var preview = await PostAsync(p, "/contracts/merge", ("do", "preview"), ("survivorId", keep.ToString()), ("absorbedIds", other.ToString()));
        Assert.Equal(HttpStatusCode.OK, preview.Status);
        Assert.Contains("Telefon Seite", preview.Html);
        Assert.Contains("name=\"do\" value=\"merge\"", preview.Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/contracts/merge", ("do", "merge"), ("survivorId", keep.ToString()), ("absorbedIds", other.ToString()))).Status);
        Assert.DoesNotContain("Telefon Zwei Seite", (await GetAsync(p, "/contracts")).Html);
        var wrong = await PostAsync(p, "/contracts/merge", ("do", "preview"), ("survivorId", keep.ToString()));
        Assert.NotEqual(HttpStatusCode.OK, wrong.Status);                    // nobody to merge with
    }

    [Fact]
    public async Task Saving_a_scope_keeps_what_the_budget_counts_even_when_the_form_did_not_list_it_before_the_save()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var cats = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).Take(2).ToArray();
        var (archived, other) = (cats[0], cats[1]);
        var made = await PostAsync(p, "/budgets/new", ("name", "Archiv Seite"), ("amount", "100"), ("currency", "EUR"), ("period", "monthly"), ("carry", "off"), ("carryStart", "first"), ("isActive", "on"));
        var id = Guid.Parse(made.Location!.Split('/')[^1]);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/budgets/{id}/scope/categories", ("ids", archived.ToString()))).Status);
        await app.Db.ExecAsync("update categories set archived_at = now() where user_id = $1 and id = $2", None, p.Id, archived);

        // the archived category is still shown (ticked) so that a save which adds another one keeps it
        var form = await GetAsync(p, $"/budgets/{id}/scope/categories");
        Assert.Contains(archived.ToString(), form.Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/budgets/{id}/scope/categories", ("ids", archived.ToString()), ("ids", other.ToString()))).Status);

        var counted = await app.Db.QueryAsync("select category_id from budget_categories where user_id = $1 and budget_id = $2", r => r.GetGuid(0), None, p.Id, id);
        Assert.Equal(new[] { archived, other }.Order(), counted.Order());
    }

    [Fact]
    public async Task Budgets_are_grouped_by_period_with_a_meter_and_a_page_each_and_its_scope_and_suggestion_have_pages_of_their_own()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Budget Seite");
        var foodRow = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().First(c => c.GetProperty("key").GetString() == "food");
        var (food, foodName) = (foodRow.GetProperty("id").GetGuid(), foodRow.GetProperty("name").GetString()!);
        await p.BookingAsync(account, Ago(1), -42m, "Laden Seite");
        var made = await PostAsync(p, "/budgets/new", ("name", "Essen Seite"), ("amount", "200"), ("currency", "EUR"), ("period", "monthly"), ("carry", "off"), ("carryStart", "first"), ("isActive", "on"));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        var id = Guid.Parse(made.Location!.Split('/')[^1]);
        await PostAsync(p, "/budgets/new", ("name", "Woche Seite"), ("amount", "50"), ("currency", "EUR"), ("period", "weekly"), ("carry", "off"), ("carryStart", "first"), ("isActive", "on"));
        var (status, list) = await GetAsync(p, "/budgets");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Essen Seite", list);
        Assert.Contains("Monatlich", list);
        Assert.Contains("Wöchentlich", list);
        Assert.Contains("role=\"meter\"", list);
        Assert.Contains($"href=\"/budgets/{id}\"", list);
        Assert.Contains("noch ", list);
        var detail = await GetAsync(p, $"/budgets/{id}");
        Assert.Equal(HttpStatusCode.OK, detail.Status);
        Assert.Contains("Essen Seite", detail.Html);
        Assert.Contains("data-src=\"/budgets/" + id + "/rows\"", detail.Html);   // the counted bookings arrive after the page
        var rows = await GetAsync(p, $"/budgets/{id}/rows");
        Assert.Equal(HttpStatusCode.OK, rows.Status);
        // what it counts: one kind at a time
        var scope = await GetAsync(p, $"/budgets/{id}/scope/categories");
        Assert.Equal(HttpStatusCode.OK, scope.Status);
        Assert.Contains(food.ToString(), scope.Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/budgets/{id}/scope/categories", ("ids", food.ToString()))).Status);
        Assert.Contains(System.Net.WebUtility.HtmlEncode(foodName), (await GetAsync(p, $"/budgets/{id}")).Html);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, $"/budgets/{id}/scope/bogus")).Status);
        var edit = await PostAsync(p, $"/budgets/{id}/edit", ("name", ""), ("amount", "x"), ("currency", "EUR"), ("period", "monthly"), ("carry", "off"), ("carryStart", "first"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, edit.Status);
        var saved = await PostAsync(p, $"/budgets/{id}/edit", ("name", "Essen Neu Seite"), ("amount", "250"), ("currency", "EUR"), ("period", "monthly"), ("carry", "positive"), ("carryStart", "first"), ("isActive", "on"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Contains("Essen Neu Seite", (await GetAsync(p, $"/budgets/{id}")).Html);
        Assert.Contains("Essen Neu Seite", (await GetAsync(p, $"/budgets/{id}/suggest")).Html.Length > 0 ? (await GetAsync(p, "/budgets")).Html : "");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, $"/budgets/{id}/suggest")).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, $"/budgets/{id}/delete")).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/budgets/{id}/delete")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, $"/budgets/{id}")).Status);
        // a stranger finds nothing of another person's
        var other = await PersonAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(other, $"/budgets/{id}/rows")).Status);
    }

    [Fact]
    public async Task Prognose_draws_the_plan_with_its_band_and_names_the_day_and_a_scenario_lives_in_the_address()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var empty = await GetAsync(p, "/forecast");
        Assert.Equal(HttpStatusCode.OK, empty.Status);
        Assert.Contains("Für eine Prognose braucht Finanzen den Stand eines Kontos", empty.Html);
        var account = await p.AccountAsync("Prognose Seite");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 1000m, currency = "EUR", asOf = Ago(0) }));
        var rent = await ContractAsync(p, "Miete Seite", 700m, Ahead(5));
        await ContractAsync(p, "Gehalt Seite", 0m, null, new { direction = "income", name = "Gehalt Seite", amount = 2000m, currency = "EUR", cycle = "monthly", anchorOn = Ahead(20) });
        var (status, html) = await GetAsync(p, "/forecast");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("class=\"pc-line\"", html);
        Assert.Contains("class=\"pc-band\"", html);
        Assert.Contains("voraussichtlich", html);
        Assert.Contains("Miete Seite", html);                                // the moves of the first day with a move
        Assert.Contains("Tiefster Stand", html);
        // a year: the line is dashed from the 91st day on; a ten-year address is asked, never more
        var year = await GetAsync(p, "/forecast/h%3D365");
        Assert.Contains("pc-line pc-dash", year.Html);
        Assert.Contains("+ 1 Jahr", year.Html);
        // a scenario: without the rent, and a one-off payment; both are chips that lead back
        var without = await GetAsync(p, "/forecast/" + Uri.EscapeDataString($"skip={rent}"));
        Assert.Equal(HttpStatusCode.OK, without.Status);
        Assert.Contains("Ohne Miete Seite", without.Html);
        Assert.DoesNotContain(">Miete Seite<", without.Html.Split("Bewegungen")[^1]);
        var once = await PostAsync(p, "/forecast/choose/once", ("q", ""), ("day", Ahead(10)), ("amount", "800"));
        Assert.Equal(HttpStatusCode.SeeOther, once.Status);
        Assert.Contains("extra%3D", once.Location);
        Assert.Contains("Einmalig", (await GetAsync(p, once.Location!)).Html);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync(p, "/forecast/choose/once", ("q", ""), ("day", Ago(3)), ("amount", "800"))).Status);
        // a stranger's account in the address is "not found"
        var other = await PersonAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(other, "/forecast/" + Uri.EscapeDataString($"acc={account}"))).Status);
        foreach (var dialog in new[] { "whatif", "accounts", "contracts", "once" }) Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, "/forecast/choose/" + dialog)).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/forecast", ("state", ""), ("day", Ahead(6)))).Status);
    }

    [Fact]
    public async Task The_future_of_Buchungen_holds_what_contracts_and_budgets_expect_with_the_balance_expected_and_a_booking_that_comes_replaces_its_row()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Zukunft Seite");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 500m, currency = "EUR", asOf = Ago(0) }));
        await ContractAsync(p, "Zeitung Seite", 25m, Ahead(2));
        await p.OkAsync(p.Post("/api/budgets", new { name = "Essen Zukunft", amount = 300m, currency = "EUR", period = "monthly" }));
        var (status, before) = await GetAsync(p, "/bookings");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Zeitung Seite", before);
        Assert.Contains("voraussichtlich", before);
        Assert.True(Expected().Matches(before).Count >= 1);
        Assert.Contains("href=\"/contracts/", before);
        // the booking arrives: it is linked to the contract, and the row that stood for it is gone for that day (the next month has its own)
        var booking = await p.BookingAsync(account, Ago(0), -25m, "Zeitung Seite");
        var (_, after) = await GetAsync(p, "/bookings");
        var day = Ahead(2);
        Assert.DoesNotContain($"data-day=\"{day}\"", after.Split("data-day=\"" + Ahead(3))[0].Length > 0 ? after : "");
        Assert.Contains($"/bookings/{booking}", after);
        // the future can be left out
        Assert.DoesNotContain("href=\"/contracts/", (await GetAsync(p, "/bookings?noFuture=1")).Html);
    }

    [Fact]
    public async Task The_future_of_Buchungen_is_day_cards_above_today_the_farthest_on_top_with_no_fold()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Falte Seite");
        var yesterday = await p.BookingAsync(account, Ago(1), -5m, "Gestern Laden");
        await p.BookingAsync(account, Ago(0), -6m, "Heute Laden");
        await ContractAsync(p, "Falte Zeitung", 25m, Ahead(2));
        // a booking by hand may not lie ahead (booking.future): one that is already known to lie ahead comes from a bank, so it is written as one
        await app.Db.ExecAsync("insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, first_seen_at, updated_at) values (gen_random_uuid(), $1, $2, 'ahead-1', 'booked', $3, -7, 'EUR', 'Falte Spaeter', 'FALTE SPAETER', now(), now())", None, p.Id, account, Today.AddDays(5));
        var (_, html) = await GetAsync(p, "/bookings");
        Assert.DoesNotContain("bk-future", html);
        var far = html.IndexOf($"data-day=\"{Ahead(5)}\"", StringComparison.Ordinal);
        var near = html.IndexOf($"data-day=\"{Ahead(2)}\"", StringComparison.Ordinal);
        var today = html.IndexOf("id=\"today\"", StringComparison.Ordinal);
        Assert.True(far >= 0 && far < near && near < today);                                   // the farthest day on top, today's head under the future
        Assert.Contains("Falte Spaeter", html);
        Assert.Contains("Falte Zeitung", html);
        Assert.True(html.IndexOf("Heute Laden", StringComparison.Ordinal) < html.IndexOf("Gestern Laden", StringComparison.Ordinal));
        // behind a cursor there is no anchor
        Assert.DoesNotContain("id=\"today\"", (await GetAsync(p, "/bookings?after=" + Uri.EscapeDataString(Finance.Bookings.BookingCursor.Of(Today.AddDays(-1), yesterday)))).Html);
    }
}
