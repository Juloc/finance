using System.Net;
using System.Text.RegularExpressions;
using Base.Data;

namespace Finance.Tests;

/// <summary>
/// The pages of Planung as the browser gets them (M5): the HTML the server writes with no script. Verträge (the list, its proposals and price changes, a contract's page and its forms, a merge, the delete question), Budgets (the groups, the tiles with their
/// meter, a budget's page and the page of its scope and of its suggestion), Prognose (the picture, the kinds that add up to its end, what is played through in the address, the dialogs) and the future in Buchungen (what contracts and budgets expect, "voraussichtlich", replaced by the real booking).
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

    [GeneratedRegex(@"day-plan")]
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
        Assert.Contains(">Fixkosten<", html);                                // the fixed costs: the average, this month and the next, twelve columns
        Assert.Contains("id=\"contracts-year-EUR\"", html);
        Assert.Contains("href=\"/contracts/month?m=", html);
        Assert.Contains("class=\"vt-ended\"", html);                          // the ended one is folded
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
        var fold = all.IndexOf("class=\"vt-ended\"", StringComparison.Ordinal);
        Assert.True(fold > 0);
        Assert.True(all.IndexOf("Laufend Seite", StringComparison.Ordinal) is > 0 and var running && running < fold);       // the running one is in the list above the fold
        Assert.True(all.LastIndexOf("Vorbei Seite", StringComparison.Ordinal) > fold);                                      // the ended one only inside it
        Assert.Matches(@"<span class=""vt-count"">1</span></summary>", all);
        Assert.DoesNotMatch(@"<details class=""vt-ended""[^>]*\bopen\b", all);
        var numbers = all[all.IndexOf("class=\"vt-box\"", StringComparison.Ordinal)..all.IndexOf("class=\"vt-main\"", StringComparison.Ordinal)];          // the fixed costs stand in the side column
        Assert.DoesNotContain("777,00", numbers);                                                                           // the figures do not count it
        Assert.Contains("120,00", numbers);                                                                                  // 10 a month, 120 a year: the running one only
        var ended = (await GetAsync(p, "/contracts?state=ended")).Html;
        Assert.Contains("Vorbei Seite", ended);
        Assert.DoesNotContain("Laufend Seite", ended);
    }

    [Fact]
    public async Task A_found_contract_is_a_hint_with_two_answers_and_a_no_can_be_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Vorschlag Seite");
        foreach (var d in new[] { 95, 65, 34, 4 }) await p.BookingAsync(account, Ago(d), -9.99m, "Musik Dienst Seite GmbH");
        var (_, html) = await GetAsync(p, "/contracts");
        Assert.Contains("Musik Dienst Seite", html);
        Assert.Contains("href=\"/contracts/proposal/view?", html);                   // "Anlegen" opens the dialog of the proposal
        var key = WebUtility.HtmlDecode(Regex.Match(html, "name=\"key\" value=\"(proposal:[^\"]*)\"").Groups[1].Value);
        var no = await PostAsync(p, "/contracts", ("do", "answer"), ("key", key));
        Assert.Equal(HttpStatusCode.SeeOther, no.Status);
        Assert.DoesNotContain("Musik Dienst Seite", (await GetAsync(p, "/contracts")).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/contracts?undo=answer&h=" + Token(key))).Status);
        Assert.Contains("Musik Dienst Seite", (await GetAsync(p, "/contracts")).Html);
    }

    [Fact]
    public async Task A_deadline_is_answered_as_cancelled_and_taken_back_and_a_stranger_cannot_answer_or_cancel_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var stranger = await PersonAsync();
        var id = await ContractAsync(p, "Frist Seite", 20m, null, new { name = "Frist Seite", amount = 20m, currency = "EUR", cycle = "monthly", anchorOn = Ahead(5), minTermEndsOn = Ahead(40), noticeValue = 1, noticeUnit = "months", autoRenews = true });
        var (_, html) = await GetAsync(p, "/contracts");
        Assert.Contains("Frist Seite kündigen?", html);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(stranger, $"/contracts/{id}/cancel", ("endsOn", ""))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(stranger, $"/contracts/{id}/cancel")).Status);
        Assert.DoesNotContain("Frist Seite", (await GetAsync(stranger, "/contracts")).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts/{id}/cancel?to=%2Fcontracts", ("endsOn", ""))).Status);
        Assert.DoesNotContain("Frist Seite kündigen?", (await GetAsync(p, "/contracts")).Html);
        Assert.Contains("Gekündigt", (await GetAsync(p, $"/contracts/{id}")).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts?undo=cancel&id={id}&s=none&e=&cc=")).Status);
        Assert.Contains("Frist Seite kündigen?", (await GetAsync(p, "/contracts")).Html);
    }

    [Fact]
    public async Task The_contracts_are_ordered_and_filtered_by_the_address_and_a_month_lists_its_payments()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await ContractAsync(p, "Ordnung Monat Seite", 10m, Ahead(3));
        await ContractAsync(p, "Ordnung Jahr Seite", 200m, Ahead(3), new { name = "Ordnung Jahr Seite", amount = 200m, currency = "EUR", cycle = "yearly", anchorOn = Ahead(3) });
        var (status, html) = await GetAsync(p, "/contracts?group=amount&cycles=yearly%3A1&cycles=monthly%3A1");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(html.IndexOf("Ordnung Jahr Seite", html.IndexOf("class=\"vt-list\"", StringComparison.Ordinal), StringComparison.Ordinal) < html.LastIndexOf("Ordnung Monat Seite", StringComparison.Ordinal));
        var only = (await GetAsync(p, "/contracts?cycles=yearly%3A1")).Html;
        Assert.Contains("class=\"chip on list-bar-chip\"", only);
        var month = Today.AddDays(3).ToString("yyyy-MM");
        var dialog = await GetAsync(p, "/contracts/month?m=" + month);
        Assert.Equal(HttpStatusCode.OK, dialog.Status);
        Assert.Contains("Ordnung Jahr Seite", dialog.Html);
    }

    private static string Token(string key) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..16];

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
        Assert.Contains("Wenn du bis", changed);                             // computed from the term and the notice
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts/{id}/cancel", ("endsOn", Ago(1)))).Status);
        Assert.Contains("class=\"vt-ended\"", (await GetAsync(p, "/contracts")).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/contracts/{id}", ("do", "reactivate"))).Status);
        Assert.DoesNotContain("class=\"vt-ended\"", (await GetAsync(p, "/contracts")).Html);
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
        var cats = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Where(c => !c.TryGetProperty("parentId", out var up) || up.ValueKind == System.Text.Json.JsonValueKind.Null).Select(c => c.GetProperty("id").GetGuid()).Take(2).ToArray();
        var (archived, other) = (cats[0], cats[1]);
        var made = await PostAsync(p, "/budgets/new", ("name", "Archiv Seite"), ("amount", "100"), ("currency", "EUR"), ("kind", "monthly"), ("rest", "none"), ("carryStart", "first"), ("isActive", "on"));
        var id = Guid.Parse(made.Location!.Split('/')[^1]);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/budgets/{id}/scope/categories", ("categories", archived.ToString()))).Status);
        await app.Db.ExecAsync("update categories set archived_at = now() where user_id = $1 and id = $2", None, p.Id, archived);

        // the archived category is still shown (ticked) so that a save which adds another one keeps it
        var form = await GetAsync(p, $"/budgets/{id}/scope/categories");
        Assert.Contains(archived.ToString(), form.Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/budgets/{id}/scope/categories", ("categories", archived.ToString()), ("categories", other.ToString()))).Status);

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
        var made = await PostAsync(p, "/budgets/new", ("name", "Essen Seite"), ("amount", "200"), ("currency", "EUR"), ("kind", "monthly"), ("rest", "none"), ("carryStart", "first"), ("isActive", "on"));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        var id = Guid.Parse(made.Location!.Split('/')[^1]);
        await PostAsync(p, "/budgets/new", ("name", "Woche Seite"), ("amount", "50"), ("currency", "EUR"), ("kind", "other"), ("rhythm", "weekly"), ("rest", "none"), ("carryStart", "first"), ("isActive", "on"));
        var (status, list) = await GetAsync(p, "/budgets");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Essen Seite", list);
        Assert.Contains("Monatlich", list);
        Assert.Contains("Wöchentlich", list);
        Assert.Contains("role=\"meter\"", list);
        Assert.Contains($"href=\"/budgets/{id}\"", list);
        Assert.Contains(" übrig", list);
        var detail = await GetAsync(p, $"/budgets/{id}");
        Assert.Equal(HttpStatusCode.OK, detail.Status);
        Assert.Contains("Essen Seite", detail.Html);
        Assert.Contains("Laden Seite", detail.Html);                            // the bookings it counts stand on the page
        // what it counts: one kind at a time
        var scope = await GetAsync(p, $"/budgets/{id}/scope/categories");
        Assert.Equal(HttpStatusCode.OK, scope.Status);
        Assert.Contains(food.ToString(), scope.Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/budgets/{id}/scope/categories", ("categories", food.ToString()))).Status);
        Assert.Contains(System.Net.WebUtility.HtmlEncode(foodName), (await GetAsync(p, $"/budgets/{id}")).Html);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, $"/budgets/{id}/scope/bogus")).Status);
        var edit = await PostAsync(p, $"/budgets/{id}/edit", ("name", ""), ("amount", "x"), ("currency", "EUR"), ("kind", "monthly"), ("rest", "none"), ("carryStart", "first"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, edit.Status);
        var saved = await PostAsync(p, $"/budgets/{id}/edit", ("name", "Essen Neu Seite"), ("amount", "250"), ("currency", "EUR"), ("kind", "monthly"), ("rest", "collect"), ("cap", "80"), ("over", "on"), ("carryStart", "first"), ("isActive", "on"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal(("full", 80m), (await app.Db.QueryAsync("select carry, carry_cap from budgets where id = $1", r => (r.GetString(0), r.GetDecimal(1)), None, id)).Single());
        Assert.Contains("Essen Neu Seite", (await GetAsync(p, $"/budgets/{id}")).Html);
        Assert.Contains("Essen Neu Seite", (await GetAsync(p, $"/budgets/{id}/suggest")).Html.Length > 0 ? (await GetAsync(p, "/budgets")).Html : "");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, $"/budgets/{id}/suggest")).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, $"/budgets/{id}/delete")).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/budgets/{id}/delete")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, $"/budgets/{id}")).Status);
        // a stranger finds nothing of another person's
        var other = await PersonAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(other, $"/budgets/{id}")).Status);
    }

    /// <summary>The figures of "Eingerechnet" as they stand in the page: today, each kind, the end.</summary>
    private static (decimal Start, decimal[] Kinds, decimal End) Counted(string html)
    {
        var tray = html.Split("fc-tray")[1];
        static decimal Read(string text) => decimal.Parse(WebUtility.HtmlDecode(text).Replace("\u2212", "-").Replace("€", "").Replace(".", "").Replace("\u00a0", "").Replace("\u202f", "").Trim());
        var edges = Edge().Matches(tray);
        return (Read(edges[0].Groups[1].Value), [.. KindSum().Matches(tray).Select(m => Read(m.Groups[1].Value))], Read(edges[1].Groups[1].Value));
    }

    [GeneratedRegex("""class="fc-edge"><span>[^<]*</span><b>([^<]*)</b>""")]
    private static partial Regex Edge();
    [GeneratedRegex("""</span><b class="fc-sum">([^<]+)</b><svg""")]
    private static partial Regex KindSum();

    [Fact]
    public async Task Prognose_draws_the_past_and_what_is_to_come_and_its_kinds_add_up_to_the_figure_at_the_end()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var empty = await GetAsync(p, "/forecast");
        Assert.Equal(HttpStatusCode.OK, empty.Status);
        Assert.Contains("Für eine Prognose braucht Finanzen den Stand eines Kontos", empty.Html);
        var account = await p.AccountAsync("Prognose Seite");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 1000m, currency = "EUR", asOf = Ago(0) }));
        var rent = await ContractAsync(p, "Miete Seite", 700.45m, Ahead(5));
        await ContractAsync(p, "Gehalt Seite", 0m, null, new { direction = "income", name = "Gehalt Seite", amount = 2000.25m, currency = "EUR", cycle = "monthly", anchorOn = Ahead(20) });
        var (status, html) = await GetAsync(p, "/forecast");
        Assert.Equal(HttpStatusCode.OK, status);
        foreach (var part in new[] { "fc-line", "fc-dashed", "fc-next", "fc-low", "fc-today", "Am wenigsten", "Eingerechnet", "Miete Seite", "Gehalt Seite" }) Assert.Contains(part, html);
        Assert.DoesNotContain("Was wäre wenn", html);
        Assert.DoesNotContain("Alles zurück", html);
        foreach (var q in new[] { "", "h=salary", "h=90", "h=365", "h=730", "off=" + rent, "sum=" + rent + ":12.34", "off=contracts", "extra=" + Ahead(9) + ":-800.55:Fahrrad" })
        {
            var (start, kinds, end) = Counted((await GetAsync(p, "/forecast?q=" + Uri.EscapeDataString(q))).Html);
            Assert.Equal(1000m, start);
            Assert.NotEmpty(kinds);
            Assert.Equal(end, start + kinds.Sum());
        }
        // an address of before leads to the same forecast; from eleven months on the picture speaks of months
        var old = await p.RawGetAsync("/forecast/h%3D365", withCookie: true);
        Assert.Equal(HttpStatusCode.SeeOther, old.StatusCode);
        Assert.Contains("fc-months", (await GetAsync(p, old.Headers.Location!.OriginalString)).Html);
    }

    [Fact]
    public async Task What_is_played_through_in_Prognose_lives_in_the_address_and_one_key_puts_it_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Spiel Seite");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 1000m, currency = "EUR", asOf = Ago(0) }));
        var rent = (await ContractAsync(p, "Miete Seite", 700m, Ahead(5))).ToString("D");
        // a switch
        var off = await PostAsync(p, "/forecast", ("q", ""), ("shown", rent), ("shown", "contracts"), ("on-contracts", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, off.Status);
        Assert.Equal("/forecast?q=" + Uri.EscapeDataString("off=" + rent), off.Location);
        var without = await GetAsync(p, off.Location!);
        Assert.Contains("Alles zurück", without.Html);
        Assert.Contains("fc-before", without.Html);
        Assert.Equal(1000m, Counted(without.Html).End);
        Assert.Equal("/forecast", (await PostAsync(p, "/forecast", ("q", "off=" + rent), ("set", "back"))).Location);
        // another figure for a line; one that is no money, and a line that is not there
        Assert.Contains("700,00", (await GetAsync(p, "/forecast/choose/figure?id=" + rent)).Html);
        var figure = await p.RawGetAsync($"/forecast/choose/figure?id={rent}&go=1&amount=350,50", withCookie: true);
        Assert.Equal(HttpStatusCode.SeeOther, figure.StatusCode);
        Assert.Contains("sonst 700", (await GetAsync(p, figure.Headers.Location!.OriginalString)).Html);
        Assert.Contains("value=\"abc\"", (await GetAsync(p, $"/forecast/choose/figure?id={rent}&go=1&amount=abc")).Html);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, "/forecast/choose/figure?id=" + Guid.NewGuid())).Status);
        // a one-off payment, and one on a day that is over
        var once = await p.RawGetAsync($"/forecast/choose/once?go=1&what=Fahrrad&amount=800&day={Ahead(10)}", withCookie: true);
        Assert.Equal(HttpStatusCode.SeeOther, once.StatusCode);
        var bought = (await GetAsync(p, once.Headers.Location!.OriginalString)).Html;
        Assert.Contains("Fahrrad", bought);
        Assert.Equal(-800m, Counted(bought).Kinds[^1]);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, $"/forecast/choose/once?go=1&amount=800&day={Ago(3)}")).Status);
        // a span of one's own
        var span = await p.RawGetAsync($"/forecast/choose/span?go=1&from={Ago(20)}&to={Ahead(40)}", withCookie: true);
        Assert.Equal("/forecast?q=" + Uri.EscapeDataString($"from={Ago(20)}&to={Ahead(40)}"), span.Headers.Location!.OriginalString);
        foreach (var dialog in new[] { "accounts", "once", "span" }) Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, "/forecast/choose/" + dialog)).Status);
        // a stranger's account in the address is "not found", and another person's contract is no line of the page
        var other = await PersonAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(other, "/forecast?q=" + Uri.EscapeDataString($"acc={account}"))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(other, "/forecast/choose/figure?id=" + rent)).Status);
        // names a person typed are written escaped
        Assert.DoesNotContain("<b>x", (await GetAsync(p, "/forecast?q=" + Uri.EscapeDataString($"extra={Ahead(9)}:-5:" + Uri.EscapeDataString("<b>x")))).Html);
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
        // (the last day of a month still stands there for what the budget expects)
        Assert.DoesNotContain("Zeitung Seite", Regex.Match(after, $"data-day=\"{day}\".*?</section>", RegexOptions.Singleline).Value);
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

    [Fact]
    public async Task The_keys_of_a_categorys_menu_share_one_form_and_still_move_and_archive_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("m" + Guid.NewGuid().ToString("N")[..8]);
        async Task<string> New(string name) => (await PostAsync(p, "/categories/new", ("name", name), ("parentId", ""))).Location!.Split("made=")[1].Split('&')[0];
        var first = await New("Beispielteich");
        var second = await New("Beispielhecke");
        var html = (await GetAsync(p, "/categories")).Html;
        Assert.Contains($"form=\"kg-keys\" name=\"do\" value=\"up:{second}\"", html);
        Assert.Contains("id=\"kg-keys\"", html);
        Task<int> Sort(string id) => app.Db.ScalarAsync<int>("select sort from categories where id = $1", None, Guid.Parse(id))!;
        Assert.True(await Sort(first) < await Sort(second));
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/categories", ("do", "up:" + second))).Status);
        Assert.True(await Sort(second) < await Sort(first));
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/categories", ("do", "archive:" + first))).Status);
        Task<bool> Archived() => app.Db.ScalarAsync<bool>("select archived_at is not null from categories where id = $1", None, Guid.Parse(first))!;
        Assert.True(await Archived());
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/categories", ("do", "unarchive:" + first))).Status);
        Assert.False(await Archived());
    }

    [Fact]
    public async Task A_category_is_changed_and_one_under_it_is_made_where_it_is_chosen()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("v" + Guid.NewGuid().ToString("N")[..8]);
        async Task<string> New(string name, string parent) => (await PostAsync(p, "/categories/new", ("name", name), ("parentId", parent))).Location!.Split("made=")[1].Split('&')[0];
        var top = await New("Beispielgarten", "");
        var under = await New("Beispielbeet", top);
        var (status, html) = await GetAsync(p, "/contracts/new");
        Assert.Equal(HttpStatusCode.OK, status);
        foreach (var id in new[] { top, under })
        {
            Assert.Contains($"data-pf-card=\"/categories/{id}/edit\"", html);
            Assert.Contains($"data-pf-card=\"/categories/new?parent={id}\"", html);
        }
        var fold = html[html.IndexOf($"value=\"{top}\"", StringComparison.Ordinal)..];
        Assert.True(fold.IndexOf($"value=\"{under}\"", StringComparison.Ordinal) < fold.IndexOf($"/categories/new?parent={top}\"", StringComparison.Ordinal));   // the last row of what it holds
        // the deepest level takes none under it
        var deep = await New("Beispielreihe", await New("Beispielreihen", under));
        Assert.DoesNotContain($"/categories/new?parent={deep}\"", (await GetAsync(p, "/contracts/new")).Html);
    }

    [Fact]
    public async Task The_rows_of_a_category_choice_can_be_read_anew()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("v" + Guid.NewGuid().ToString("N")[..8]);
        var made = await PostAsync(p, "/categories/new", ("name", "Beispielgarten"));
        Assert.StartsWith("/categories?made=", made.Location);
        var id = made.Location!.Split("made=")[1].Split('&')[0];
        var (status, html) = await GetAsync(p, "/categories/pick");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains($"value=\"{id}\"", html);
        Assert.Contains("Beispielgarten", html);
        Assert.DoesNotContain(id, (await GetAsync(app.Anna, "/categories/pick")).Html);          // every person's own
    }
}
