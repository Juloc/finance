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
        "GET /api/accounts/totals?currency",
        "GET /api/loans", "GET /api/loans/{id:guid}", "POST /api/loans", "PUT /api/loans/{id:guid}", "DELETE /api/loans/{id:guid}", "POST /api/loans/{id:guid}/balances", "GET /api/loans/{id:guid}/schedule", "POST /api/loans/{id:guid}/contract",
        "GET /api/assets", "GET /api/assets/{id:guid}", "POST /api/assets", "PUT /api/assets/{id:guid}", "DELETE /api/assets/{id:guid}", "POST /api/assets/{id:guid}/valuations", "DELETE /api/assets/{id:guid}/valuations/{valuationId:guid}", "PUT /api/assets/{id:guid}/debts", "PUT /api/assets/{id:guid}/contracts",
        "GET /api/depots?currency", "GET /api/depots/{accountId:guid}?on&currency", "GET /api/depots/{accountId:guid}/trades?limit&cursor", "POST /api/depots/{accountId:guid}/trades", "PUT /api/depots/{accountId:guid}/trades/{id:guid}",
        "DELETE /api/depots/{accountId:guid}/trades/{id:guid}", "GET /api/depots/{accountId:guid}/proposals", "POST /api/depots/{accountId:guid}/proposals/accept", "POST /api/depots/{accountId:guid}/proposals/dismiss",
        "GET /api/depots/{accountId:guid}/performance?from&to&securityId", "GET /api/securities", "PUT /api/securities/{id:guid}", "DELETE /api/securities/{id:guid}", "POST /api/securities/{id:guid}/prices", "POST /api/depots/prices/refresh",
        "GET /api/wealth?currency", "GET /api/wealth/history?from&to&step&currency&parts", "GET /api/rates/status", "GET /api/rates?on&currencies", "POST /api/accounts/{id:guid}/hide", "POST /api/accounts/{id:guid}/show", "POST /api/accounts/{id:guid}/count", "POST /api/accounts/{id:guid}/uncount", "POST /api/accounts/{id:guid}/balances",
        "GET /api/bookings?accountId&q&direction&from&to&categoryIds&merchantId&collectionId&contractId&unconfirmed&transfers&past&counted&uncategorised&accountIds&notSavings&min&max&limit&cursor", "GET /api/balances/day-ends?accountId&currency&days", "POST /api/bookings", "PUT /api/bookings/{id:guid}", "DELETE /api/bookings/{id:guid}",
        "GET /api/imports?limit&cursor", "POST /api/imports/{id:guid}/apply", "POST /api/imports/{id:guid}/replay", "POST /api/imports/{id:guid}/rollback",
        "POST /api/imports", "PUT /api/imports/{id:guid}/accounts", "GET /api/imports/{id:guid}/rows?show&limit&cursor",
        "GET /api/bank/profile", "PUT /api/bank/profile", "POST /api/bank/profile/verify", "DELETE /api/bank/profile", "GET /api/bank/institutions?country",
        "POST /api/bank/connect", "POST /api/bank/connect/finish", "GET /api/bank/connections?limit&cursor", "GET /api/bank/connections/{id:guid}",
        "PUT /api/bank/connections/{id:guid}/accounts", "DELETE /api/bank/connections/{id:guid}",
        "POST /api/bank/connections/{id:guid}/sync", "GET /api/bank/connections/{id:guid}/runs?limit", "POST /api/accounts/{id:guid}/refresh",
        "GET /api/categories", "POST /api/categories", "PUT /api/categories/{id:guid}", "DELETE /api/categories/{id:guid}", "POST /api/categories/{id:guid}/merge", "POST /api/categories/{id:guid}/move",
        "GET /api/rules", "POST /api/rules", "PUT /api/rules/{id:guid}", "DELETE /api/rules/{id:guid}", "POST /api/rules/{id:guid}/move", "POST /api/rules/preview", "POST /api/rules/reapply",
        "PUT /api/bookings/{id:guid}/category", "GET /api/bookings/{id:guid}/learn-preview?categoryId", "POST /api/bookings/bulk",
        "GET /api/merchants?lite", "GET /api/merchants/proposals", "POST /api/merchants", "GET /api/merchants/{id:guid}", "PUT /api/merchants/{id:guid}", "DELETE /api/merchants/{id:guid}",
        "POST /api/merchants/{id:guid}/merge", "POST /api/merchants/{id:guid}/spellings", "DELETE /api/merchants/{id:guid}/spellings?spelling", "POST /api/merchants/{id:guid}/proposals",
        "GET /api/merchants/{id:guid}/picture?v", "PUT /api/merchants/{id:guid}/picture", "DELETE /api/merchants/{id:guid}/picture", "POST /api/merchants/{id:guid}/picture/fetch",
        // the picture of a bank is the installation's, no row of a person
        "GET /api/banks/pictures/{key}?v",
        "GET /api/bookings/{id:guid}", "PUT /api/bookings/{id:guid}/lines", "PUT /api/bookings/{id:guid}/collections", "PUT /api/bookings/{id:guid}/transfer", "PUT /api/bookings/{id:guid}/refund-of",
        "GET /api/bookings/{id:guid}/refund-candidates", "POST /api/bookings/{id:guid}/refund-candidates/dismiss",
        "GET /api/collections", "POST /api/collections", "GET /api/collections/{id:guid}", "PUT /api/collections/{id:guid}", "DELETE /api/collections/{id:guid}",
        "POST /api/collections/{id:guid}/bookings", "POST /api/collections/{id:guid}/bookings/remove",
        "GET /api/transfers/candidates", "POST /api/transfers/link", "POST /api/transfers/unlink", "POST /api/transfers/detect", "POST /api/transfers/dismiss", "GET /api/transfers/rules", "DELETE /api/transfers/rules/{id:guid}",
        "GET /api/contracts?state", "GET /api/contracts/summary", "GET /api/contracts/{id:guid}", "POST /api/contracts", "PUT /api/contracts/{id:guid}", "DELETE /api/contracts/{id:guid}",
        "GET /api/contracts/proposals", "POST /api/contracts/proposals/accept", "POST /api/contracts/proposals/dismiss", "POST /api/contracts/merge",
        "GET /api/contracts/price-changes", "POST /api/contracts/price-changes/{id:guid}/confirm", "POST /api/contracts/price-changes/{id:guid}/ignore", "PUT /api/bookings/{id:guid}/contract",
        "GET /api/budgets?at", "GET /api/budgets/{id:guid}?at", "POST /api/budgets", "PUT /api/budgets/{id:guid}", "DELETE /api/budgets/{id:guid}", "POST /api/budgets/suggest",
        "GET /api/budgets/{id:guid}/bookings?at&limit&cursor",
        "GET /api/analysis?period&at&from&to&accounts&collection&compare&currency",
        "GET /api/forecast?to&accounts&skip&extra&step&currency", "GET /api/forecast/day?day&to&accounts&skip&extra&currency",
        "GET /api/hints?limit&cursor", "POST /api/hints/dismiss", "GET /api/start",
        "GET /api/bookings/ahead?from&accountId&q&direction&categoryIds&contractId&limit&cursor",
        // sharing (ARCHITECTURE 17): the routes that manage it and the ones a guest may use are held in four roles by ShareIsolationTests, the other routes by its probe of all of them
        "GET /api/accounts/{id:guid}/shares", "POST /api/accounts/{id:guid}/shares", "PUT /api/accounts/{id:guid}/shares/{personId:guid}", "DELETE /api/accounts/{id:guid}/shares/{personId:guid}",
        "GET /api/shares", "GET /api/shares/incoming", "GET /api/shares/categories?accountId", "GET /api/shares/merchants?accountId", "POST /api/shares/{accountId:guid}/accept", "DELETE /api/shares/{accountId:guid}/mine",
        "PUT /api/bookings/{id:guid}/note",
        "GET /api/jobs/{id:guid}", "GET /api/export/info", "POST /api/export", "POST /api/export/import/plan", "POST /api/export/import/apply?digest",
        // taxes (ARCHITECTURE 20.6): TaxApiTests holds each of them from Ben's side; the probe of ShareIsolationTests meets all of them
        "GET /api/tax/settings", "PUT /api/tax/settings", "GET /api/tax/catalog?year", "GET /api/tax/years/{year:int}", "GET /api/tax/candidates?year&code&status&cursor&limit", "POST /api/tax/years/{year:int}/analyse",
        "PUT /api/tax/candidates/{id:guid}", "POST /api/tax/candidates", "POST /api/tax/candidates/bulk", "GET /api/tax/mappings", "DELETE /api/tax/mappings/{id:guid}", "POST /api/tax/years/{year:int}/export", "DELETE /api/tax/data",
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

        // what moved to services answers through them (ServiceRoutes), the rest is still mapped: together they are what is covered below
        Assert.Equal(Covered.Order(), own.Concat(ServiceRoutes.Addresses).Concat(ServiceRoutes.PlanAddresses).Concat(ServiceRoutes.WealthAddresses).Concat(ServiceRoutes.ShareAddresses).Concat(ServiceRoutes.AnalysisAddresses).Concat(ServiceRoutes.TaxAddresses).Concat(ServiceRoutes.StartAddresses).Concat(ServiceRoutes.DepotAddresses).Order());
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
            // the lists of Konten come whole (no cursor to continue from); the others page, and one of hers is no way into his
            if (list is "/api/groups" or "/api/accounts") continue;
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
        await NotFound(ben.Post($"/api/accounts/{annaAccount}/count"));
        await NotFound(ben.Post($"/api/accounts/{annaAccount}/uncount"));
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
        var connect = await anna.OkAsync(anna.Post("/api/bank/fints/connect", new { login = FakeFinTsBank.Login, pin = FakeFinTsBank.FirstPin }));
        var id = connect.GetProperty("id").GetGuid();
        var bankAccounts = connect.GetProperty("connection").GetProperty("accounts").EnumerateArray().Select(a => new { bankAccountId = a.GetProperty("id").GetGuid(), choice = "new" }).ToArray();
        await anna.OkAsync(anna.Put($"/api/bank/connections/{id}/accounts", new { accounts = bankAccounts }));
        await anna.OkAsync(anna.Post($"/api/bank/connections/{id}/sync"));                    // stops at a TAN: the challenge is parked
        var (before, asked) = (await BankSnapshotAsync(anna.Id), app.FinTs.Requests.Count);

        await NotFound(ben.Get($"/api/bank/connections/{id}/challenge"));
        await NotFound(ben.Post($"/api/bank/connections/{id}/tan", new { tan = FakeFinTsBank.TanCode }));
        await NotFound(ben.Post($"/api/bank/connections/{id}/poll"));
        await NotFound(ben.Post($"/api/bank/connections/{id}/cancel"));
        await NotFound(ben.Put($"/api/bank/connections/{id}/pin", new { pin = FakeFinTsBank.ChangedPin }));
        await NotFound(ben.Post($"/api/bank/connections/{id}/sync"));
        await NotFound(ben.Delete($"/api/bank/connections/{id}"));
        // an Enable Banking connection is not a FinTS one: its id is "not found" on the FinTS routes, for its own person too
        var other = await BankKit.LinkedAsync(app);
        await app.Db.ExecAsync("update users set password_hash = $2 where id = $1", CancellationToken.None, other.Person.Id, hash);
        await NotFound(other.Person.Get($"/api/bank/connections/{other.ConnectionId}/challenge"));
        await NotFound(other.Person.Post($"/api/bank/connections/{other.ConnectionId}/tan", new { tan = "123456" }));
        await NotFound(other.Person.Put($"/api/bank/connections/{other.ConnectionId}/pin", new { pin = FakeFinTsBank.ChangedPin }));

        Assert.Equal((before, asked), (await BankSnapshotAsync(anna.Id), app.FinTs.Requests.Count));
        Assert.Contains("TAN", (await anna.OkAsync(anna.Get($"/api/bank/connections/{id}/challenge"))).GetProperty("text").GetString());       // hers, still
        // the one FinTS bank a person has is theirs: Ben's own connection is not Anna's, and hers does not count as his
        app.FinTs.TanAtTransactions = false;
        var bens = await ben.OkAsync(ben.Post("/api/bank/fints/connect", new { login = FakeFinTsBank.Login, pin = FakeFinTsBank.FirstPin }));
        Assert.NotEqual(id, bens.GetProperty("id").GetGuid());
        await NotFound(anna.Post($"/api/bank/connections/{bens.GetProperty("id").GetGuid()}/cancel"));
        await app.Db.ExecAsync("delete from bank_connections where user_id = $1", CancellationToken.None, ben.Id);
    }

    /// <summary>
    /// The categories, the rules and a person's act on a booking's category, from Ben's side: Anna's tree, rules and bookings are not his, also where he names them
    /// from his own rows, and nothing of hers changes. His own tree is his: made apart, with other ids.
    /// </summary>
    [Fact]
    public async Task Ben_gets_nothing_of_Annas_categories_and_rules_and_cannot_name_them_from_his_own_rows()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var annaTree = (await anna.OkAsync(anna.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        var benTree = (await ben.OkAsync(ben.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        var annaCustom = (await anna.OkAsync(anna.Post("/api/categories", new { name = "Annas eigene" }))).GetProperty("id").GetGuid();
        var annaRule = (await anna.OkAsync(anna.Post("/api/rules", new { matchField = "counterparty", pattern = "Kiosk", categoryId = annaTree["leisure"] }))).GetProperty("id").GetGuid();
        var annaAccount = await anna.AccountAsync("Annas Konto");
        var annaBooking = await anna.BookingAsync(annaAccount, "2026-11-01", -12.34m, "Kiosk Ecke");
        var benAccount = await ben.AccountAsync("Bens Konto");
        var benBooking = await ben.BookingAsync(benAccount, "2026-11-01", -1m, "Kiosk Ecke");
        var before = (await AssignmentSnapshotAsync(anna.Id), await AssignmentSnapshotAsync(ben.Id));

        Assert.Empty(annaTree.Values.Intersect(benTree.Values));                          // his tree is made apart
        Assert.DoesNotContain(annaCustom, (await ben.OkAsync(ben.Get("/api/categories"))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));
        Assert.Empty((await ben.OkAsync(ben.Get("/api/rules"))).GetProperty("items").EnumerateArray());
        // her rows by their ids
        await NotFound(ben.Put($"/api/categories/{annaCustom}", new { name = "taken" }));
        await NotFound(ben.Delete($"/api/categories/{annaCustom}"));
        await NotFound(ben.Post($"/api/categories/{annaCustom}/move", new { direction = "up" }));
        await NotFound(ben.Post($"/api/categories/{annaCustom}/merge", new { targetId = benTree["leisure"] }));
        await NotFound(ben.Put($"/api/rules/{annaRule}", new { matchField = "counterparty", pattern = "x", categoryId = benTree["leisure"] }));
        await NotFound(ben.Delete($"/api/rules/{annaRule}"));
        await NotFound(ben.Post($"/api/rules/{annaRule}/move", new { direction = "down" }));
        await NotFound(ben.Put($"/api/bookings/{annaBooking}/category", new { categoryId = benTree["leisure"] }));
        await NotFound(ben.Get($"/api/bookings/{annaBooking}/learn-preview?categoryId={benTree["leisure"]}"));
        // her rows named from his own: the composite keys refuse them
        await NotFound(ben.Post("/api/categories", new { name = "x", parentId = annaTree["food"] }));
        await NotFound(ben.Put($"/api/categories/{benTree["food"]}", new { name = "x", parentId = annaTree["housing"] }));
        await NotFound(ben.Post($"/api/categories/{benTree["leisure"]}/merge", new { targetId = annaCustom }));
        await NotFound(ben.Post("/api/rules", new { matchField = "counterparty", pattern = "x", categoryId = annaTree["leisure"] }));
        await NotFound(ben.Put($"/api/bookings/{benBooking}/category", new { categoryId = annaTree["leisure"] }));
        await NotFound(ben.Get($"/api/bookings?categoryIds={annaTree["leisure"]}"));
        await NotFound(ben.Get($"/api/bookings?merchantId={Guid.NewGuid()}"));
        // a bulk call names ids that are not his: counted, never named, nothing changes
        var bulk = await ben.OkAsync(ben.Post("/api/bookings/bulk", new { ids = new[] { annaBooking, benBooking }, action = "category", categoryId = benTree["leisure"] }));
        await NotFound(ben.Post("/api/bookings/bulk", new { ids = new[] { benBooking }, action = "category", categoryId = annaTree["leisure"] }));
        Assert.Equal((1, 0, 1), (bulk.GetProperty("changed").GetInt32(), bulk.GetProperty("unchanged").GetInt32(), bulk.GetProperty("notFound").GetInt32()));
        // what he does for himself changes nothing of hers
        await ben.OkAsync(ben.Post("/api/rules/reapply", new { dryRun = false }));

        var (annaAfter, benAfter) = (await AssignmentSnapshotAsync(anna.Id), await AssignmentSnapshotAsync(ben.Id));
        Assert.Equal(before.Item1, annaAfter);
        Assert.NotEqual(before.Item2, benAfter);                                            // only his own booking took his category
        Assert.Equal(benTree["leisure"], await app.Db.ScalarAsync<Guid>("select category_id from bookings where id = $1", CancellationToken.None, benBooking));
    }

    /// <summary>
    /// The merchants and their pictures from Ben's side: Anna's merchant, its spellings, its picture and its proposals are not his, also where he names them from his
    /// own rows (a rule, a merge, a filter), the picture is served to nobody but its owner, and the fetch for her merchant asks no website.
    /// </summary>
    [Fact]
    public async Task Ben_gets_nothing_of_Annas_merchants_and_pictures_and_cannot_name_them_from_his_own_rows()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var annaMerchant = (await anna.OkAsync(anna.Post("/api/merchants", new { name = "Annas Kiosk" }))).GetProperty("merchant").GetProperty("id").GetGuid();
        var benMerchant = (await ben.OkAsync(ben.Post("/api/merchants", new { name = "Bens Kiosk" }))).GetProperty("merchant").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await anna.PutBytesAsync($"/api/merchants/{annaMerchant}/picture", Images.RealPng(64))).StatusCode);
        var benTree = (await ben.OkAsync(ben.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "leisure").GetProperty("id").GetGuid();
        var before = (await MerchantSnapshotAsync(anna.Id), await MerchantSnapshotAsync(ben.Id));
        app.Logos.Reset();

        var hers = (await ben.OkAsync(ben.Get("/api/merchants"))).GetProperty("items").EnumerateArray().Select(m => m.GetProperty("id").GetGuid()).ToArray();
        await NotFound(ben.Get($"/api/merchants/{annaMerchant}"));
        await NotFound(ben.Put($"/api/merchants/{annaMerchant}", new { name = "taken" }));
        await NotFound(ben.Delete($"/api/merchants/{annaMerchant}"));
        await NotFound(ben.Post($"/api/merchants/{annaMerchant}/spellings", new { text = "KIOSK" }));
        await NotFound(ben.Delete($"/api/merchants/{annaMerchant}/spellings?spelling=ANNAS%20KIOSK"));
        await NotFound(ben.Post($"/api/merchants/{annaMerchant}/proposals", new { spelling = "KIOSK", accept = true }));
        await NotFound(ben.Post($"/api/merchants/{annaMerchant}/merge", new { targetId = benMerchant }));
        await NotFound(ben.Post($"/api/merchants/{benMerchant}/merge", new { targetId = annaMerchant }));
        await NotFound(ben.Get($"/api/merchants/{annaMerchant}/picture"));
        Assert.Equal(HttpStatusCode.NotFound, (await ben.PutBytesAsync($"/api/merchants/{annaMerchant}/picture", Images.RealPng(64))).StatusCode);
        await NotFound(ben.Delete($"/api/merchants/{annaMerchant}/picture"));
        await NotFound(ben.Post($"/api/merchants/{annaMerchant}/picture/fetch", new { domain = "annas-kiosk.example" }));
        await NotFound(ben.Post("/api/rules", new { matchField = "merchant", merchantId = annaMerchant, categoryId = benTree }));
        await NotFound(ben.Post("/api/merchants", new { name = "x", categoryId = Guid.NewGuid() }));
        await NotFound(ben.Get($"/api/bookings?merchantId={annaMerchant}"));

        Assert.DoesNotContain(annaMerchant, hers);
        Assert.Contains(benMerchant, hers);
        Assert.Empty(app.Logos.Asked);                                                              // the fetch for her merchant asked no website
        Assert.Equal(before, (await MerchantSnapshotAsync(anna.Id), await MerchantSnapshotAsync(ben.Id)));
        Assert.Equal(HttpStatusCode.OK, (await anna.RawGetAsync($"/api/merchants/{annaMerchant}/picture", withCookie: true)).StatusCode);        // hers, still
    }

    /// <summary>
    /// Collections, transfers, refunds and split lines from Ben's side: Anna's collections, her transfer rules and legs, her bookings as originals or as legs, and her
    /// accounts are not his, also where he names them from his own rows. Nothing of hers changes.
    /// </summary>
    [Fact]
    public async Task Ben_gets_nothing_of_Annas_collections_transfers_refunds_and_lines_and_cannot_name_them_from_his_own_rows()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var (annaA, annaB) = (await anna.AccountAsync("Annas Giro"), await anna.AccountAsync("Annas Sparen"));
        var (annaOut, annaIn) = (await anna.BookingAsync(annaA, "2026-11-01", -40m, "Dauerauftrag"), await anna.BookingAsync(annaB, "2026-11-01", 40m, "Von Giro"));
        var annaRefund = await anna.BookingAsync(annaA, "2026-11-03", 5m, "Rückgabe");
        var annaSplit = await anna.BookingAsync(annaA, "2026-11-04", -10m, "Einkauf");
        await anna.DoneAsync(anna.Post("/api/transfers/link", new { firstId = annaOut, secondId = annaIn }));
        var annaCollection = (await anna.OkAsync(anna.Post("/api/collections", new { name = "Annas Reise " + Guid.NewGuid().ToString("N")[..6] }))).GetProperty("id").GetGuid();
        await anna.OkAsync(anna.Post($"/api/collections/{annaCollection}/bookings", new { ids = new[] { annaSplit } }));
        var annaRule = (await anna.OkAsync(anna.Get("/api/transfers/rules"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        var benAccount = await ben.AccountAsync("Bens Konto");
        var (benOut, benIn) = (await ben.BookingAsync(benAccount, "2026-11-01", -40m, "Dauerauftrag"), await ben.BookingAsync(benAccount, "2026-11-02", 40m, "Rückgabe"));
        var benCollection = (await ben.OkAsync(ben.Post("/api/collections", new { name = "Bens Reise" }))).GetProperty("id").GetGuid();
        var before = (await AssignmentSnapshotAsync(anna.Id), await TransferSnapshotAsync(anna.Id), await TransferSnapshotAsync(ben.Id));

        Assert.DoesNotContain(annaCollection, (await ben.OkAsync(ben.Get("/api/collections"))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));
        Assert.Empty((await ben.OkAsync(ben.Get("/api/transfers/rules"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await ben.OkAsync(ben.Get("/api/transfers/candidates"))).GetProperty("items").EnumerateArray());
        // her rows by their ids
        await NotFound(ben.Get($"/api/collections/{annaCollection}"));
        await NotFound(ben.Put($"/api/collections/{annaCollection}", new { name = "taken" }));
        await NotFound(ben.Delete($"/api/collections/{annaCollection}"));
        await NotFound(ben.Post($"/api/collections/{annaCollection}/bookings", new { ids = new[] { benOut } }));
        await NotFound(ben.Post($"/api/collections/{annaCollection}/bookings/remove", new { ids = new[] { annaSplit } }));
        await NotFound(ben.Get($"/api/bookings?collectionId={annaCollection}"));
        await NotFound(ben.Get($"/api/bookings/{annaOut}"));
        await NotFound(ben.Put($"/api/bookings/{annaSplit}/lines", new { lines = new[] { new { amount = -4m, note = "" }, new { amount = -6m, note = "" } } }));
        await NotFound(ben.Put($"/api/bookings/{annaSplit}/collections", new { ids = new[] { benCollection } }));
        await NotFound(ben.Put($"/api/bookings/{annaOut}/transfer", new { mark = false }));
        await NotFound(ben.Put($"/api/bookings/{annaRefund}/refund-of", new { id = annaSplit }));
        await NotFound(ben.Get($"/api/bookings/{annaRefund}/refund-candidates"));
        await NotFound(ben.Post($"/api/bookings/{annaRefund}/refund-candidates/dismiss", new { originalId = annaSplit }));
        await NotFound(ben.Post("/api/transfers/unlink", new { id = annaOut }));
        await NotFound(ben.Delete($"/api/transfers/rules/{annaRule}"));
        // her rows named from his own: the composite keys refuse them
        await NotFound(ben.Put($"/api/bookings/{benOut}/collections", new { ids = new[] { annaCollection } }));
        await NotFound(ben.Post("/api/transfers/link", new { firstId = benOut, secondId = annaOut }));
        await NotFound(ben.Post("/api/transfers/link", new { firstId = annaOut, secondId = annaIn }));
        await NotFound(ben.Put($"/api/bookings/{benOut}/transfer", new { mark = true, targetAccountId = annaA }));
        await NotFound(ben.Put($"/api/bookings/{benIn}/refund-of", new { id = annaSplit }));
        await NotFound(ben.Post($"/api/bookings/{benIn}/refund-candidates/dismiss", new { originalId = annaSplit }));
        await NotFound(ben.Put($"/api/bookings/{benOut}/lines", new { lines = new object[] { new { amount = -10m, categoryId = Guid.NewGuid() }, new { amount = -30m } } }));
        var bulk = await ben.OkAsync(ben.Post("/api/bookings/bulk", new { ids = new[] { annaSplit, benOut }, action = "collection_add", collectionId = benCollection }));
        await NotFound(ben.Post("/api/bookings/bulk", new { ids = new[] { benOut }, action = "collection_add", collectionId = annaCollection }));
        Assert.Equal((1, 1), (bulk.GetProperty("changed").GetInt32(), bulk.GetProperty("notFound").GetInt32()));
        // what he does for himself changes nothing of hers
        await ben.OkAsync(ben.Post("/api/transfers/detect", new { apply = true }));

        Assert.Equal(before.Item1, await AssignmentSnapshotAsync(anna.Id));
        Assert.Equal(before.Item2, await TransferSnapshotAsync(anna.Id));
        Assert.NotEqual(before.Item3, await TransferSnapshotAsync(ben.Id));              // only his own booking joined his collection
    }

    [Theory]
    [InlineData("insert into booking_collections (user_id, collection_id, booking_id, added_at) select $1, $3, $2, now() where $2::uuid is not null")]
    [InlineData("insert into transfer_rules (id, user_id, account_id, counterparty_norm, direction, target_account_id, updated_at) select gen_random_uuid(), $1, (select id from accounts where user_id = $1 limit 1), 'X', 'in', $3, now() where $2::uuid is not null")]
    [InlineData("insert into transfer_rules (id, user_id, account_id, counterparty_norm, direction, updated_at) select gen_random_uuid(), $1, $3, 'X', 'in', now() where $2::uuid is not null")]
    [InlineData("insert into refund_dismissals (user_id, refund_id, original_id) values ($1, $2, $3)")]
    [InlineData("update bookings set refund_of_id = $3 where user_id = $1 and id = $2")]
    public async Task The_database_itself_refuses_a_collection_an_account_or_a_booking_of_somebody_else(string sql)
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var annaAccount = await anna.AccountAsync("Annas Konto");
        var annaBooking = await anna.BookingAsync(annaAccount, "2026-11-01", -1m);
        var annaCollection = (await anna.OkAsync(anna.Post("/api/collections", new { name = "Annas Liste " + Guid.NewGuid().ToString("N")[..6] }))).GetProperty("id").GetGuid();
        var benAccount = await ben.AccountAsync("Bens Konto");
        var benBooking = await ben.BookingAsync(benAccount, "2026-11-01", -1m);
        var target = sql.Contains("collection_id") ? annaCollection : sql.Contains("target_account_id") || sql.Contains("$3, 'X'") ? annaAccount : annaBooking;

        var e = await Assert.ThrowsAsync<PostgresException>(() => app.Db.ExecAsync(sql, CancellationToken.None, ben.Id, benBooking, target));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, e.SqlState);
    }

    private async Task<string> TransferSnapshotAsync(Guid userId)
    {
        var rows = new List<string>();
        foreach (var table in new[] { "collections", "booking_collections", "transfer_rules", "refund_dismissals", "bookings", "booking_lines" })
            rows.AddRange(await app.Db.QueryAsync($"select row_to_json(t)::text from {table} t where user_id = $1 order by 1", r => r.GetString(0), CancellationToken.None, userId));
        return string.Join("\n", rows);
    }

    [Theory]
    [InlineData("insert into merchant_spellings (id, user_id, merchant_id, spelling_norm, created_at) values (gen_random_uuid(), $1, $3, 'X', now())")]
    [InlineData("insert into merchant_pictures (merchant_id, user_id, content_type, bytes, sha256, width, height, source, created_at) select $3, $1, 'image/png', decode('00', 'hex'), decode('00', 'hex'), 1, 1, 'upload', now() where $2::uuid is not null")]
    [InlineData("insert into merchant_dismissals (user_id, merchant_id, spelling_norm) values ($1, $3, 'X')")]
    [InlineData("update bookings set merchant_id = $3 where user_id = $1 and id = $2")]
    [InlineData("insert into category_rules (id, user_id, origin, match_field, merchant_id, category_id, created_at, updated_at) values (gen_random_uuid(), $1, 'own', 'merchant', $3, (select id from categories where user_id = $1 limit 1), now(), now())")]
    public async Task The_database_itself_refuses_a_merchant_of_somebody_else(string sql)
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var annaMerchant = (await anna.OkAsync(anna.Post("/api/merchants", new { name = "Annas Laden " + Guid.NewGuid().ToString("N")[..6] }))).GetProperty("merchant").GetProperty("id").GetGuid();
        await ben.OkAsync(ben.Get("/api/categories"));
        var benBooking = await ben.BookingAsync(await ben.AccountAsync("Bens Konto"), "2026-11-01", -1m);

        var e = await Assert.ThrowsAsync<PostgresException>(() => app.Db.ExecAsync(sql, CancellationToken.None, ben.Id, benBooking, annaMerchant));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, e.SqlState);
    }

    private async Task<string> MerchantSnapshotAsync(Guid userId)
    {
        var rows = new List<string>();
        foreach (var table in new[] { "merchants", "merchant_spellings", "merchant_dismissals", "category_rules", "bookings" })
            rows.AddRange(await app.Db.QueryAsync($"select row_to_json(t)::text from {table} t where user_id = $1 order by 1", r => r.GetString(0), CancellationToken.None, userId));
        rows.AddRange(await app.Db.QueryAsync("select merchant_id::text || sha256::text from merchant_pictures where user_id = $1 order by 1", r => r.GetString(0), CancellationToken.None, userId));
        return string.Join("\n", rows);
    }

    [Theory]
    [InlineData("update bookings set category_id = $3, category_source = 'manual' where user_id = $1 and id = $2")]
    [InlineData("insert into category_rules (id, user_id, origin, match_field, category_id, created_at, updated_at) values (gen_random_uuid(), $1, 'own', 'any', $3, now(), now())")]
    [InlineData("insert into booking_lines (id, user_id, booking_id, amount, category_id) values (gen_random_uuid(), $1, $2, 1, $3)")]
    [InlineData("update categories set parent_id = $3 where user_id = $1 and id = (select id from categories where user_id = $1 limit 1)")]
    public async Task The_database_itself_refuses_a_category_of_somebody_else(string sql)
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var annaFood = (await anna.OkAsync(anna.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        await ben.OkAsync(ben.Get("/api/categories"));
        var benBooking = await ben.BookingAsync(await ben.AccountAsync("Bens Konto"), "2026-11-01", -1m);

        var e = await Assert.ThrowsAsync<PostgresException>(() => app.Db.ExecAsync(sql, CancellationToken.None, ben.Id, benBooking, annaFood));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, e.SqlState);
    }

    private async Task<string> AssignmentSnapshotAsync(Guid userId)
    {
        var rows = new List<string>();
        foreach (var table in new[] { "categories", "category_rules", "bookings", "booking_lines" })
            rows.AddRange(await app.Db.QueryAsync($"select row_to_json(t)::text from {table} t where user_id = $1 order by 1", r => r.GetString(0), CancellationToken.None, userId));
        return string.Join("\n", rows);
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

    /// <summary>
    /// The contracts from Ben's side (ARCHITECTURE 14.6): Anna's contract, its price change and its payments are not his, also where he names them from his own rows
    /// (a booking's link, a merge, a filter, an account or a category of hers on a contract), his proposals and his dismissals are his own, and nothing of hers changes.
    /// </summary>
    [Fact]
    public async Task Ben_gets_nothing_of_Annas_contracts_and_cannot_name_them_from_his_own_rows()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var day = DateOnly.FromDateTime(DateTime.Now).AddDays(-3).ToString("yyyy-MM-dd");
        var annaAccount = await anna.AccountAsync("Annas Vertragskonto");
        var annaBooking = await anna.BookingAsync(annaAccount, day, -9.99m, "Streaming Beispiel");
        var annaContract = (await anna.OkAsync(anna.Post("/api/contracts", new { name = "Streaming Beispiel", amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = day }))).GetProperty("id").GetGuid();
        var annaOther = (await anna.OkAsync(anna.Post("/api/contracts", new { name = "Zeitung Beispiel", amount = 5m, currency = "EUR", cycle = "monthly", anchorOn = day }))).GetProperty("id").GetGuid();
        var annaChange = Guid.NewGuid();
        await app.Db.ExecAsync("insert into contract_price_changes (id, user_id, contract_id, old_amount, new_amount, percent, detected_on, created_at) values ($1, $2, $3, 9.99, 12, 20.12, current_date, now())", CancellationToken.None, annaChange, anna.Id, annaContract);
        var annaCategory = (await anna.OkAsync(anna.Get("/api/categories"))).GetProperty("items").EnumerateArray().First().GetProperty("id").GetGuid();
        var benAccount = await ben.AccountAsync("Bens Vertragskonto");
        var benBooking = await ben.BookingAsync(benAccount, day, -9.99m, "Streaming Beispiel");
        var benContract = (await ben.OkAsync(ben.Post("/api/contracts", new { name = "Strom Beispiel", amount = 50m, currency = "EUR", cycle = "monthly", anchorOn = day }))).GetProperty("id").GetGuid();
        var before = (await ContractSnapshotAsync(anna.Id), await ContractSnapshotAsync(ben.Id));

        // reading: nothing of hers in his lists, his own proposals and sums are his
        Assert.Contains(benContract, (await ben.OkAsync(ben.Get("/api/contracts"))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));
        Assert.DoesNotContain(annaContract, (await ben.OkAsync(ben.Get("/api/contracts"))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));
        Assert.Empty((await ben.OkAsync(ben.Get("/api/contracts/price-changes"))).GetProperty("items").EnumerateArray());
        Assert.Equal((await ben.OkAsync(ben.Get("/api/contracts?state=active"))).GetProperty("items").GetArrayLength(), (await ben.OkAsync(ben.Get("/api/contracts/summary"))).GetProperty("items")[0].GetProperty("contracts").GetInt32());
        // her rows by their ids
        await NotFound(ben.Get($"/api/contracts/{annaContract}"));
        await NotFound(ben.Put($"/api/contracts/{annaContract}", new { name = "taken", amount = 1m, currency = "EUR", cycle = "monthly", anchorOn = day }));
        await NotFound(ben.Delete($"/api/contracts/{annaContract}"));
        await NotFound(ben.Post($"/api/contracts/price-changes/{annaChange}/confirm"));
        await NotFound(ben.Post($"/api/contracts/price-changes/{annaChange}/ignore"));
        await NotFound(ben.Put($"/api/bookings/{annaBooking}/contract", new { contractId = benContract }));
        await NotFound(ben.Put($"/api/bookings/{annaBooking}/contract", new { none = true }));
        await NotFound(ben.Get($"/api/bookings?contractId={annaContract}"));
        // her rows named from his own: the composite keys refuse them
        await NotFound(ben.Put($"/api/bookings/{benBooking}/contract", new { contractId = annaContract }));
        await NotFound(ben.Post("/api/contracts/merge", new { survivorId = benContract, absorbedIds = new[] { annaContract }, preview = false }));
        await NotFound(ben.Post("/api/contracts/merge", new { survivorId = annaContract, absorbedIds = new[] { benContract }, preview = true }));
        await NotFound(ben.Post("/api/contracts", new { name = "x", amount = 1m, currency = "EUR", cycle = "monthly", anchorOn = day, accountId = annaAccount }));
        await NotFound(ben.Post("/api/contracts", new { name = "x", amount = 1m, currency = "EUR", cycle = "monthly", anchorOn = day, categoryId = annaCategory }));
        await NotFound(ben.Put($"/api/contracts/{benContract}", new { name = "x", amount = 1m, currency = "EUR", cycle = "monthly", anchorOn = day, accountId = annaAccount }));
        // a dismissal is written for him only, and a proposal of the same provider is still hers
        foreach (var ago in new[] { 95, 65, 34, 4 }) await ben.BookingAsync(benAccount, DateOnly.FromDateTime(DateTime.Now).AddDays(-ago).ToString("yyyy-MM-dd"), -8m, "Fernsehen Beispiel");     // a proposal of his own: only one that is there can be dismissed
        await ben.DoneAsync(ben.Post("/api/contracts/proposals/dismiss", new { providerKey = "FERNSEHEN BEISPIEL", currency = "EUR" }));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from contract_dismissals where user_id = $1", CancellationToken.None, ben.Id));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from contract_dismissals where user_id = $1", CancellationToken.None, anna.Id));
        Assert.Equal(HttpStatusCode.Conflict, (await ben.Post("/api/contracts/proposals/accept", new { providerKey = "STREAMING BEISPIEL", currency = "EUR", direction = "expense", cycle = "monthly", interval = 1, amount = 9.99m })).Status);

        Assert.Equal(before.Item1, await ContractSnapshotAsync(anna.Id));
        Assert.NotEqual(before.Item2, await ContractSnapshotAsync(ben.Id));              // only his own dismissal was written
        _ = annaOther;
    }

    /// <summary>The budgets from Ben's side (ARCHITECTURE 14.6): Anna's budget, its counted bookings and its scope are not his, and a scope that names her rows is refused from his own budget and his own suggestion.</summary>
    [Fact]
    public async Task Ben_gets_nothing_of_Annas_budgets_and_cannot_name_her_rows_in_a_scope()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var annaAccount = await anna.AccountAsync("Annas Budgetkonto");
        var annaTree = (await anna.OkAsync(anna.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        var annaCollection = (await anna.OkAsync(anna.Post("/api/collections", new { name = "Annas Sammlung " + Guid.NewGuid().ToString("N")[..6] }))).GetProperty("id").GetGuid();
        var annaBudget = (await anna.OkAsync(anna.Post("/api/budgets", new { name = "Annas Essen", amount = 100m, currency = "EUR", period = "monthly", categories = new[] { new { id = annaTree["food"], includeChildren = true } } }))).GetProperty("id").GetGuid();
        var benAccount = await ben.AccountAsync("Bens Budgetkonto");
        var benBudget = (await ben.OkAsync(ben.Post("/api/budgets", new { name = "Bens Alles", amount = 50m, currency = "EUR", period = "monthly" }))).GetProperty("id").GetGuid();
        var before = await BudgetSnapshotAsync(anna.Id);

        Assert.Equal([benBudget], (await ben.OkAsync(ben.Get("/api/budgets"))).GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetGuid()));
        await NotFound(ben.Get($"/api/budgets/{annaBudget}"));
        await NotFound(ben.Get($"/api/budgets/{annaBudget}?at=2026-11-15"));
        await NotFound(ben.Get($"/api/budgets/{annaBudget}/bookings"));
        await NotFound(ben.Put($"/api/budgets/{annaBudget}", new { name = "taken", amount = 1m, currency = "EUR", period = "monthly" }));
        await NotFound(ben.Delete($"/api/budgets/{annaBudget}"));
        // her rows named from his own budget, and from the suggestion
        var make = (string key, object value) => new Dictionary<string, object> { ["name"] = "x", ["amount"] = 1m, ["currency"] = "EUR", ["period"] = "monthly", [key] = value };
        await NotFound(ben.Post("/api/budgets", make("categories", new[] { new { id = annaTree["food"], includeChildren = true } })));
        await NotFound(ben.Post("/api/budgets", make("accounts", new[] { annaAccount })));
        await NotFound(ben.Post("/api/budgets", make("merchants", new[] { Guid.NewGuid() })));
        await NotFound(ben.Post("/api/budgets", make("collections", new[] { annaCollection })));
        await NotFound(ben.Put($"/api/budgets/{benBudget}", make("accounts", new[] { annaAccount })));
        await NotFound(ben.Post("/api/budgets/suggest", new { currency = "EUR", period = "monthly", accounts = new[] { annaAccount } }));
        await NotFound(ben.Post("/api/budgets/suggest", new { currency = "EUR", period = "monthly", categories = new[] { new { id = annaTree["food"], includeChildren = true } } }));
        _ = benAccount;

        Assert.Equal(before, await BudgetSnapshotAsync(anna.Id));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from budgets where user_id = $1", CancellationToken.None, ben.Id));
    }

    /// <summary>The future from Ben's side (ARCHITECTURE 14.6): his rows are his own, the pending bookings, contracts and budgets of Anna are not in them, and her account, category or contract as a filter is "not found".</summary>
    [Fact]
    public async Task Ben_gets_none_of_Annas_future_and_cannot_filter_by_her_rows()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var day = DateOnly.FromDateTime(DateTime.Now).AddDays(3).ToString("yyyy-MM-dd");
        var annaAccount = await anna.AccountAsync("Annas Zukunftskonto");
        var annaContract = (await anna.OkAsync(anna.Post("/api/contracts", new { name = "Annas Zukunft", amount = 7m, currency = "EUR", cycle = "monthly", anchorOn = day }))).GetProperty("id").GetGuid();
        await anna.OkAsync(anna.Post("/api/budgets", new { name = "Annas Rest", amount = 70m, currency = "EUR", period = "yearly" }));
        var annaCategory = (await anna.OkAsync(anna.Get("/api/categories"))).GetProperty("items").EnumerateArray().First().GetProperty("id").GetGuid();
        var benContract = (await ben.OkAsync(ben.Post("/api/contracts", new { name = "Bens Zukunft", amount = 3m, currency = "EUR", cycle = "monthly", anchorOn = day }))).GetProperty("id").GetGuid();

        var labels = (await ben.OkAsync(ben.Get("/api/bookings/ahead"))).GetProperty("items").EnumerateArray().Select(r => r.GetProperty("label").GetString()).Distinct().ToArray();
        Assert.Contains("Bens Zukunft", labels);      // his own rows are there, whatever else of his another test of this class made; none of hers
        Assert.DoesNotContain(labels, l => l!.StartsWith("Annas"));
        await NotFound(ben.Get($"/api/bookings/ahead?accountId={annaAccount}"));
        await NotFound(ben.Get($"/api/bookings/ahead?contractId={annaContract}"));
        await NotFound(ben.Get($"/api/bookings/ahead?categoryIds={annaCategory}"));
        // a cursor of hers leads nowhere in his list
        var annasCursor = (await anna.OkAsync(anna.Get("/api/bookings/ahead?limit=1"))).GetProperty("next").GetString();
        Assert.DoesNotContain("Annas", (await ben.OkAsync(ben.Get("/api/bookings/ahead?cursor=" + Uri.EscapeDataString(annasCursor!)))).ToString());
        _ = benContract;
    }

    private async Task<string> BudgetSnapshotAsync(Guid userId)
    {
        var rows = new List<string>();
        foreach (var table in new[] { "budgets", "budget_categories", "budget_accounts", "budget_merchants", "budget_collections" })
            rows.AddRange(await app.Db.QueryAsync($"select row_to_json(t)::text from {table} t where user_id = $1 order by 1", r => r.GetString(0), CancellationToken.None, userId));
        return string.Join("\n", rows);
    }

    private async Task<string> ContractSnapshotAsync(Guid userId)
    {
        var rows = new List<string>();
        foreach (var table in new[] { "contracts", "contract_price_changes", "contract_dismissals" })
            rows.AddRange(await app.Db.QueryAsync($"select row_to_json(t)::text from {table} t where user_id = $1 order by 1", r => r.GetString(0), CancellationToken.None, userId));
        rows.AddRange(await app.Db.QueryAsync("select id || ' ' || coalesce(contract_id::text, '') || ' ' || coalesce(contract_source, '') from bookings where user_id = $1 order by 1", r => r.GetString(0), CancellationToken.None, userId));
        return string.Join("\n", rows);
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
