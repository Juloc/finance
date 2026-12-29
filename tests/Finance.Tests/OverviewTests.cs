using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Finance.Overview;

namespace Finance.Tests;

/// <summary>
/// The overview every amount leads to (invented data only): the booking's overview holds the bookings of its provider and only those, a figure of the analysis links to an overview whose rows sum to that figure, "Bearbeiten" opens the
/// form and saving returns to the overview, and a person with a share sees what the share allows and nothing of the owner's other rows.
/// </summary>
public partial class OverviewTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [GeneratedRegex(@"href=""/bookings/([0-9a-f]{8}-[0-9a-f-]{27})""")]
    private static partial Regex BookingLink();

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private static HashSet<Guid> Listed(string html) => [.. BookingLink().Matches(html).Select(m => Guid.Parse(m.Groups[1].Value))];

    [Fact]
    public async Task The_overview_of_a_booking_lists_all_bookings_of_its_provider_and_only_them()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("ov" + Guid.NewGuid().ToString("N")[..6]);
        var giro = await p.AccountAsync("Girokonto Uebersicht", "EUR");
        var second = await p.AccountAsync("Zweitkonto Uebersicht", "EUR");
        var same = new[]
        {
            await p.BookingAsync(giro, "2026-09-03", -40m, "Stadtwerke Nord"),
            await p.BookingAsync(giro, "2026-10-03", -42m, "Stadtwerke Nord"),
            await p.BookingAsync(second, "2026-11-03", -44m, "STADTWERKE NORD GMBH"),          // the same provider by the rule contracts use, on another account
        };
        var others = new[]
        {
            await p.BookingAsync(giro, "2026-10-05", -7m, "Baeckerei Eins"),
            await p.BookingAsync(giro, "2026-10-06", -8m, "Stadtbibliothek"),
        };
        var (status, html, _) = await GetAsync(p, $"/bookings/{same[0]}/overview");
        Assert.Equal(HttpStatusCode.OK, status);
        var listed = Listed(html);
        Assert.True(listed.SetEquals(same), "the overview holds exactly the bookings of the provider");
        Assert.DoesNotContain(others[0], listed);
        Assert.DoesNotContain(others[1], listed);
        // the total, the count and the average are those of the set (-126 in three bookings)
        Assert.Contains("126,00", html);
        Assert.Contains("overview", html);
        // a period that is over: its average is over its own months, not over those up to today (-82 in two months)
        var (_, over, _) = await GetAsync(p, $"/overview?accountId={giro}&from=2026-09-01&to=2026-10-04");
        Assert.Contains("82,00", over);
        Assert.Contains("41,00", over);
        // a booking without a twin is alone in its overview
        var (_, alone, _) = await GetAsync(p, $"/bookings/{others[0]}/overview");
        Assert.True(Listed(alone).SetEquals([others[0]]));
    }

    [Fact]
    public async Task The_overview_of_a_booking_of_a_contract_holds_the_contracts_bookings()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("ovc" + Guid.NewGuid().ToString("N")[..6]);
        var giro = await p.AccountAsync("Girokonto Vertrag", "EUR");
        var a = await p.BookingAsync(giro, "2026-09-09", -9.99m, "Streamingdienst Eins");
        var b = await p.BookingAsync(giro, "2026-10-09", -9.99m, "Streaming Dienst Alias");        // another text, paid for the same contract
        var other = await p.BookingAsync(giro, "2026-10-10", -3m, "Streamingdienst Eins");          // the same text, but not the contract's
        var contract = (await p.OkAsync(p.Post("/api/contracts", new { name = "Streamingdienst", amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = "2026-09-09" }))).GetProperty("id").GetGuid();
        await p.DoneAsync(p.Put($"/api/bookings/{a}/contract", new { contractId = contract }));
        await p.DoneAsync(p.Put($"/api/bookings/{b}/contract", new { contractId = contract }));
        var (_, html, _) = await GetAsync(p, $"/bookings/{a}/overview");
        var listed = Listed(html);
        Assert.True(listed.SetEquals([a, b]), "a booking of a contract shows the contract's bookings, whatever their text");
        Assert.DoesNotContain(other, listed);
        // the contract's page opens the same set through its overview
        var (status, viaContract, _) = await GetAsync(p, $"/overview?contractId={contract}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(Listed(viaContract).SetEquals([a, b]));
    }

    [Fact]
    public async Task A_category_sum_of_the_analysis_links_to_an_overview_whose_bookings_sum_to_the_figure()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("ova" + Guid.NewGuid().ToString("N")[..6]);
        var giro = await p.AccountAsync("Girokonto Analyse", "EUR");
        var tree = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        var food = tree["food"];
        var leisure = tree["leisure"];
        var counted = new List<Guid>();
        foreach (var (day, amount, name) in new[] { ("2026-11-03", -30m, "Markt Eins"), ("2026-11-10", -20m, "Markt Zwei"), ("2026-11-12", -50m, "Markt Drei") })
        {
            var id = await p.BookingAsync(giro, day, amount, name);
            await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = food }));
            counted.Add(id);
        }
        // a booking split between food (-40) and leisure (-60): only its food line is in the food figure
        var split = await p.BookingAsync(giro, "2026-11-15", -100m, "Grosseinkauf");
        await p.DoneAsync(p.Put($"/api/bookings/{split}/lines", new { lines = new object[] { new { amount = -40m, categoryId = food, note = "a" }, new { amount = -60m, categoryId = leisure, note = "b" } } }));
        counted.Add(split);
        // not in the figure: another month, and a booking of another category
        var october = await p.BookingAsync(giro, "2026-10-20", -99m, "Markt Alt");
        await p.OkAsync(p.Put($"/api/bookings/{october}/category", new { categoryId = food }));
        var cinema = await p.BookingAsync(giro, "2026-11-20", -13m, "Kino");
        await p.OkAsync(p.Put($"/api/bookings/{cinema}/category", new { categoryId = leisure }));

        var (status, analysis, _) = await GetAsync(p, "/analysis/p%3Dcustom%26from%3D2026-11-01%26to%3D2026-11-30");
        Assert.Equal(HttpStatusCode.OK, status);
        var link = Regex.Matches(analysis, @"href=""(/overview\?[^""]*categoryIds=" + food + @"[^""]*)""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).FirstOrDefault();
        Assert.NotNull(link);
        var (overviewStatus, overview, _) = await GetAsync(p, link!);
        Assert.Equal(HttpStatusCode.OK, overviewStatus);
        var listed = Listed(overview);
        Assert.True(listed.SetEquals(counted), "the overview holds the bookings behind the figure");
        // the figure of the analysis is 140 (30 + 20 + 50 + the food line of the split); the counted rows of exactly these bookings sum to it
        var sum = await app.Db.ScalarAsync<decimal>("select coalesce(sum(amount), 0) from counted_rows where user_id = $1 and booking_id = any($2) and category_id = $3 and status = 'booked'", None, p.Id, listed.ToArray(), food);
        Assert.Equal(-140m, sum);
        Assert.Contains("140,00", overview);          // the total of the overview is the figure
        Assert.Contains("140 €", analysis);            // and it is the figure the analysis shows
        // the row of the split booking shows what the figure counts of it (-40), not the whole booking, so the rows add up to the total
        Assert.Contains("40,00", overview);
    }

    [Fact]
    public async Task Bearbeiten_opens_the_form_and_saving_it_returns_to_the_overview()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("ove" + Guid.NewGuid().ToString("N")[..6]);
        var giro = await p.AccountAsync("Girokonto Bearbeiten", "EUR");
        var id = await p.BookingAsync(giro, "2026-11-03", -15m, "Gaertnerei Beispiel");
        var (status, html, _) = await GetAsync(p, $"/bookings/{id}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains($"href=\"/bookings/{id}/edit\"", html);        // the clear button
        Assert.Contains("name=\"note\"", html);                        // the note is written on the page
        var noted = await PostAsync(p, $"/bookings/{id}", ("note", "Auf der Seite"));
        Assert.Equal(HttpStatusCode.SeeOther, noted.Status);
        Assert.Equal("Auf der Seite", await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, id));
        var (editStatus, form, _) = await GetAsync(p, $"/bookings/{id}/edit");
        Assert.Equal(HttpStatusCode.OK, editStatus);
        Assert.Contains("name=\"note\"", form);
        Assert.Contains($"/bookings/{id}/category", form);              // the sub-pages stay reachable from the form
        foreach (var sub in new[] { "category", "split", "collections", "transfer", "refund" })
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, $"/bookings/{id}/{sub}")).Status);
        var saved = await PostAsync(p, $"/bookings/{id}/edit", ("note", "Neue Notiz"), ("shared", "0"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal($"/bookings/{id}", saved.Location);
        Assert.Equal("Neue Notiz", await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, id));
        // a sub-page returns to the form it was opened from
        var category = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().First().GetProperty("id").GetGuid();
        var chosen = await PostAsync(p, $"/bookings/{id}/category", ("categoryId", category.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, chosen.Status);
        Assert.Equal($"/bookings/{id}/edit", chosen.Location?.Split('?')[0]);
        // the choice has a search, knows what was used last and leads back to "Ordnen" when it was opened there, and to no other address
        await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = category }));
        var (_, picker, _) = await GetAsync(p, $"/bookings/{id}/category?from=/categories");
        Assert.Contains("data-pf-find", picker);
        Assert.Contains("pf-recent", picker);
        Assert.Equal("/categories", (await PostAsync(p, $"/bookings/{id}/category", ("category", category.ToString()), ("from", "/categories"))).Location?.Split('?')[0]);
        Assert.Equal($"/bookings/{id}/edit", (await PostAsync(p, $"/bookings/{id}/category", ("category", category.ToString()), ("from", "//example.com"))).Location?.Split('?')[0]);
    }

    [Fact]
    public async Task A_person_with_a_share_sees_only_what_the_share_allows_in_the_overview()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        // the owner's own overview of the shared account's booking lists the provider's rows, and the page of the owner has the button
        var (_, own, _) = await GetAsync(w.Owner, $"/bookings/{w.Booking}");
        Assert.Contains(w.Booking.ToString(), own);
        foreach (var guest in w.Guests)
        {
            var (status, html, _) = await GetAsync(guest, $"/bookings/{w.Booking}");
            Assert.Equal(HttpStatusCode.OK, status);
            // the facts of the shared booking, no overview of the owner's other rows, no merchant, contract or other account
            Assert.DoesNotContain(w.CanaryPrivate, html);
            Assert.DoesNotContain(w.PrivateBooking.ToString(), html);
            Assert.DoesNotContain(w.Contracted.ToString(), html);
            Assert.DoesNotContain("/contracts/", html);
            Assert.DoesNotContain("booking-months", html);
            Assert.DoesNotContain("/overview", html);
            // an address that names the owner's account or contract is not found for the guest, never an empty overview
            Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(guest, $"/overview?accountId={w.Private}")).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(guest, $"/overview?contractId={w.Contract}")).Status);
            var (_, mine, _) = await GetAsync(guest, "/overview");
            Assert.DoesNotContain(w.CanaryAccount, mine);
            Assert.DoesNotContain(w.CanaryPrivate, mine);
        }
        // the editor may change what the share allows: the button is there, the viewer has none
        Assert.Contains($"/bookings/{w.Booking}/edit", (await GetAsync(w.Editor, $"/bookings/{w.Booking}")).Html);
        Assert.DoesNotContain($"/bookings/{w.Booking}/edit", (await GetAsync(w.Viewer, $"/bookings/{w.Booking}")).Html);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(w.Stranger, $"/bookings/{w.Booking}")).Status);
    }

    [Fact]
    public void The_figures_are_exact_and_the_comparison_is_in_percent()
    {
        var today = new DateOnly(2026, 12, 15);
        var math = new OverviewMath([
            new OverviewMonth(new DateOnly(2025, 12, 1), "EUR", -100m, 1), new OverviewMonth(new DateOnly(2026, 10, 1), "EUR", -50m, 2), new OverviewMonth(new DateOnly(2026, 12, 1), "EUR", -150m, 1),
            new OverviewMonth(new DateOnly(2026, 12, 1), "USD", -999m, 1)], "EUR");
        Assert.Equal(-300m, math.Total);
        Assert.Equal(4, math.Count);
        Assert.Equal(13, math.Span(today));
        Assert.Equal(decimal.Round(-300m / 13, 6), decimal.Round(math.AveragePerMonth(today), 6));
        Assert.Equal(12, math.Bars(today, false).Count);
        Assert.Equal(13, math.Bars(today, true).Count);
        var (average, lastYear) = math.Comparison(today);
        Assert.Equal(50m, lastYear.Percent);                      // 150 against 100 a year before
        Assert.Equal(550m, average.Percent);                      // 150 against about 23.08 a month
        Assert.Null(OverviewMath.Compare(10m, 0m).Percent);
    }
}
