using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Data;
using Finance.Accounts;
using Finance.Imports;
using Finance.Secrets;
using Finance.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>
/// Which account of the person each account of a Finanzguru file is, and what an account made from the file carries: an e-mail to a PayPal bank account that is not turned on yet (which the apply then turns on), an 18-digit
/// reference to the account with its IBAN, a name that two connections share to the one of the sibling's connection, and kind and bank of an account made from the file. All values are invented; IBANs are built here.
/// </summary>
public class ImportAccountsTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>A German IBAN of an invented bank code and number (built, never written out).</summary>
    private static string Iban(string bankCode, string number) => AccountIds.GermanIban(bankCode, number);

    [Fact]
    public void The_IBAN_of_a_bank_code_and_an_account_number_has_its_check_digits()
    {
        Assert.Equal(FinanzguruWorkbook.SampleIban, AccountIds.GermanIban("37040044", "0532013000"));
        Assert.Equal("37040044", AccountIds.BankCodeOf("370400440532013000"));
        Assert.Equal("37040044", AccountIds.BankCodeOf(FinanzguruWorkbook.SampleIban));
        Assert.Null(AccountIds.BankCodeOf("erika.beispiel@example.com"));
        var tokens = new IbanToken(Convert.ToBase64String(new byte[32]));
        var kinds = AccountIds.Candidates(tokens, "370400440532013000").Select(k => k.Via).ToArray();
        Assert.Equal(["acct", "iban", "account"], kinds);
        Assert.Equal(tokens.Of(FinanzguruWorkbook.SampleIban), AccountIds.Candidates(tokens, "370400440532013000").Single(k => k.Via == "iban").Token);
    }

    [Theory]
    [InlineData("Tagesgeld", "savings")]
    [InlineData("C24 PocketZINS Smart Beispiel", "savings")]
    [InlineData("Extra-Konto Urlaub", "savings")]
    [InlineData("Bargeld", "cash")]
    [InlineData("Visa Kreditkarte", "credit_card")]
    [InlineData("Girokonto", "current")]
    [InlineData("Euro - Konto", "current")]
    public void The_kind_of_an_account_made_from_a_file_comes_from_its_name(string name, string kind) => Assert.Equal(kind, AccountMatching.KindOf(name, false));

    [Fact]
    public void An_email_account_is_a_wallet() => Assert.Equal("wallet", AccountMatching.KindOf("erika.beispiel@example.com", true));

    private static Dictionary<string, string?> Row(string reference, string name, string id, decimal amount = -10m) =>
        FinanzguruWorkbook.Row("12.09.2026", amount, "Laden Beispiel", "Einkauf", "Lebensmittel", "Supermarkt", id, reference: reference, referenceName: name);

    private async Task<JsonElement> DryRunAsync(Person p, params Dictionary<string, string?>[] rows) =>
        await p.OkAsync(p.UploadAsync("finanzguru.xlsx", FinanzguruWorkbook.Create(rows)));

    private static JsonElement Account(JsonElement dry, string name) => dry.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("name").GetString() == name);

    /// <summary>A connection of the person with the accounts named (uid, name, IBAN or none), each turned on as a new account unless <paramref name="choose"/> is false; the bank account ids by name.</summary>
    private async Task<(Guid Connection, Dictionary<string, Guid> BankAccounts)> ConnectAsync(Person person, string session, bool choose, params (string Name, string? Iban)[] accounts)
    {
        var data = new JsonArray([.. accounts.Select((a, i) =>
        {
            var one = new JsonObject { ["uid"] = "uid-" + (i + 1), ["identification_hash"] = "hash-" + session + i, ["product"] = a.Name, ["currency"] = "EUR", ["cash_account_type"] = "CACC" };
            if (a.Iban is not null) one["account_id"] = new JsonObject { ["iban"] = a.Iban };
            return (JsonNode)one;
        })]);
        var body = Session(session);
        body["accounts_data"] = data;
        app.Bank.SessionBody = body;
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var made = await person.OkAsync(person.Post("/api/bank/connect/finish", new { state = app.Bank.LastState, code = FakeBank.Code }));
        var connection = made.GetProperty("id").GetGuid();
        var bank = made.GetProperty("accounts").EnumerateArray().GroupBy(a => a.GetProperty("displayName").GetString()!).ToDictionary(g => g.Key, g => g.First().GetProperty("id").GetGuid());
        if (choose)
            await person.OkAsync(person.Put($"/api/bank/connections/{connection}/accounts", new { accounts = bank.Values.Select(id => new { bankAccountId = id, choice = "new" }).ToArray() }));
        return (connection, bank);
    }

    private static async Task<string> PageAsync(Person p, string path) =>
        System.Net.WebUtility.HtmlDecode(await (await p.SendRawAsync(Person.Request(HttpMethod.Get, path, null, p.Cookie))).Content.ReadAsStringAsync());

    private Task<Guid> AccountOfAsync(Guid bankAccount) => app.Db.ScalarAsync<Guid>("select account_id from bank_accounts where id = $1", None, bankAccount);

    [Fact]
    public async Task An_email_account_goes_to_the_PayPal_bank_account_that_is_not_turned_on_and_the_apply_turns_it_on_with_the_currency_of_the_file()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var (connection, bank) = await ConnectAsync(person, "paypal-1", false, ("PayPal", null));
        await app.Db.ExecAsync("update bank_connections set institution = 'PayPal' where id = $1", None, connection);
        await app.Db.ExecAsync("update bank_accounts set currency = null, sync = false, account_id = null where id = $1", None, bank["PayPal"]);
        const string mail = "erika.beispiel@example.com";

        var dry = await DryRunAsync(person, Row(mail, mail, "fg-p1", -12.5m));
        var account = Account(dry, mail);
        Assert.Equal(bank["PayPal"], account.GetProperty("bankAccountId").GetGuid());
        Assert.Equal("provider", account.GetProperty("matchedBy").GetString());          // a suggestion, marked
        Assert.Equal("wallet", account.GetProperty("newKind").GetString());
        Assert.Null(await app.Db.ScalarAsync<Guid?>("select account_id from bank_accounts where id = $1", None, bank["PayPal"]));   // nothing turned on by looking
        var accountsStep = await PageAsync(person, "/settings/import/" + dry.GetProperty("id").GetGuid() + "?step=accounts&all=1");
        Assert.Contains("data-sub=\"wird beim Übernehmen eingeschaltet\"", accountsStep);
        Assert.DoesNotContain("noch nicht eingeschaltet", accountsStep);

        await person.OkAsync(person.Post($"/api/imports/{account.GetProperty("runId").GetGuid()}/apply", new { digest = account.GetProperty("digest").GetString() }));
        var made = await AccountOfAsync(bank["PayPal"]);
        var row = (await app.Db.QueryAsync("select kind, currency, source from accounts where id = $1", r => (r.GetString(0), r.GetString(1).Trim(), r.GetString(2)), None, made)).Single();
        Assert.Equal(("wallet", "EUR", "enable_banking"), row);
        Assert.Equal((true, "EUR"), (await app.Db.QueryAsync("select sync, currency from bank_accounts where id = $1", r => (r.GetBoolean(0), r.GetString(1).Trim()), None, bank["PayPal"])).Single());
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1", None, made));
    }

    [Fact]
    public async Task A_not_turned_on_bank_account_can_be_chosen_by_the_person_too()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var (_, bank) = await ConnectAsync(person, "off-1", false, ("Sparbuch Beispiel", null));
        await app.Db.ExecAsync("update bank_accounts set currency = null, sync = false, account_id = null where id = $1", None, bank["Sparbuch Beispiel"]);
        var other = Iban("10020030", "0123456789");

        var dry = await DryRunAsync(person, Row(other, "Sparen", "fg-o1"));
        var source = Account(dry, "Sparen").GetProperty("sourceKey").GetString();
        Assert.False(Account(dry, "Sparen").TryGetProperty("bankAccountId", out _));
        var mapped = await person.OkAsync(person.Put($"/api/imports/{dry.GetProperty("id").GetGuid()}/accounts", new { accounts = new[] { new { sourceKey = source, accountId = bank["Sparbuch Beispiel"] } } }));
        var run = mapped.GetProperty("accounts")[0];
        Assert.Equal(bank["Sparbuch Beispiel"], run.GetProperty("bankAccountId").GetGuid());
        await person.OkAsync(person.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/apply", new { digest = run.GetProperty("digest").GetString() }));
        var made = await AccountOfAsync(bank["Sparbuch Beispiel"]);
        Assert.Equal(("savings", "Sparbuch Beispiel"), (await app.Db.QueryAsync("select kind, name from accounts where id = $1", r => (r.GetString(0), r.GetString(1)), None, made)).Single());
    }

    [Fact]
    public async Task An_18_digit_reference_finds_the_account_with_that_IBAN_and_the_one_with_that_number_and_bank_code()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        var tokens = app.Services.GetRequiredService<IbanToken>();
        var (byIban, byNumber) = (await person.AccountAsync("Eins"), await person.AccountAsync("Zwei"));
        var iban = Iban("20030040", "0000012345");
        await app.Db.ExecAsync("update accounts set iban_token = $2, iban_last4 = '2345' where id = $1", None, byIban, Convert.FromHexString(tokens.Of(iban)));
        var ids = new List<AccountIdValue>();
        ids.Add(AccountIds.Of(tokens, AccountIds.Acct, AccountIds.AcctText("30040050", "54321"), null));
        await app.Services.GetRequiredService<AccountIdStore>().AddAsync(person.Id, byNumber, null, ids);

        var dry = await DryRunAsync(person, Row("20030040" + "0000012345", "C24 PocketZINS Smart", "fg-n1"), Row("30040050" + "0000054321", "Anderes", "fg-n2"));
        Assert.Equal(byIban, Account(dry, "C24 PocketZINS Smart").GetProperty("accountId").GetGuid());
        Assert.Equal(byNumber, Account(dry, "Anderes").GetProperty("accountId").GetGuid());
    }

    [Fact]
    public async Task The_PocketZINS_of_each_person_goes_to_the_one_in_the_connection_of_their_Smartkonto()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var (ibanHis, ibanHers) = (Iban("50060070", "1111111111"), Iban("50060070", "2222222222"));
        var (_, his) = await ConnectAsync(person, "c24-his", true, ("C24 Smartkonto", ibanHis), ("C24 PocketZINS Smart", null));
        var (_, hers) = await ConnectAsync(person, "c24-hers", true, ("C24 Smartkonto", ibanHers), ("C24 PocketZINS Smart", null));
        var (zinsHis, zinsHers) = (await AccountOfAsync(his["C24 PocketZINS Smart"]), await AccountOfAsync(hers["C24 PocketZINS Smart"]));
        Assert.NotEqual(zinsHis, zinsHers);

        var dry = await DryRunAsync(person,
            Row(ibanHis, "C24 Smartkonto", "fg-c1"), Row(ibanHers, "C24 Smartkonto Beispiel", "fg-c2"),
            Row("50060070" + "0000000001", "C24 PocketZINS Smart", "fg-c3"), Row("50060070" + "0000000002", "C24 PocketZINS Smart Beispiel", "fg-c4"));
        Assert.Equal(await AccountOfAsync(his["C24 Smartkonto"]), Account(dry, "C24 Smartkonto").GetProperty("accountId").GetGuid());
        var (a, b) = (Account(dry, "C24 PocketZINS Smart"), Account(dry, "C24 PocketZINS Smart Beispiel"));
        Assert.Equal((zinsHis, "name"), (a.GetProperty("accountId").GetGuid(), a.GetProperty("matchedBy").GetString()));       // a suggestion the person confirms
        Assert.Equal((zinsHers, "name"), (b.GetProperty("accountId").GetGuid(), b.GetProperty("matchedBy").GetString()));
    }

    [Fact]
    public async Task Two_C24_connections_with_pockets_send_each_PocketZINS_to_the_connection_of_its_Smartkonto_with_the_reason_shown()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var (ibanHis, ibanHers) = (Iban("50060070", "1111111111"), Iban("50060070", "2222222222"));
        var pockets = new[] { Iban("50060070", "1111111130"), Iban("50060070", "1111111132"), Iban("50060070", "1111111133") };
        var (_, his) = await ConnectAsync(person, "c24-his2", true, ("C24 Smartkonto", ibanHis), ("C24 Pocket", pockets[0]), ("C24 Pocket", pockets[1]), ("C24 Pocket", pockets[2]), ("C24 PocketZINS Smart", null));
        var (_, hers) = await ConnectAsync(person, "c24-hers2", true, ("C24 Smartkonto", ibanHers), ("C24 PocketZINS Smart", null));
        var (zinsHis, zinsHers) = (await AccountOfAsync(his["C24 PocketZINS Smart"]), await AccountOfAsync(hers["C24 PocketZINS Smart"]));

        await person.AccountAsync("C24 PocketZINS Smart");   // an account of that name without a bank connection (made by an earlier import or by hand) must not block the sibling rule
        var dry = await DryRunAsync(person,
            Row(ibanHis, "C24 Smartkonto", "fg-d1"), Row(ibanHers, "C24 Smartkonto Partner", "fg-d2"),
            Row("50060070" + "0000003131", "C24 PocketZINS Smart", "fg-d3"), Row("50060070" + "0000009230", "C24 PocketZINS Smart Partner", "fg-d4"));
        var (a, b) = (Account(dry, "C24 PocketZINS Smart"), Account(dry, "C24 PocketZINS Smart Partner"));
        Assert.Equal((zinsHis, "name"), (a.GetProperty("accountId").GetGuid(), a.GetProperty("matchedBy").GetString()));
        Assert.Equal((zinsHers, "name"), (b.GetProperty("accountId").GetGuid(), b.GetProperty("matchedBy").GetString()));
    }

    [Fact]
    public async Task The_PocketZINS_rows_match_when_the_bank_puts_the_person_s_name_in_the_middle()
    {
        // seen live (15 Dec): the bank names the partner's accounts "C24 <name> Smartkonto" and "C24 <name> PocketZINS Smart", the file "C24 Smartkonto <name>" and "C24 PocketZINS Smart <name>"
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var (ibanHis, ibanHers) = (Iban("50060070", "3333333331"), Iban("50060070", "3333333332"));
        var (_, his) = await ConnectAsync(person, "c24-his3", true, ("C24 Smartkonto", ibanHis), ("C24 Pocket", Iban("50060070", "3333333330")), ("C24 PocketZINS Smart", null));
        var (_, hers) = await ConnectAsync(person, "c24-hers3", true, ("C24 Partner Smartkonto", ibanHers), ("C24 Partner PocketZINS Smart", null));
        var (zinsHis, zinsHers) = (await AccountOfAsync(his["C24 PocketZINS Smart"]), await AccountOfAsync(hers["C24 Partner PocketZINS Smart"]));

        var dry = await DryRunAsync(person,
            Row(ibanHers, "C24 Smartkonto Partner", "fg-f1"), Row("50060070" + "0000009230", "C24 PocketZINS Smart Partner", "fg-f2"),
            Row(ibanHis, "C24 Smartkonto", "fg-f3"), Row("50060070" + "0000003131", "C24 PocketZINS Smart", "fg-f4"));
        var (a, b) = (Account(dry, "C24 PocketZINS Smart"), Account(dry, "C24 PocketZINS Smart Partner"));
        Assert.Equal((zinsHis, "name"), (a.GetProperty("accountId").GetGuid(), a.GetProperty("matchedBy").GetString()));
        Assert.Equal((zinsHers, "name"), (b.GetProperty("accountId").GetGuid(), b.GetProperty("matchedBy").GetString()));
    }

    [Fact]
    public async Task Same_named_accounts_of_two_connections_without_a_sibling_in_the_file_are_never_guessed()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        await ConnectAsync(person, "nos-1", true, ("C24 Smartkonto", Iban("50060070", "5555555551")), ("C24 PocketZINS Smart", null));
        await ConnectAsync(person, "nos-2", true, ("C24 Smartkonto", Iban("50060070", "5555555552")), ("C24 PocketZINS Smart", null));
        await person.AccountAsync("C24 PocketZINS Smart");

        var dry = await DryRunAsync(person, Row("50060070" + "0000000007", "C24 PocketZINS Smart", "fg-e1"), Row("50060070" + "0000000008", "C24 PocketZINS Smart Partner", "fg-e2"));
        foreach (var name in new[] { "C24 PocketZINS Smart", "C24 PocketZINS Smart Partner" })
            Assert.False(Account(dry, name).TryGetProperty("accountId", out _));
    }

    [Fact]
    public async Task A_new_account_with_no_known_bank_says_so_and_is_made_without_one()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var dry = await DryRunAsync(person, Row(Iban("70080090", "6666666666"), "Euro-Konto", "fg-u1"));
        var account = Account(dry, "Euro-Konto");
        Assert.False(account.TryGetProperty("newInstitution", out _));
        var step = await PageAsync(person, "/settings/import/" + dry.GetProperty("id").GetGuid() + "?step=accounts");
        Assert.Contains("data-sub=\"wird angelegt als Girokonto · Bank unbekannt\" data-badge=\"Vorschlag\">Neues Konto anlegen: Euro-Konto (EUR)", step);
        await person.OkAsync(person.Post($"/api/imports/{account.GetProperty("runId").GetGuid()}/apply", new { digest = account.GetProperty("digest").GetString() }));
        Assert.Equal("", await app.Db.ScalarAsync<string>("select institution from accounts where user_id = $1 and name = 'Euro-Konto'", None, person.Id));
    }

    [Fact]
    public async Task The_start_page_continues_with_the_newest_upload_once_and_does_not_list_the_ones_never_applied()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var rows = new[] { Row(Iban("70080090", "1212121212"), "Euro-Konto", "fg-s1") };
        var first = (await DryRunAsync(person, rows)).GetProperty("id").GetGuid();
        var second = (await DryRunAsync(person, rows)).GetProperty("id").GetGuid();          // the same file again: the first is replaced
        var page = await PageAsync(person, "/settings/import");
        Assert.Contains("Weitermachen", page);
        Assert.Contains("Neue Datei", page);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "href=\"/settings/import/" + second + "\\?"));         // the card's button, and no row of a list
        Assert.DoesNotContain("href=\"/settings/import/" + first + "?", page);              // the replaced one is not listed ...
        Assert.DoesNotContain("Frühere Dateien", page);                                     // ... and with nothing applied there is no such list at all
        Assert.DoesNotContain(">ersetzt<", page);

        var other = (await person.OkAsync(person.UploadAsync("anderes-konto.xlsx", FinanzguruWorkbook.Create(Row(Iban("70080090", "3434343434"), "Tagesgeld", "fg-s2"))))).GetProperty("id").GetGuid();
        page = await PageAsync(person, "/settings/import");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "href=\"/settings/import/" + other + "\\?"));          // another name and other content is the newest now
        Assert.DoesNotContain("href=\"/settings/import/" + second + "?", page);            // the one before it is gone from the page
        Assert.DoesNotContain("Frühere Dateien", page);
    }

    [Fact]
    public async Task The_start_page_names_file_rows_accounts_and_the_next_step_of_an_open_upload_and_has_no_pager_without_more_items()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var dry = await DryRunAsync(person, Row(Iban("70080090", "7777777777"), "Euro-Konto", "fg-h1"), Row(Iban("70080090", "8888888888"), "Tagesgeld", "fg-h2"));
        var upload = dry.GetProperty("id").GetGuid();

        var page = await PageAsync(person, "/settings/import");
        Assert.DoesNotContain("Noch kein Import", page);
        // two accounts, one upload, one card: the file's name, "2 Konten", what comes next, and the button that goes on
        Assert.Contains("finanzguru.xlsx", page);
        Assert.Contains("2 Buchungen · 2 Konten", page);
        Assert.Contains("Nächster Schritt: Konten zuordnen.", page);                       // both accounts would be made: asked
        Assert.Contains("href=\"/settings/import/" + upload + "?step=accounts", page);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "href=\"/settings/import/" + upload + "\\?"));
        Assert.DoesNotContain("rel=\"next\"", page);
    }

    [Fact]
    public async Task Fruehere_Dateien_lists_only_a_file_that_was_applied_and_it_is_one_row_with_its_replay_and_count()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var rows = new[] { Row(Iban("70080090", "1313131313"), "Euro-Konto", "fg-k9") };
        var dry = await DryRunAsync(person, rows);
        await DryRunAsync(person, rows);
        await DryRunAsync(person, rows);                                                    // the same file three times, none applied
        var page = await PageAsync(person, "/settings/import");
        Assert.DoesNotContain("Frühere Dateien", page);
        Assert.DoesNotContain("Gespeicherte Dateien", page);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "Weitermachen"));

        var account = Account(dry, "Euro-Konto");
        await person.OkAsync(person.Post($"/api/imports/{account.GetProperty("runId").GetGuid()}/apply", new { digest = account.GetProperty("digest").GetString() }));
        page = await PageAsync(person, "/settings/import");
        Assert.Contains("Frühere Dateien", page);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "action=\"/settings/import/replay/"));        // exactly one row: the file once
        Assert.Contains("1 Mal übernommen", page);
        Assert.Contains("/settings/import/replay/", page);                                  // the replay is a post form: it works without script
    }

    [Fact]
    public async Task A_file_with_two_accounts_applied_is_not_open_and_is_one_row_with_the_sums_and_its_details()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var dry = await DryRunAsync(person, Row(Iban("70080090", "1414141414"), "Euro-Konto", "fg-m1"), Row(Iban("70080090", "1515151515"), "Tagesgeld", "fg-m2"));
        var upload = dry.GetProperty("id").GetGuid();
        foreach (var name in new[] { "Euro-Konto", "Tagesgeld" })
        {
            var account = Account(dry, name);
            await person.OkAsync(person.Post($"/api/imports/{account.GetProperty("runId").GetGuid()}/apply", new { digest = account.GetProperty("digest").GetString() }));
        }
        // one more open run of the same upload stays (an account not applied): the upload is still not open, it has applied runs
        var page = await PageAsync(person, "/settings/import");
        Assert.DoesNotContain("Weitermachen", page);
        Assert.DoesNotContain("Noch nichts übernommen", page);
        Assert.Contains("Frühere Dateien", page);
        Assert.Contains("2 neu, 0 ergänzt", page);                                           // the sums over both runs, in one row
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "action=\"/settings/import/replay/"));
        Assert.Contains("href=\"/settings/import/files/" + upload + "?", page);              // taking back is per run: the row has "Details"
        Assert.DoesNotContain("/rollback", page);
        var details = await PageAsync(person, "/settings/import/files/" + upload);
        Assert.Contains("Euro-Konto", details);
        Assert.Contains("Tagesgeld", details);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(details, "/rollback").Count);
    }

    [Fact]
    public async Task Each_choice_list_marks_the_accounts_another_row_already_goes_to()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        var tokens = app.Services.GetRequiredService<IbanToken>();
        var (giroIban, savingsIban) = (Iban("60070080", "5555555551"), Iban("60070080", "5555555552"));
        foreach (var (name, iban) in new[] { ("Girokonto", giroIban), ("Tagesgeld", savingsIban) })
        {
            var id = await person.AccountAsync(name);
            await app.Db.ExecAsync("update accounts set iban_token = $2, iban_last4 = $3 where id = $1", None, id, Convert.FromHexString(tokens.Of(iban)), iban[^4..]);
        }
        var dry = await DryRunAsync(person, Row(giroIban, "Giro aus der Datei", "fg-k1"), Row(savingsIban, "Tagesgeld aus der Datei", "fg-k2"));
        var page = await PageAsync(person, "/settings/import/" + dry.GetProperty("id").GetGuid() + "?step=accounts&all=1");
        Assert.Contains("schon zugeordnet zu „Tagesgeld aus der Datei“", page);    // in the list of the Giro row
        Assert.Contains("schon zugeordnet zu „Giro aus der Datei“", page);         // in the list of the Tagesgeld row
        Assert.Contains("<b-dropdown class=\"dd\"", page);                          // the base's list with search, a sheet on a phone
        Assert.Contains("<optgroup label=\"Noch frei\">", page);                  // free accounts and taken ones in groups, the taken with a badge (decision 764)
        Assert.Contains("<optgroup label=\"Schon zugeordnet\">", page);
        Assert.Contains("data-badge=\"vergeben\"", page);
        // in the Giro row's list the free account (its own) comes before the one the other row took
        var giroList = page[page.IndexOf("name=\"map.0\"", StringComparison.Ordinal)..page.IndexOf("name=\"map.1\"", StringComparison.Ordinal)];
        Assert.True(giroList.IndexOf("Girokonto", StringComparison.Ordinal) < giroList.IndexOf("schon zugeordnet", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_wizard_has_four_steps_and_skips_the_ones_with_nothing_to_ask()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        var tokens = app.Services.GetRequiredService<IbanToken>();
        var giroIban = Iban("60070080", "6161616161");
        var giro = await person.AccountAsync("Girokonto");
        await app.Db.ExecAsync("update accounts set iban_token = $2, iban_last4 = '6161' where id = $1", None, giro, Convert.FromHexString(tokens.Of(giroIban)));

        // the one account of the file is found by its IBAN and there are no doubles: it goes straight to Prüfen, with Zuordnen and Doppelte marked done
        var sure = await DryRunAsync(person, Row(giroIban, "Girokonto", "fg-w1"));
        var review = await PageAsync(person, "/settings/import/" + sure.GetProperty("id").GetGuid());
        var steps = System.Text.RegularExpressions.Regex.Match(review, "<ol class=\"flow-steps\".*?</ol>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        Assert.Equal(["Datei", "Zuordnen", "Doppelte", "Prüfen"], System.Text.RegularExpressions.Regex.Matches(steps, "class=\"step-label\">([^<]*)<").Select(m => m.Groups[1].Value).ToArray());
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(steps, "class=\"flow-step done").Count + System.Text.RegularExpressions.Regex.Matches(steps, "class=\"flow-step now").Count - 1);
        Assert.Matches("class=\"flow-step now\"[^>]*aria-current=\"step\"><span class=\"step-in\"><span class=\"step-mark\" aria-hidden=\"true\">4<", steps);

        // an account that would be made from the file is asked: the wizard stops at Zuordnen
        var asked = await DryRunAsync(person, Row(Iban("60070080", "7272727272"), "Tagesgeld", "fg-w2"));
        var accounts = await PageAsync(person, "/settings/import/" + asked.GetProperty("id").GetGuid());
        steps = System.Text.RegularExpressions.Regex.Match(accounts, "<ol class=\"flow-steps\".*?</ol>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        Assert.Matches("class=\"flow-step now\"[^>]*aria-current=\"step\"><span class=\"step-in\"><span class=\"step-mark\" aria-hidden=\"true\">2<", steps);
    }

    private async Task<(Guid Giro, string Iban)> AccountWithIbanAsync(Person person, string name, string bankCode, string number, string? currency = null)
    {
        var tokens = app.Services.GetRequiredService<IbanToken>();
        var iban = Iban(bankCode, number);
        var id = await person.AccountAsync(name);
        await app.Db.ExecAsync("update accounts set iban_token = $2, iban_last4 = $3 where id = $1", None, id, Convert.FromHexString(tokens.Of(iban)), iban[^4..]);
        if (currency is not null) await app.Db.ExecAsync("update accounts set currency = $2 where id = $1", None, id, currency);
        return (id, iban);
    }

    [Fact]
    public async Task Zuordnen_asks_only_the_accounts_that_are_not_found_for_sure_and_posts_the_found_ones_in_hidden_fields()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        var (giro, giroIban) = await AccountWithIbanAsync(person, "Girokonto", "60070080", "1818181818");
        var dry = await DryRunAsync(person, Row(giroIban, "Girokonto", "fg-z1"), Row(Iban("60070080", "2929292929"), "Tagesgeld", "fg-z2"));
        var page = await PageAsync(person, "/settings/import/" + dry.GetProperty("id").GetGuid());                         // opens at Zuordnen: one account is asked
        Assert.Contains("1 von 2 Konten hat Finanzen selbst erkannt.", page);
        Assert.Contains("Die erkannten siehst du bei „Prüfen“.", page);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "<select"));                                          // only the asked one is a question
        Assert.Contains("name=\"map.1\"", page);
        Assert.DoesNotContain("<select class=\"select\" id=\"f-map.0\"", page);
        Assert.Matches("name=\"map.0\" value=\"" + giro + "\"", page);                                                       // the found one still posts its choice
        Assert.Contains("Tagesgeld", page);
        Assert.Contains("1 Buchungen · 12.09.2026", page);                                                                   // the bookings and the period, in German dates
        Assert.Contains("data-badge=\"Vorschlag\"", page);                                                                  // the proposal is chosen and badged
        Assert.Contains("noch nicht. Vorschlag: ein neues Konto.", page);                                                                   // and says why in one line
        Assert.DoesNotContain("Girokonto …", page.Split("Bitte zuordnen")[1]);                                                // the found account is not listed as a question
        Assert.DoesNotContain("Nächster", page);

        // all=1 shows the found one too, as a question that says how it was recognised
        var all = await PageAsync(person, "/settings/import/" + dry.GetProperty("id").GetGuid() + "?step=accounts&all=1");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(all, "<select").Count);
        Assert.Contains("Erkannt per IBAN.", all);
    }

    [Fact]
    public async Task An_account_with_another_currency_is_never_matched_without_asking_and_says_so_in_a_warning()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        var (_, iban) = await AccountWithIbanAsync(person, "Konto Rupiah", "60070080", "3030303030", currency: "IDR");
        var dry = await DryRunAsync(person, Row(iban, "Euro-Konto aus der Datei", "fg-c1"));
        var page = await PageAsync(person, "/settings/import/" + dry.GetProperty("id").GetGuid());                           // found by its IBAN, but the currency is another: asked
        Assert.Contains("0 von 1 Konten hat Finanzen selbst erkannt.", page);
        Assert.Contains("Das gefundene Konto führt IDR, die Datei eine andere Währung. Vorschlag: nicht übernehmen.", page);   // the account in another currency is not proposed (seen live, 15 Dec 2026)
        Assert.Matches("<option value=\"skip\" selected", page);                                                       // "Nicht übernehmen" is
        Assert.Contains("Währung IDR", page);                                                                               // the list says it, too, for the account that is not chosen
    }

    [Fact]
    public async Task A_Tagesgeld_made_from_a_file_is_savings_at_the_bank_of_the_account_with_the_same_bank_code()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        var tokens = app.Services.GetRequiredService<IbanToken>();
        var giro = await person.AccountAsync("Girokonto");
        var (giroIban, savingsIban) = (Iban("60070080", "3333333333"), Iban("60070080", "4444444444"));
        await app.Db.ExecAsync("update accounts set iban_token = $2, iban_last4 = '3333', institution = 'Beispielbank' where id = $1", None, giro, Convert.FromHexString(tokens.Of(giroIban)));

        var dry = await DryRunAsync(person, Row(giroIban, "Girokonto", "fg-t1"), Row(savingsIban, "Tagesgeld", "fg-t2"));
        var saving = Account(dry, "Tagesgeld");
        Assert.False(saving.TryGetProperty("accountId", out _));
        Assert.Equal(("savings", "Beispielbank"), (saving.GetProperty("newKind").GetString(), saving.GetProperty("newInstitution").GetString()));
        Assert.Contains("data-sub=\"wird angelegt als Sparkonto bei Beispielbank\" data-badge=\"Vorschlag\">Neues Konto anlegen: Tagesgeld (EUR)", await PageAsync(person, "/settings/import/" + dry.GetProperty("id").GetGuid() + "?step=accounts"));
        await person.OkAsync(person.Post($"/api/imports/{saving.GetProperty("runId").GetGuid()}/apply", new { digest = saving.GetProperty("digest").GetString() }));
        var made = (await app.Db.QueryAsync("select kind, institution, iban_last4 from accounts where user_id = $1 and name = 'Tagesgeld'", r => (r.GetString(0), r.GetString(1), r.TextOrNull(2)), None, person.Id)).Single();
        Assert.Equal(("savings", "Beispielbank", "4444"), made);
    }
}
