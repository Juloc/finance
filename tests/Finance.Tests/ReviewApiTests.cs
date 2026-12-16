using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Data;
using Finance.Accounts;
using Finance.Imports;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Finance.Tests.Rows;

namespace Finance.Tests;

/// <summary>The findings of the independent review of milestone 1 that need a real PostgreSQL (STATE.md); the pure ones are in <see cref="HardeningTests"/>.</summary>
public class ReviewApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private ImportStore Imports => app.Services.GetRequiredService<ImportStore>();

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Repository.Root, "dev", "fixtures", name));

    /// <summary>The dry run of a file of rows through the store, as an upload: the run and the id of its upload.</summary>
    private async Task<(Guid Upload, PlannedRun Run)> PlanUploadAsync(Person person, Guid account, params Candidate[] rows)
    {
        var upload = new ImportUpload(Guid.CreateVersion7(), "csv", "konto.csv", SHA256.HashData(Encoding.UTF8.GetBytes(rows.Length.ToString())), null);
        var run = (await Imports.PlanAsync(person.Id, upload, Source(rows), account, None)).Value;
        return (upload.Id, run);
    }

    private static string[] Days(JsonElement page) => [.. page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("day").GetString()!)];

    // --- 7. IBANs at rest

    [Fact]
    public async Task No_iban_stands_in_the_clear_in_the_import_tables()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;

        var upload = await anna.UploadAsync(@"C:\Users\Beispiel\DE89 3704 0044 0532 0130 00 Umsätze 0532013000.mt940", Fixture("statement.mt940"));
        var dryRun = await anna.OkAsync(Task.FromResult(upload));
        var run = dryRun.GetProperty("accounts")[0];
        await anna.OkAsync(anna.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/apply", new { digest = run.GetProperty("digest").GetString() }));

        // the file name: no directory, no IBAN, no account number
        var listed = await anna.OkAsync(anna.Get("/api/imports?limit=1"));
        Assert.Equal("… Umsätze ….mt940", listed.GetProperty("items")[0].GetProperty("fileName").GetString());
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from import_runs where file_name ~ '[0-9]{10}'", None));
        // the key of the source: the token of the account, not a plain hash that anybody could compute from a guessed IBAN
        var key = await app.Db.ScalarAsync<string>("select source_key from import_sources where user_id = $1 and format = 'mt940' and account_id = $2", None, anna.Id,
            Guid.Parse(listed.GetProperty("items")[0].GetProperty("accountId").GetString()!));
        Assert.Equal(Tokens.Of("DE89370400440532013000"), key);
        Assert.NotEqual(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("DE89370400440532013000")))[..32], key);
    }

    // --- 8. who owns an effect

    [Fact]
    public async Task An_effect_of_a_run_names_a_run_and_a_booking_of_its_own_person()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var (annaAccount, benAccount) = (await anna.AccountAsync("Effekte"), await ben.AccountAsync("Effekte"));
        var (_, annaRun) = await PlanUploadAsync(anna, annaAccount, Row("2026-10-01", -1m));
        var (_, benRun) = await PlanUploadAsync(ben, benAccount, Row("2026-10-01", -2m));
        await anna.OkAsync(anna.Post($"/api/imports/{annaRun.Id}/apply", new { digest = annaRun.Digest }));
        await ben.OkAsync(ben.Post($"/api/imports/{benRun.Id}/apply", new { digest = benRun.Digest }));
        var annaBooking = await app.Db.ScalarAsync<Guid>("select booking_id from import_effects where run_id = $1", None, annaRun.Id);
        var benBooking = await app.Db.ScalarAsync<Guid>("select booking_id from import_effects where run_id = $1", None, benRun.Id);

        // Ben's row naming Anna's run, and Ben's row naming Anna's booking: refused by the composite keys
        foreach (var (run, booking) in new[] { (annaRun.Id, benBooking), (benRun.Id, annaBooking) })
        {
            var e = await Assert.ThrowsAsync<PostgresException>(() => app.Db.ExecAsync(
                "insert into import_effects (run_id, user_id, booking_id, effect) values ($1, $2, $3, 'enriched')", None, run, ben.Id, booking));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, e.SqlState);
        }
        // and the run still takes its effects with it when the account goes
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from import_effects where run_id = $1 and user_id = $2", None, benRun.Id, ben.Id));
    }

    // --- 9. the lists of a dry run

    [Fact]
    public async Task The_pages_of_a_list_follow_the_last_row_not_a_count_and_a_cursor_of_another_plan_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Seiten");
        // three rows a day over twenty days: the days tie, the order inside a day is the file's
        var (upload, run) = await PlanUploadAsync(anna, account, [.. Enumerable.Range(0, 60).Select(i => Row($"2026-10-{1 + i / 3:D2}", -1m - i, $"Laden {i}"))]);

        var page1 = await anna.OkAsync(anna.Get($"/api/imports/{upload}/rows?limit=25"));
        var page2 = await anna.OkAsync(anna.Get($"/api/imports/{upload}/rows?limit=25&cursor={Uri.EscapeDataString(page1.GetProperty("next").GetString()!)}"));
        var page3 = await anna.OkAsync(anna.Get($"/api/imports/{upload}/rows?limit=25&cursor={Uri.EscapeDataString(page2.GetProperty("next").GetString()!)}"));
        var days = new[] { page1, page2, page3 }.SelectMany(Days).ToArray();
        Assert.Equal(60, days.Length);
        Assert.Equal(days.OrderByDescending(d => d, StringComparer.Ordinal), days);
        Assert.Equal(60, new[] { page1, page2, page3 }.SelectMany(p => p.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("counterparty").GetString())).Distinct().Count());
        Assert.False(page3.TryGetProperty("next", out _));

        // another plan (a booking of the same meaning on the first day, planned again through the mapping): the old cursor does not belong to it any more
        await anna.BookingAsync(account, "2026-09-28", -1m, "Anderer Laden");
        await anna.OkAsync(anna.Put($"/api/imports/{upload}/accounts", new { accounts = new[] { new { sourceKey = FinanzguruSampleKey, accountId = account } } }));
        var (status, body) = await anna.Get($"/api/imports/{upload}/rows?limit=25&cursor={Uri.EscapeDataString(page1.GetProperty("next").GetString()!)}");
        Assert.Equal((HttpStatusCode.Conflict, "import.cursor_stale"), (status, body.GetProperty("error").GetString()));
        // from the top it is the new plan: one row less is coming, one is probably the same
        var fresh = await anna.OkAsync(anna.Get($"/api/imports/{upload}/rows?limit=100"));
        Assert.Equal(59, fresh.GetProperty("items").GetArrayLength());
        Assert.Equal(1, (await anna.OkAsync(anna.Get($"/api/imports/{upload}/rows?show=probably_same"))).GetProperty("items").GetArrayLength());
        // a cursor that is none of ours starts at the top
        Assert.Equal(25, (await anna.OkAsync(anna.Get($"/api/imports/{upload}/rows?limit=25&cursor=garbage"))).GetProperty("items").GetArrayLength());
        _ = run;
    }

    private static string FinanzguruSampleKey => Tests.Fixtures.FinanzguruWorkbook.SampleIban;

    [Fact]
    public async Task The_answer_that_the_plan_changed_is_paged_like_a_dry_run()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Geändert und lang");
        var (upload, run) = await PlanUploadAsync(anna, account, [.. Enumerable.Range(0, 120).Select(i => Row($"2026-10-{1 + i / 6:D2}", -1m - i, $"Laden {i}"))]);
        await anna.BookingAsync(account, "2026-09-28", -1m, "Anderer Laden");

        var (status, body) = await anna.Post($"/api/imports/{run.Id}/apply", new { digest = run.Digest }) is var answer ? answer : default;

        Assert.Equal((HttpStatusCode.Conflict, "import.changed"), (status, body.GetProperty("error").GetString()));
        var plan = body.GetProperty("plan");
        Assert.Equal(upload, plan.GetProperty("id").GetGuid());
        var coming = plan.GetProperty("coming");
        Assert.Equal(50, coming.GetProperty("items").GetArrayLength());
        var more = await anna.OkAsync(anna.Get($"/api/imports/{upload}/rows?limit=200&cursor={Uri.EscapeDataString(coming.GetProperty("next").GetString()!)}"));
        Assert.Equal(119 - 50, more.GetProperty("items").GetArrayLength());
        Assert.Equal(1, plan.GetProperty("probablySame").GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task The_lists_read_piece_by_piece_from_the_stored_plan_are_the_lists_made_from_memory()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Stücke");
        // more than one piece of a stored plan (5 000 rows), with rows of every kind: new, probably the same, refused
        var rows = Enumerable.Range(0, 5600).Select(i => Row($"2026-09-{1 + i % 28:D2}", -1m - i, $"Laden {i % 300}", id: i == 5000 ? "dup" : i == 5001 ? "dup" : null)).ToArray();
        var (upload, run) = await PlanUploadAsync(anna, account, rows);

        var fromMemory = DryRunView.Of([run]);
        var fromStore = (await Imports.ViewAsync(anna.Id, upload, None)).Value.View;

        Assert.Equal(fromMemory.Digest, fromStore.Digest);
        foreach (var list in DryRunView.Names)
        {
            string[] All(DryRunView view)
            {
                var items = new List<string>();
                string? cursor = null;
                do
                {
                    var page = view.Page(list, new(200, cursor)).Value;
                    items.AddRange(page.Items.Select(i => JsonSerializer.Serialize(i)));
                    cursor = page.Next;
                } while (cursor is not null);
                return [.. items];
            }
            Assert.Equal(All(fromMemory), All(fromStore));
        }
        Assert.Equal(5600, DryRunView.Names.Sum(list => ListLength(fromStore, list)));
    }

    private static int ListLength(DryRunView view, string list)
    {
        var count = 0;
        string? cursor = null;
        do
        {
            var page = view.Page(list, new(200, cursor)).Value;
            count += page.Items.Count;
            cursor = page.Next;
        } while (cursor is not null);
        return count;
    }

    [Fact]
    public async Task The_pages_after_the_first_come_from_the_kept_lists_and_not_from_the_stored_plan()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Ben;      // the statement of Anna's other test is already on her account: its rows would not be coming
        var upload = await anna.OkAsync(anna.UploadAsync("auszug.mt940", Fixture("statement.mt940")));
        var id = upload.GetProperty("id").GetGuid();
        var first = await anna.OkAsync(anna.Get($"/api/imports/{id}/rows?limit=1"));

        // the stored plan is damaged: a page that opened it would fail, one that comes from the kept lists does not
        await app.Db.ExecAsync("update import_runs set plan = '\\x00'::bytea where upload_id = $1", None, id);
        var second = await anna.OkAsync(anna.Get($"/api/imports/{id}/rows?limit=1&cursor={Uri.EscapeDataString(first.GetProperty("next").GetString()!)}"));

        Assert.Equal(1, second.GetProperty("items").GetArrayLength());
        Assert.NotEqual(Days(first), Days(second));
    }

    // --- 10. a read does not write

    [Fact]
    public async Task Reading_the_groups_makes_none_and_a_group_or_an_account_made_makes_the_default_one()
    {
        FinanceApp.SkipIfMissing();
        var ben = app.Ben;
        var before = await app.Db.ScalarAsync<long>("select count(*) from account_groups where user_id = $1", None, ben.Id);

        var groups = await ben.OkAsync(ben.Get("/api/groups"));

        Assert.Equal(before, await app.Db.ScalarAsync<long>("select count(*) from account_groups where user_id = $1", None, ben.Id));
        Assert.Equal(before, groups.GetProperty("items").GetArrayLength());
        await ben.AccountAsync("Danach");
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from account_groups where user_id = $1 and is_default", None, ben.Id));
    }

    [Fact]
    public async Task A_plan_older_than_a_day_reads_as_expired_without_anything_being_written()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Alt");
        var (upload, run) = await PlanUploadAsync(anna, account, Row("2026-10-01", -1m), Row("2026-10-02", -2m));
        await app.Db.ExecAsync("update import_runs set created_at = now() - interval '25 hours' where id = $1", None, run.Id);

        var listed = await anna.OkAsync(anna.Get("/api/imports?limit=200"));
        var rows = await anna.OkAsync(anna.Get($"/api/imports/{upload}/rows"));

        Assert.Equal("expired", listed.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == run.Id).GetProperty("state").GetString());
        Assert.Equal(0, rows.GetProperty("items").GetArrayLength());
        // nothing was written by the two reads: the row is as it was
        Assert.Equal((true, "previewed"), (await app.Db.ScalarAsync<bool>("select plan is not null from import_runs where id = $1", None, run.Id),
            await app.Db.ScalarAsync<string>("select state from import_runs where id = $1", None, run.Id)));
        // a call that writes makes it so, and says why
        var (status, body) = await anna.Post($"/api/imports/{run.Id}/apply", new { digest = run.Digest });
        Assert.Equal((HttpStatusCode.Conflict, "import.expired"), (status, body.GetProperty("error").GetString()));
        Assert.Equal("expired", await app.Db.ScalarAsync<string>("select state from import_runs where id = $1", None, run.Id));
    }

    // --- 12. the lock of an account

    [Fact]
    public async Task A_booking_by_hand_waits_for_the_lock_of_its_account_when_it_is_added_and_when_it_is_deleted()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Sperre");
        var booking = await anna.BookingAsync(account, "2026-10-01", -1m);

        await using var holder = await app.Db.OpenConnectionAsync();
        await using var tx = await holder.BeginTransactionAsync();
        await holder.ExecAsync(tx, AccountLock.Sql, None, account);
        var add = anna.Post("/api/bookings", new { accountId = account, day = "2026-10-02", amount = -2m, currency = "EUR", counterparty = "Kiosk Beispiel" });
        var delete = anna.Delete($"/api/bookings/{booking}");
        await Task.Delay(700);
        Assert.False(add.IsCompleted);
        Assert.False(delete.IsCompleted);
        await tx.CommitAsync();

        Assert.Equal(HttpStatusCode.OK, (await add).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await delete).Status);
    }
}
