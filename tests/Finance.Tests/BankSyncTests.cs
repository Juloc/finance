using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Banks;
using Finance.Banks.EnableBanking;
using Finance.Bookings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>
/// The sync (ARCHITECTURE 6.5 to 6.8) on a real PostgreSQL against the fake provider: the first read, a second read that changes nothing, the fields the
/// bank owns and those a person owns, pending rows resolved, paired and remembered, a key that is upgraded in place, the window, the page fuse, a bank
/// that rests, a consent that ends, a provider that fails and recovers, the person's switch, and a renewal that keeps the accounts.
/// </summary>
public class BankSyncTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<string> SnapshotAsync(FinanceApp app, Guid accountId) =>
        string.Join("\n", await app.Db.QueryAsync("select row_to_json(b)::text from bookings b where account_id = $1 order by key", r => r.GetString(0), None, accountId))
        + "\n" + string.Join("\n", await app.Db.QueryAsync("select row_to_json(x)::text from balances x where account_id = $1 order by id", r => r.GetString(0), None, accountId));

    private static Task<List<string>> StatesAsync(FinanceApp app, Guid accountId) =>
        app.Db.QueryAsync("select key || ' ' || status from bookings where account_id = $1 order by key", r => r.GetString(0), None, accountId);

    // ---- the first read and the second

    [Fact]
    public async Task The_first_read_stores_every_row_with_its_key_marks_the_pending_one_and_writes_the_balances()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-3", "2026-11-20", -12.5m, "Kiosk Beispiel"), Tx("ER-2", "2026-11-19", -4m), Tx(null, "2026-11-18", 2500m, "Arbeitgeber Beispiel AG"), Tx("ER-P", "2026-11-21", -45.10m, "Tankstelle Muster", "PDNG"));
        app.Bank.Balances[Uid] = BalanceList("1000.00", "954.90");

        var summary = await SyncAsync(app, link, "connect");

        Assert.Equal("success", summary.Result);
        Assert.Equal((4, 2), (Count(summary, "new"), Count(summary, "pages")));            // two rows to a page: the continuation key is followed
        var rows = await BookingsAsync(app, link.AccountId);
        Assert.Equal(["er:ER-2", "er:ER-3", "er:ER-P"], rows.Where(r => r.Key.StartsWith("er:")).Select(r => r.Key));
        Assert.Single(rows, r => r.Key.StartsWith("fp:") && r.Key.EndsWith("#1") && r.Amount == 2500m);           // a bank without a reference: the key of its meaning
        Assert.Equal(-45.10m, rows.Single(r => r.Status == "pending").Amount);
        var listed = await link.Person.OkAsync(link.Person.Get($"/api/bookings?accountId={link.AccountId}"));
        Assert.Equal(1, listed.GetProperty("items").EnumerateArray().Count(b => b.GetProperty("status").GetString() == "pending"));      // "vorgemerkt" comes out marked

        var balances = await app.Db.QueryAsync("select type, amount, source from balances where account_id = $1 order by type", r => (r.GetString(0), r.GetDecimal(1), r.GetString(2)), None, link.AccountId);
        Assert.Equal([("CLBD", 1000.00m, "enable_banking"), ("ITAV", 954.90m, "enable_banking")], balances);       // ISO types, as the bank sent them
        // the first read asks for the whole history, with no dates; the newest booked day (not the pending one) is where the next window starts
        var asked = app.Bank.Calls.Where(IsTransactions).First();
        Assert.Contains("strategy=longest", asked.Path);
        Assert.DoesNotContain("date_from", asked.Path);
        var account = (await app.Db.QueryAsync("select latest_booking_day, last_complete_at is not null from bank_accounts where id = $1", r => (r.GetFieldValue<DateOnly>(0), r.GetBoolean(1)), None, link.BankAccountId)).Single();
        Assert.Equal((new DateOnly(2026, 11, 20), true), account);
        var connection = (await app.Db.QueryAsync("select state, failures, next_run_at - last_attempt_at, last_ok_at is not null from bank_connections where id = $1", r => (r.GetString(0), r.GetInt32(1), r.GetFieldValue<TimeSpan>(2), r.GetBoolean(3)), None, link.ConnectionId)).Single();
        Assert.Equal(("active", 0, true), (connection.Item1, connection.Item2, connection.Item4));
        Assert.InRange(connection.Item3, TimeSpan.FromMinutes(359), TimeSpan.FromMinutes(361));
        var run = (await app.Db.QueryAsync("select trigger, result, counts->>'new' from bank_sync_runs where connection_id = $1", r => (r.GetString(0), r.GetString(1), r.GetString(2)), None, link.ConnectionId)).Single();
        Assert.Equal(("connect", "success", "4"), run);
        // no session, no amount and no name of a booking in any log line
        Assert.DoesNotContain(app.Logs.Lines, l => l.Contains(FakeBank.SessionId) || l.Contains("45.1") || l.Contains("Tankstelle"));
        // and one line per call (the path with placeholders, status, milliseconds) and one per account read (counts only)
        Assert.Contains(app.Logs.Lines, l => l.Contains("GET /accounts/{uid}/balances -> 200 in ") && l.Contains(" ms"));
        Assert.Contains(app.Logs.Lines, l => l.Contains("GET /sessions/{id} -> 200"));
        Assert.Contains(app.Logs.Lines, l => l.Contains("an account read got 4 rows: 4 new, 0 known") && l.Contains("2 pages") && l.Contains(", complete"));
        Assert.DoesNotContain(app.Logs.Lines, l => l.Contains(Uid) || l.Contains("Arbeitgeber") || l.Contains("Kiosk") || l.Contains("2500") || l.Contains("12.5"));
    }

    [Fact]
    public async Task A_second_read_of_the_same_data_changes_nothing_and_asks_only_for_the_window()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m), Tx(null, "2026-11-19", -4m), Tx(null, "2026-11-19", -4m), Tx("ER-P", "2026-11-21", -9m, "Kino Beispiel", "PDNG"));
        app.Bank.Balances[Uid] = BalanceList("1000.00", "991.00");
        await SyncAsync(app, link);
        var before = await SnapshotAsync(app, link.AccountId);
        var asked = app.Bank.Calls.Length;

        var second = await SyncAsync(app, link);

        Assert.Equal("success", second.Result);
        Assert.Equal((0, 0, 0, 0, 4, 0), (Count(second, "new"), Count(second, "updated"), Count(second, "upgraded"), Count(second, "resolved"), Count(second, "same"), Count(second, "balances")));
        Assert.Equal(before, await SnapshotAsync(app, link.AccountId));                      // not a row written, not even updated_at or the sealed raw row; no balance appended
        var window = app.Bank.Calls.Skip(asked).Where(IsTransactions).Last().Path;
        Assert.Contains("strategy=default", window);
        Assert.Contains("date_from=2026-11-13", window);                                      // the newest booked day minus the 7 days of overlap
        Assert.Contains($"date_to={DateOnly.FromDateTime(DateTime.Now):yyyy-MM-dd}", window);
        // two identical rows of a day without a reference are two bookings, and stay two
        Assert.Equal(2, (await StatesAsync(app, link.AccountId)).Count(s => s.StartsWith("fp:")));
    }

    [Fact]
    public async Task A_changed_balance_is_appended_and_a_day_end_never_counts_a_pending_row()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        var today = DateOnly.FromDateTime(DateTime.Now);
        Rows(app, Tx("ER-1", today.AddDays(-1).ToString("yyyy-MM-dd"), -10m), Tx("ER-P", today.ToString("yyyy-MM-dd"), -5m, "Kino Beispiel", "PDNG"));
        app.Bank.Balances[Uid] = BalanceList("100.00");
        await SyncAsync(app, link);

        // the pending row has not moved the money yet: the end of the day before yesterday is the figure without yesterday's booking only
        var ends = await link.Person.OkAsync(link.Person.Get($"/api/balances/day-ends?accountId={link.AccountId}&days={today.AddDays(-2):yyyy-MM-dd}"));
        Assert.Equal(110m, decimal.Parse(ends.GetProperty("days")[0].GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture));

        app.Bank.Balances[Uid] = BalanceList("95.00");
        Assert.Equal(1, Count(await SyncAsync(app, link), "balances"));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from balances where account_id = $1 and type = 'CLBD'", None, link.AccountId));
    }

    // ---- what the bank owns and what the person owns

    [Fact]
    public async Task A_booking_the_bank_changes_is_updated_in_place_and_nothing_a_person_set_is_touched()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m, "Kiosk Beispiel", purpose: "Zeitung"), Tx("ER-2", "2026-11-19", -4m, "Bäckerei Beispiel", "PDNG"));
        await SyncAsync(app, link);
        var id = (await BookingsAsync(app, link.AccountId)).Single(b => b.Key == "er:ER-1").Id;
        var transfer = Guid.NewGuid();
        await link.Person.OkAsync(link.Person.Put($"/api/bookings/{id}", new { note = "für die Steuer", isIgnored = true }));
        await app.Db.ExecAsync("update bookings set transfer_id = $2, is_transfer = true, transfer_source = 'manual' where id = $1", None, id, transfer);

        Rows(app, Tx("ER-1", "2026-11-20", -13.5m, "Kiosk Beispiel GmbH", purpose: "Zeitung und Heft"), Tx("ER-2", "2026-11-20", -4m, "Bäckerei Beispiel"));
        var summary = await SyncAsync(app, link);

        Assert.Equal((2, 0), (Count(summary, "updated"), Count(summary, "new")));
        var row = (await app.Db.QueryAsync("select amount, counterparty, purpose, note, is_ignored, transfer_id, id from bookings where key = 'er:ER-1' and account_id = $1",
            r => (r.GetDecimal(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), r.GetGuid(5), r.GetGuid(6)), None, link.AccountId)).Single();
        Assert.Equal((-13.5m, "Kiosk Beispiel GmbH", "Zeitung und Heft", "für die Steuer", true, transfer, id), row);      // the bank's fields follow it, the person's do not
        Assert.Equal(["er:ER-1 booked", "er:ER-2 booked"], await StatesAsync(app, link.AccountId));                     // pending becomes booked in place, on the same key
        Assert.Equal(id, (await BookingsAsync(app, link.AccountId)).Single(b => b.Key == "er:ER-1").Id);
    }

    [Fact]
    public async Task A_booking_a_person_split_keeps_its_amount_and_its_lines()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -10m));
        await SyncAsync(app, link);
        var id = (await BookingsAsync(app, link.AccountId)).Single().Id;
        await app.Db.ExecAsync("insert into booking_lines (id, user_id, booking_id, amount, note) values (gen_random_uuid(), $1, $2, -6, 'a'), (gen_random_uuid(), $1, $2, -4, 'b')", None, link.Person.Id, id);

        Rows(app, Tx("ER-1", "2026-11-20", -12m, purpose: "Zeitung und Heft"));
        var summary = await SyncAsync(app, link);
        var after = await SyncAsync(app, link);

        Assert.Equal((1, 1, "success"), (Count(summary, "held_back"), Count(summary, "updated"), summary.Result));       // the rest of the row follows the bank; the amount is counted, not written
        Assert.Equal((0, 1), (Count(after, "updated"), Count(after, "held_back")));                                   // and the next sync does not write the same nothing again
        Assert.Equal(-10m, (await BookingsAsync(app, link.AccountId)).Single().Amount);
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from booking_lines where booking_id = $1", None, id));
    }

    [Fact]
    public async Task Every_column_of_a_booking_belongs_to_the_bank_the_person_or_nobody_and_the_update_names_no_owner_field()
    {
        FinanceApp.SkipIfMissing();
        var columns = await app.Db.QueryAsync("select column_name from information_schema.columns where table_schema = current_schema() and table_name = 'bookings'", r => r.GetString(0), None);

        var unclassified = columns.Except(BankSyncStore.WrittenColumns).Except(BookingStore.OwnerColumns).Except(BankSyncStore.FixedColumns).Order().ToArray();
        // a column added later (a category, a collection, a contract link) is the person's until a test says otherwise: it must be put into one of the lists
        Assert.True(unclassified.Length == 0, "a column of bookings that the sync does not know whose it is: " + string.Join(", ", unclassified));
        foreach (var owner in BookingStore.OwnerColumns)
            Assert.DoesNotMatch($@"\b{owner}\b", BankSyncStore.UpdateSql);
        Assert.Empty(BankSyncStore.WrittenColumns.Intersect(BookingStore.OwnerColumns));
    }

    // ---- pending

    [Fact]
    public async Task A_pending_row_the_bank_no_longer_reports_goes_after_a_complete_read_and_its_id_is_remembered_as_gone()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m), Tx("ER-P", "2026-11-21", -9m, "Kino Beispiel", "PDNG"));
        await SyncAsync(app, link);
        var pending = (await BookingsAsync(app, link.AccountId)).Single(b => b.Status == "pending");

        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        var summary = await SyncAsync(app, link);

        Assert.Equal(1, Count(summary, "resolved"));
        Assert.Equal(["er:ER-1 booked"], await StatesAsync(app, link.AccountId));
        var resolved = await app.Services.GetRequiredService<BookingStore>().ResolveAsync(link.Person.Id, pending.Id);
        Assert.IsType<BookingResolution.Gone>(resolved);                                                          // never an empty 404 for an id that once was
        Assert.IsType<BookingResolution.NeverExisted>(await app.Services.GetRequiredService<BookingStore>().ResolveAsync(link.Person.Id, Guid.NewGuid()));
        Assert.Equal("er:ER-P", await app.Db.ScalarAsync<string>("select old_key from booking_successors where old_id = $1", None, pending.Id));
    }

    [Fact]
    public async Task A_pending_row_a_person_worked_on_stays_marked_comes_back_clean_and_may_be_deleted_by_the_person()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-P", "2026-11-21", -9m, "Kino Beispiel", "PDNG"), Tx("ER-Q", "2026-11-21", -3m, "Imbiss Beispiel", "PDNG"));
        await SyncAsync(app, link);
        var rows = await BookingsAsync(app, link.AccountId);
        var (noted, plain) = (rows.Single(r => r.Key == "er:ER-P").Id, rows.Single(r => r.Key == "er:ER-Q").Id);
        await link.Person.OkAsync(link.Person.Put($"/api/bookings/{noted}", new { note = "Kinoabend", isIgnored = false }));
        Assert.Equal(HttpStatusCode.Conflict, (await link.Person.Delete($"/api/bookings/{noted}")).Status);      // still reported: not deletable

        Rows(app);
        var gone = await SyncAsync(app, link);
        Assert.Equal((1, 1), (Count(gone, "resolved"), Count(gone, "ended")));
        var mark = await app.Db.ScalarAsync<DateTime?>("select ended_at from bookings where id = $1", None, noted);
        Assert.NotNull(mark);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where id = $1", None, plain));
        var listed = await link.Person.OkAsync(link.Person.Get($"/api/bookings?accountId={link.AccountId}"));
        Assert.NotNull(listed.GetProperty("items")[0].GetProperty("endedAt").GetString());                         // "Bank meldet nicht mehr" can be shown

        var again = await SyncAsync(app, link);
        Assert.Equal((0, 0), (Count(again, "ended"), Count(again, "resolved")));
        Assert.Equal(mark, await app.Db.ScalarAsync<DateTime?>("select ended_at from bookings where id = $1", None, noted));      // marked once, not again

        Rows(app, Tx("ER-P", "2026-11-21", -9m, "Kino Beispiel", "PDNG"));
        await SyncAsync(app, link);
        Assert.Null(await app.Db.ScalarAsync<DateTime?>("select ended_at from bookings where id = $1", None, noted));              // it came back: the mark is cleared

        Rows(app);
        await SyncAsync(app, link);
        Assert.Equal(HttpStatusCode.NoContent, (await link.Person.Delete($"/api/bookings/{noted}")).Status);   // such a row, and only such a row, of a bank account
        Assert.IsType<BookingResolution.Gone>(await app.Services.GetRequiredService<BookingStore>().ResolveAsync(link.Person.Id, noted));
    }

    [Fact]
    public async Task An_incomplete_read_resolves_nothing()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        app.Bank.PageSize = 1;
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m), Tx("ER-P", "2026-11-21", -9m, "Kino Beispiel", "PDNG"));
        await SyncAsync(app, link);

        // the bank drops the pending row, but the read ends in the middle: the row may only not have been reached
        Rows(app, Tx("ER-2", "2026-11-25", -1m), Tx("ER-1", "2026-11-20", -12.5m));
        app.Bank.Override = call => IsTransactions(call) && call.Path.Contains("continuation_key=1") ? Reply(HttpStatusCode.BadRequest, "BAD_REQUEST") : null;
        var partial = await SyncAsync(app, link);

        Assert.Equal(("partial", "bank.request_rejected"), (partial.Result, partial.ErrorCode));
        Assert.Equal(0, Count(partial, "resolved"));
        Assert.Contains("er:ER-P pending", await StatesAsync(app, link.AccountId));
        Assert.Equal(new DateOnly(2026, 11, 20), await app.Db.ScalarAsync<DateOnly>("select latest_booking_day from bank_accounts where id = $1", None, link.BankAccountId));     // the newer row of the cut-off read did not move the window
        var connection = (await app.Db.QueryAsync("select failures, state, error_code from bank_connections where id = $1", r => (r.GetInt32(0), r.GetString(1), r.GetString(2)), None, link.ConnectionId)).Single();
        Assert.Equal((1, "active", "bank.request_rejected"), connection);            // a partial run counts as a failure of the back-off, and loses nothing that was written
    }

    [Fact]
    public async Task The_page_fuse_makes_the_read_partial_moves_no_window_and_resolves_nothing()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        app.Bank.PageSize = 1;
        Rows(app, Tx("ER-P", "2026-11-21", -9m, "Kino Beispiel", "PDNG"));
        await SyncAsync(app, link);
        Rows(app, [.. Enumerable.Range(0, BankSyncService.MaxPages + 5).Select(i => Tx($"ER-{i}", "2026-11-20", -(i + 1) / 100m))]);

        var summary = await SyncAsync(app, link);

        Assert.Equal(("partial", BankSyncService.MaxPages), (summary.Result, Count(summary, "pages")));
        Assert.Contains("history_page_limit", summary.Counts.GetProperty("flags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(0, Count(summary, "resolved"));
        Assert.Contains("er:ER-P pending", await StatesAsync(app, link.AccountId));
        Assert.Equal(BankSyncService.MaxPages, Count(summary, "new"));                                      // what was read stays written
        Assert.Null(await app.Db.ScalarAsync<DateOnly?>("select latest_booking_day from bank_accounts where id = $1", None, link.BankAccountId));
    }

    [Fact]
    public async Task A_cancelled_payment_is_no_fault_but_a_row_that_cannot_be_read_leaves_the_read_incomplete()
    {
        FinanceApp.SkipIfMissing();
        var recent = DateOnly.FromDateTime(DateTime.Now).AddDays(-2).ToString("yyyy-MM-dd");     // a row that is long gone is let go of even then (PendingStaysTests)
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-P", recent, -9m, "Kino Beispiel", "PDNG"));
        await SyncAsync(app, link);

        Rows(app, Tx("ER-C", "2026-11-20", -3m, status: "CNCL"));
        var cancelled = await SyncAsync(app, link);
        Assert.Equal(("success", 1, 1), (cancelled.Result, Count(cancelled, "resolved"), cancelled.Counts.GetProperty("refused").GetProperty(Finance.Banks.EnableBanking.EbRows.StatusRefused).GetInt32()));

        Rows(app, Tx("ER-Q", recent, -9m, "Kino Beispiel", "PDNG"));         // another key: the first is remembered as one the bank dropped
        await SyncAsync(app, link);
        var unreadable = Tx("ER-X", "2026-11-20", -3m);
        unreadable["transaction_amount"]!["amount"] = "viel";
        Rows(app, unreadable);
        var broken = await SyncAsync(app, link);

        Assert.Equal(("partial", 0), (broken.Result, Count(broken, "resolved")));                       // its key is not among those seen, so nothing may be called gone
        Assert.Contains("er:ER-Q pending", await StatesAsync(app, link.AccountId));
        Assert.Contains("rows_unreadable", broken.Counts.GetProperty("flags").EnumerateArray().Select(f => f.GetString()));
    }

    [Fact]
    public async Task A_booking_that_replaces_a_pending_row_the_bank_keeps_reporting_pairs_with_it_and_the_key_stays_skipped_for_90_days()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-P", "2026-11-20", -45.10m, "Tankstelle Muster", "PDNG"));
        await SyncAsync(app, link);
        var pending = (await BookingsAsync(app, link.AccountId)).Single().Id;

        // the bank booked it under another reference and still reports the pending row
        Rows(app, Tx("ER-P", "2026-11-20", -45.10m, "Tankstelle Muster", "PDNG"), Tx("ER-B", "2026-11-21", -45.10m, "Tankstelle Muster"));
        var paired = await SyncAsync(app, link);

        Assert.Equal(1, Count(paired, "superseded"));
        Assert.Equal(["er:ER-B booked"], await StatesAsync(app, link.AccountId));
        var booked = (await BookingsAsync(app, link.AccountId)).Single().Id;
        Assert.Equal(new BookingResolution.ReplacedBy(booked), await app.Services.GetRequiredService<BookingStore>().ResolveAsync(link.Person.Id, pending));      // the old id points at the new one

        // the next read hands the pending row over again: it is skipped, not made again
        var skipped = await SyncAsync(app, link);
        Assert.Equal((1, 0), (Count(skipped, "skipped"), Count(skipped, "new")));
        Assert.Equal(["er:ER-B booked"], await StatesAsync(app, link.AccountId));

        // after 90 days a bank does not repeat a pending entry: a row of that key is read as new
        var later = new StepTime(DateTimeOffset.UtcNow.AddDays(91));
        var afterwards = await SyncAsync(app, link, "manual", later);
        Assert.Equal((0, 1), (Count(afterwards, "skipped"), Count(afterwards, "new")));
    }

    [Fact]
    public async Task A_pending_row_a_person_worked_on_is_ended_by_the_booking_not_deleted()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-P", "2026-11-20", -45.10m, "Tankstelle Muster", "PDNG"));
        await SyncAsync(app, link);
        var pending = (await BookingsAsync(app, link.AccountId)).Single().Id;
        await link.Person.OkAsync(link.Person.Put($"/api/bookings/{pending}", new { note = "Dienstreise", isIgnored = false }));

        Rows(app, Tx("ER-P", "2026-11-20", -45.10m, "Tankstelle Muster", "PDNG"), Tx("ER-B", "2026-11-21", -45.10m, "Tankstelle Muster"));
        var paired = await SyncAsync(app, link);
        var again = await SyncAsync(app, link);

        Assert.Equal((0, 1, 0), (Count(paired, "superseded"), Count(paired, "ended"), Count(again, "ended")));
        var row = (await app.Db.QueryAsync("select ended_at is not null, ended_by_id, note from bookings where id = $1", r => (r.GetBoolean(0), r.GetGuid(1), r.GetString(2)), None, pending)).Single();
        Assert.Equal((true, (await BookingsAsync(app, link.AccountId)).Single(b => b.Key == "er:ER-B").Id, "Dienstreise"), row);
    }

    // ---- keys

    [Fact]
    public async Task A_reference_that_appears_later_re_keys_the_row_in_place_and_a_second_copy_is_merged_away()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx(null, "2026-11-20", -12.5m), Tx(null, "2026-11-19", -4m));
        await SyncAsync(app, link);
        var before = await BookingsAsync(app, link.AccountId);

        Rows(app, Tx("ER-1", "2026-11-20", -12.5m), Tx("ER-2", "2026-11-19", -4m));
        var upgraded = await SyncAsync(app, link);

        Assert.Equal((2, 0, 0), (Count(upgraded, "upgraded"), Count(upgraded, "new"), Count(upgraded, "resolved")));
        var after = await BookingsAsync(app, link.AccountId);
        Assert.Equal(["er:ER-1", "er:ER-2"], after.Select(r => r.Key));
        Assert.Equal(before.Select(r => r.Id).Order(), after.Select(r => r.Id).Order());                      // the ids stayed: nothing replaced anything
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from booking_successors where user_id = $1", None, link.Person.Id));

        // the same payment stored under both keys (the old one made by an earlier read): the copy nobody touched goes, a touched one is ended
        foreach (var (day, amount) in new[] { ("2026-11-20", -12.5m), ("2026-11-19", -4m) })
            await app.Db.ExecAsync("insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, first_seen_at, updated_at) values ($1, $2, $3, $4, 'booked', $5, $6, 'EUR', 'Bäckerei Beispiel', 'BÄCKEREI BEISPIEL', now(), now())",
                None, Guid.NewGuid(), link.Person.Id, link.AccountId, FpKey(link.AccountId, day, amount), DateOnly.Parse(day), amount);
        var touched = await app.Db.ScalarAsync<Guid>("select id from bookings where key = $1 and account_id = $2", None, FpKey(link.AccountId, "2026-11-19", -4m), link.AccountId);
        await app.Db.ExecAsync("update bookings set note = 'meins' where id = $1", None, touched);

        var merged = await SyncAsync(app, link);

        Assert.Equal(2, Count(merged, "merged"));
        Assert.Equal(["er:ER-1", "er:ER-2", FpKey(link.AccountId, "2026-11-19", -4m)], (await BookingsAsync(app, link.AccountId)).Select(r => r.Key).Order(StringComparer.Ordinal));
        Assert.Equal(after.Single(a => a.Key == "er:ER-2").Id, await app.Db.ScalarAsync<Guid>("select ended_by_id from bookings where id = $1", None, touched));
        var again = await SyncAsync(app, link);
        Assert.Equal((0, 0), (Count(again, "merged"), Count(again, "updated")));                              // a kept copy is not written every sync
    }

    private static string FpKey(Guid account, string day, decimal amount) =>
        BankIngest.Keys(account, [new(new("s", null, DateOnly.Parse(day), null, Money.Of(amount, "EUR").Value, "Bäckerei Beispiel", "", "booked", null, null, []), null, null, null)], new())[0].Key;

    // ---- a bank that rests, a consent that ends, a provider that fails

    [Fact]
    public async Task A_rate_limit_rests_the_connection_is_no_fault_and_a_refresh_by_hand_is_refused_until_it_is_over()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        app.Bank.Override = call => IsTransactions(call) ? Reply(HttpStatusCode.TooManyRequests, "ASPSP_RATE_LIMIT_EXCEEDED", "7200") : null;

        var (status, body) = await link.Person.Post($"/api/bank/connections/{link.ConnectionId}/sync");
        Assert.Equal((HttpStatusCode.OK, "failed", "bank.rate_limited"), (status, body.GetProperty("result").GetString(), body.GetProperty("errorCode").GetString()));
        var connection = (await app.Db.QueryAsync("select failures, state, rest_until - last_attempt_at, next_run_at = rest_until from bank_connections where id = $1",
            r => (r.GetInt32(0), r.GetString(1), r.GetFieldValue<TimeSpan>(2), r.GetBoolean(3)), None, link.ConnectionId)).Single();
        Assert.Equal((0, "active", true), (connection.Item1, connection.Item2, connection.Item4));              // not a fault: failures stay
        Assert.InRange(connection.Item3, TimeSpan.FromMinutes(359), TimeSpan.FromMinutes(361));               // the setting (6 h) is longer than the 2 h the bank asked for

        var asked = app.Bank.Calls.Length;
        var refused = await link.Person.Post($"/api/bank/connections/{link.ConnectionId}/sync");
        Assert.Equal((HttpStatusCode.TooManyRequests, "bank.resting"), (refused.Status, refused.Body.GetProperty("error").GetString()));
        Assert.Equal(asked, app.Bank.Calls.Length);                                                            // nothing was asked of a bank that rests
        Assert.DoesNotContain(await app.Services.GetRequiredService<BankSyncStore>().DueAsync(DateTimeOffset.UtcNow.AddHours(5), 20, None), d => d.Id == link.ConnectionId);

        // after the rest the runner reads it again; and "Jetzt aktualisieren" bypasses the cadence the success sets
        app.Bank.Override = null;
        var later = new StepTime(DateTimeOffset.UtcNow.AddHours(7));
        var service = Service(app, later, out var store);
        Assert.Contains(await store.DueAsync(later.GetUtcNow(), 20, None), d => d.Id == link.ConnectionId);
        Assert.Equal("success", (await service.SyncAsync(link.Person.Id, link.ConnectionId, "auto", null, null, None)).Value.Result);
        Assert.Null(await app.Db.ScalarAsync<DateTime?>("select rest_until from bank_connections where id = $1", None, link.ConnectionId));
        Assert.DoesNotContain(await store.DueAsync(later.GetUtcNow(), 20, None), d => d.Id == link.ConnectionId);
        Assert.Equal("success", (await link.Person.OkAsync(link.Person.Post($"/api/bank/connections/{link.ConnectionId}/sync"))).GetProperty("result").GetString());
    }

    [Fact]
    public async Task A_consent_that_ended_at_the_bank_stops_every_read_and_one_that_ran_out_ends_without_a_call()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        app.Bank.SessionStatus = "EXPIRED";

        var ended = await SyncAsync(app, link);
        Assert.Equal(("failed", "bank.consent_ended"), (ended.Result, ended.ErrorCode));
        var connection = (await app.Db.QueryAsync("select state, next_run_at is null from bank_connections where id = $1", r => (r.GetString(0), r.GetBoolean(1)), None, link.ConnectionId)).Single();
        Assert.Equal(("consent_ended", true), connection);
        var asked = app.Bank.Calls.Length;
        var refused = await link.Person.Post($"/api/bank/connections/{link.ConnectionId}/sync");
        Assert.Equal((HttpStatusCode.Conflict, "bank.consent_ended"), (refused.Status, refused.Body.GetProperty("error").GetString()));       // said first, before anything is asked
        Assert.Equal(asked, app.Bank.Calls.Length);
        Assert.Empty(await BookingsAsync(app, link.AccountId));

        // a consent whose date has passed ends without a call at all
        var second = await LinkedAsync(app);
        await app.Db.ExecAsync("update bank_connections set valid_until = now() - interval '1 day' where id = $1", None, second.ConnectionId);
        var calls = app.Bank.Calls.Length;
        var result = await Service(app, TimeProvider.System, out var store).SyncAsync(second.Person.Id, second.ConnectionId, "auto", null, null, None);
        Assert.Equal("bank.consent_ended", result.Error!.Code);
        Assert.Equal(calls, app.Bank.Calls.Length);
        Assert.Equal("consent_ended", await app.Db.ScalarAsync<string>("select state from bank_connections where id = $1", None, second.ConnectionId));
        await app.Db.ExecAsync("update bank_connections set state = 'active', valid_until = now() - interval '1 second', next_run_at = now() where id = $1", None, second.ConnectionId);
        await store.EndExpiredConsentsAsync(DateTimeOffset.UtcNow, None);                                      // the runner's own sweep
        Assert.Equal("consent_ended", await app.Db.ScalarAsync<string>("select state from bank_connections where id = $1", None, second.ConnectionId));
    }

    [Fact]
    public async Task A_provider_that_fails_once_recovers_through_the_retry_and_one_that_keeps_failing_backs_off()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        var failures = 1;
        app.Bank.Override = call => IsTransactions(call) && failures-- > 0 ? Reply(HttpStatusCode.ServiceUnavailable, "UPSTREAM", "0") : null;

        var recovered = await SyncAsync(app, link);

        Assert.Equal(("success", 1), (recovered.Result, Count(recovered, "new")));
        Assert.Equal(2, app.Bank.Calls.Count(IsTransactions));                                                 // the 503 and the retry

        app.Bank.Override = call => IsTransactions(call) ? Reply(HttpStatusCode.ServiceUnavailable, "UPSTREAM", "0") : null;
        var states = new List<(int, string)>();
        for (var i = 0; i < 3; i++)
        {
            var failed = await SyncAsync(app, link);
            Assert.Equal(("partial", "bank.provider_unavailable"), (failed.Result, failed.ErrorCode));
            states.Add((await app.Db.ScalarAsync<int>("select failures from bank_connections where id = $1", None, link.ConnectionId), await app.Db.ScalarAsync<string>("select state from bank_connections where id = $1", None, link.ConnectionId) ?? ""));
        }
        Assert.Equal([(1, "active"), (2, "active"), (3, "failing")], states);                                  // from the third in a row the state says so
        var wait = await app.Db.ScalarAsync<TimeSpan>("select next_run_at - last_attempt_at from bank_connections where id = $1", None, link.ConnectionId);
        Assert.InRange(wait, TimeSpan.FromHours(23), TimeSpan.FromHours(25));                                  // 6 h, 12 h, 24 h
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_sync_runs where connection_id = $1 and result = 'success'", None, link.ConnectionId));
    }

    [Fact]
    public async Task A_refusal_of_the_application_needs_a_person_and_is_audited_by_its_class_once_and_never_with_an_amount()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        app.Bank.Override = call => IsTransactions(call) ? Reply(HttpStatusCode.Unauthorized, "UNAUTHORIZED") : null;

        var first = await SyncAsync(app, link);
        await SyncAsync(app, link);

        Assert.Equal(("failed", "bank.app_auth_failed"), (first.Result, first.ErrorCode));
        var connection = (await app.Db.QueryAsync("select state, next_run_at is null from bank_connections where id = $1", r => (r.GetString(0), r.GetBoolean(1)), None, link.ConnectionId)).Single();
        Assert.Equal(("failing", true), connection);                                                             // nothing is due: somebody has to look
        var audit = await app.Db.QueryAsync("select detail::text from app_audit where user_id = $1 and action = 'bank.sync_failed'", r => r.GetString(0), None, link.Person.Id);
        Assert.Single(audit);                                                                                    // the first of a streak, not every read
        Assert.Contains("application", audit[0]);
        Assert.DoesNotContain("12", audit[0]);
        // the runs say it too, with the bank's code cut to its letters
        var runs = await link.Person.OkAsync(link.Person.Get($"/api/bank/connections/{link.ConnectionId}/runs"));
        Assert.Equal("failed", runs.GetProperty("items")[0].GetProperty("result").GetString());
    }

    [Fact]
    public async Task A_person_who_switches_the_unattended_reads_off_is_not_read_by_the_runner_but_by_hand()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        var store = app.Services.GetRequiredService<BankSyncStore>();
        Assert.Contains(await store.DueAsync(DateTimeOffset.UtcNow.AddMinutes(1), 20, None), d => d.Id == link.ConnectionId && d.First);

        Assert.Equal(HttpStatusCode.NoContent, (await link.Person.Put("/api/settings/bank.auto_sync", new { value = false })).Status);
        Assert.DoesNotContain(await store.DueAsync(DateTimeOffset.UtcNow.AddMinutes(1), 20, None), d => d.Id == link.ConnectionId);
        Assert.Equal("success", (await link.Person.OkAsync(link.Person.Post($"/api/bank/connections/{link.ConnectionId}/sync"))).GetProperty("result").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await link.Person.Put("/api/settings/bank.auto_sync", new { value = true })).Status);
        await app.Db.ExecAsync("update bank_connections set next_run_at = now() where id = $1", None, link.ConnectionId);
        Assert.Contains(await store.DueAsync(DateTimeOffset.UtcNow.AddMinutes(1), 20, None), d => d.Id == link.ConnectionId && !d.First);
    }

    [Fact]
    public async Task A_refresh_of_one_account_reads_only_that_account_and_a_manual_account_has_no_bank_to_ask()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));

        var refreshed = await link.Person.OkAsync(link.Person.Post($"/api/accounts/{link.AccountId}/refresh"));

        Assert.Equal("success", refreshed.GetProperty("result").GetString());
        Assert.Equal(1, Count(new("success", null, refreshed.GetProperty("counts")), "new"));
        var manual = await link.Person.AccountAsync("Von Hand");
        var none = await link.Person.Post($"/api/accounts/{manual}/refresh");
        Assert.Equal((HttpStatusCode.Conflict, "bank.not_linked"), (none.Status, none.Body.GetProperty("error").GetString()));
    }

    // ---- the review of phase B

    [Fact]
    public async Task A_key_twice_in_one_read_across_pages_leaves_the_read_incomplete_and_resolves_nothing()
    {
        FinanceApp.SkipIfMissing();
        var recent = DateOnly.FromDateTime(DateTime.Now).AddDays(-2).ToString("yyyy-MM-dd");     // a row that is long gone is let go of even then (PendingStaysTests)
        var link = await LinkedAsync(app);
        app.Bank.PageSize = 1;
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m), Tx("ER-P", recent, -9m, "Kino Beispiel", "PDNG"));
        await SyncAsync(app, link);

        // the bank repeats a reference on its third page and no longer reports the pending row: that cannot be told from a row it did not reach
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m), Tx("ER-2", "2026-11-19", -1m), Tx("ER-2", "2026-11-19", -1m, purpose: "again"));
        var summary = await SyncAsync(app, link);

        Assert.Equal(("partial", 0), (summary.Result, Count(summary, "resolved")));
        Assert.Equal(1, summary.Counts.GetProperty("refused").GetProperty(EbRows.DuplicateKey).GetInt32());
        Assert.Contains("rows_unreadable", summary.Counts.GetProperty("flags").EnumerateArray().Select(f => f.GetString()));
        Assert.Contains("er:ER-P pending", await StatesAsync(app, link.AccountId));
    }

    [Fact]
    public async Task A_refresh_of_an_account_the_person_skipped_reads_nothing_and_is_no_success()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        await app.Db.ExecAsync("update bank_accounts set sync = false where id = $1", None, link.BankAccountId);
        await app.Db.ExecAsync("update bank_connections set failures = 2, error_code = 'bank.sync_failed' where id = $1", None, link.ConnectionId);

        var refused = await link.Person.Post($"/api/accounts/{link.AccountId}/refresh");

        Assert.Equal((HttpStatusCode.Conflict, "bank.not_linked"), (refused.Status, refused.Body.GetProperty("error").GetString()));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_sync_runs where connection_id = $1", None, link.ConnectionId));
        Assert.Equal((2, "bank.sync_failed"), (await app.Db.QueryAsync("select failures, error_code from bank_connections where id = $1", r => (r.GetInt32(0), r.GetString(1)), None, link.ConnectionId)).Single());      // the failures were not wiped by a read of nothing
    }

    [Fact]
    public async Task A_removal_waits_for_no_read_and_a_run_that_ends_afterwards_cannot_bring_the_connection_back()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Service(app, TimeProvider.System, out var store);

        await using (await store.TryLockAsync(link.ConnectionId, None))         // a read is running
        {
            var busy = await link.Person.Delete($"/api/bank/connections/{link.ConnectionId}");
            Assert.Equal((HttpStatusCode.Conflict, "bank.sync_running"), (busy.Status, busy.Body.GetProperty("error").GetString()));
            Assert.Equal("active", await app.Db.ScalarAsync<string>("select state from bank_connections where id = $1", None, link.ConnectionId));
        }
        Assert.Equal(HttpStatusCode.NoContent, (await link.Person.Delete($"/api/bank/connections/{link.ConnectionId}")).Status);

        // whatever still ends its run now writes the run and leaves the state alone
        var now = DateTimeOffset.UtcNow;
        await store.RecordRunAsync(link.Person.Id, link.ConnectionId, "auto", now, "success", null, null, null, new SyncCounts(), new("active", now.AddHours(6), null, 0, null, true, null), None);
        Assert.Equal(("removed", (DateTimeOffset?)null), (await app.Db.QueryAsync("select state, next_run_at from bank_connections where id = $1", r => (r.GetString(0), r.IsDBNull(1) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(1)), None, link.ConnectionId)).Single());
    }

    [Fact]
    public async Task A_read_that_throws_fails_only_its_own_connection_and_the_job_goes_on_with_the_next()
    {
        FinanceApp.SkipIfMissing();
        var (crashing, fine) = (await LinkedAsync(app, "SESSION-ID-CRASH-0001"), await LinkedAsync(app, "SESSION-ID-FINE-0002"));
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        await app.Db.ExecAsync("update bank_connections set next_run_at = now() - interval '2 hours' where id = $1", None, crashing.ConnectionId);
        await app.Db.ExecAsync("update bank_connections set next_run_at = now() - interval '1 hour' where id = $1", None, fine.ConnectionId);
        app.Bank.Override = call => call.Path.Contains("SESSION-ID-CRASH-0001") ? throw new InvalidOperationException("what the exception says is stored nowhere") : null;
        var service = Service(app, TimeProvider.System, out var store);
        var job = RunnerJobs.BankSync(service, store, app.Services.GetRequiredService<BankConfig>(), TimeProvider.System, app.Services.GetRequiredService<ILogger<BankSyncService>>());

        await job.Run(None);                                                    // does not throw: the job does not fail, so it does not back off for everybody

        var crashed = (await app.Db.QueryAsync("select state, failures, error_code, next_run_at > now() from bank_connections where id = $1", r => (r.GetString(0), r.GetInt32(1), r.GetString(2), r.GetBoolean(3)), None, crashing.ConnectionId)).Single();
        Assert.Equal(("active", 1, "bank.sync_failed", true), crashed);        // that connection backs off like any failed run
        Assert.Equal(("failed", "bank.sync_failed"), (await app.Db.QueryAsync("select result, error_code from bank_sync_runs where connection_id = $1", r => (r.GetString(0), r.GetString(1)), None, crashing.ConnectionId)).Single());
        Assert.Equal("success", await app.Db.ScalarAsync<string>("select result from bank_sync_runs where connection_id = $1", None, fine.ConnectionId));
        Assert.DoesNotContain(app.Logs.Lines, l => l.Contains("what the exception says"));
    }

    [Fact]
    public async Task A_request_aborted_while_the_old_session_is_closed_does_not_close_the_new_one()
    {
        FinanceApp.SkipIfMissing();
        var old = await LinkedAsync(app);
        await old.Person.OkAsync(old.Person.Post("/api/bank/connect", new { renews = old.ConnectionId }));
        app.Bank.SessionBody = Session("SESSION-ID-NEW-0003");
        using var aborted = new CancellationTokenSource();
        app.Bank.Override = call => { if (call.Method == HttpMethod.Delete && call.Path.EndsWith(FakeBank.SessionId)) aborted.Cancel(); return null; };

        try { await app.Services.GetRequiredService<BankService>().FinishAsync(old.Person.Id, new PsuContext(null, new Dictionary<string, string>()), new(app.Bank.LastState, FakeBank.Code, null), aborted.Token); }
        catch (Exception) { /* the request is gone: its own answer is not the question */ }

        Assert.DoesNotContain(app.Bank.Calls, c => c.Method == HttpMethod.Delete && c.Path.EndsWith("SESSION-ID-NEW-0003"));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1 and state = 'active'", None, old.Person.Id));
    }

    // ---- renewal

    [Fact]
    public async Task A_renewal_keeps_the_accounts_the_history_and_the_window_and_the_old_connection_goes()
    {
        FinanceApp.SkipIfMissing();
        var old = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        await SyncAsync(app, old);
        var latest = await app.Db.ScalarAsync<DateOnly>("select latest_booking_day from bank_accounts where id = $1", None, old.BankAccountId);

        // a renewal that is abandoned leaves everything as it was
        await old.Person.OkAsync(old.Person.Post("/api/bank/connect", new { renews = old.ConnectionId }));
        var denied = await old.Person.Post("/api/bank/connect/finish", new { state = app.Bank.LastState, error = "access_denied" });
        Assert.Equal("bank.connect_denied", denied.Body.GetProperty("error").GetString());
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, old.Person.Id));
        Assert.Equal(old.AccountId, await app.Db.ScalarAsync<Guid>("select account_id from bank_accounts where id = $1", None, old.BankAccountId));
        Assert.Equal(HttpStatusCode.NotFound, (await old.Person.Post("/api/bank/connect", new { renews = Guid.NewGuid() })).Status);

        var renewed = await ConnectAsync(app, old.Person, "SESSION-ID-SECRET-0002", new { renews = old.ConnectionId });

        Assert.NotEqual(old.ConnectionId, renewed.ConnectionId);
        Assert.Equal(old.AccountId, renewed.AccountId);                                                         // the account is the same: no duplicate, no choice again
        Assert.Equal(HttpStatusCode.NotFound, (await old.Person.Get($"/api/bank/connections/{old.ConnectionId}")).Status);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1", None, old.Person.Id));
        var moved = (await app.Db.QueryAsync("select latest_booking_day, sync from bank_accounts where id = $1", r => (r.GetFieldValue<DateOnly>(0), r.GetBoolean(1)), None, renewed.BankAccountId)).Single();
        Assert.Equal((latest, true), moved);
        Assert.NotNull(await app.Db.ScalarAsync<DateTime?>("select next_run_at from bank_connections where id = $1", None, renewed.ConnectionId));      // due at once
        Assert.Contains(app.Bank.Calls, c => c.Method == HttpMethod.Delete && c.Path.EndsWith(FakeBank.SessionId));                                     // the old consent is closed at the bank

        var asked = app.Bank.Calls.Length;
        var summary = await SyncAsync(app, renewed);
        Assert.Equal((0, 1), (Count(summary, "new"), Count(summary, "same")));                                 // not read from the start again
        Assert.Contains("strategy=default", app.Bank.Calls.Skip(asked).Where(IsTransactions).Last().Path);
    }

    // ---- ids that once were

    [Fact]
    public async Task A_booking_deleted_by_hand_and_a_rolled_back_import_leave_their_ids_as_gone()
    {
        FinanceApp.SkipIfMissing();
        var (person, store) = (app.Anna, app.Services.GetRequiredService<BookingStore>());
        var account = await person.AccountAsync("Erinnerung");
        var manual = await person.BookingAsync(account, "2026-11-01", -1m);
        Assert.IsType<BookingResolution.Found>(await store.ResolveAsync(person.Id, manual));

        Assert.Equal(HttpStatusCode.NoContent, (await person.Delete($"/api/bookings/{manual}")).Status);

        Assert.IsType<BookingResolution.Gone>(await store.ResolveAsync(person.Id, manual));
        Assert.IsType<BookingResolution.NeverExisted>(await store.ResolveAsync(app.Ben.Id, manual));            // another person's id says nothing about mine
        var planned = (await app.Services.GetRequiredService<Finance.Imports.ImportStore>().PlanAsync(person.Id, new(Guid.CreateVersion7(), "csv", "k.csv", new byte[32], null), Rows.Source(Rows.Row("2026-10-20", -7m)), account)).Value;
        await person.OkAsync(person.Post($"/api/imports/{planned.Id}/apply", new { digest = planned.Digest }));
        var imported = await app.Db.ScalarAsync<Guid>("select id from bookings where account_id = $1 and key like 'file:%'", None, account);
        await person.OkAsync(person.Post($"/api/imports/{planned.Id}/rollback"));
        Assert.IsType<BookingResolution.Gone>(await store.ResolveAsync(person.Id, imported));
    }
}
