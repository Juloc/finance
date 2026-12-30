using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Finance.Banks;
using Finance.Depot;
using Finance.Imports;
using Finance.Jobs;
using Finance.Legal;
using Finance.Notices;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>AUTH-14: a person whose access ends loses at once what only Finanzen knows of them (<see cref="Finance.AccessEnd"/>), one test for each kind.</summary>
public class AccessEndTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task BlockAsync(Person person, bool blocked = true)
    {
        var admin = new SessionIdentity(app.Anna.Id, "anna", ["admin"], "", null, Guid.NewGuid());
        var done = await app.Services.GetRequiredService<PeopleService>().SetBlockedAsync(admin, person.Id, blocked, "127.0.0.1");
        Assert.True(done.Ok, done.Error?.Code);
    }

    private Task<Person> NewAsync() => app.NewPersonAsync("x" + Guid.NewGuid().ToString("N")[..8]);

    private Task<long> CountAsync(string sql, Guid person) => app.Db.ScalarAsync<long>(sql, None, person);

    [Fact]
    public async Task Shares_and_invitations_given_and_received_are_gone_and_the_other_side_sees_it_at_once()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var own = await w.Editor.AccountAsync("Eigenes");
        await app.ShareAsync(w.Editor, own, w.Stranger, "viewer");
        await w.Editor.OkAsync(w.Editor.Post($"/api/accounts/{own}/shares", new { person = await app.NameOfAsync(w.Viewer), mode = "viewer" }));       // invited by the editor

        await BlockAsync(w.Editor);

        Assert.Equal(0, await CountAsync("select count(*) from account_shares s join accounts a on a.id = s.account_id where s.person_id = $1 or a.user_id = $1", w.Editor.Id));
        Assert.Equal(0, await CountAsync("select count(*) from account_access where person_id = $1 and access <> 'owner'", w.Stranger.Id));
        var owners = await w.Owner.OkAsync(w.Owner.Get($"/api/accounts/{w.Shared}/shares"));
        Assert.DoesNotContain(w.Editor.Id.ToString(), owners.GetRawText());
        Assert.True(await CountAsync("select count(*) from app_audit where user_id = $1 and action = 'share.left'", w.Owner.Id) > 0);
        Assert.True(await CountAsync("select count(*) from app_audit where user_id = $1 and action = 'share.revoked'", w.Stranger.Id) > 0);

        // the person comes back: nothing returns, the invitation is made anew
        await BlockAsync(w.Editor, false);
        Assert.Equal(0, await CountAsync("select count(*) from account_shares where person_id = $1", w.Editor.Id));
        Assert.Equal(1, await CountAsync("select count(*) from accounts where user_id = $1", w.Editor.Id));
    }

    [Fact]
    public async Task Nobody_invites_a_person_the_hub_ended()
    {
        FinanceApp.SkipIfMissing();
        var (owner, gone) = (await NewAsync(), await NewAsync());
        var account = await owner.AccountAsync();
        await app.Db.ExecAsync("update users set hub_ended_at = now() where id = $1", None, gone.Id);
        var (status, code) = await owner.Post($"/api/accounts/{account}/shares", new { person = await app.NameOfAsync(gone), mode = "viewer" }).CodeAsync();
        Assert.Equal((HttpStatusCode.BadRequest, "share.person_unknown"), (status, code));
    }

    [Fact]
    public async Task The_public_address_of_the_legal_texts_is_dead_and_the_texts_stay()
    {
        FinanceApp.SkipIfMissing();
        var person = await NewAsync();
        var store = app.Services.GetRequiredService<LegalStore>();
        var before = await store.GetAsync(person.Id, None);
        await store.SaveAsync(person.Id, "de", "Erika Beispiel", "Beispielweg 1", "erika@example.com", null, null, None);

        await BlockAsync(person);

        Assert.Null(await store.BySlugAsync(before.Slug, None));
        var after = (await store.FindAsync(person.Id, None))!;
        Assert.Equal("Erika Beispiel", after.Name);
        Assert.NotEqual(before.Slug, after.Slug);
    }

    [Fact]
    public async Task Enable_banking_loses_the_session_and_the_key_and_is_not_read_again_the_bookings_stay()
    {
        FinanceApp.SkipIfMissing();
        var link = await BankKit.LinkedAsync(app);
        var person = link.Person;
        BankKit.Rows(app, BankKit.Tx("ref-1", "2026-11-03", -12.50m, "Beispiel-Kiosk"));
        await BankKit.SyncAsync(app, link);
        var bookings = await CountAsync("select count(*) from bookings where user_id = $1", person.Id);
        Assert.True(bookings > 0);
        var calls = app.Bank.Calls.Length;

        await BlockAsync(person);

        foreach (var table in new[] { "bank_profiles", "bank_connections", "bank_accounts", "bank_callbacks", "bank_sync_runs" })
            Assert.Equal(0, await CountAsync($"select count(*) from {table} where user_id = $1", person.Id));
        Assert.Equal(bookings, await CountAsync("select count(*) from bookings where user_id = $1", person.Id));
        var read = await BankKit.Service(app, TimeProvider.System, out var store).SyncAsync(person.Id, link.ConnectionId, "manual", null, null, None);
        Assert.False(read.Ok);
        Assert.DoesNotContain(await store.DueAsync(DateTimeOffset.UtcNow.AddYears(1), 100, None), d => d.UserId == person.Id);
        Assert.Equal(calls, app.Bank.Calls.Length);
        Assert.Equal(2, await CountAsync("select count(*) from app_audit where user_id = $1 and action in ('bank.removed', 'bank.profile_removed')", person.Id));
    }

    [Fact]
    public async Task FinTs_loses_the_login_the_pin_and_the_wait_for_an_approval()
    {
        FinanceApp.SkipIfMissing();
        app.FinTs.Reset();
        app.FinTs.TanAtOpen = app.FinTs.Decoupled = true;
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.fints_product_id", new { value = "TEST-PRODUCT-ID" })).Status);
        var person = await NewAsync();
        var connected = await person.OkAsync(person.Post("/api/bank/fints/connect", new { login = FakeFinTsBank.Login, pin = FakeFinTsBank.FirstPin }));
        var id = connected.GetProperty("id").GetGuid();
        var waits = app.Services.GetRequiredService<ApprovalWaits>();
        waits.Ensure(person.Id, id, 60);
        var once = app.Services.GetRequiredService<Finance.Banks.FinTs.FinTsOnce>();
        var asked = 0;
        Task<Base.Core.Result<Finance.Banks.FinTs.FinTsAnswer>> Ask() => once.RunAsync("pin", person.Id, id.ToString(), "1234", () => { asked++; return Task.FromResult<Base.Core.Result<Finance.Banks.FinTs.FinTsAnswer>>(new Finance.Banks.FinTs.FinTsAnswer(id, "active", null, null)); });
        await Ask();

        await BlockAsync(person);

        Assert.Equal(0, await CountAsync("select count(*) from bank_connections where user_id = $1", person.Id));
        Assert.False(waits.Runs(person.Id, id));
        await Ask();
        Assert.Equal(2, asked);          // the kept answer went with the person
    }

    [Fact]
    public async Task Running_and_ended_jobs_are_stopped_and_gone_with_what_they_made()
    {
        FinanceApp.SkipIfMissing();
        var person = await NewAsync();
        var jobs = app.Services.GetRequiredService<JobRegistry>();
        var (running, ended, late) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var stopped = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var (file, lateFile) = (new Made(), new Made());
        Assert.True(jobs.Start(person.Id, running, async (_, ct) =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { stopped.SetResult(); throw; }
            return new JobEnd("done");
        }));
        Assert.True(jobs.Start(person.Id, late, async (_, _) => { await release.Task; return new JobEnd("file", lateFile); }));          // one that does not listen
        Assert.True(jobs.Start(person.Id, ended, (_, _) => Task.FromResult(new JobEnd("file", file))));
        while (jobs.Find(person.Id, ended)?.State != "done") await Task.Delay(20, TestContext.Current.CancellationToken);

        await BlockAsync(person);

        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        foreach (var job in new[] { running, ended, late }) Assert.Null(jobs.Find(person.Id, job));
        Assert.True(file.Gone);
        release.SetResult();
        for (var i = 0; i < 200 && !lateFile.Gone; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(lateFile.Gone);
    }

    private sealed class Made : IDisposable
    {
        public volatile bool Gone;
        public void Dispose() => Gone = true;
    }

    [Fact]
    public async Task Imports_in_progress_and_drafts_of_uploads_are_gone()
    {
        FinanceApp.SkipIfMissing();
        var person = await NewAsync();
        var (uploads, depot, id) = (app.Services.GetRequiredService<ImportPending>(), app.Services.GetRequiredService<DepotImportPending>(), Guid.NewGuid());
        uploads.Keep(person.Id, id, [1, 2, 3], "beispiel.csv", null!);
        depot.Keep(person.Id, id, Guid.NewGuid(), "beispiel.csv", null!);
        await app.Db.ExecAsync("insert into import_runs (id, user_id, format, file_name, file_sha256, plan, plan_digest, state, counts, created_at) values ($1, $2, 'csv', 'beispiel.csv', '\\x01', '\\x02', '\\x03', 'previewed', '{}', now())", None, id, person.Id);

        await BlockAsync(person);

        Assert.Null(uploads.Find(person.Id, id));
        Assert.Null(depot.Find(person.Id, id));
        Assert.Equal(1, await CountAsync("select count(*) from import_runs where user_id = $1 and state = 'expired' and plan is null and plan_digest is null", person.Id));
    }

    [Theory]
    [InlineData("/api/live/bank/tan/")]
    [InlineData("/api/live/bank/read/")]
    public async Task A_live_stream_ends_with_the_access(string path)
    {
        FinanceApp.SkipIfMissing();
        var person = await NewAsync();
        using var stream = await person.StreamAsync(path + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
        var read = stream.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        await BlockAsync(person);

        await read.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task No_runner_job_takes_the_person_until_they_sign_in_anew()
    {
        FinanceApp.SkipIfMissing();
        var person = await NewAsync();
        await person.AccountAsync();
        var notices = app.Services.GetRequiredService<NoticeService>();
        Assert.Contains(person.Id, await notices.PeopleAsync(None));

        await BlockAsync(person);
        Assert.DoesNotContain(person.Id, await notices.PeopleAsync(None));
        await BlockAsync(person, false);                 // unblocked is not yet signed in
        Assert.DoesNotContain(person.Id, await notices.PeopleAsync(None));

        await app.Services.GetRequiredService<SessionStore>().CreateAsync(person.Id, "127.0.0.1", "test");
        Assert.Contains(person.Id, await notices.PeopleAsync(None));

        // the hub's mark counts too
        await app.Db.ExecAsync("update users set hub_ended_at = now() where id = $1", None, person.Id);
        Assert.DoesNotContain(person.Id, await notices.PeopleAsync(None));
    }

    [Fact]
    public async Task Ending_twice_does_no_harm()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        await BlockAsync(w.Editor);
        await BlockAsync(w.Editor, false);
        await BlockAsync(w.Editor);
        Assert.Equal(1, await CountAsync("select count(*) from access_ended where user_id = $1", w.Editor.Id));
    }

    [Fact]
    public async Task An_error_in_the_hook_ends_nothing_half()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        await app.Services.GetRequiredService<LegalStore>().GetAsync(w.Editor.Id, None);
        await app.Db.ExecAsync("create or replace function refuse_change() returns trigger language plpgsql as $$ begin raise exception 'refused by the test'; end $$", None);
        await app.Db.ExecAsync("create trigger refuse_change before update on legal_texts for each row execute function refuse_change()", None);
        try
        {
            var admin = new SessionIdentity(app.Anna.Id, "anna", ["admin"], "", null, Guid.NewGuid());
            await Assert.ThrowsAnyAsync<Exception>(() => app.Services.GetRequiredService<PeopleService>().SetBlockedAsync(admin, w.Editor.Id, true, "127.0.0.1"));
        }
        finally { await app.Db.ExecAsync("drop trigger refuse_change on legal_texts", None); }

        Assert.Equal(1, await CountAsync("select count(*) from account_shares where person_id = $1", w.Editor.Id));
        Assert.Equal(1, await CountAsync("select count(*) from sessions where user_id = $1", w.Editor.Id));
        Assert.Equal(1, await CountAsync("select count(*) from users where id = $1 and state = 'active'", w.Editor.Id));
        Assert.Equal(0, await CountAsync("select count(*) from access_ended where user_id = $1", w.Editor.Id));
    }

    // what holds no access: figures to recognise an account again, and content that is the person's own data and is read only for them
    private static readonly string[] NoAccess =
    [
        "accounts.iban_token", "accounts.iban_sealed", "account_ids.token", "bookings.counter_iban_token", "bookings.raw", "card_statements.debit_token", "category_rules.iban_token",
        "merchant_pictures.bytes", "merchant_pictures.sha256", "bank_pictures.bytes", "bank_pictures.sha256", "bank_raw_reports.body", "bank_raw_reports.body_mac", "source_dumps.body", "source_dumps.body_mac",
        "import_runs.file_sha256",
    ];

    // what the hook ends: the row goes, or the column is emptied or made new
    private static readonly string[] Ended = ["bank_profiles.private_key", "bank_connections.secret", "bank_accounts.iban_token", "bank_callbacks.state_hash", "import_runs.plan", "import_runs.plan_digest", "legal_texts.slug"];

    // merges and merge_journal are kept when access ends. merges holds names and counts. merge_journal holds rows as jsonb, sealed columns included, but only rows of the watched tables that a merge changed: the person's own content
    // (the short list above), sealed as it was for its row and opened for nobody else. No bank connection, application key, PIN or session is watched. Two watched tables have columns the hook ends: bank_accounts, which no merge
    // changes (MergeTests asserts that it is in no journal), and import_runs, whose sealed plan the journal's trigger leaves out (MergeTests asserts that too). So both merge tables are kept.
    [Fact]
    public async Task The_journal_of_a_merge_can_hold_nothing_that_gives_access()
    {
        FinanceApp.SkipIfMissing();
        var columns = await app.Db.QueryAsync("""
            select table_name || '.' || column_name from information_schema.columns
            where table_schema = current_schema() and (data_type = 'bytea' or column_name ~ '(token|secret|sealed|password|slug|private_key|api_key|(^|_)pin($|_))')
              and table_name in (select c.relname from pg_trigger g join pg_class c on c.oid = g.tgrelid where g.tgname = 'merge_journal' and c.relnamespace = current_schema()::regnamespace)
            """, r => r.GetString(0), None);
        Assert.Contains("bookings.raw", columns);
        Assert.Equal(["bank_accounts.iban_token", "import_runs.plan", "import_runs.plan_digest"], columns.Except(NoAccess).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Every_sealed_column_and_token_is_ended_by_the_hook_or_is_on_the_short_list()
    {
        FinanceApp.SkipIfMissing();
        var sql = string.Join('\n', typeof(FinanzenHost).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal))
            .Select(n => new StreamReader(typeof(FinanzenHost).Assembly.GetManifestResourceStream(n)!).ReadToEnd()));
        var tables = Regex.Matches(sql, @"create table (\w+)").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Contains("bank_connections", tables);
        var columns = await app.Db.QueryAsync("""
            select table_name || '.' || column_name from information_schema.columns
            where table_schema = current_schema() and table_name = any($1) and (data_type = 'bytea' or column_name ~ '(token|secret|sealed|password|slug|private_key|api_key|(^|_)pin($|_))')
            """, r => r.GetString(0), None, new object[] { tables.ToArray() });

        Assert.Empty(columns.Except(NoAccess).Except(Ended).Order());
        Assert.Empty(NoAccess.Concat(Ended).Except(columns).Order());
    }
}
