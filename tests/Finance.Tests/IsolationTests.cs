using System.Net;
using System.Reflection;
using Base.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Finance.Tests;

/// <summary>
/// DATA-03, ARCHITECTURE 9: Ben gets "not found" for everything of Anna, on every endpoint of the app, also where he only names her row from his
/// own (a group, a "counts as" account, a refunded booking) and the composite keys have to refuse it. The answer is the same as for an id that
/// does not exist, so it does not even tell him that the row is there. Afterwards Anna's rows are unchanged.
/// </summary>
public class IsolationTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    /// <summary>
    /// Every endpoint of the app with the query parameters it reads, each covered below. A new endpoint or a new parameter (a filter, a cursor)
    /// turns <see cref="Every_endpoint_of_the_app_is_covered"/> red until it is covered too.
    /// </summary>
    private static readonly string[] Covered =
    [
        "GET /api/groups?limit&cursor", "POST /api/groups", "PUT /api/groups/{id:guid}", "DELETE /api/groups/{id:guid}",
        "GET /api/accounts?limit&cursor", "POST /api/accounts", "PUT /api/accounts/{id:guid}", "DELETE /api/accounts/{id:guid}",
        "POST /api/accounts/{id:guid}/hide", "POST /api/accounts/{id:guid}/show", "POST /api/accounts/{id:guid}/balances",
        "GET /api/bookings?accountId&q&direction&from&to&limit&cursor", "GET /api/balances/day-ends?accountId&currency&days", "POST /api/bookings", "PUT /api/bookings/{id:guid}", "DELETE /api/bookings/{id:guid}",
        "GET /api/imports?limit&cursor", "POST /api/imports/{id:guid}/apply", "POST /api/imports/{id:guid}/rollback",
        "POST /api/imports", "PUT /api/imports/{id:guid}/accounts", "GET /api/imports/{id:guid}/rows?show&limit&cursor",
        "GET /api/bank/profile", "PUT /api/bank/profile", "POST /api/bank/profile/verify", "DELETE /api/bank/profile", "GET /api/bank/institutions?country",
        "POST /api/bank/connect", "POST /api/bank/connect/finish", "GET /api/bank/connections?limit&cursor", "GET /api/bank/connections/{id:guid}",
        "PUT /api/bank/connections/{id:guid}/accounts", "DELETE /api/bank/connections/{id:guid}", "GET /bank/callback",
        "POST /api/bank/connections/{id:guid}/sync", "GET /api/bank/connections/{id:guid}/runs?limit", "POST /api/accounts/{id:guid}/refresh",
        "POST /api/bank/fints/connect", "GET /api/bank/connections/{id:guid}/challenge", "POST /api/bank/connections/{id:guid}/tan", "POST /api/bank/connections/{id:guid}/poll",
        "POST /api/bank/connections/{id:guid}/cancel", "PUT /api/bank/connections/{id:guid}/pin",
    ];

    [Fact]
    public void Every_endpoint_of_the_app_is_covered()
    {
        FinanceApp.SkipIfMissing();
        var own = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<MethodInfo>()?.DeclaringType?.Assembly == typeof(Program).Assembly)
            .SelectMany(e =>
            {
                // the query parameters: plain values of the handler that are not part of the route (the body is a record, services are classes)
                var query = e.Metadata.GetMetadata<MethodInfo>()!.GetParameters()
                    .Where(p => (p.ParameterType == typeof(string) || Nullable.GetUnderlyingType(p.ParameterType) is not null) && e.RoutePattern.GetParameter(p.Name!) is null)
                    .Select(p => p.Name).ToArray();
                return e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => $"{m} {e.RoutePattern.RawText}" + (query.Length == 0 ? "" : "?" + string.Join("&", query)));
            });

        Assert.Equal(Covered.Order(), own.Order());
    }

    [Fact]
    public async Task Ben_gets_not_found_for_everything_of_Anna()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var annaGroup = (await anna.OkAsync(anna.Post("/api/groups", new { name = "Annas Gruppe" }))).GetProperty("id").GetGuid();
        var annaDefault = (await anna.OkAsync(anna.Get("/api/groups"))).GetProperty("items").EnumerateArray().Single(g => g.GetProperty("isDefault").GetBoolean()).GetProperty("id").GetGuid();
        var annaAccount = await anna.AccountAsync("Annas Konto", groupId: annaGroup);
        var annaEmpty = await anna.AccountAsync("Annas leeres Konto");
        var annaBooking = await anna.BookingAsync(annaAccount, "2026-11-01", -12.34m);
        var annaOlder = await anna.BookingAsync(annaAccount, "2026-10-01", -2m);      // a second one, so her list has a cursor to steal
        await anna.OkAsync(anna.Post($"/api/accounts/{annaAccount}/balances", new { amount = 500m, currency = "EUR", asOf = "2026-11-01" }));
        // two runs of hers: one applied (it can be rolled back), one only planned (it can be applied)
        var annaApplied = await PlanAsync(anna, annaAccount, Rows.Row("2026-10-20", -7m));
        await anna.OkAsync(anna.Post($"/api/imports/{annaApplied.Id}/apply", new { digest = annaApplied.Digest }));
        var annaPlanned = await PlanAsync(anna, annaAccount, Rows.Row("2026-10-21", -8m));
        var benAccount = await ben.AccountAsync("Bens Konto");
        var benBooking = await ben.BookingAsync(benAccount, "2026-11-01", -1m);
        var benRun = await PlanAsync(ben, benAccount, Rows.Row("2026-10-21", -8m));
        // a statement each, uploaded and only planned: hers can be remapped and paged, his could be remapped onto her account
        var statement = File.ReadAllBytes(Path.Combine(Repository.Root, "dev", "fixtures", "statement.mt940"));
        var annaUpload = (await anna.OkAsync(anna.UploadAsync("auszug.sta", statement))).GetProperty("id").GetGuid();
        var benUpload = await ben.OkAsync(ben.UploadAsync("auszug.sta", statement));
        var annaUploadRun = await app.Db.ScalarAsync<Guid>("select id from import_runs where user_id = $1 and upload_id = $2", CancellationToken.None, anna.Id, annaUpload);
        var mapping = (Guid to) => new { accounts = new[] { new { sourceKey = benUpload.GetProperty("accounts")[0].GetProperty("sourceKey").GetString(), accountId = to } } };
        // what he makes himself is his: a new group is not one of hers
        var benGroup = (await ben.OkAsync(ben.Post("/api/groups", new { name = "Bens Gruppe" }))).GetProperty("id").GetGuid();
        Assert.Equal(ben.Id, await app.Db.ScalarAsync<Guid>("select user_id from account_groups where id = $1", CancellationToken.None, benGroup));
        var before = (await SnapshotAsync(anna.Id), await SnapshotAsync(ben.Id));

        // reading: nothing of Anna's on any page of his lists, also when he continues from one of her cursors; her account as a filter is not found
        Guid[] hers = [annaGroup, annaDefault, annaAccount, annaEmpty, annaBooking, annaOlder, annaApplied.Id, annaPlanned.Id, annaUploadRun];
        var listed = new List<Guid>();
        foreach (var list in new[] { "/api/groups", "/api/accounts", "/api/bookings", "/api/imports" })
        {
            listed.AddRange(await WalkAsync(ben, list, null));
            var annasCursor = (await anna.OkAsync(anna.Get($"{list}?limit=1"))).GetProperty("next").GetString();
            listed.AddRange(await WalkAsync(ben, list, annasCursor));
        }
        Assert.Contains(benGroup, listed);
        Assert.Contains(benAccount, listed);
        Assert.Contains(benBooking, listed);
        Assert.Contains(benRun.Id, listed);
        Assert.Empty(listed.Intersect(hers));
        await NotFound(ben.Get($"/api/bookings?accountId={annaAccount}"));
        await NotFound(ben.Get($"/api/bookings?accountId={annaAccount}&limit=1&cursor=" + Uri.EscapeDataString(
            (await anna.OkAsync(anna.Get($"/api/bookings?limit=1"))).GetProperty("next").GetString()!)));

        // her rows by their ids
        await NotFound(ben.Put($"/api/groups/{annaGroup}", new { name = "taken" }));
        await NotFound(ben.Delete($"/api/groups/{annaGroup}"));
        await NotFound(ben.Delete($"/api/groups/{annaDefault}"));                     // not "conflict": that would tell him it is somebody's default group
        await NotFound(ben.Put($"/api/accounts/{annaAccount}", new { name = "taken", kind = "current" }));
        await NotFound(ben.Post($"/api/accounts/{annaAccount}/hide"));
        await NotFound(ben.Post($"/api/accounts/{annaAccount}/show"));
        await NotFound(ben.Delete($"/api/accounts/{annaEmpty}"));
        await NotFound(ben.Delete($"/api/accounts/{annaAccount}"));                   // not "has bookings" either
        await NotFound(ben.Post($"/api/accounts/{annaAccount}/balances", new { amount = 1m, currency = "EUR", asOf = "2026-11-01" }));
        await NotFound(ben.Post("/api/bookings", new { accountId = annaAccount, day = "2026-11-02", amount = -1m, currency = "EUR" }));
        await NotFound(ben.Put($"/api/bookings/{annaBooking}", new { note = "taken", isIgnored = true }));
        await NotFound(ben.Delete($"/api/bookings/{annaBooking}"));
        await NotFound(ben.Post($"/api/imports/{annaPlanned.Id}/apply", new { digest = annaPlanned.Digest }));
        await NotFound(ben.Post($"/api/imports/{annaApplied.Id}/rollback"));
        await NotFound(ben.Put($"/api/imports/{annaUpload}/accounts", mapping(benAccount)));
        await NotFound(ben.Get($"/api/balances/day-ends?accountId={annaAccount}&days=2026-11-01"));
        await NotFound(ben.Get($"/api/bookings?accountId={annaAccount}&q=x"));
        await NotFound(ben.Get($"/api/imports/{annaUpload}/rows"));
        await NotFound(ben.Get($"/api/imports/{annaUpload}/rows?show=refused&limit=1"));

        // her rows named from his own: the composite keys refuse them
        await NotFound(ben.Post("/api/accounts", new { name = "x", kind = "current", currency = "EUR", groupId = annaGroup }));
        await NotFound(ben.Post("/api/accounts", new { name = "x", kind = "current", currency = "EUR", countsAsId = annaAccount }));
        await NotFound(ben.Put($"/api/accounts/{benAccount}", new { name = "x", kind = "current", groupId = annaGroup }));
        await NotFound(ben.Put($"/api/accounts/{benAccount}", new { name = "x", kind = "current", countsAsId = annaAccount }));
        await NotFound(ben.Post("/api/bookings", new { accountId = benAccount, day = "2026-11-02", amount = 1m, currency = "EUR", refundOfId = annaBooking }));
        await NotFound(ben.Put($"/api/bookings/{benBooking}", new { refundOfId = annaBooking }));
        await NotFound(ben.UploadAsync("konto.csv", File.ReadAllBytes(Path.Combine(Repository.Root, "dev", "fixtures", "bookings.csv")),
            ("roles", "booking_day,amount,currency,counterparty,purpose"), ("accountId", annaAccount.ToString())));
        await NotFound(ben.UploadAsync("auszug.sta", statement, ("accountId", annaAccount.ToString())));
        await NotFound(ben.Put($"/api/imports/{benUpload.GetProperty("id").GetGuid()}/accounts", mapping(annaAccount)));
        var import = await app.Services.GetRequiredService<Finance.Imports.ImportStore>().PlanAsync(ben.Id, Upload(), Rows.Source(Rows.Row("2026-10-22", -1m)), annaAccount);
        Assert.Equal(Base.Core.ErrorKind.NotFound, import.Error?.Kind);              // a dry run onto her account: refused by the composite key

        // nothing changed on either side: her rows are untouched, and none of his calls left a row or a pointer behind
        Assert.Equal(before, (await SnapshotAsync(anna.Id), await SnapshotAsync(ben.Id)));
    }

    /// <summary>
    /// Every route of the bank, from Ben's side: Anna's profile, connections, bank accounts and the state of her connect are not his, also where he
    /// names them from his own rows. Nothing of hers changes, and her state is still hers to use.
    /// </summary>
    [Fact]
    public async Task Ben_gets_nothing_of_Annas_bank_connection()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        app.Bank.Reset();
        await anna.Put("/api/instance-settings/bank.redirect_url", new { value = app.Bank.Redirect });
        await anna.Put("/api/instance-settings/bank.base_url", new { value = "http://fake-bank:8090" });
        var banks = app.Services.GetRequiredService<Finance.Banks.BankStore>();
        await banks.SaveProfileAsync(anna.Id, app.Bank.AppId, app.Bank.PrivateKeyPem, "sandbox", true, CancellationToken.None);
        await anna.OkAsync(anna.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var annasState = app.Bank.LastState!;                                      // a connect of hers that is still open
        await anna.OkAsync(anna.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var connection = await anna.OkAsync(anna.Post("/api/bank/connect/finish", new { state = app.Bank.LastState, code = FakeBank.Code }));
        var annaConnection = connection.GetProperty("id").GetGuid();
        var annaBankAccount = connection.GetProperty("accounts")[0].GetProperty("id").GetGuid();
        var annaAccount = await anna.AccountAsync("Annas leeres Konto");
        var benAccount = await ben.AccountAsync("Bens Konto");
        var before = await BankSnapshotAsync(anna.Id);

        // Ben has no application of his own: he sees none of hers, and can do nothing with hers
        Assert.False((await ben.OkAsync(ben.Get("/api/bank/profile"))).TryGetProperty("appId", out _));
        await NotFound(ben.Post("/api/bank/profile/verify"));
        await NotFound(ben.Delete("/api/bank/profile"));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, (await ben.Get("/api/bank/institutions?country=DE")).Status);
        Assert.Equal("bank.no_profile", (await ben.Get("/api/bank/institutions?country=DE")).Body.GetProperty("error").GetString());
        Assert.Equal("bank.no_profile", (await ben.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" })).Body.GetProperty("error").GetString());
        // her connection: not in his lists (also from her cursor), not by id, not changed, not removed
        Assert.Empty((await ben.OkAsync(ben.Get("/api/bank/connections"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await ben.OkAsync(ben.Get("/api/bank/connections?cursor=" + Uri.EscapeDataString(Base.Core.Cursor.Encode(Guid.Empty.ToString()))))).GetProperty("items").EnumerateArray());
        await NotFound(ben.Get($"/api/bank/connections/{annaConnection}"));
        await NotFound(ben.Put($"/api/bank/connections/{annaConnection}/accounts", new { accounts = new object[] { new { bankAccountId = annaBankAccount, choice = "skip" } } }));
        await NotFound(ben.Delete($"/api/bank/connections/{annaConnection}"));
        // her bank account or her account named from his own side
        await banks.SaveProfileAsync(ben.Id, app.Bank.AppId, app.Bank.PrivateKeyPem, "sandbox", true, CancellationToken.None);
        await ben.OkAsync(ben.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var bensState = app.Bank.LastState!;
        var bens = await ben.OkAsync(ben.Post("/api/bank/connect/finish", new { state = bensState, code = FakeBank.Code }));
        var benConnection = bens.GetProperty("id").GetGuid();
        var benBankAccount = bens.GetProperty("accounts")[0].GetProperty("id").GetGuid();
        await NotFound(ben.Put($"/api/bank/connections/{benConnection}/accounts", new { accounts = new object[] { new { bankAccountId = annaBankAccount, choice = "new" } } }));
        await NotFound(ben.Put($"/api/bank/connections/{benConnection}/accounts", new { accounts = new object[] { new { bankAccountId = benBankAccount, choice = "existing", accountId = annaAccount } } }));
        await NotFound(ben.Put($"/api/bank/connections/{annaConnection}/accounts", new { accounts = new object[] { new { bankAccountId = benBankAccount, choice = "skip" } } }));
        // her open state: he cannot use it, and it does not tell him that it exists
        var refused = await ben.Post("/api/bank/connect/finish", new { state = annasState, code = FakeBank.Code });
        Assert.Equal((System.Net.HttpStatusCode.BadRequest, "bank.state_invalid"), (refused.Status, refused.Body.GetProperty("error").GetString()));
        Assert.Equal(before, await BankSnapshotAsync(anna.Id));
        var hers = await anna.OkAsync(anna.Post("/api/bank/connect/finish", new { state = annasState, code = FakeBank.Code }));
        Assert.Equal("active", hers.GetProperty("state").GetString());           // still hers to use
        Assert.NotEqual(benAccount, annaAccount);
        // the removal of his own profile touches nothing of hers
        await ben.Delete($"/api/bank/connections/{benConnection}");
        await app.Db.ExecAsync("delete from bank_connections where user_id = $1", CancellationToken.None, ben.Id);
        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await ben.Delete("/api/bank/profile")).Status);
        Assert.Equal(app.Bank.AppId, (await anna.OkAsync(anna.Get("/api/bank/profile"))).GetProperty("appId").GetString());
    }

    /// <summary>Ben cannot make the bank be read, see its runs or refresh an account for Anna: the answer is the one of an id that does not exist, and nothing is asked of the provider.</summary>
    [Fact]
    public async Task Ben_cannot_make_Annas_bank_be_read_or_see_her_runs()
    {
        FinanceApp.SkipIfMissing();
        var ben = app.Ben;
        var anna = await BankKit.LinkedAsync(app);
        BankKit.Rows(app, BankKit.Tx("ER-1", "2026-11-20", -12.5m));
        await BankKit.SyncAsync(app, anna);
        var (asked, runs) = (app.Bank.Calls.Length, await app.Db.ScalarAsync<long>("select count(*) from bank_sync_runs where user_id = $1", CancellationToken.None, anna.Person.Id));
        var before = await BankSnapshotAsync(anna.Person.Id);

        await NotFound(ben.Post($"/api/bank/connections/{anna.ConnectionId}/sync"));
        await NotFound(ben.Get($"/api/bank/connections/{anna.ConnectionId}/runs"));
        await NotFound(ben.Post($"/api/accounts/{anna.AccountId}/refresh"));
        await NotFound(ben.Post($"/api/accounts/{Guid.NewGuid()}/refresh"));

        Assert.Equal((asked, runs), (app.Bank.Calls.Length, await app.Db.ScalarAsync<long>("select count(*) from bank_sync_runs where user_id = $1", CancellationToken.None, anna.Person.Id)));
        Assert.Equal(before, await BankSnapshotAsync(anna.Person.Id));
        Assert.Equal(1, (await anna.Person.OkAsync(anna.Person.Get($"/api/bank/connections/{anna.ConnectionId}/runs"))).GetProperty("items").GetArrayLength());       // hers, still
    }

    /// <summary>
    /// The FinTS routes from Ben's side (ARCHITECTURE 6.9): Anna's connection waits for a TAN with its challenge parked, and Ben, with a password of his own,
    /// gets "not found" for the challenge, a TAN, a poll, a cancel and a new PIN, and for a read of it. Nothing is asked of the bank, and her secret and her
    /// parked challenge are the same afterwards. His own FinTS bank is his: it is not hers to see either.
    /// </summary>
    [Fact]
    public async Task Ben_gets_nothing_of_Annas_FinTS_bank_and_cannot_answer_her_TAN()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        app.FinTs.Reset();
        app.FinTs.TanAtTransactions = true;
        Assert.Equal(HttpStatusCode.NoContent, (await anna.Put("/api/instance-settings/bank.fints_product_id", new { value = "TEST-PRODUCT-ID" })).Status);
        var hash = await new Base.Accounts.PasswordHasher().HashAsync(FinanceApp.Password);
        await app.Db.ExecAsync("update users set password_hash = $2 where id = $1", CancellationToken.None, ben.Id, hash);
        var connect = await anna.OkAsync(anna.Post("/api/bank/fints/connect", new { login = FakeFinTsBank.Login, pin = FakeFinTsBank.FirstPin, current = FinanceApp.Password }));
        var id = connect.GetProperty("id").GetGuid();
        var bankAccounts = connect.GetProperty("connection").GetProperty("accounts").EnumerateArray().Select(a => new { bankAccountId = a.GetProperty("id").GetGuid(), choice = "new" }).ToArray();
        await anna.OkAsync(anna.Put($"/api/bank/connections/{id}/accounts", new { accounts = bankAccounts }));
        await anna.OkAsync(anna.Post($"/api/bank/connections/{id}/sync"));                    // stops at a TAN: the challenge is parked
        var (before, asked) = (await BankSnapshotAsync(anna.Id), app.FinTs.Requests.Count);

        await NotFound(ben.Get($"/api/bank/connections/{id}/challenge"));
        await NotFound(ben.Post($"/api/bank/connections/{id}/tan", new { tan = FakeFinTsBank.TanCode }));
        await NotFound(ben.Post($"/api/bank/connections/{id}/poll"));
        await NotFound(ben.Post($"/api/bank/connections/{id}/cancel"));
        await NotFound(ben.Put($"/api/bank/connections/{id}/pin", new { pin = "99999", current = FinanceApp.Password }));
        await NotFound(ben.Post($"/api/bank/connections/{id}/sync"));
        await NotFound(ben.Delete($"/api/bank/connections/{id}"));
        // an Enable Banking connection is not a FinTS one: its id is "not found" on the FinTS routes, for its own person too
        var other = await BankKit.LinkedAsync(app);
        await app.Db.ExecAsync("update users set password_hash = $2 where id = $1", CancellationToken.None, other.Person.Id, hash);
        await NotFound(other.Person.Get($"/api/bank/connections/{other.ConnectionId}/challenge"));
        await NotFound(other.Person.Post($"/api/bank/connections/{other.ConnectionId}/tan", new { tan = "123456" }));
        await NotFound(other.Person.Put($"/api/bank/connections/{other.ConnectionId}/pin", new { pin = "99999", current = FinanceApp.Password }));

        Assert.Equal((before, asked), (await BankSnapshotAsync(anna.Id), app.FinTs.Requests.Count));
        Assert.Contains("TAN", (await anna.OkAsync(anna.Get($"/api/bank/connections/{id}/challenge"))).GetProperty("text").GetString());       // hers, still
        // the one FinTS bank a person has is theirs: Ben's own connection is not Anna's, and hers does not count as his
        app.FinTs.TanAtTransactions = false;
        var bens = await ben.OkAsync(ben.Post("/api/bank/fints/connect", new { login = FakeFinTsBank.Login, pin = FakeFinTsBank.FirstPin, current = FinanceApp.Password }));
        Assert.NotEqual(id, bens.GetProperty("id").GetGuid());
        await NotFound(anna.Post($"/api/bank/connections/{bens.GetProperty("id").GetGuid()}/cancel"));
        await app.Db.ExecAsync("delete from bank_connections where user_id = $1", CancellationToken.None, ben.Id);
    }

    private async Task<string> BankSnapshotAsync(Guid userId)
    {
        var rows = new List<string>();
        foreach (var table in new[] { "bank_profiles", "bank_connections", "bank_accounts", "bank_callbacks", "accounts" })
            rows.AddRange(await app.Db.QueryAsync($"select row_to_json(t)::text from {table} t where user_id = $1 order by 1", r => r.GetString(0), CancellationToken.None, userId));
        return string.Join("\n", rows);
    }

    [Theory]
    [InlineData("update accounts set group_id = $3 where user_id = $1 and id = $2")]
    [InlineData("update accounts set counts_as_id = $3 where user_id = $1 and id = $2")]
    [InlineData("insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at) values (gen_random_uuid(), $1, $3, 1, 'EUR', 'entered', 'manual', '2026-11-01', now())")]
    [InlineData("insert into bookings (id, user_id, account_id, key, status, amount, currency, first_seen_at, updated_at) values (gen_random_uuid(), $1, $3, 'manual:x', 'booked', 1, 'EUR', now(), now())")]
    [InlineData("update bookings set refund_of_id = $3 where user_id = $1")]
    public async Task The_database_itself_refuses_a_pointer_to_a_row_of_somebody_else(string sql)
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var annaGroup = (await anna.OkAsync(anna.Post("/api/groups", new { name = "Annas Gruppe" }))).GetProperty("id").GetGuid();
        var annaAccount = await anna.AccountAsync("Annas Konto", groupId: annaGroup);
        var annaBooking = await anna.BookingAsync(annaAccount, "2026-11-01", -1m);
        var benAccount = await ben.AccountAsync("Bens Konto");
        await ben.BookingAsync(benAccount, "2026-11-01", -1m);
        var target = sql.Contains("group_id") ? annaGroup : sql.Contains("refund_of_id") ? annaBooking : annaAccount;

        var e = await Assert.ThrowsAsync<PostgresException>(() => app.Db.ExecAsync(sql, CancellationToken.None, ben.Id, benAccount, target));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, e.SqlState);
    }

    /// <summary>A dry run of a file through the store: the upload that makes one from a file comes with slice 1d.</summary>
    private async Task<Finance.Imports.PlannedRun> PlanAsync(Person person, Guid account, params Finance.Imports.Candidate[] rows) =>
        (await app.Services.GetRequiredService<Finance.Imports.ImportStore>().PlanAsync(person.Id, Upload(), Rows.Source(rows), account)).Value;

    private static Finance.Imports.ImportUpload Upload() => new(Guid.CreateVersion7(), "csv", "konto.csv", new byte[32], null);

    /// <summary>Every id on every page of a list, one row per page, starting after <paramref name="cursor"/>.</summary>
    private static async Task<List<Guid>> WalkAsync(Person person, string list, string? cursor)
    {
        var ids = new List<Guid>();
        do
        {
            var page = await person.OkAsync(person.Get($"{list}?limit=1" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))));
            ids.AddRange(page.GetProperty("items").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()));
            cursor = page.TryGetProperty("next", out var next) ? next.GetString() : null;
        }
        while (cursor is not null);
        return ids;
    }

    private static async Task NotFound(Task<(HttpStatusCode Status, System.Text.Json.JsonElement Body)> call)
    {
        var (status, body) = await call;
        Assert.True(status == HttpStatusCode.NotFound, $"expected 404, got {(int)status}: {body}");
        Assert.Equal("not_found", body.GetProperty("error").GetString());
    }

    /// <summary>Everything of a person as text, to compare before and after.</summary>
    private async Task<string> SnapshotAsync(Guid userId)
    {
        var rows = new List<string>();
        foreach (var table in new[] { "account_groups", "accounts", "balances", "bookings", "booking_lines", "import_runs", "import_effects", "import_sources" })
            rows.AddRange(await app.Db.QueryAsync($"select row_to_json(t)::text from {table} t where user_id = $1 order by 1", r => r.GetString(0), CancellationToken.None, userId));
        return string.Join("\n", rows);
    }
}
