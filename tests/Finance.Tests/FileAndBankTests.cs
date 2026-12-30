using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Data;
using Finance.Banks;
using Finance.Tests.Fixtures;
using static Finance.Tests.BankKit;
using static Finance.Tests.Fixtures.RevolutWorkbook;

namespace Finance.Tests;

/// <summary>A payment that comes once from a file and once from the bank is one booking, whichever comes first, and a pending row of a file ends when a later file says how (ARCHITECTURE 3.2). Every value is invented.</summary>
public class FileAndBankTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static string Day(int ago) => DateOnly.FromDateTime(DateTime.Now).AddDays(-ago).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static byte[] Camt(string? before, string? after, params (string Day, decimal Amount, string Name, string Status)[] rows)
    {
        var b = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\"><BkToCstmrStmt><GrpHdr><MsgId>M</MsgId></GrpHdr><Stmt><Id>S</Id>");
        b.Append($"<Acct><Id><IBAN>{FinanzguruWorkbook.SampleIban}</IBAN></Id><Ccy>EUR</Ccy></Acct>");
        void Bal(string code, string? amount, string day) { if (amount is not null) b.Append($"<Bal><Tp><CdOrPrtry><Cd>{code}</Cd></CdOrPrtry></Tp><Amt Ccy=\"EUR\">{amount}</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>{day}</Dt></Dt></Bal>"); }
        Bal("OPBD", before, rows[0].Day);
        Bal("CLBD", after, rows[^1].Day);
        foreach (var r in rows)
        {
            var debit = r.Amount < 0;
            b.Append($"<Ntry><Amt Ccy=\"EUR\">{Math.Abs(r.Amount).ToString("0.00", CultureInfo.InvariantCulture)}</Amt><CdtDbtInd>{(debit ? "DBIT" : "CRDT")}</CdtDbtInd><Sts>{r.Status}</Sts><BookgDt><Dt>{r.Day}</Dt></BookgDt><ValDt><Dt>{r.Day}</Dt></ValDt>");
            b.Append($"<NtryDtls><TxDtls><RltdPties><{(debit ? "Cdtr" : "Dbtr")}><Nm>{r.Name}</Nm></{(debit ? "Cdtr" : "Dbtr")}></RltdPties><RmtInf><Ustrd>Brötchen</Ustrd></RmtInf></TxDtls></NtryDtls></Ntry>");
        }
        return Encoding.UTF8.GetBytes(b.Append("</Stmt></BkToCstmrStmt></Document>").ToString());
    }

    private static (string, decimal, string, string)[] FileRows() => [(Day(40), -10m, "Kiosk Beispiel", "BOOK"), (Day(30), -20m, "Markt Beispiel", "BOOK"), (Day(20), -30m, "Kino Beispiel", "BOOK")];
    private static JsonObject[] BankRows() => [Tx("ER-1", Day(40), -10m, "Kiosk Beispiel"), Tx("ER-2", Day(30), -20m, "Markt Beispiel"), Tx("ER-3", Day(20), -30m, "Kino Beispiel")];

    private static async Task<JsonElement> UploadAsync(Person p, string name, byte[] file, Guid? account = null) =>
        await p.OkAsync(account is { } a ? p.UploadAsync(name, file, ("accountId", a.ToString())) : p.UploadAsync(name, file));

    /// <summary>Applies every account of a dry run; the first run's id.</summary>
    private static async Task<Guid> ApplyAsync(Person p, JsonElement dry)
    {
        foreach (var run in dry.GetProperty("accounts").EnumerateArray())
            await p.OkAsync(p.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/apply", new { digest = run.GetProperty("digest").GetString() }));
        return dry.GetProperty("accounts")[0].GetProperty("runId").GetGuid();
    }

    private static JsonElement Counts(JsonElement dry) => dry.GetProperty("accounts")[0].GetProperty("counts");
    private static int N(JsonElement counts, string name) => counts.TryGetProperty(name, out var n) ? n.GetInt32() : 0;

    private Task<List<(Guid Id, string Key, string Status, decimal Amount, string Day)>> RowsAsync(Guid account) =>
        app.Db.QueryAsync("select id, key, status, amount, day::text from bookings where account_id = $1 order by day, amount, key", r => (r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetString(4)), None, account);

    private Task<decimal> SpendingAsync(Person p) =>
        app.Db.ScalarAsync<decimal>("select coalesce(-sum(amount) filter (where amount < 0), 0) from bookings where user_id = $1 and status = 'booked' and not is_ignored", None, p.Id);

    private async Task<string> HtmlAsync(Person p, string path) =>
        WebUtility.HtmlDecode(await (await p.SendRawAsync(Person.Request(HttpMethod.Get, path, null, p.Cookie))).Content.ReadAsStringAsync());

    private async Task<(Person Person, Guid Connection, Guid BankAccount)> ConnectedAsync(Person person, string? type = null)
    {
        var session = Session(FakeBank.SessionId);
        if (type is not null) session["accounts_data"]![0]!["cash_account_type"] = type;
        app.Bank.SessionBody = session;
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var c = await person.OkAsync(person.Post("/api/bank/connect/finish", new { state = app.Bank.LastState, code = FakeBank.Code }));
        return (person, c.GetProperty("id").GetGuid(), c.GetProperty("accounts")[0].GetProperty("id").GetGuid());
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> ChooseAsync(Person p, Guid connection, Guid bankAccount, Guid existing) =>
        p.Put($"/api/bank/connections/{connection}/accounts", new { accounts = new[] { new { bankAccountId = bankAccount, choice = "existing", accountId = existing } } });

    private async Task<decimal> WorthAsync(Person p)
    {
        var items = (await p.OkAsync(p.Get("/api/accounts"))).GetProperty("items").EnumerateArray();
        return items.Sum(a => a.GetProperty("balances").GetArrayLength() == 0 ? 0m : decimal.Parse(a.GetProperty("balances")[0].GetProperty("amount").GetString()!, CultureInfo.InvariantCulture));
    }

    // ---- 1: the bank takes over what a file brought

    [Fact]
    public async Task A_first_read_over_several_pages_takes_over_the_file_bookings_and_keeps_what_the_person_set()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        var rows = FileRows().Concat([(Day(2), -40m, "Imbiss Beispiel", "BOOK"), (Day(1), -50m, "Laden Beispiel", "BOOK")]).ToArray();
        await ApplyAsync(link.Person, await UploadAsync(link.Person, "a.xml", Camt(null, null, rows), link.AccountId));
        var before = await RowsAsync(link.AccountId);
        await app.Db.ExecAsync("update bookings set note = 'Meine Notiz', category_source = 'manual', category_id = (select id from categories where user_id = $2 limit 1) where id = $1", None, before[0].Id, link.Person.Id);
        var category = await app.Db.ScalarAsync<Guid?>("select category_id from bookings where id = $1", None, before[0].Id);

        Rows(app, [.. BankRows(), Tx("ER-4", Day(2), -40m, "Imbiss Beispiel"), Tx("ER-5", Day(1), -50m, "Laden Beispiel")]);
        var summary = await SyncAsync(app, link);

        var after = await RowsAsync(link.AccountId);
        Assert.Equal((5, 150m), (after.Count, await SpendingAsync(link.Person)));
        Assert.Equal(before.Select(r => r.Id), after.Select(r => r.Id));
        Assert.All(after, r => Assert.StartsWith("er:ER-", r.Key));
        Assert.Equal((0, 5), (Count(summary, "new"), Count(summary, "taken")));
        Assert.Equal(("Meine Notiz", "manual"), (await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, before[0].Id), await app.Db.ScalarAsync<string>("select category_source from bookings where id = $1", None, before[0].Id)));
        Assert.Equal(category, await app.Db.ScalarAsync<Guid?>("select category_id from bookings where id = $1", None, before[0].Id));
        Assert.Equal(5, await app.Db.ScalarAsync<long>("select count(distinct booking_id) from booking_origins where user_id = $1 and kind = 'bank'", None, link.Person.Id));
        // the second read changes nothing, and the file again is "there already"
        await SyncAsync(app, link);
        Assert.Equal(after, await RowsAsync(link.AccountId));
        var again = Counts(await UploadAsync(link.Person, "a.xml", Camt(null, null, rows), link.AccountId));
        Assert.Equal((0, 5), (N(again, "new"), N(again, "same")));
    }

    [Theory]
    [InlineData(2, 2, 2)]
    [InlineData(1, 2, 2)]
    [InlineData(2, 1, 2)]
    public async Task Equal_payments_of_one_day_stay_as_many_as_there_are(int inFile, int fromBank, int expected)
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        await ApplyAsync(link.Person, await UploadAsync(link.Person, "a.xml", Camt(null, null, [.. Enumerable.Repeat((Day(10), -3m, "Kiosk Beispiel", "BOOK"), inFile)]), link.AccountId));
        Rows(app, [.. Enumerable.Range(1, fromBank).Select(i => Tx("ER-" + i, Day(10), -3m, "Kiosk Beispiel"))]);
        await SyncAsync(app, link);
        Assert.Equal(expected, (await RowsAsync(link.AccountId)).Count);
    }

    [Fact]
    public async Task A_pair_of_fourteen_months_ago_is_still_one_and_the_nearest_day_is_taken_over_all_pages()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        await ApplyAsync(link.Person, await UploadAsync(link.Person, "a.xml", Camt(null, null, (Day(430), -7m, "Altladen Beispiel", "BOOK"), (Day(10), -3m, "Kiosk Beispiel", "BOOK")), link.AccountId));
        var before = await RowsAsync(link.AccountId);
        // two rows to a page: the later kiosk row (a page before the exact one) must not take the file's booking
        Rows(app, Tx("ER-2", Day(8), -3m, "Kiosk Beispiel"), Tx("ER-9", Day(9), -4m, "Markt Beispiel"), Tx("ER-1", Day(10), -3m, "Kiosk Beispiel"), Tx("ER-0", Day(430), -7m, "Altladen Beispiel"));
        await SyncAsync(app, link);
        var after = await RowsAsync(link.AccountId);
        Assert.Equal(4, after.Count);
        Assert.Equal("er:ER-0", after.Single(r => r.Id == before[0].Id).Key);
        Assert.Equal("er:ER-1", after.Single(r => r.Id == before[1].Id).Key);
    }

    [Fact]
    public async Task Another_name_on_the_banks_side_stays_a_second_booking_and_a_question()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        await ApplyAsync(link.Person, await UploadAsync(link.Person, "a.xml", Camt(null, null, (Day(5), -50m, "PayShop 4711", "BOOK")), link.AccountId));
        Rows(app, Tx("ER-5", Day(5), -50m, "Laden Ganzanders", purpose: "Referenz 99"));
        await SyncAsync(app, link);
        Assert.Equal(2, (await RowsAsync(link.AccountId)).Count);
        Assert.Contains("value=\"same\"", await HtmlAsync(link.Person, "/tidy/double"));
    }

    [Fact]
    public async Task Two_reads_at_the_same_time_take_a_file_booking_once()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        await ApplyAsync(link.Person, await UploadAsync(link.Person, "a.xml", Camt(null, null, FileRows()), link.AccountId));
        Rows(app, BankRows());
        _ = Service(app, TimeProvider.System, out var store);
        var tokens = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Finance.IbanToken>(app.Services);
        var body = JsonSerializer.SerializeToElement(new { transactions = BankRows() });
        var parsed = Finance.Banks.EnableBanking.EbRows.ParsePage(body, link.BankAccountId.ToString(), "EUR", tokens)!;
        Task<PageApplied> Read()
        {
            var read = new BankIngest.ReadState();
            return store.ApplyPageAsync(link.Person.Id, link.AccountId, BankIngest.Keys(link.AccountId, parsed.Rows, read), read, new SyncCounts(), None);
        }
        await Task.WhenAll(Read(), Read(), Read());
        Assert.Equal((3, 60m), ((await RowsAsync(link.AccountId)).Count, await SpendingAsync(link.Person)));
    }

    [Fact]
    public async Task A_gap_filled_by_a_file_is_taken_over_by_the_next_read()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, BankRows()[..1]);
        await SyncAsync(app, link);
        await ApplyAsync(link.Person, await UploadAsync(link.Person, "a.xml", Camt(null, null, FileRows()), link.AccountId));
        Rows(app, BankRows());
        await SyncAsync(app, link);
        Assert.Equal((3, 60m), ((await RowsAsync(link.AccountId)).Count, await SpendingAsync(link.Person)));
    }

    // ---- 2: taking the import back

    [Fact]
    public async Task Taking_the_import_back_keeps_what_the_bank_took_over_and_removes_the_rest()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        var run = await ApplyAsync(link.Person, await UploadAsync(link.Person, "a.xml", Camt("100.00", "40.00", [.. FileRows(), (Day(2), -0.5m, "Nur Datei", "BOOK"), (Day(1), 0.5m, "Nur Datei", "BOOK")]), link.AccountId));
        Rows(app, BankRows());
        await SyncAsync(app, link);
        var back = await link.Person.OkAsync(link.Person.Post($"/api/imports/{run}/rollback"));
        var after = await RowsAsync(link.AccountId);
        Assert.Equal((3, 2), (after.Count, back.GetProperty("deleted").GetInt32()));
        Assert.All(after, r => Assert.StartsWith("er:", r.Key));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from balances where account_id = $1 and source = 'file'", None, link.AccountId));
    }

    // ---- 3: pending rows of a file

    private static byte[] Revolut(params string[][] rows) => Csv(English, rows);
    private static string[] Rv(string started, string? completed, string name, string amount, string state, string? balance) =>
        Row("CARD_PAYMENT", "Current", started + " 10:00:00", completed is null ? null : completed + " 10:00:00", name, amount, "0.00", "EUR", state, balance);
    private static string[][] Booked() => [Rv(Day(20), Day(20), "Kiosk Beispiel", "-10.00", "COMPLETED", "90.00"), Rv(Day(15), Day(15), "Markt Beispiel", "-5.00", "COMPLETED", "85.00")];

    private async Task<(Person Person, Guid Account, Guid First, Guid Pending)> WithPendingAsync()
    {
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        var first = await ApplyAsync(person, await UploadAsync(person, "revolut.csv", Revolut([.. Booked(), Rv(Day(10), null, "Tankstelle Muster", "-20.00", "PENDING", null)])));
        var account = await app.Db.ScalarAsync<Guid>("select id from accounts where user_id = $1", None, person.Id);
        return (person, account, first, await app.Db.ScalarAsync<Guid>("select id from bookings where account_id = $1 and status = 'pending'", None, account));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(8)]
    [InlineData(3)]
    public async Task A_later_file_with_the_payment_booked_books_the_pending_row_and_the_rollback_makes_it_pending_again(int completed)
    {
        FinanceApp.SkipIfMissing();
        var (person, account, _, pending) = await WithPendingAsync();
        await app.Db.ExecAsync("update bookings set note = 'Tanken' where id = $1", None, pending);
        var second = Revolut([.. Booked(), Rv(Day(10), Day(completed), "Tankstelle Muster", "-20.00", "COMPLETED", "65.00"), Rv(Day(1), Day(1), "Baecker Beispiel", "-1.00", "COMPLETED", "64.00")]);
        var dry = await UploadAsync(person, "revolut2.csv", second);
        Assert.Equal((1, 1), (N(Counts(dry), "new"), N(Counts(dry), "booked")));
        var run = await ApplyAsync(person, dry);

        var rows = await RowsAsync(account);
        Assert.Equal(("booked", "Tanken"), (rows.Single(r => r.Id == pending).Status, await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, pending)));
        Assert.Equal((4, 36m, 64m), (rows.Count, await SpendingAsync(person), await WorthAsync(person)));
        var same = Counts(await UploadAsync(person, "revolut2.csv", second));
        Assert.Equal((0, 4, 0), (N(same, "new"), N(same, "same"), N(same, "booked")));

        await person.OkAsync(person.Post($"/api/imports/{run}/rollback"));
        Assert.Equal((3, "pending"), ((await RowsAsync(account)).Count, (await RowsAsync(account)).Single(r => r.Id == pending).Status));
    }

    [Theory]
    [InlineData("amount changed", 4, 34.5)]
    [InlineData("reverted", 3, 16)]
    public async Task A_pending_row_the_newer_file_no_longer_lists_goes_and_the_dry_run_says_so_and_the_rollback_brings_it_back(string what, int count, double spending)
    {
        FinanceApp.SkipIfMissing();
        var (person, account, first, pending) = await WithPendingAsync();
        var later = what == "reverted" ? Rv(Day(10), null, "Tankstelle Muster", "-20.00", "REVERTED", null) : Rv(Day(10), Day(9), "Tankstelle Muster", "-18.50", "COMPLETED", "66.50");
        var dry = await UploadAsync(person, "revolut2.csv", Revolut([.. Booked(), later, Rv(Day(1), Day(1), "Baecker Beispiel", "-1.00", "COMPLETED", what == "reverted" ? "84.00" : "65.50")]));
        Assert.Equal(1, N(Counts(dry), "dropped"));
        var page = await HtmlAsync(person, $"/settings/import/{dry.GetProperty("id").GetGuid()}?step=review");
        Assert.Matches("(One pending booking goes away|1 vorgemerkte fällt weg)", page);
        var run = dry.GetProperty("accounts")[0];
        await person.OkAsync(person.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/apply", new { digest = run.GetProperty("digest").GetString() }));
        Assert.Equal((count, (decimal)spending), ((await RowsAsync(account)).Count, await SpendingAsync(person)));

        await person.OkAsync(person.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/rollback"));
        Assert.Equal("pending", (await RowsAsync(account)).Single(r => r.Id == pending).Status);
        Assert.Equal(3, (await RowsAsync(account)).Count);
        // the first file's rollback still takes its pending row with it
        await person.OkAsync(person.Post($"/api/imports/{first}/rollback"));
        Assert.Empty(await RowsAsync(account));
    }

    [Fact]
    public async Task A_pending_row_the_person_worked_on_stays()
    {
        FinanceApp.SkipIfMissing();
        var (person, account, _, pending) = await WithPendingAsync();
        await app.Db.ExecAsync("update bookings set note = 'behalten' where id = $1", None, pending);
        var dry = await UploadAsync(person, "revolut2.csv", Revolut([.. Booked(), Rv(Day(1), Day(1), "Baecker Beispiel", "-1.00", "COMPLETED", "84.00")]));
        Assert.Equal(0, N(Counts(dry), "dropped"));
        await ApplyAsync(person, dry);
        Assert.Contains(await RowsAsync(account), r => r.Id == pending);
    }

    [Fact]
    public async Task A_camt_pending_row_is_booked_by_the_next_statement()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        await ApplyAsync(person, await UploadAsync(person, "a.xml", Camt("100.00", "90.00", (Day(20), -10m, "Kiosk Beispiel", "BOOK"), (Day(10), -20m, "Tankstelle Muster", "PDNG"))));
        await ApplyAsync(person, await UploadAsync(person, "b.xml", Camt("100.00", "70.00", (Day(20), -10m, "Kiosk Beispiel", "BOOK"), (Day(10), -20m, "Tankstelle Muster", "BOOK"))));
        Assert.Equal(30m, await SpendingAsync(person));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and status = 'booked'", None, person.Id));
    }

    // ---- 4: an account made from a file is continued by the bank

    private async Task<(Person Person, Guid Account)> FileAccountAsync()
    {
        var person = await PersonWithProfileAsync(app);
        await ApplyAsync(person, await UploadAsync(person, "konto.xml", Camt("100.00", "40.00", FileRows())));
        return (person, await app.Db.ScalarAsync<Guid>("select id from accounts where user_id = $1", None, person.Id));
    }

    [Fact]
    public async Task An_account_made_from_a_file_can_be_chosen_and_stays_one_account()
    {
        FinanceApp.SkipIfMissing();
        var (person, account) = await FileAccountAsync();
        var (_, connection, bankAccount) = await ConnectedAsync(person);
        var page = await HtmlAsync(person, $"/settings/banks/choose/{connection}");
        Assert.Contains("existing:" + account, page);
        Assert.Matches("3 (bookings|Buchungen)", page);
        await person.OkAsync(Task.FromResult(await ChooseAsync(person, connection, bankAccount, account)));
        Rows(app, BankRows());
        app.Bank.Balances[Uid] = BalanceList("40.00");
        var summary = await SyncAsync(app, new Linked(person, connection, bankAccount, account));
        Assert.Equal((3, 60m, 40m), ((await RowsAsync(account)).Count, await SpendingAsync(person), await WorthAsync(person)));
        Assert.Equal(3, Count(summary, "taken"));
    }

    [Fact]
    public async Task A_file_account_of_another_kind_or_number_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var (person, account) = await FileAccountAsync();
        var (_, connection, bankAccount) = await ConnectedAsync(person, "SVGS");
        var (status, body) = await ChooseAsync(person, connection, bankAccount, account);
        Assert.Equal((HttpStatusCode.Conflict, "bank.account_mismatch"), (status, body.GetProperty("error").GetString()));
        await app.Db.ExecAsync("update accounts set kind = 'savings', iban_token = decode(repeat('ab', 32), 'hex') where id = $1", None, account);
        (status, body) = await ChooseAsync(person, connection, bankAccount, account);
        Assert.Equal((HttpStatusCode.Conflict, "bank.account_mismatch"), (status, body.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task A_restored_file_account_is_continued_by_the_bank()
    {
        FinanceApp.SkipIfMissing();
        var (old, _) = await FileAccountAsync();
        var zip = await app.ExportAsync(old);
        await app.EraseAsync(old.Id);
        var person = await PersonWithProfileAsync(app);
        await app.ApplyAsync(person, zip);
        var account = await app.Db.ScalarAsync<Guid>("select id from accounts where user_id = $1", None, person.Id);
        var (_, connection, bankAccount) = await ConnectedAsync(person);
        await person.OkAsync(Task.FromResult(await ChooseAsync(person, connection, bankAccount, account)));
        Rows(app, BankRows());
        await SyncAsync(app, new Linked(person, connection, bankAccount, account));
        Assert.Equal((3, 60m), ((await RowsAsync(account)).Count, await SpendingAsync(person)));
    }

    // ---- pages: an account with file bookings has its read applied whole, and must end as one without

    private static JsonObject Filler => Tx("ER-F", Day(6), -1m, "Fueller Beispiel");

    private static JsonObject[] Scenario(string what) => what switch
    {
        "the same row on two pages" => [Filler, Tx("ER-1", Day(3), -20m, "Tankstelle Muster"), Tx("ER-1", Day(3), -20m, "Tankstelle Muster")],
        "pending then booked, one reference" => [Filler, Tx("ER-1", Day(3), -20m, "Tankstelle Muster", "PDNG"), Tx("ER-1", Day(3), -20m, "Tankstelle Muster")],
        "pending without reference then booked" => [Filler, Tx(null, Day(3), -20m, "Tankstelle Muster", "PDNG"), Tx("ER-1", Day(3), -20m, "Tankstelle Muster")],
        "two equal payments with references" => [Filler, Tx("ER-1", Day(3), -20m, "Tankstelle Muster"), Tx("ER-2", Day(3), -20m, "Tankstelle Muster")],
        "two equal payments without" => [Filler, Tx(null, Day(3), -20m, "Tankstelle Muster"), Tx(null, Day(3), -20m, "Tankstelle Muster")],
        _ => [Filler, Tx("ER-1", Day(3), -20m, "Tankstelle Muster"), Tx("ER-2", Day(3), -30m, "Kino Beispiel"), Tx("ER-3", Day(3), -40m, "Markt Beispiel"), Tx("ER-4", Day(3), -50m, "Laden Beispiel"), Tx("ER-5", Day(3), -60m, "Imbiss Beispiel")],
    };

    /// <summary>Reads the scenario into an account whose file holds <paramref name="file"/> (and always one row no bank row matches), and says how the account and the read ended. <paramref name="broken"/> answers page 3 with an error.</summary>
    private async Task<List<string>> ReadScenarioAsync(string what, bool withFile, (string, decimal, string, string)[] file, bool broken = false)
    {
        var link = await LinkedAsync(app);
        if (withFile) await ApplyAsync(link.Person, await UploadAsync(link.Person, "a.xml", Camt(null, null, [(Day(200), -99m, "Nur Datei", "BOOK"), .. file]), link.AccountId));
        // the file was read yesterday, not in the same minutes as the bank
        await app.Db.ExecAsync("update bookings set first_seen_at = first_seen_at - interval '1 day' where account_id = $1", None, link.AccountId);
        Rows(app, Scenario(what));
        if (broken) app.Bank.Override = call => IsTransactions(call) && call.Path.Contains("continuation_key=4") ? Reply(HttpStatusCode.BadRequest, "BAD_REQUEST") : null;
        var states = new List<string>();
        async Task StateAsync(SyncSummary s)
        {
            var counts = string.Join(' ', new[] { "updated", "upgraded", "skipped", "same", "duplicate", "merged", "superseded", "resolved", "ended" }.Select(n => $"{n}={Count(s, n)}"));
            states.Add($"{s.Result} {s.ErrorCode} new or taken={Count(s, "new") + Count(s, "taken")} {counts}");
            states.AddRange(await app.Db.QueryAsync("select status || ' ' || amount || ' ' || day::text || ' ' || split_part(key, ':', 1) || ' ' || (ended_at is null) from bookings where account_id = $1 and amount <> -99 order by amount, status, key", r => r.GetString(0), None, link.AccountId));
        }
        await StateAsync(await SyncAsync(app, link));
        app.Bank.Override = null;
        await StateAsync(await SyncAsync(app, link));
        return states;
    }

    [Theory]
    [InlineData("the same row on two pages", false)]
    [InlineData("the same row on two pages", true)]
    [InlineData("pending then booked, one reference", false)]
    [InlineData("pending then booked, one reference", true)]
    [InlineData("pending without reference then booked", false)]
    [InlineData("pending without reference then booked", true)]
    [InlineData("two equal payments with references", false)]
    [InlineData("two equal payments with references", true)]
    [InlineData("two equal payments without", false)]
    [InlineData("two equal payments without", true)]
    public async Task Pages_of_a_read_held_together_end_as_pages_applied_one_by_one(string what, bool fileHasThePayment)
    {
        FinanceApp.SkipIfMissing();
        (string, decimal, string, string)[] file = !fileHasThePayment ? []
            : [.. Enumerable.Repeat((Day(3), -20m, "Tankstelle Muster", "BOOK"), what.StartsWith("two", StringComparison.Ordinal) ? 2 : 1)];
        Assert.Equal(await ReadScenarioAsync(what, false, []), await ReadScenarioAsync(what, true, file));
    }

    [Fact]
    public async Task A_read_broken_off_on_page_three_leaves_no_half_page_and_the_next_read_is_right()
    {
        FinanceApp.SkipIfMissing();
        var without = await ReadScenarioAsync("broken", false, [], true);
        var with = await ReadScenarioAsync("broken", true, [(Day(3), -20m, "Tankstelle Muster", "BOOK"), (Day(3), -60m, "Imbiss Beispiel", "BOOK")], true);
        // the account with the file has the file's -60 from the start
        Assert.Equal(without.TakeWhile(l => !l.StartsWith("success", StringComparison.Ordinal)).Count() + 1, with.TakeWhile(l => !l.StartsWith("success", StringComparison.Ordinal)).Count());
        Assert.Equal(without.SkipWhile(l => !l.StartsWith("success", StringComparison.Ordinal)).Skip(1), with.SkipWhile(l => !l.StartsWith("success", StringComparison.Ordinal)).Skip(1));
    }

    // ---- card accounts

    [Fact]
    public async Task A_cards_purchases_and_instalment_plan_keep_their_bookings()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var to = DateOnly.FromDateTime(DateTime.Now).AddDays(-20);
        await CardImportTests.ReadAsync(person, CardSample.Of(to.AddMonths(-1).AddDays(1), to, -1000m, -1240m, null, [CardSample.Row(to.AddDays(-4), "MOEBELHAUS BEISPIEL MUSTERSTADT DE", -240m)],
            [CardSample.Row(to.AddDays(-1), "RATENKAUF, 003 MONATE - MOEBELHAUS BEISPI", -240m), CardSample.Row(to, "RATE MOEBELHAUS BEISPIEL M (001/003)", 80m, sign: false)]));
        var account = await app.Db.ScalarAsync<Guid>("select id from accounts where user_id = $1", None, person.Id);
        var before = await RowsAsync(account);
        var plans = await app.Db.QueryAsync("select booking_id::text from card_plans where account_id = $1", r => r.TextOrNull(0), None, account);
        var (_, connection, bankAccount) = await ConnectedAsync(person, "CARD");
        await person.OkAsync(Task.FromResult(await ChooseAsync(person, connection, bankAccount, account)));
        Rows(app, Tx("ER-1", to.AddDays(-4).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), -240m, "Moebelhaus Beispiel"));
        await SyncAsync(app, new Linked(person, connection, bankAccount, account));
        Assert.Equal(before.Select(r => r.Id), (await RowsAsync(account)).Select(r => r.Id));
        Assert.Equal(plans, await app.Db.QueryAsync("select booking_id::text from card_plans where account_id = $1", r => r.TextOrNull(0), None, account));
    }
}
