using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Banks;
using Microsoft.Extensions.DependencyInjection;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>
/// The originals and the origins of bookings on a real PostgreSQL: an uploaded file is kept once, "Neu einlesen" makes the same dry run again, a bank read keeps its answers and a replay brings back a booking with the bank switched
/// off, no body is in a log, and every path that makes or changes a booking leaves its row in <c>booking_origins</c>. All data is invented (SEC-06).
/// </summary>
public class SourceDumpTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static byte[] Statement => File.ReadAllBytes(Path.Combine(Repository.Root, "dev", "fixtures", "statement.mt940"));

    private static string Counts(JsonElement dry) => dry.GetProperty("accounts")[0].GetProperty("counts").GetRawText();

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("s" + Guid.NewGuid().ToString("N")[..8]);

    private Task<Guid> KeptFileAsync(Person p) => app.Db.ScalarAsync<Guid>("select id from source_dumps where user_id = $1 and kind = 'import_file'", None, p.Id);

    private static async Task ApplyAsync(Person p, JsonElement dry)
    {
        var run = dry.GetProperty("accounts")[0];
        await p.OkAsync(p.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/apply", new { digest = run.GetProperty("digest").GetString() }));
    }

    private Task<List<string>> KeysAsync(Person p) => app.Db.QueryAsync("select amount::text || ' ' || day::text || ' ' || counterparty from bookings where user_id = $1 order by 1", r => r.GetString(0), None, p.Id);

    // ---- import files

    [Fact]
    public async Task An_upload_keeps_the_file_once_and_the_same_file_twice_is_one_row()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();

        var first = await p.OkAsync(p.UploadAsync("auszug.sta", Statement));
        var second = await p.OkAsync(p.UploadAsync("auszug.sta", Statement));

        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from source_dumps where user_id = $1 and kind = 'import_file'", None, p.Id));
        // both runs point at the one original; it is sealed (the bytes of the file are not in the column) and its size is known
        var runs = await app.Db.QueryAsync("select distinct source_id from import_runs where user_id = $1", r => r.GetGuid(0), None, p.Id);
        Assert.Equal([await KeptFileAsync(p)], runs);
        var sealedBody = await app.Db.ScalarAsync<byte[]>("select body from source_dumps where user_id = $1", None, p.Id);
        Assert.DoesNotContain("Beispiel", System.Text.Encoding.Latin1.GetString(sealedBody!));
        Assert.Equal(Counts(first), Counts(second));
    }

    [Fact]
    public async Task Reading_a_kept_file_again_makes_a_new_dry_run_with_the_same_counts_and_a_rollback_then_apply_gives_the_same_bookings()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var first = await p.OkAsync(p.UploadAsync("auszug.sta", Statement));
        var kept = await KeptFileAsync(p);

        var again = await p.OkAsync(p.Post($"/api/imports/{kept}/replay"));

        Assert.NotEqual(first.GetProperty("id").GetGuid(), again.GetProperty("id").GetGuid());       // a dry run of its own, as an upload makes
        Assert.Equal(Counts(first), Counts(again));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from source_dumps where user_id = $1", None, p.Id));      // nothing was kept twice

        await ApplyAsync(p, again);
        var bookings = await KeysAsync(p);
        Assert.NotEmpty(bookings);
        var run = await app.Db.ScalarAsync<Guid>("select id from import_runs where user_id = $1 and state = 'applied'", None, p.Id);
        await p.OkAsync(p.Post($"/api/imports/{run}/rollback"));
        Assert.Empty(await KeysAsync(p));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from booking_origins where user_id = $1", None, p.Id));         // a booking that is gone leaves no row

        // the run that was rolled back leads to the same kept file, and applying what it makes gives the same bookings
        var third = await p.OkAsync(p.Post($"/api/imports/{run}/replay"));
        Assert.Equal(Counts(first), Counts(third));
        await ApplyAsync(p, third);
        Assert.Equal(bookings, await KeysAsync(p));
        var origins = await app.Db.QueryAsync("select distinct kind || ' ' || effect from booking_origins where user_id = $1", r => r.GetString(0), None, p.Id);
        Assert.Equal(["file created"], origins);
        var files = await app.Services.GetRequiredService<Finance.Sources.SourceStore>().FilesAsync(p.Id, None);
        Assert.Equal(("auszug.sta", 1), (files.Single().Name, files.Single().RunsApplied));
    }

    [Fact]
    public async Task The_import_page_lists_the_kept_files_with_a_button_to_read_them_again()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var dry = await p.OkAsync(p.UploadAsync("auszug.sta", Statement));
        await ApplyAsync(p, dry);

        var page = await (await p.SendRawAsync(Person.Request(HttpMethod.Get, "/settings/import", null, p.Cookie))).Content.ReadAsStringAsync();

        Assert.Contains("auszug.sta", page);
        Assert.Contains($"/settings/import/replay/{await KeptFileAsync(p)}", page);
    }

    // ---- Enable Banking

    [Fact]
    public async Task A_bank_read_keeps_its_pages_and_a_replay_with_the_bank_switched_off_brings_back_a_deleted_booking()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-3", "2026-11-20", -12.5m, "Kiosk Beispiel"), Tx("ER-2", "2026-11-19", -4m), Tx("ER-1", "2026-11-18", 2500m, "Arbeitgeber Beispiel AG"));
        app.Bank.Balances[Uid] = BalanceList("1000.00");
        await SyncAsync(app, link, "connect");
        Assert.Equal((2, 1), (
            (int)await app.Db.ScalarAsync<long>("select count(*) from source_dumps where user_id = $1 and kind = 'eb_transactions' and bank_account_id = $2", None, link.Person.Id, link.BankAccountId),
            (int)await app.Db.ScalarAsync<long>("select count(*) from source_dumps where user_id = $1 and kind = 'eb_balances' and bank_account_id = $2", None, link.Person.Id, link.BankAccountId)));
        var before = await BookingsAsync(app, link.AccountId);
        var gone = before.First(r => r.Key == "er:ER-2");
        await app.Db.ExecAsync("delete from bookings where id = $1", None, gone.Id);
        var asked = app.Bank.Calls.Length;
        var logged = app.Logs.Lines.Length;

        var replay = await app.Services.GetRequiredService<BankReplayService>().ReplayAsync(link.Person.Id, link.BankAccountId, None);

        Assert.True(replay.Ok, replay.Error?.Code);
        Assert.Equal(asked, app.Bank.Calls.Length);                                                      // no call to the bank
        Assert.Equal(1, Count(replay.Value, "new"));
        Assert.Equal(before.Select(r => r.Key), (await BookingsAsync(app, link.AccountId)).Select(r => r.Key));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_sync_runs where user_id = $1 and connection_id = $2 and trigger = 'replay'", None, link.Person.Id, link.ConnectionId));
        // the connection's own schedule is not touched by a replay
        Assert.Equal("active", await app.Db.ScalarAsync<string>("select state from bank_connections where id = $1", None, link.ConnectionId));
        // the brought-back booking says it was read again; the others were seen again
        var kinds = await app.Db.QueryAsync("select o.kind || ' ' || o.effect from booking_origins o join bookings b on b.id = o.booking_id where b.key = 'er:ER-2' and b.account_id = $1", r => r.GetString(0), None, link.AccountId);
        Assert.Equal(["replay created"], kinds);
        // no body of the bank is in any log line
        Assert.DoesNotContain(app.Logs.Lines, l => l.Contains("Kiosk Beispiel") || l.Contains("Arbeitgeber Beispiel") || l.Contains("Brötchen"));
        Assert.True(app.Logs.Lines.Length >= logged);
    }

    [Fact]
    public async Task A_bank_read_writes_an_origin_for_a_new_row_and_one_for_a_row_it_sees_again_and_the_page_shows_them()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-9", "2026-11-20", -12.5m, "Kiosk Beispiel"));
        await SyncAsync(app, link, "connect");
        var id = (await BookingsAsync(app, link.AccountId)).Single().Id;
        await SyncAsync(app, link, "manual");
        await link.Person.OkAsync(link.Person.Put($"/api/bookings/{id}", new { note = "Zeitung" }));

        var rows = await app.Db.QueryAsync("select kind, effect, sync_run_id is not null, source_id is not null, version, fields from booking_origins where booking_id = $1 order by at, effect",
            r => (r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3), r.GetString(4), r.IsDBNull(5) ? [] : r.GetFieldValue<string[]>(5)), None, id);

        Assert.Equal([("bank", "confirmed", true, true), ("bank", "created", true, true), ("manual", "edited", false, false)], rows.Select(r => (r.Item1, r.Item2, r.Item3, r.Item4)).Order());
        Assert.All(rows, r => Assert.NotNull(r.Item5));
        Assert.Equal(["is_ignored", "note"], rows.Single(r => r.Item2 == "edited").Item6.Order());                        // the names of the fields, never a value
        var page = await (await link.Person.SendRawAsync(Person.Request(HttpMethod.Get, "/bookings/" + id, null, link.Person.Cookie))).Content.ReadAsStringAsync();
        Assert.Contains("Herkunft", page);
        Assert.Contains("Bankabruf", page);
        Assert.Contains("bestätigt", page);
    }

    [Fact]
    public async Task The_origin_of_a_booking_shows_its_time_in_the_zone_of_the_person()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-8", "2026-11-20", -12.5m));
        await SyncAsync(app, link, "connect");
        var id = (await BookingsAsync(app, link.AccountId)).Single().Id;
        await app.Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'zone', '\"Europe/Berlin\"'::jsonb) on conflict (user_id, key) do update set value = excluded.value", None, link.Person.Id);
        await app.Db.ExecAsync("update booking_origins set at = '2026-07-01 06:17:00+00' where booking_id = $1", None, id);          // 08:17 in Berlin in summer

        var page = await (await link.Person.SendRawAsync(Person.Request(HttpMethod.Get, "/bookings/" + id, null, link.Person.Cookie))).Content.ReadAsStringAsync();

        Assert.Contains(">01.07.2026 08:17<", page);
        Assert.DoesNotContain(">01.07.2026 06:17<", page);
    }

    // ---- by hand and by file

    [Fact]
    public async Task A_booking_by_hand_and_its_edits_leave_origins_and_an_import_that_sees_it_again_confirms_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var first = await p.OkAsync(p.UploadAsync("auszug.sta", Statement));
        await ApplyAsync(p, first);
        var second = await p.OkAsync(p.UploadAsync("auszug.sta", Statement));
        await ApplyAsync(p, second);                                                                   // the same rows again: nothing new, every one confirmed
        var account = await p.AccountAsync("Hand");
        var id = await p.BookingAsync(account, "2026-10-05", -20m, "Markt Beispiel");
        await p.OkAsync(p.Put($"/api/bookings/{id}", new { note = "Wochenmarkt", isIgnored = true }));

        var summary = await app.Db.QueryAsync("select kind || ' ' || effect from booking_origins where user_id = $1 group by 1 order by 1", r => r.GetString(0), None, p.Id);

        Assert.Equal(["file confirmed", "file created", "manual created", "manual edited"], summary);
        Assert.Equal(["is_ignored", "note"], (await app.Db.ScalarAsync<string[]>("select fields from booking_origins where booking_id = $1 and effect = 'edited'", None, id))!.Order());
    }

    // ---- FinTS

    [Fact]
    public async Task A_FinTS_read_keeps_the_statements_and_a_replay_needs_no_bank_and_no_TAN()
    {
        FinanceApp.SkipIfMissing();
        app.FinTs.Reset();
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.fints_product_id", new { value = "TEST-PRODUCT-ID" })).Status);
        var person = await PersonAsync();
        var today = DateOnly.FromDateTime(DateTime.Now);
        app.FinTs.Pages.Add((FakeFinTsBank.Mt940((today.AddDays(-3), -12.34m, FakeFinTsBank.Field86("Beispiel-Baeckerei", "Brot")), (today.AddDays(-5), 2000m, FakeFinTsBank.Field86("Beispiel GmbH", "Gehalt"))), null));
        var connected = await person.OkAsync(person.Post("/api/bank/fints/connect", new { login = FakeFinTsBank.Login, pin = FakeFinTsBank.FirstPin }));
        var id = connected.GetProperty("id").GetGuid();
        var accounts = connected.GetProperty("connection").GetProperty("accounts").EnumerateArray().ToArray();
        var chosen = await person.OkAsync(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = accounts.Select(a => new { bankAccountId = a.GetProperty("id").GetGuid(), choice = "new" }) }));
        var cash = chosen.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("displayName").GetString() == "Girokonto Beispiel").GetProperty("accountId").GetGuid();
        await person.OkAsync(person.Post($"/api/bank/connections/{id}/sync"));
        var bankAccount = await app.Db.ScalarAsync<Guid>("select id from bank_accounts where account_id = $1", None, cash);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from source_dumps where user_id = $1 and kind = 'fints_statement' and bank_account_id = $2", None, person.Id, bankAccount));
        var before = await BookingsAsync(app, cash);
        Assert.Equal(2, before.Count);
        await app.Db.ExecAsync("delete from bookings where id = $1", None, before[0].Id);
        var asked = app.FinTs.Requests.Count;
        app.FinTs.Pages.Clear();
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.fints_product_id", new { value = "" })).Status);        // FinTS is off: the bank could not be asked

        var replay = await app.Services.GetRequiredService<BankReplayService>().ReplayAsync(person.Id, bankAccount, None);

        Assert.True(replay.Ok, replay.Error?.Code);
        Assert.Equal(asked, app.FinTs.Requests.Count);
        Assert.Equal(before.Select(r => r.Key), (await BookingsAsync(app, cash)).Select(r => r.Key));
        Assert.DoesNotContain(app.Logs.Lines, l => l.Contains("Beispiel-Baeckerei") || l.Contains("Beispiel GmbH"));
    }

    [Fact]
    public async Task Deleting_a_connection_keeps_its_answers_and_deleting_the_person_removes_them()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-5", "2026-11-20", -3m));
        await SyncAsync(app, link, "connect");
        var kept = await app.Db.ScalarAsync<long>("select count(*) from source_dumps where user_id = $1", None, link.Person.Id);
        Assert.True(kept > 0);

        await app.Db.ExecAsync("delete from bank_connections where id = $1", None, link.ConnectionId);
        Assert.Equal(kept, await app.Db.ScalarAsync<long>("select count(*) from source_dumps where user_id = $1", None, link.Person.Id));

        await app.Db.ExecAsync("delete from users where id = $1", None, link.Person.Id);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from source_dumps where user_id = $1", None, link.Person.Id));
    }
}
