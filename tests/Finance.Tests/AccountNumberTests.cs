using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Data;
using Finance.Accounts;
using Finance.Tests.Fixtures;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>The whole IBAN and the BIC of an account (migration 078): kept only when its owner asks for it, sealed, shown to nobody else and in no file. The numbers are built from invented bank codes or are the public sample.</summary>
public class AccountNumberTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Bic = "BEISPDEFFXX";

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    private static async Task<(HttpStatusCode Status, string Html)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    private Task<Person> PersonAsync() => app.NewPersonAsync("iban" + Guid.NewGuid().ToString("N")[..6]);

    private async Task<(bool Keep, byte[]? Sealed, string? Bic)> StoredAsync(Guid account) =>
        (await app.Db.QueryAsync("select keep_iban, iban_sealed, bic from accounts where id = $1", r => (r.GetBoolean(0), r.IsDBNull(1) ? null : r.GetFieldValue<byte[]>(1), r.IsDBNull(2) ? null : r.GetString(2)), None, account))[0];

    /// <summary>The sample with one check digit off.</summary>
    private static readonly string Wrong = FinanzguruWorkbook.SampleIban.Replace("DE89", "DE88", StringComparison.Ordinal);

    [Fact]
    public void An_IBAN_is_known_by_its_check_digits()
    {
        Assert.True(AccountIds.IsIban(FinanzguruWorkbook.SampleIban));
        Assert.False(AccountIds.IsIban(Wrong));
        Assert.True(AccountIds.IsIban("GB82WEST12345698765432"));          // the public British sample: letters count as 10 to 35
        Assert.False(AccountIds.IsIban("532013000"));
    }

    [Fact]
    public void The_answer_of_a_bank_gives_IBAN_and_BIC_and_what_is_no_IBAN_gives_none()
    {
        static (string?, string?) Of(string json) => AccountIds.NumberOf(JsonDocument.Parse(json).RootElement);
        Assert.Equal((FinanzguruWorkbook.SampleIban, Bic), Of($$"""{ "account_id": { "iban": "{{FinanzguruWorkbook.SampleIban}}" }, "account_servicer": { "bic_fi": "beispdeffxx" } }"""));
        Assert.Equal((FinanzguruWorkbook.SampleIban, null), Of($$"""{ "account_id": null, "all_account_ids": [ { "identification": "erika@example.com" }, { "identification": "{{FinanzguruWorkbook.SampleIban}}" } ] }"""));
        Assert.Equal((null, null), Of("""{ "account_id": { "iban": "DE00" }, "account_servicer": { "bic_fi": "kurz" } }"""));
        Assert.Equal((null, null), Of("[]"));
    }

    [Fact]
    public async Task What_the_owner_types_is_kept_sealed_only_when_asked_for_and_only_the_owner_sees_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Girokonto Nummer");
        var (edit, place) = ($"/accounts/{account}/edit", $"/accounts/{account}/details?part=details");
        (string, string)[] Fields(params (string, string)[] more) => [("name", "Girokonto Nummer"), ("kind", "current"), ("institution", "Beispielbank"), .. more];

        // not asked for: the token and the last four characters, as always
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, edit, Fields(("iban", FinanzguruWorkbook.SampleIban)))).Status);
        Assert.Equal((false, null, null), await StoredAsync(account));
        Assert.DoesNotContain(FinanzguruWorkbook.SampleIban, (await GetAsync(p, place)).Html);

        // a slip of the pen is said, nothing is written
        var wrong = await PostAsync(p, edit, Fields(("iban", Wrong), ("bic", "BEISP"), ("keepIban", "1")));
        Assert.Contains("Diese IBAN stimmt nicht", wrong.Html);
        Assert.Contains("Eine BIC hat 8 oder 11 Zeichen", wrong.Html);
        Assert.False((await StoredAsync(account)).Keep);

        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, edit, Fields(("iban", "de89 3704 0044 0532 0130 00"), ("bic", "beispdeffxx"), ("keepIban", "1")))).Status);
        var kept = await StoredAsync(account);
        Assert.True(kept.Keep);
        Assert.Equal(Bic, kept.Bic);
        Assert.DoesNotContain("0532013000", Encoding.UTF8.GetString(kept.Sealed!));
        Assert.Contains($"data-iban=\"{FinanzguruWorkbook.SampleIban}\"", (await GetAsync(p, place)).Html);
        Assert.Equal($"/accounts/{account}/details", (await p.RawGetAsync("/first/account", withCookie: true)).Headers.Location?.ToString());
        Assert.DoesNotContain(FinanzguruWorkbook.SampleIban, (await GetAsync(p, "/accounts")).Html);

        // in no list, no answer of a tool and no export; another person finds nothing
        Assert.DoesNotContain("0532013000", (await p.OkAsync(p.Get("/api/accounts"))).ToString());
        var zip = ExportKit.Unzip(await app.ExportAsync(p));
        Assert.All(zip.Where(f => f.Key.StartsWith("data/", StringComparison.Ordinal)), f => Assert.DoesNotContain("0532013000", Encoding.UTF8.GetString(f.Value)));
        Assert.Contains($"\"bic\":\"{Bic}\"", Assert.Single(zip.Lines("data/accounts.ndjson")).Replace(" ", ""));
        var stranger = await PersonAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(stranger, place)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(stranger, $"/accounts/{account}/details", ("what", "iban"))).Status);
        Assert.True((await StoredAsync(account)).Keep);

        // a sealed value opens only in its own row
        var other = await p.AccountAsync("Zweites Nummer");
        await app.Db.ExecAsync("update accounts set keep_iban = true, iban_sealed = $2 where id = $1", None, other, kept.Sealed!);
        Assert.DoesNotContain("0532013000", (await GetAsync(p, $"/accounts/{other}/details?part=details")).Html);

        // an empty field leaves it, another reference that is no IBAN does not leave the old number behind
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, edit, Fields(("bic", Bic), ("keepIban", "1")))).Status);
        Assert.NotNull((await StoredAsync(account)).Sealed);
        await p.OkAsync(p.Put($"/api/accounts/{account}", new { name = "Girokonto Nummer", kind = "current", iban = "123456789" }));
        Assert.Null((await StoredAsync(account)).Sealed);

        // the switch off deletes all of it
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, edit, Fields(("iban", FinanzguruWorkbook.SampleIban), ("keepIban", "1")))).Status);
        Assert.NotNull((await StoredAsync(account)).Sealed);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/accounts/{account}/details", ("what", "iban"))).Status);
        Assert.Equal((false, null, null), await StoredAsync(account));
    }

    [Fact]
    public async Task A_bank_is_asked_for_the_number_when_the_owner_wants_it_and_another_number_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        var asked = 0;
        app.Bank.Override = call =>
        {
            if (!call.Path.EndsWith("/details", StringComparison.Ordinal)) return null;
            asked++;
            var body = new JsonObject { ["uid"] = Uid, ["account_id"] = new JsonObject { ["iban"] = FinanzguruWorkbook.SampleIban }, ["account_servicer"] = new JsonObject { ["bic_fi"] = Bic } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        };
        await SyncAsync(app, link);
        Assert.Equal((false, null, null), await StoredAsync(link.AccountId));                 // read, and not kept
        await SyncAsync(app, link);
        Assert.Equal(1, asked);                                                              // the details are asked once

        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(link.Person, $"/accounts/{link.AccountId}/details", ("what", "iban"), ("keepIban", "1"))).Status);
        Assert.Contains("nächsten Abruf", (await GetAsync(link.Person, $"/accounts/{link.AccountId}/details?part=details")).Html);
        await SyncAsync(app, link);
        await SyncAsync(app, link);
        Assert.Equal(2, asked);                                                              // once more, and then no longer
        Assert.Contains(FinanzguruWorkbook.SampleIban, (await GetAsync(link.Person, $"/accounts/{link.AccountId}/details?part=details")).Html);
        Assert.Equal(Bic, (await StoredAsync(link.AccountId)).Bic);

        var other = await PostAsync(link.Person, $"/accounts/{link.AccountId}/edit", ("name", "Girokonto"), ("ownKind", "current"), ("iban", AccountIds.GermanIban("60070080", "1818181818")), ("keepIban", "1"));
        Assert.Contains("andere IBAN", other.Html);
        Assert.Contains(FinanzguruWorkbook.SampleIban, (await GetAsync(link.Person, $"/accounts/{link.AccountId}/details?part=details")).Html);
    }

    [Fact]
    public async Task The_choice_of_a_banks_accounts_asks_whether_the_numbers_are_kept()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        app.Bank.SessionBody = Session(FakeBank.SessionId);
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var made = await person.OkAsync(person.Post("/api/bank/connect/finish", new { state = app.Bank.LastState, code = FakeBank.Code }));
        var (id, bankAccount) = (made.GetProperty("id").GetGuid(), made.GetProperty("accounts")[0].GetProperty("id").GetGuid());
        Assert.Contains("name=\"keepIban\"", (await GetAsync(person, $"/settings/banks/choose/{id}")).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(person, $"/settings/banks/choose/{id}", ($"a.{bankAccount:N}", "new"), ("keepIban", "1"))).Status);
        Assert.True((await StoredAsync(await app.Db.ScalarAsync<Guid>("select account_id from bank_accounts where id = $1", None, bankAccount))).Keep);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_import_keeps_the_numbers_of_its_accounts_when_asked(bool keep)
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var iban = AccountIds.GermanIban("60070080", keep ? "1717171717" : "1616161616");
        var dry = await p.OkAsync(p.UploadAsync("finanzguru.xlsx", FinanzguruWorkbook.Create(
            FinanzguruWorkbook.Row("12.09.2026", -10m, "Laden Beispiel", "Einkauf", "Lebensmittel", "Supermarkt", "fg-n" + keep, reference: iban, referenceName: "Nummer aus Datei"))));
        Assert.DoesNotContain(iban[4..], dry.ToString());                                       // the dry run only says that there is one
        var (id, run) = (dry.GetProperty("id").GetGuid(), dry.GetProperty("accounts")[0]);
        Assert.Contains("name=\"keepIban\"", (await GetAsync(p, $"/settings/import/{id}?step=review")).Html);
        List<(string, string)> fields = [("_form", "apply"), ("run.0", run.GetProperty("runId").GetString()!), ("digest.0", run.GetProperty("digest").GetString()!)];
        if (keep) fields.Add(("keepIban", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/settings/import/{id}", [.. fields])).Status);
        var account = Guid.Empty;
        for (var i = 0; i < 100 && account == Guid.Empty; i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            account = await app.Db.ScalarAsync<Guid>("select id from accounts where user_id = $1 and name = 'Nummer aus Datei'", None, p.Id);
        }
        Assert.Equal((keep, keep), ((await StoredAsync(account)).Keep, (await StoredAsync(account)).Sealed is not null));
        Assert.Equal(keep, (await GetAsync(p, $"/accounts/{account}/details?part=details")).Html.Contains(iban, StringComparison.Ordinal));
    }
}
