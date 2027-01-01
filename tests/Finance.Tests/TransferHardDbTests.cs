using Base.Data;
using Finance.Transfers;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The hard cases that need the database: an ignored booking is left alone, one deleted and entered again is linked again. Invented data only (SEC-06).</summary>
public class TransferHardDbTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task An_ignored_booking_is_left_alone_and_one_entered_again_is_linked_again()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("hard");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        Task<bool> LinkedAsync(Guid id) => app.Db.ScalarAsync<bool>("select transfer_id is not null from bookings where id = $1", None, id);

        var ignored = await p.BookingAsync(giro, "2026-11-02", -70m, "Beispiel");
        await app.Db.ExecAsync("update bookings set is_ignored = true where id = $1", None, ignored);
        await p.BookingAsync(save, "2026-11-02", 70m, "");
        Assert.False(await LinkedAsync(ignored));

        var leaves = await p.BookingAsync(giro, "2026-11-09", -90m, "Urlaub");
        var arrives = await p.BookingAsync(save, "2026-11-09", 90m, "");
        Assert.True(await LinkedAsync(leaves));
        await p.DoneAsync(p.Delete($"/api/bookings/{arrives}"));
        Assert.False(await LinkedAsync(leaves));
        await p.BookingAsync(save, "2026-11-09", 90m, "");
        Assert.True(await LinkedAsync(leaves));
    }

    private Task<string> StateAsync(Guid id) => app.Db.ScalarAsync<string>("select is_transfer || ' ' || coalesce(transfer_source, '-') || ' ' || (transfer_id is not null) from bookings where id = $1", None, id)!;

    [Fact]
    public async Task Taking_a_link_apart_puts_back_what_the_person_had_marked()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("marked");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        var leaves = await p.BookingAsync(giro, "2026-11-02", -70m, "Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{leaves}/transfer", new { mark = true }));
        var arrives = await p.BookingAsync(save, "2026-11-02", 70m, "Beispiel Zwei");
        await p.DoneAsync(p.Post("/api/transfers/link", new { firstId = leaves, secondId = arrives }));
        await p.DoneAsync(p.Post("/api/transfers/unlink", new { id = arrives }));
        Assert.Equal(("true manual false", "false - false"), (await StateAsync(leaves), await StateAsync(arrives)));
    }

    [Fact]
    public async Task A_run_that_stops_halfway_loses_no_line_and_take_all_back_leaves_nothing()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("halt");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        for (var i = 1; i <= 5; i++)
        {
            await p.BookingAsync(giro, $"2026-0{i}-02", -50m, "Urlaub");
            await p.BookingAsync(save, $"2026-0{i}-02", 50m, "");
        }
        // one pair stays as a bank's sync would have linked it before the run; the others are as before the update
        await app.Db.ExecAsync("update bookings set transfer_id = null, is_transfer = false, transfer_source = null where user_id = $1 and day > date '2026-01-31'", None, p.Id);
        await app.Db.ExecAsync("delete from transfer_runs where user_id = $1", None, p.Id);
        await app.Db.ExecAsync($"create function stop_run() returns trigger language plpgsql as $f$ begin if (select count(*) from transfer_run_pairs where user_id = new.user_id) >= 3 and not exists (select 1 from transfer_run_pairs where user_id = new.user_id and transfer_id = new.transfer_id) then raise exception 'stopped'; end if; return new; end $f$", None);
        await app.Db.ExecAsync("create trigger stop_run before insert on transfer_run_pairs for each row execute function stop_run()", None);
        var transfers = app.Services.GetRequiredService<TransferService>();
        await Assert.ThrowsAnyAsync<Exception>(() => transfers.HistoryAsync(p.Id));
        await app.Db.ExecAsync("drop trigger stop_run on transfer_run_pairs", None);
        // the pair that could not be listed is not linked either
        var state = await app.Db.ScalarAsync<string>("select (select count(*) from transfer_run_pairs where user_id = $1) || ' listed, ' || (select count(distinct transfer_id) from bookings where user_id = $1) || ' linked'", None, p.Id);
        Assert.Equal("3 listed, 3 linked", state);
        Assert.Equal(3L * 2, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and transfer_id is not null", None, p.Id));
        await transfers.HistoryAsync(p.Id);

        var request = Person.Request(HttpMethod.Post, "/bookings/transfers/apart", null, p.Cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["n"] = "5", ["_"] = "1" });
        await p.SendRawAsync(request);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and is_transfer", None, p.Id));
        await transfers.DetectAsync(p.Id, null, true, None);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and is_transfer", None, p.Id));
    }

    [Fact]
    public async Task A_deleted_leg_lets_the_other_one_count_again()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("gone");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        var leaves = await p.BookingAsync(giro, "2026-11-09", -90m, "Urlaub");
        var arrives = await p.BookingAsync(save, "2026-11-09", 90m, "");
        await p.DoneAsync(p.Delete($"/api/bookings/{arrives}"));
        Assert.Equal("false - false", await StateAsync(leaves));
    }

    private static async Task<string> PageAsync(Person p, string url) => await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(None);

    private static async Task<string> PostAsync(Person p, string url, params (string Name, string Value)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)), new("_", "1")]);
        var answer = await p.SendRawAsync(request);
        var body = await answer.Content.ReadAsStringAsync(None);
        Assert.True((int)answer.StatusCode < 400, answer.StatusCode + " " + body[..Math.Min(body.Length, 3000)]);
        return body;
    }

    [Fact]
    public async Task Ja_means_yes_it_saves_the_recognised_account_at_once_and_else_saves_nothing_without_a_choice()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("ja");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        var known = await p.BookingAsync(giro, "2026-11-02", -70m, "Urlaub");
        var unknown = await p.BookingAsync(giro, "2026-11-03", -80m, "Welt Sparplan");
        var page = await PageAsync(p, "/bookings/transfers");
        Assert.Contains("name=\"to\" value=\"" + save.ToString("D"), page);
        await PostAsync(p, "/bookings/transfers", await YesAsync(p));
        Assert.Equal("true manual false", await StateAsync(known));
        await UndoAsync(p);
        Assert.Equal("false - false", await StateAsync(known));
        await PostAsync(p, $"/bookings/{unknown}/transfer?all=1", ("to", ""));
        Assert.Equal("false - false", await StateAsync(unknown));
        await PostAsync(p, $"/bookings/{unknown}/transfer?all=1", ("to", "elsewhere"));
        Assert.Equal("true manual false", await StateAsync(unknown));
    }

    [Fact]
    public async Task A_filter_that_fits_one_leg_shows_it_and_only_a_line_that_shows_the_pair_selects_both()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("filter");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        await p.BookingAsync(giro, "2026-11-02", -70m, "Urlaub");
        var arrives = await p.BookingAsync(save, "2026-11-02", 70m, "");
        var all = await PageAsync(p, "/bookings");
        Assert.Contains("Giro → Urlaub", all);
        Assert.DoesNotContain($"value=\"{arrives}", all);
        // a filter both legs fit folds them; one only the arriving leg fits shows it, alone
        var one = await PageAsync(p, $"/bookings?accountIds={save}");
        Assert.Contains("← Giro", one);
        var income = await PageAsync(p, "/bookings?direction=in");
        Assert.Contains($"value=\"{arrives}\"", income);
    }

    [Fact]
    public async Task Take_all_back_takes_no_link_made_before_the_update()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("older");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        await p.BookingAsync(giro, "2026-03-02", -50m, "Urlaub");
        await p.BookingAsync(save, "2026-03-02", 50m, "");
        // a link of an earlier month: its id carries that moment
        await app.Db.ExecAsync("update bookings set transfer_id = '01700000-0000-7000-8000-000000000001' where user_id = $1 and transfer_id is not null", None, p.Id);
        await app.Db.ExecAsync("delete from transfer_runs where user_id = $1", None, p.Id);
        await app.Services.GetRequiredService<TransferService>().HistoryAsync(p.Id);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from transfer_run_pairs where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task Ja_changes_only_what_the_card_shows_and_teaches_only_the_same_kind_of_booking()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("fee");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        await app.Db.ExecAsync("update accounts set institution = 'Sparkasse' where id = $1", None, save);
        async Task<Guid> Book(string day, decimal amount, string purpose) =>
            (await p.OkAsync(p.Post("/api/bookings", new { accountId = giro, day, amount, currency = "EUR", counterparty = "Sparkasse", purpose }))).GetProperty("id").GetGuid();
        var fee = await Book("2026-11-02", -4.90m, "Entgelt 10/2026");
        var loan = await Book("2026-11-03", -800m, "Darlehensrate 11/2026");
        await PostAsync(p, "/bookings/transfers", ("do", "answer"), ("first", fee.ToString()), ("yes", "1"), ("n", "1"), ("card", Finance.Transfers.TransfersLogic.CardOf([(fee, null)])), ("to", save.ToString()));
        Assert.Equal("true manual false", await StateAsync(fee));
        Assert.Equal("false - false", await StateAsync(loan));
        Assert.Equal("false - false", await StateAsync(await Book("2026-12-03", -800m, "Darlehensrate 12/2026")));
    }

    [Fact]
    public async Task Undo_puts_back_only_what_the_answer_changed()
    {
        FinanceApp.SkipIfMissing();
        app.Stand(2026, 12, 20);
        var p = await app.NewPersonAsync("undo");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        var own = await p.BookingAsync(giro, "2026-11-02", -70m, "Urlaub");
        var other = await p.BookingAsync(giro, "2026-11-09", -71m, "Urlaub");
        await p.DoneAsync(p.Put($"/api/bookings/{own}/transfer", new { mark = true }));
        await app.Db.ExecAsync("delete from transfer_rules where user_id = $1", None, p.Id);
        await PostAsync(p, "/bookings/transfers", ("do", "answer"), ("first", other.ToString()), ("yes", "1"), ("n", "1"), ("card", await CardAsync(p)), ("to", save.ToString()));
        Assert.Equal("true manual false", await StateAsync(other));
        await UndoAsync(p);
        Assert.Equal(("true manual false", "false - false"), (await StateAsync(own), await StateAsync(other)));
    }

    private async Task UndoAsync(Person p)
    {
        var answer = await app.Db.ScalarAsync<Guid>("select answer from transfer_answer_rows where user_id = $1 limit 1", None, p.Id);
        await PostAsync(p, $"/bookings/transfers?undo=answer&of={answer}");
    }

    [Fact]
    public async Task Equal_questions_are_one_card_answered_and_taken_back_as_a_whole_and_only_at_the_number_shown()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("group");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        for (var i = 1; i <= 3; i++) await p.BookingAsync(giro, $"2026-0{i}-02", -70m, "Welt Sparplan");
        var first = await app.Db.ScalarAsync<Guid>("select id from bookings where user_id = $1 order by day desc limit 1", None, p.Id);
        Task<long> Marked() => app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and is_transfer", None, p.Id);

        Assert.Contains("3 Buchungen, zusammen", await PageAsync(p, "/bookings/transfers"));
        Assert.Equal(1, await app.Services.GetRequiredService<TransferService>().OfferCountAsync(p.Id));
        await PostAsync(p, "/bookings/transfers", ("do", "answer"), ("first", first.ToString()), ("yes", "1"), ("n", "2"), ("card", await CardAsync(p)), ("to", save.ToString()));
        Assert.Equal(0L, await Marked());
        await PostAsync(p, "/bookings/transfers", ("do", "answer"), ("first", first.ToString()), ("yes", "1"), ("n", "3"), ("card", await CardAsync(p)), ("to", save.ToString()));
        Assert.Equal(3L, await Marked());
        await UndoAsync(p);
        Assert.Equal(0L, await Marked());
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from transfer_rules where user_id = $1", None, p.Id));
    }

    // what the "Ja" of the card sends, as the page wrote it
    private static async Task<(string, string)[]> YesAsync(Person p)
    {
        var page = await PageAsync(p, "/bookings/transfers");
        var form = System.Text.RegularExpressions.Regex.Matches(page, "<form[^>]*>.*?</form>", System.Text.RegularExpressions.RegexOptions.Singleline)
            .Select(m => m.Value).First(f => f.Contains("name=\"yes\" value=\"1\"", StringComparison.Ordinal));
        return [.. System.Text.RegularExpressions.Regex.Matches(form, "name=\"([a-z]+)\" value=\"([^\"]*)\"").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).Where(f => f.Item1 != "_")];
    }

    private Task<long> MarkedAsync(Person p) => app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and is_transfer", None, p.Id);

    [Fact]
    public async Task A_card_answered_after_a_closer_partner_came_in_changes_nothing()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("closer");
        var (giro, save) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        for (var i = 1; i <= 2; i++)
        {
            await p.BookingAsync(giro, $"2026-0{i}-02", -500m, "Max Beispiel");
            await p.BookingAsync(save, $"2026-0{i}-04", 500m, "Eingang");
        }
        var fields = await YesAsync(p);
        await p.BookingAsync(save, "2026-01-02", 500m, "Eingang");
        await PostAsync(p, "/bookings/transfers", fields);
        Assert.Equal(0L, await MarkedAsync(p));
    }

    [Fact]
    public async Task Ja_all_three_from_an_old_window_changes_nothing_when_they_are_three_others()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("old");
        var (giro, _) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        for (var i = 1; i <= 3; i++) await p.BookingAsync(giro, $"2026-0{i}-02", -70m, "Urlaub");
        var fields = await YesAsync(p);
        var one = await app.Db.ScalarAsync<Guid>("select id from bookings where user_id = $1 order by day limit 1", None, p.Id);
        await p.DoneAsync(p.Put($"/api/bookings/{one}/transfer", new { mark = false }));
        await app.Db.ExecAsync("delete from transfer_rules where user_id = $1", None, p.Id);
        await p.BookingAsync(giro, "2026-04-02", -950m, "Urlaub");
        await PostAsync(p, "/bookings/transfers", fields);
        Assert.Equal(0L, await MarkedAsync(p));
    }

    [Fact]
    public async Task Undo_takes_the_mark_back_from_a_booking_noted_since_but_not_from_one_decided_anew()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("noted");
        var (giro, _) = (await p.AccountAsync("Giro"), await p.AccountAsync("Urlaub"));
        var noted = await p.BookingAsync(giro, "2026-01-02", -70m, "Urlaub");
        var decided = await p.BookingAsync(giro, "2026-02-02", -70m, "Urlaub");
        app.Stand(2026, 12, 1);
        await PostAsync(p, "/bookings/transfers", await YesAsync(p));
        app.Stand(2026, 12, 2);
        await p.OkAsync(p.Put($"/api/bookings/{noted}", new { note = "gesehen", isIgnored = false }));
        await p.DoneAsync(p.Put($"/api/bookings/{decided}/transfer", new { mark = true }));
        await UndoAsync(p);
        Assert.Equal(("false - false", "true manual false"), (await StateAsync(noted), await StateAsync(decided)));
    }

    private static async Task<string> CardAsync(Person p) => System.Text.RegularExpressions.Regex.Match(await PageAsync(p, "/bookings/transfers"), "name=\"card\" value=\"([0-9a-f]+)\"").Groups[1].Value;
}
