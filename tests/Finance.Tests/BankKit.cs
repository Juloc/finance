using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Data;
using Finance.Audit;
using Finance.Banks;
using Finance.Banks.EnableBanking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Finance.Tests;

/// <summary>A connection a test made and chose: the person's way into the sync (its ids), and the account that fills it.</summary>
internal sealed record Linked(Person Person, Guid ConnectionId, Guid BankAccountId, Guid AccountId);

/// <summary>
/// What the tests of the sync share: a person with an application at the fake provider, one connected account (<c>uid-1</c>) chosen as a new
/// account, invented rows in the shape the provider sends them, and the sync with a clock a test moves. All data is invented (SEC-06).
/// </summary>
internal static class BankKit
{
    public const string Uid = "uid-1";

    /// <summary>The installation's two addresses, a clean fake, and a person with an application.</summary>
    public static async Task<Person> PersonWithProfileAsync(FinanceApp app)
    {
        app.Bank.Reset();
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.redirect_url", new { value = app.Bank.Redirect })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.base_url", new { value = "http://fake-bank:8090" })).Status);
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        await app.Services.GetRequiredService<BankStore>().SaveProfileAsync(person.Id, app.Bank.AppId, app.Bank.PrivateKeyPem, "sandbox", true, CancellationToken.None);
        return person;
    }

    public static JsonObject Session(string sessionId) => new()
    {
        ["session_id"] = sessionId,
        ["access"] = new JsonObject { ["valid_until"] = DateTimeOffset.UtcNow.AddDays(180).ToString("O") },
        ["accounts_data"] = new JsonArray(new JsonObject
        {
            ["uid"] = Uid, ["identification_hash"] = "hash-1", ["product"] = "Girokonto", ["currency"] = "EUR", ["cash_account_type"] = "CACC",
            ["account_id"] = new JsonObject { ["iban"] = Fixtures.FinanzguruWorkbook.SampleIban },
        }),
    };

    /// <summary>Connects through the callback and chooses the one account as a new one: the connection is due at once.</summary>
    public static async Task<Linked> LinkedAsync(FinanceApp app, string sessionId = FakeBank.SessionId, object? renews = null)
    {
        var person = await PersonWithProfileAsync(app);
        return await ConnectAsync(app, person, sessionId, renews);
    }

    public static async Task<Linked> ConnectAsync(FinanceApp app, Person person, string sessionId = FakeBank.SessionId, object? renews = null)
    {
        app.Bank.SessionBody = Session(sessionId);
        await person.OkAsync(person.Post("/api/bank/connect", renews ?? new { institution = "Beispielbank", country = "DE" }));
        var connection = await person.OkAsync(person.Post("/api/bank/connect/finish", new { state = app.Bank.LastState, code = FakeBank.Code }));
        var (id, bankAccount) = (connection.GetProperty("id").GetGuid(), connection.GetProperty("accounts")[0].GetProperty("id").GetGuid());
        if (connection.GetProperty("accounts")[0].TryGetProperty("accountId", out var moved) && moved.ValueKind == JsonValueKind.String)
            return new(person, id, bankAccount, moved.GetGuid());      // a renewal moved the account along
        var chosen = await person.OkAsync(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new[] { new { bankAccountId = bankAccount, choice = "new" } } }));
        return new(person, id, bankAccount, chosen.GetProperty("accounts")[0].GetProperty("accountId").GetGuid());
    }

    /// <summary>A transaction as the provider sends it. A debit has a negative <paramref name="amount"/>; a row without a <paramref name="reference"/> is one of a bank that gives none.</summary>
    public static JsonObject Tx(string? reference, string day, decimal amount, string counterparty = "Bäckerei Beispiel", string status = "BOOK", string purpose = "Brötchen")
    {
        var row = new JsonObject
        {
            ["transaction_amount"] = new JsonObject { ["currency"] = "EUR", ["amount"] = Math.Abs(amount).ToString(System.Globalization.CultureInfo.InvariantCulture) },
            ["credit_debit_indicator"] = amount < 0 ? "DBIT" : "CRDT", ["status"] = status, ["value_date"] = day, ["transaction_date"] = day,
            [amount < 0 ? "creditor" : "debtor"] = new JsonObject { ["name"] = counterparty }, ["remittance_information"] = new JsonArray(purpose),
        };
        if (status == "BOOK") row["booking_date"] = day;
        if (reference is not null) row["entry_reference"] = reference;
        return row;
    }

    public static JsonArray BalanceList(string booked, string? available = null)
    {
        var list = new JsonArray(Balance("CLBD", booked));
        if (available is not null) list.Add(Balance("ITAV", available));
        return list;
    }

    private static JsonObject Balance(string type, string amount) => new()
    {
        ["balance_type"] = type, ["balance_amount"] = new JsonObject { ["currency"] = "EUR", ["amount"] = amount }, ["reference_date"] = DateTime.Now.ToString("yyyy-MM-dd"),
    };

    /// <summary>A failure of the provider, as the fake's <see cref="FakeBank.Override"/> answers it.</summary>
    public static HttpResponseMessage Reply(HttpStatusCode status, string code = "UPSTREAM", string? retryAfter = null)
    {
        var reply = new HttpResponseMessage(status) { Content = new StringContent(JsonSerializer.Serialize(new { error_code = code }), System.Text.Encoding.UTF8, "application/json") };
        if (retryAfter is not null) reply.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return reply;
    }

    public static bool IsTransactions(BankCall call) => call.Path.Contains("/transactions", StringComparison.Ordinal);

    public static void Rows(FinanceApp app, params JsonObject[] rows) => app.Bank.Transactions[Uid] = [.. rows];

    /// <summary>The sync with its own clock, built from the app's parts: a test can move a week in a line without moving the sessions of the app itself.</summary>
    public static BankSyncService Service(FinanceApp app, TimeProvider time, out BankSyncStore store)
    {
        var s = app.Services;
        store = new BankSyncStore(app.Db, s.GetRequiredService<SecretBox>(), new AppAuditStore(time), s.GetRequiredService<Finance.Bookings.BookingWriter>(), s.GetRequiredService<Finance.Categories.Assigner>(), s.GetRequiredService<Finance.Transfers.TransferService>(), time);
        return new(s.GetRequiredService<BankStore>(), store, s.GetRequiredService<Finance.Accounts.AccountIdStore>(), s.GetRequiredService<EbClient>(), s.GetRequiredService<IbanToken>(), s.GetRequiredService<BankConfig>(), s.GetRequiredService<Finance.Banks.FinTs.FinTsSyncService>(), s.GetRequiredService<Finance.Sources.SourceStore>(), time,
            s.GetRequiredService<ILogger<BankSyncService>>(), app.Days(time), s.GetRequiredService<Finance.Jobs.PersonStop>());
    }

    public static async Task<SyncSummary> SyncAsync(FinanceApp app, Linked link, string trigger = "manual", TimeProvider? time = null)
    {
        var result = await Service(app, time ?? TimeProvider.System, out _).SyncAsync(link.Person.Id, link.ConnectionId, trigger, null, null, CancellationToken.None);
        Assert.True(result.Ok, result.Error?.Code);
        return result.Value;
    }

    public static int Count(SyncSummary s, string name) => s.Counts.TryGetProperty(name, out var n) ? n.GetInt32() : 0;

    public static async Task<List<(Guid Id, string Key, string Status, decimal Amount, string Counterparty, DateTimeOffset UpdatedAt)>> BookingsAsync(FinanceApp app, Guid accountId) =>
        await app.Db.QueryAsync("select id, key, status, amount, counterparty, updated_at from bookings where account_id = $1 order by key", r => (r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetString(4), r.GetFieldValue<DateTimeOffset>(5)),
            CancellationToken.None, accountId);
}
