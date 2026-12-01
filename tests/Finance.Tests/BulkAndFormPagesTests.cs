using System.Net;
using System.Text.RegularExpressions;
using Base.Data;

namespace Finance.Tests;

/// <summary>
/// The review of M1 as the pages get it: text that is no number is a wrong field and never a 500, the selection posts its ids in the body (a hundred rows, a repeated id, one that is no id), a question before what is
/// asked and an answer with counts, more than 500 refused with a hint, and a person with a share setting a category of the owner's tree with the version they saw.
/// </summary>
public partial class KontenBuchungenPagesTests
{
    [GeneratedRegex(@"action=""([^""]*/category\?version=[^""]+)""")]
    private static partial Regex CategoryAction();

    [Fact]
    public async Task Text_that_is_no_number_is_a_wrong_field_at_every_form_that_takes_an_amount_and_never_a_500()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("zahl" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Zahlen Seite");
        var booking = await p.BookingAsync(account, "2026-11-10", -10m, "Laden Zahl");
        foreach (var bad in new[] { "12x", "1,2,3", "--5", "zwölf" })
        {
            var made = await PostAsync(p, "/bookings/new", ("accountId", account.ToString()), ("day", "2026-11-12"), ("amount", bad), ("counterparty", "Falsch"));
            Assert.True(made.Status == HttpStatusCode.UnprocessableEntity, bad + " answered " + made.Status);
            Assert.Contains("f-amount-error", made.Html);
            var balance = await PostAsync(p, $"/accounts/{account}/balance", ("amount", bad), ("currency", "EUR"), ("asOf", "2026-11-10"));
            Assert.True(balance.Status == HttpStatusCode.UnprocessableEntity, bad + " answered " + balance.Status);
            Assert.Contains("f-amount-error", balance.Html);
            var split = await PostAsync(p, $"/bookings/{booking}/split", ("currency", "EUR"), ("lines.0.amount", bad), ("lines.0.note", "a"), ("lines.1.amount", "-5"), ("lines.1.note", "b"));
            Assert.True(split.Status == HttpStatusCode.UnprocessableEntity, bad + " answered " + split.Status);
            Assert.Contains("f-lines-0-amount-error", split.Html.Replace('.', '-'));                      // the error is at the field it names
        }
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and counterparty = 'Falsch'", None, p.Id));
    }

    [Fact]
    public async Task A_split_of_a_currency_with_three_decimals_shows_its_amounts_as_they_were_and_reads_them_back_the_same()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("kwd" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Dinar Seite", "KWD");
        var booking = (await p.OkAsync(p.Post("/api/bookings", new { accountId = account, day = "2026-11-10", amount = -3m, currency = "KWD", counterparty = "Souk" }))).GetProperty("id").GetGuid();
        var saved = await PostAsync(p, $"/bookings/{booking}/split", ("currency", "KWD"), ("lines.0.amount", "-1,500"), ("lines.0.note", "a"), ("lines.1.amount", "-1,500"), ("lines.1.note", "b"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal([-1.5m, -1.5m], await app.Db.QueryAsync("select amount from booking_lines where booking_id = $1 order by sort", r => r.GetDecimal(0), None, booking));
        var (_, form) = await GetAsync(p, $"/bookings/{booking}/split");
        Assert.Contains("value=\"-1,500\"", form);                                                    // shown with the three decimals of the currency, and not as 1 500
    }

    [Fact]
    public async Task The_selection_posts_its_ids_in_the_body_asks_before_it_deletes_and_answers_with_counts()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("auswahl" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Auswahl Seite");
        var ids = new List<Guid>();
        for (var i = 0; i < 70; i++) ids.Add(await p.BookingAsync(account, "2026-10-10", -1m - i, "Zeile " + i));
        // seventy rows in one post, a repeated id and a text that is no id: the repeated counts once, the other is dropped
        var fields = ids.Select(x => ("ids", x.ToString())).Append(("ids", ids[0].ToString())).Append(("ids", "kein-id")).Prepend(("do", "ignore")).ToArray();
        var done = await PostAsync(p, "/bookings/bulk?back=%2Fbookings", fields);
        Assert.Equal(HttpStatusCode.OK, done.Status);
        Assert.Contains("70 geändert, 0 behalten, 0 nicht möglich", done.Html);
        Assert.Equal(70L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and is_ignored", None, p.Id));
        // the same again: nothing left to change, and it says so
        Assert.Contains("0 geändert, 70 behalten", (await PostAsync(p, "/bookings/bulk", fields)).Html);
        // a note asks for the words first, with the ids carried as hidden fields, and the second post does it
        var ask = await PostAsync(p, "/bookings/bulk", ids.Take(65).Select(x => ("ids", x.ToString())).Prepend(("do", "note")).ToArray());
        Assert.Equal(HttpStatusCode.OK, ask.Status);
        Assert.Equal(65, Regex.Matches(ask.Html, @"name=""ids""").Count);
        var noted = await PostAsync(p, "/bookings/bulk", ids.Take(65).Select(x => ("ids", x.ToString())).Prepend(("confirm", "1")).Prepend(("note", "Sammelnotiz")).Prepend(("do", "note")).ToArray());
        Assert.Contains("65 geändert", noted.Html);
        Assert.Equal(65L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and note = 'Sammelnotiz'", None, p.Id));
        // more than 500 is refused, with a hint, and nothing happens
        var tooMany = await PostAsync(p, "/bookings/bulk", Enumerable.Range(0, 501).Select(_ => ("ids", Guid.NewGuid().ToString())).Prepend(("do", "ignore")).ToArray());
        Assert.Equal(HttpStatusCode.SeeOther, tooMany.Status);
        // nothing chosen
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/bookings/bulk", ("do", "delete"))).Status);
    }

    [Fact]
    public async Task Deleting_a_selection_asks_first_removes_what_may_go_in_one_transaction_and_says_what_it_kept()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("loeschen" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Loeschen Seite");
        var (a, b, bank) = (await p.BookingAsync(account, "2026-10-10", -1m, "Eins"), await p.BookingAsync(account, "2026-10-11", -2m, "Zwei"), await p.BookingAsync(account, "2026-10-12", -3m, "Bank"));
        await app.Db.ExecAsync("update bookings set key = 'bank-row' where id = $1", None, bank);                 // a row a bank brought: only a person's own can be deleted
        var ask = await PostAsync(p, "/bookings/bulk", ("do", "delete"), ("ids", a.ToString()), ("ids", b.ToString()), ("ids", bank.ToString()));
        Assert.Equal(HttpStatusCode.OK, ask.Status);
        Assert.Equal(3L, await app.Db.ScalarAsync<long>("select count(*) from bookings where id = any($1)", None, new[] { a, b, bank }));
        var done = await PostAsync(p, "/bookings/bulk", ("do", "delete"), ("confirm", "1"), ("ids", a.ToString()), ("ids", b.ToString()), ("ids", bank.ToString()));
        Assert.Contains("2 gelöscht, 1 nicht löschbar, 0 nicht möglich", done.Html);
        Assert.Contains("lassen sich nicht löschen", done.Html);                                                  // and says why
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from bookings where id = any($1)", None, new[] { a, b, bank }));
        Assert.Equal(2L, await app.Db.ScalarAsync<long>("select count(*) from booking_successors where old_id = any($1)", None, new[] { a, b }));       // an id that is gone is remembered
    }

    [Fact]
    public async Task A_bulk_note_and_delete_with_somebody_elses_ids_change_nothing_and_count_them_as_not_possible()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var theirs = await anna.BookingAsync(await anna.AccountAsync("Annas Bulk"), "2026-10-10", -9m, "Annas Laden");
        var mine = await ben.BookingAsync(await ben.AccountAsync("Bens Bulk"), "2026-10-10", -9m, "Bens Laden");
        var noted = await ben.OkAsync(ben.Post("/api/bookings/bulk", new { ids = new[] { theirs, mine }, action = "note", note = "fremd" }));
        Assert.Equal((1, 0, 1), (noted.GetProperty("changed").GetInt32(), noted.GetProperty("unchanged").GetInt32(), noted.GetProperty("notFound").GetInt32()));
        Assert.Equal("", await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, theirs));
        var deleted = await ben.OkAsync(ben.Post("/api/bookings/bulk", new { ids = new[] { theirs, mine }, action = "delete" }));
        Assert.Equal((1, 0, 1), (deleted.GetProperty("changed").GetInt32(), deleted.GetProperty("unchanged").GetInt32(), deleted.GetProperty("notFound").GetInt32()));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from bookings where id = $1", None, theirs));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where id = $1", None, mine));
    }

    [Fact]
    public async Task A_person_with_a_share_chooses_a_category_of_the_owners_tree_with_the_version_they_saw_and_somebody_elses_change_in_between_is_not_overwritten()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var editor = w.Editor;
        // the page offers the owner's tree (the editor has made none of their own), and its form carries the version that was shown
        var (status, html) = await GetAsync(editor, $"/bookings/{w.Booking}/category");
        Assert.Equal(HttpStatusCode.OK, status);
        var action = CategoryAction().Match(html);
        Assert.True(action.Success, "the form of a person with a share has no version");
        var target = System.Net.WebUtility.HtmlDecode(action.Groups[1].Value);
        Assert.Contains(w.Leisure.ToString(), html);
        // somebody else changes the booking meanwhile: the guest's post carries the old version and is refused with the hint, the booking keeps the other change
        await w.Owner.DoneAsync(w.Owner.Put($"/api/bookings/{w.Booking}/lines", new { lines = Array.Empty<object>() }));
        await w.Owner.OkAsync(w.Owner.Put($"/api/bookings/{w.Booking}", new { note = "Später geändert", isIgnored = false }));
        var stale = await PostAsync(editor, target, ("category", w.Leisure.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, stale.Status);
        Assert.Equal(w.Food, await app.Db.ScalarAsync<Guid>("select category_id from bookings where id = $1", None, w.Booking));
        // with the version that is current it is saved, as the person's own act (never a rule)
        var (_, fresh) = await GetAsync(editor, $"/bookings/{w.Booking}/category");
        var current = System.Net.WebUtility.HtmlDecode(CategoryAction().Match(fresh).Groups[1].Value);
        var saved = await PostAsync(editor, current, ("category", w.Leisure.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal(w.Leisure, await app.Db.ScalarAsync<Guid>("select category_id from bookings where id = $1", None, w.Booking));
        // the split form offers the same tree
        var (_, split) = await GetAsync(editor, $"/bookings/{w.Booking}/split");
        Assert.Contains(w.Leisure.ToString(), split);
        // and a person who only reads has no form of the page: the shared list is theirs to look at
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(w.Viewer, $"/bookings/{w.Booking}")).Status);
    }
}
