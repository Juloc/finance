using System.Net;
using Base.Accounts;
using Base.Data;
using Finance.Banks;
using Finance.Banks.EnableBanking;
using Microsoft.Extensions.DependencyInjection;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>The fixes of the bank review of 2026-12-13 that concern the choice, the application and the sync of the banks. Against the fake provider; all data is invented (SEC-06).</summary>
public class BankEbFixesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task An_account_of_another_currency_cannot_be_chosen_for_a_bank_account_by_a_hand_made_post()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        app.Bank.SessionBody = Session(FakeBank.SessionId);
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var connection = await person.OkAsync(person.Post("/api/bank/connect/finish", new { state = app.Bank.LastState, code = FakeBank.Code }));
        var (id, bankAccount) = (connection.GetProperty("id").GetGuid(), connection.GetProperty("accounts")[0].GetProperty("id").GetGuid());
        var dollars = await person.AccountAsync("Dollar", "USD");
        var euros = await person.AccountAsync("Euro", "EUR");

        var (status, body) = await person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new[] { new { bankAccountId = bankAccount, choice = "existing", accountId = dollars } } });
        Assert.Equal((HttpStatusCode.Conflict, "bank.currency_mismatch"), (status, body.GetProperty("error").GetString()));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_accounts where connection_id = $1 and account_id is not null", None, id));

        await person.OkAsync(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new[] { new { bankAccountId = bankAccount, choice = "existing", accountId = euros } } }));
    }

    [Fact]
    public async Task A_FinTS_connection_does_not_keep_the_Enable_Banking_application_from_being_removed()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        app.FinTs.Reset();
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.fints_product_id", new { value = "TEST-PRODUCT-ID" })).Status);
        await app.Db.ExecAsync("update users set password_hash = $2 where id = $1", None, person.Id, await new PasswordHasher().HashAsync(FinanceApp.Password));
        await person.OkAsync(person.Post("/api/bank/fints/connect", new { login = FakeFinTsBank.Login, pin = FakeFinTsBank.FirstPin }));

        Assert.Equal(HttpStatusCode.NoContent, (await person.Delete("/api/bank/profile")).Status);
    }

    [Fact]
    public async Task A_read_of_one_account_leaves_the_failures_and_the_schedule_of_the_connection_as_they_were()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        await SyncAsync(app, link);
        await app.Db.ExecAsync("update bank_connections set failures = 2, error_code = 'bank.sync_failed', next_run_at = now() + interval '1 hour', last_ok_at = now() - interval '1 day' where id = $1", None, link.ConnectionId);
        var before = (await app.Db.QueryAsync("select failures, next_run_at, last_ok_at, error_code from bank_connections where id = $1", r => (r.GetInt32(0), r.GetFieldValue<DateTimeOffset>(1), r.GetFieldValue<DateTimeOffset>(2), r.GetString(3)), None, link.ConnectionId)).Single();

        var one = await Service(app, TimeProvider.System, out _).SyncAsync(link.Person.Id, link.ConnectionId, "manual", null, link.BankAccountId, None);

        Assert.Equal("success", one.Value.Result);                                          // BANKS-5: the run itself went well
        var after = (await app.Db.QueryAsync("select failures, next_run_at, last_ok_at, error_code from bank_connections where id = $1", r => (r.GetInt32(0), r.GetFieldValue<DateTimeOffset>(1), r.GetFieldValue<DateTimeOffset>(2), r.GetString(3)), None, link.ConnectionId)).Single();
        Assert.Equal(before, after);

        // a read of the whole connection does close the streak
        await SyncAsync(app, link);
        Assert.Equal(0, await app.Db.ScalarAsync<int>("select failures from bank_connections where id = $1", None, link.ConnectionId));
    }

    [Fact]
    public async Task A_connection_whose_application_key_does_not_open_is_a_failed_run_and_not_due_at_every_tick()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        await app.Db.ExecAsync("update bank_profiles set private_key = $2 where user_id = $1", None, link.Person.Id, new byte[] { 1, 2, 3, 4 });
        await app.Db.ExecAsync("update bank_connections set next_run_at = now() - interval '1 minute' where id = $1", None, link.ConnectionId);
        var check = Person.Request(HttpMethod.Post, "/settings/banks", null, link.Person.Cookie);
        check.Content = new FormUrlEncodedContent([new("do", "verify"), new("_", "1")]);
        Assert.Equal("/settings/banks/profile", (await link.Person.SendRawAsync(check)).Headers.Location?.OriginalString);      // the check leads to where the key is entered again
        var service = Service(app, TimeProvider.System, out var store);
        Assert.Contains(link.ConnectionId, (await store.DueAsync(DateTimeOffset.UtcNow, 100, None)).Select(d => d.Id));

        var refused = await service.SyncAsync(link.Person.Id, link.ConnectionId, "auto", null, null, None);

        Assert.Equal("bank.key_unreadable", refused.Error!.Code);                              // the application is there, only its key does not open (a backup without the server's key)
        var run = (await app.Db.QueryAsync("select result, error_code from bank_sync_runs where connection_id = $1", r => (r.GetString(0), r.GetString(1)), None, link.ConnectionId)).Single();
        Assert.Equal(("failed", "bank.key_unreadable"), run);                                   // BANKS-6: there is an answer to "why is it old"
        Assert.DoesNotContain(link.ConnectionId, (await store.DueAsync(DateTimeOffset.UtcNow, 100, None)).Select(d => d.Id));
        Assert.Equal((1, "bank.key_unreadable"), (await app.Db.QueryAsync("select failures, error_code from bank_connections where id = $1", r => (r.GetInt32(0), r.GetString(1)), None, link.ConnectionId)).Single());
    }

    [Fact]
    public async Task A_person_can_start_only_a_few_reads_a_minute()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        var reads = app.Services.GetRequiredService<BankReads>();
        var psu = new PsuContext(null, new Dictionary<string, string>());

        var results = new List<bool>();
        for (var i = 0; i < 20; i++) results.Add((await reads.StartAsync(link.Person.Id, link.ConnectionId, null, psu, None)).Ok);

        Assert.True(results[0]);                                                            // BANKS-10
        Assert.Contains(false, results);
        Assert.True(results.Count(r => r) <= 7);
    }
}
