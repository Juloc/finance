using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Bookings;
using Finance.Hints;
using Finance.Merges;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>What is in the app twice is put together with one yes and taken back (ARCHITECTURE 16.16). Every name and figure is invented.</summary>
public class MergeTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static DateOnly Ago(int days) => DateOnly.FromDateTime(DateTime.Now).AddDays(-days);

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("m" + Guid.NewGuid().ToString("N")[..8]);

    private async Task<Result<TOut>> RunAsync<TService, TIn, TOut>(Person p, TIn input) where TService : Service<TIn, TOut>
    {
        await using var request = app.Services.CreateAsyncScope();
        var sp = request.ServiceProvider;
        var scope = sp.GetRequiredService<RequestScope>();
        var read = await sp.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], false, None);
        scope.UseCaller(read.Caller!);
        return await scope.Run(sp.GetRequiredService<TService>(), input, None);
    }

    private async Task<PairsView> PairsAsync(Person p, Guid account) => (await RunAsync<ReadDoublePairs, PairsAsk, PairsView>(p, new(account))).Value;
    private Task<Result<Merged>> MergeAsync(Person p, PairsView v, IReadOnlyList<Guid>? leave = null) => RunAsync<MergeDoublePairs, MergePairsInput, Merged>(p, new(v.Account, leave, v.Fingerprint));
    private Task<Result<None>> UndoAsync(Person p, Guid merge) => RunAsync<UndoMerge, ById, None>(p, new(merge));
    private async Task<TidyDoubles> DoublesAsync(Person p) => (await RunAsync<ReadTidyDoubles, Base.Service.None, TidyDoubles>(p, new())).Value;

    private async Task<Guid> SeedAsync(Person p, Guid account, DateOnly day, decimal amount, string name, bool bank, string? note = null)
    {
        var id = Guid.CreateVersion7();
        await app.Db.ExecAsync(
            """
            insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, note, first_seen_at, updated_at)
            values ($1, $2, $3, $4, 'booked', $5, $6, 'EUR', $7, $8, '', $9, now(), now())
            """, None, id, p.Id, account, (bank ? "er:" : "file:") + id.ToString("N"), day, amount, name, Counterparty.Normalise(name), note ?? "");
        return id;
    }

    /// <summary>Five payments of 30, all from a file, all from the bank; two of them stored once already: eight rows.</summary>
    private async Task<(Person Person, Guid Account, List<Guid> Files, List<Guid> Banks)> EightAsync()
    {
        var p = await PersonAsync();
        var account = await p.AccountAsync("Girokonto");
        var (files, banks) = (new List<Guid>(), new List<Guid>());
        for (var i = 1; i <= 5; i++)
        {
            if (i <= 2) { await SeedAsync(p, account, Ago(i * 3), -30m, "Laden " + i, bank: true); continue; }
            files.Add(await SeedAsync(p, account, Ago(i * 3), -30m, "Laden " + i, bank: false));
            banks.Add(await SeedAsync(p, account, Ago(i * 3), -30m, "Laden " + i, bank: true));
        }
        return (p, account, files, banks);
    }

    private Task<long> CountAsync(Guid account) => app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1", None, account);
    private Task<decimal> SpendingAsync(Person p) => app.Db.ScalarAsync<decimal>("select coalesce(-sum(amount), 0) from counted_rows where user_id = $1 and amount < 0", None, p.Id);
    private async Task<string> DumpAsync(Person p) => string.Join('\n', await app.Db.QueryAsync(
        "select (to_jsonb(b) - 'day')::text from bookings b where user_id = $1 order by id", r => r.GetString(0), None, p.Id));
    private async Task<string> HtmlAsync(Person p, string url) =>
        WebUtility.HtmlDecode(await (await p.SendRawAsync(Person.Request(HttpMethod.Get, url, null, p.Cookie))).Content.ReadAsStringAsync());

    [Fact]
    public async Task Eight_rows_of_five_payments_become_five_keeping_the_note_and_the_category_and_go_back_exactly()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, files, banks) = await EightAsync();
        var category = Guid.CreateVersion7();
        await app.Db.ExecAsync("insert into categories (id, user_id, key, name, sort, is_default, created_at, updated_at) values ($1, $2, 'essentest', 'Essen Test', 0, false, now(), now())", None, category, p.Id);
        await app.Db.ExecAsync("update bookings set note = 'Meine Notiz' where id = $1", None, files[0]);
        await app.Db.ExecAsync("update bookings set category_id = $2, category_source = 'manual' where id = $1", None, banks[0], category);
        Assert.Equal((8, 240m), (await CountAsync(account), await SpendingAsync(p)));
        var before = await DumpAsync(p);
        var view = await PairsAsync(p, account);
        Assert.Equal((3, 90m), (view.Count, view.TooMuch.Single().Amount));
        Assert.Contains("3 Zahlungen stehen doppelt", await HtmlAsync(p, "/"));
        var page = await HtmlAsync(p, "/tidy/double");
        Assert.Contains("Girokonto: 3 Zahlungen stehen doppelt", page);
        Assert.Contains("90,00", page);
        Assert.DoesNotContain("value=\"same\"", page);
        Assert.Contains("3 zusammenlegen", await HtmlAsync(p, "/tidy/double/pairs/" + account));

        var done = await MergeAsync(p, view);
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal((5, 150m), (await CountAsync(account), await SpendingAsync(p)));
        Assert.Equal(("Meine Notiz", "manual", category), (await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, files[0]),
            await app.Db.ScalarAsync<string>("select category_source from bookings where id = $1", None, files[0]), await app.Db.ScalarAsync<Guid>("select category_id from bookings where id = $1", None, files[0])));
        Assert.All(await app.Db.QueryAsync("select key from bookings where account_id = $1", r => r.GetString(0), None, account), k => Assert.StartsWith("er:", k));
        Assert.DoesNotContain("stehen doppelt", await HtmlAsync(p, "/"));
        Assert.Contains("3 doppelte zusammengelegt", await HtmlAsync(p, "/history"));

        var back = await UndoAsync(p, done.Value.Id);
        Assert.True(back.Ok, back.Error?.Code);
        Assert.Equal(before, await DumpAsync(p));
        Assert.Equal("merge.undone", (await UndoAsync(p, done.Value.Id)).Error!.Code);
    }

    [Fact]
    public async Task A_contradiction_stays_a_question_and_two_equal_payments_of_a_day_are_two_pairs()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Girokonto");
        await SeedAsync(p, account, Ago(5), -12m, "Kino Beispiel", bank: false, note: "mit Anna");
        await SeedAsync(p, account, Ago(5), -12m, "Kino Beispiel", bank: true, note: "allein");
        for (var i = 0; i < 2; i++) { await SeedAsync(p, account, Ago(9), -3m, "Kiosk Beispiel", bank: false); await SeedAsync(p, account, Ago(9), -3m, "Kiosk Beispiel", bank: true); }
        Assert.Equal(2, (await PairsAsync(p, account)).Count);
        var found = await DoublesAsync(p);
        var question = Assert.Single(found.Single);
        Assert.False(question.Pair.Merges);
        Assert.Equal(2, Assert.Single(found.Clear).Count);
    }

    [Fact]
    public async Task What_changed_since_the_numbers_were_shown_is_asked_again()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, _, _) = await EightAsync();
        var view = await PairsAsync(p, account);
        await SeedAsync(p, account, Ago(40), -8m, "Markt Beispiel", bank: false);
        await SeedAsync(p, account, Ago(40), -8m, "Markt Beispiel", bank: true);
        Assert.Equal("merge.changed", (await MergeAsync(p, view)).Error!.Code);
        Assert.Equal(10, await CountAsync(account));
        var again = await PairsAsync(p, account);
        var done = await MergeAsync(p, again, [again.Lines[0].File]);
        Assert.Equal("merge.changed", done.Error!.Code);        // what is left out is part of the numbers
        var less = (await RunAsync<ReadDoublePairs, PairsAsk, PairsView>(p, new(account, [again.Lines[0].File]))).Value;
        Assert.Equal(3, (await MergeAsync(p, less, [again.Lines[0].File])).Value.Count);
    }

    [Fact]
    public async Task A_guest_with_a_write_share_and_another_person_find_nothing()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, _, _) = await EightAsync();
        var (guest, stranger) = (await PersonAsync(), await PersonAsync());
        await app.ShareAsync(p, account, guest, "editor");
        var view = await PairsAsync(p, account);
        foreach (var other in new[] { guest, stranger })
        {
            Assert.Equal(ErrorKind.NotFound, (await MergeAsync(other, view)).Error!.Kind);
            Assert.Equal(ErrorKind.NotFound, (await RunAsync<ReadDoublePairs, PairsAsk, PairsView>(other, new(account))).Error!.Kind);
        }
        var done = (await MergeAsync(p, view)).Value;
        Assert.Equal(ErrorKind.NotFound, (await UndoAsync(guest, done.Id)).Error!.Kind);
        Assert.Equal(ErrorKind.NotFound, (await UndoAsync(stranger, done.Id)).Error!.Kind);
        Assert.Equal(5, await CountAsync(account));
    }

    [Fact]
    public async Task Three_thousand_pairs_are_put_together_in_under_ten_seconds_and_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Girokonto");
        foreach (var origin in new[] { "file:", "er:" })
            await app.Db.ExecAsync(
                """
                insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at)
                select gen_random_uuid(), $1, $2, $3 || n, 'booked', current_date - (n % 900), -(n % 50) - 1, 'EUR', 'Laden ' || n, 'LADEN ' || n, '', now(), now() from generate_series(1, 3000) n
                """, None, p.Id, account, origin);
        var clock = Stopwatch.StartNew();
        var view = await PairsAsync(p, account);
        var read = clock.Elapsed;
        var done = await MergeAsync(p, view);
        var merged = clock.Elapsed - read;
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal((3000, 3000L), (done.Value.Count, await CountAsync(account)));
        var back = await UndoAsync(p, done.Value.Id);
        var undone = clock.Elapsed - read - merged;
        Assert.True(back.Ok, back.Error?.Code);
        Assert.Equal(6000, await CountAsync(account));
        Console.Error.WriteLine($"3000 pairs: read {read.TotalSeconds:0.00} s, merge {merged.TotalSeconds:0.00} s, undo {undone.TotalSeconds:0.00} s");
        Assert.True(read + merged < TimeSpan.FromSeconds(10), $"read {read}, merge {merged}");
    }

    /// <summary>A file's account with 45 bookings and the bank's with 40 of them, as before the app could tell (the bank's read through the fake bank).</summary>
    private async Task<(Linked Link, Guid File)> TwoAccountsAsync()
    {
        var link = await LinkedAsync(app);
        Rows(app, [.. Enumerable.Range(1, 40).Select(i => Tx("ER-" + i, Ago(i).ToString("yyyy-MM-dd"), -(decimal)i, "Laden " + i))]);
        await SyncAsync(app, link);
        var file = await link.Person.AccountAsync("Mein Giro");
        await app.Db.ExecAsync("update accounts set source = 'file' where id = $1", None, file);
        foreach (var i in Enumerable.Range(1, 45)) await SeedAsync(link.Person, file, Ago(i), -(decimal)i, "Laden " + i, bank: false);
        return (link, file);
    }

    [Fact]
    public async Task Two_accounts_become_one_with_everything_that_named_the_files_and_come_apart_again_after_a_sync()
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        var (p, bank) = (link.Person, link.AccountId);
        var guest = await PersonAsync();
        await app.ShareAsync(p, file, guest, "viewer");
        await app.Db.ExecAsync("insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at) values (gen_random_uuid(), $1, $2, 500, 'EUR', 'CLBD', 'file', $3, now())", None, p.Id, file, Ago(60));
        await app.Db.ExecAsync("insert into budgets (id, user_id, name, amount, currency, period, carry, is_active, created_at, updated_at) values (gen_random_uuid(), $1, 'Essen', 100, 'EUR', 'monthly', 'off', true, now(), now())", None, p.Id);
        await app.Db.ExecAsync("insert into budget_accounts (user_id, budget_id, account_id) select $1, id, $2 from budgets where user_id = $1", None, p.Id, file);
        await app.Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'reserve.choice', jsonb_build_object('off', jsonb_build_array($2::text, $3::text))) on conflict (user_id, key) do update set value = excluded.value", None, p.Id, file.ToString(), bank.ToString());
        async Task<string> NamedAsync() => await app.Db.ScalarAsync<string>(
            """
            select concat_ws('|', (select string_agg(account_id::text, ',') from budget_accounts where user_id = $1), (select string_agg(account_id::text, ',') from account_shares where account_id in (select id from accounts where user_id = $1)),
              (select value::text from user_settings where user_id = $1 and key = 'reserve.choice'), (select string_agg(name || ':' || id::text, ',' order by id) from accounts where user_id = $1),
              (select count(*) from balances where user_id = $1 and account_id = $2))
            """, None, p.Id, file) ?? "";
        var named = await NamedAsync();
        var (beforeRows, spent) = (await DumpAsync(p), await SpendingAsync(p));
        Assert.Equal((85L, 820m + 1035m), (await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", None, p.Id), spent));

        var found = await DoublesAsync(p);
        var view = Assert.Single(found.Accounts);
        Assert.Equal((file, bank, 45, 40, 40, 5, 1855m, 1035m, 1), (view.File, view.Bank, view.FileBookings, view.BankBookings, view.Pairs, view.OnlyFile, view.SpendingNow, view.SpendingAfter, view.Shares));
        Assert.Empty(found.Single);
        var html = await HtmlAsync(p, "/tidy/double");
        Assert.Contains("„Mein Giro“ (Datei)", html);
        Assert.Contains("40 Zahlungen stehen doppelt", await HtmlAsync(p, "/"));

        var done = await RunAsync<MergeDoubleAccounts, MergeAccountsInput, Merged>(p, new(file, bank, view.Fingerprint));
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal((45L, 1035m), (await CountAsync(bank), await SpendingAsync(p)));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from accounts where id = $1", None, file));
        Assert.Equal("Mein Giro", await app.Db.ScalarAsync<string>("select name from accounts where id = $1", None, bank));
        Assert.Equal(bank, await app.Db.ScalarAsync<Guid>("select account_id from budget_accounts where user_id = $1", None, p.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from account_shares where account_id = $1 and person_id = $2", None, bank, guest.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select jsonb_array_length(value -> 'off')::bigint from user_settings where user_id = $1 and key = 'reserve.choice'", None, p.Id));

        // the bank brings one more before the way back
        Rows(app, [.. Enumerable.Range(1, 40).Select(i => Tx("ER-" + i, Ago(i).ToString("yyyy-MM-dd"), -(decimal)i, "Laden " + i)), Tx("ER-NEW", Ago(0).ToString("yyyy-MM-dd"), -7m, "Neuer Laden")]);
        await SyncAsync(app, link);
        Assert.Equal(46, await CountAsync(bank));

        var back = await UndoAsync(p, done.Value.Id);
        Assert.True(back.Ok, back.Error?.Code);
        Assert.Equal((45L, 41L), (await CountAsync(file), await CountAsync(bank)));
        Assert.Equal(named, await NamedAsync());
        Assert.Equal(spent + 7m, await SpendingAsync(p));
        // and the next read finds every row where it left it
        await SyncAsync(app, link);
        Assert.Equal(41, await CountAsync(bank));
        Assert.Equal(beforeRows.Split('\n').Length + 1, (await DumpAsync(p)).Split('\n').Length);
    }

    [Fact]
    public async Task Two_accounts_the_person_calls_two_are_never_asked_about_again()
    {
        FinanceApp.SkipIfMissing();
        var (link, file) = await TwoAccountsAsync();
        Assert.True((await RunAsync<SayTwoAccounts, AccountsAsk, Base.Service.None>(link.Person, new(file, link.AccountId))).Ok);
        var found = await DoublesAsync(link.Person);
        Assert.Empty(found.Accounts);
        Assert.DoesNotContain("stehen doppelt", await HtmlAsync(link.Person, "/"));
    }

    [Fact]
    public async Task A_new_pointer_at_an_account_or_a_booking_is_not_forgotten()
    {
        FinanceApp.SkipIfMissing();
        var keys = await app.Db.QueryAsync(
            """
            select c.conrelid::regclass::text, a.attname from pg_constraint c join pg_attribute a on a.attrelid = c.conrelid and a.attnum = c.conkey[1]
            where c.contype = 'f' and c.confrelid in ('accounts'::regclass, 'bookings'::regclass) and c.connamespace = current_schema()::regnamespace
            """, r => r.GetString(0) + "." + r.GetString(1), None);
        Assert.Equal(keys.Distinct().Order(StringComparer.Ordinal), MergeStore.Handled.Order(StringComparer.Ordinal));
        // and every table that holds one, or goes with one that does, keeps what a merge changes
        var silent = await app.Db.QueryAsync(
            """
            with held as (select distinct c.conrelid as t from pg_constraint c where c.contype = 'f' and c.confrelid in ('accounts'::regclass, 'bookings'::regclass) and c.connamespace = current_schema()::regnamespace)
            select t::regclass::text from (select t from held union select c.conrelid from pg_constraint c join held h on h.t = c.confrelid where c.contype = 'f' and c.confdeltype = 'c') x
            where not exists (select 1 from pg_trigger g where g.tgrelid = x.t and g.tgname = 'merge_journal')
            """, r => r.GetString(0), None);
        Assert.Empty(silent);
    }
}
