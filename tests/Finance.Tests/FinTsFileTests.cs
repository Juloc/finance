using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Finance.Tests.Fixtures;

namespace Finance.Tests;

/// <summary>What a file brought and a FinTS read of the same days (ARCHITECTURE 3.2), against the bank's side in memory. Every value is invented.</summary>
public class FinTsFileTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly Lazy<Task<string>> PasswordHash = new(() => new PasswordHasher().HashAsync(FinanceApp.Password));
    private FakeFinTsBank Bank => app.FinTs;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    private static DateOnly Ago(int days) => Today.AddDays(-days);

    private async Task<Person> PersonAsync()
    {
        Bank.Reset();
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.fints_product_id", new { value = "TEST-PRODUCT-ID" })).Status);
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        await app.Db.ExecAsync("update users set password_hash = $2 where id = $1", None, person.Id, await PasswordHash.Value);
        return person;
    }

    /// <summary>Connects and chooses the cash account as <paramref name="existing"/> (or a new one); the depot is left out.</summary>
    private async Task<(Guid Connection, Guid Account)> LinkedAsync(Person person, Guid? existing = null)
    {
        var answer = await person.OkAsync(person.Post("/api/bank/fints/connect", new { login = FakeFinTsBank.Login, pin = FakeFinTsBank.FirstPin }));
        var id = answer.GetProperty("id").GetGuid();
        var accounts = answer.GetProperty("connection").GetProperty("accounts").EnumerateArray().ToArray();
        var chosen = await person.OkAsync(person.Put($"/api/bank/connections/{id}/accounts", new
        {
            accounts = accounts.Select(a => a.GetProperty("displayName").GetString() == "Girokonto Beispiel"
                ? new { bankAccountId = a.GetProperty("id").GetGuid(), choice = existing is null ? "new" : "existing", accountId = existing }
                : new { bankAccountId = a.GetProperty("id").GetGuid(), choice = "skip", accountId = (Guid?)null }),
        }));
        return (id, chosen.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("displayName").GetString() == "Girokonto Beispiel").GetProperty("accountId").GetGuid());
    }

    private static async Task<JsonElement> SyncAsync(Person person, Guid connection) => await person.OkAsync(person.Post($"/api/bank/connections/{connection}/sync"));
    private static int Count(JsonElement summary, string name) => summary.GetProperty("counts").TryGetProperty(name, out var n) ? n.GetInt32() : 0;

    private static byte[] Camt(params (DateOnly Day, decimal Amount, string Name, string Purpose, string Status)[] rows)
    {
        var b = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\"><BkToCstmrStmt><GrpHdr><MsgId>M</MsgId></GrpHdr><Stmt><Id>S</Id>");
        b.Append($"<Acct><Id><IBAN>{FakeFinTsBank.SampleIban}</IBAN></Id><Ccy>EUR</Ccy></Acct>");
        foreach (var r in rows)
        {
            var (debit, day) = (r.Amount < 0, r.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            b.Append($"<Ntry><Amt Ccy=\"EUR\">{Math.Abs(r.Amount).ToString("0.00", CultureInfo.InvariantCulture)}</Amt><CdtDbtInd>{(debit ? "DBIT" : "CRDT")}</CdtDbtInd><Sts>{r.Status}</Sts><BookgDt><Dt>{day}</Dt></BookgDt><ValDt><Dt>{day}</Dt></ValDt>");
            b.Append($"<NtryDtls><TxDtls><RltdPties><{(debit ? "Cdtr" : "Dbtr")}><Nm>{r.Name}</Nm></{(debit ? "Cdtr" : "Dbtr")}></RltdPties><RmtInf><Ustrd>{r.Purpose}</Ustrd></RmtInf></TxDtls></NtryDtls></Ntry>");
        }
        return Encoding.UTF8.GetBytes(b.Append("</Stmt></BkToCstmrStmt></Document>").ToString());
    }

    private static async Task ApplyAsync(Person p, byte[] file, Guid account)
    {
        var dry = await p.OkAsync(p.UploadAsync("a.xml", file, ("accountId", account.ToString())));
        var run = dry.GetProperty("accounts")[0];
        await p.OkAsync(p.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/apply", new { digest = run.GetProperty("digest").GetString() }));
    }

    private Task<List<(Guid Id, string Key, string Status, decimal Amount)>> RowsAsync(Guid account) =>
        app.Db.QueryAsync("select id, key, status, amount from bookings where account_id = $1 order by day, amount, key", r => (r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetDecimal(3)), None, account);

    /// <summary>Two touchdown pages: two equal debits of one day, a salary and a pending row on the first, an older debit on the second.</summary>
    private void ExampleRows()
    {
        Bank.Pages.Add((
            FakeFinTsBank.Mt940((Ago(3), -12.34m, FakeFinTsBank.Field86("Beispiel-Baeckerei", "Brot")), (Ago(3), -12.34m, FakeFinTsBank.Field86("Beispiel-Baeckerei", "Brot")),
                (Ago(5), 2000m, FakeFinTsBank.Field86("Beispiel GmbH", "Gehalt"))),
            FakeFinTsBank.Mt940((Ago(1), -4.5m, FakeFinTsBank.Field86("Beispiel-Kiosk", "Zeitung")))));
        Bank.Pages.Add((FakeFinTsBank.Mt940((Ago(20), -30m, FakeFinTsBank.Field86("Beispiel-Werkstatt", "Rechnung"))), null));
    }

    private static (DateOnly, decimal, string, string, string)[] Booked() =>
    [
        (Ago(20), -30m, "Beispiel-Werkstatt", "Rechnung", "BOOK"), (Ago(5), 2000m, "Beispiel GmbH", "Gehalt", "BOOK"),
        (Ago(3), -12.34m, "Beispiel-Baeckerei", "Brot", "BOOK"), (Ago(3), -12.34m, "Beispiel-Baeckerei", "Brot", "BOOK"),
    ];

    [Fact]
    public async Task A_read_of_the_days_of_a_file_over_two_pages_leaves_five_bookings_as_five()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        var (id, account) = await LinkedAsync(person);
        await ApplyAsync(person, Camt([.. Booked(), (Ago(1), -4.5m, "Beispiel-Kiosk", "Zeitung", "PDNG")]), account);
        var before = await RowsAsync(account);

        var first = await SyncAsync(person, id);

        var after = await RowsAsync(account);
        Assert.Equal(("success", 0, 5), (first.GetProperty("result").GetString(), Count(first, "new"), Count(first, "taken")));
        Assert.Equal(before.Select(r => r.Id).Order(), after.Select(r => r.Id).Order());
        Assert.All(after, r => Assert.StartsWith("fints:", r.Key));
        Assert.Equal(5, (await SyncAsync(person, id).ContinueWith(_ => RowsAsync(account)).Unwrap()).Count);
    }

    [Fact]
    public async Task A_row_pending_in_the_file_and_booked_by_FinTS_is_one_booked_booking()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        Bank.Pages[0] = (FakeFinTsBank.Mt940((Ago(1), -4.5m, FakeFinTsBank.Field86("Beispiel-Kiosk", "Zeitung"))), null);
        Bank.Pages.RemoveAt(1);
        var (id, account) = await LinkedAsync(person);
        await ApplyAsync(person, Camt((Ago(1), -4.5m, "Beispiel-Kiosk", "Zeitung", "PDNG")), account);
        var pending = Assert.Single(await RowsAsync(account));

        await SyncAsync(person, id);

        var row = Assert.Single(await RowsAsync(account));
        Assert.Equal((pending.Id, "booked"), (row.Id, row.Status));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_row_pending_on_the_first_page_and_booked_on_the_second_ends_as_without_a_file(bool fileHasThePayment)
    {
        FinanceApp.SkipIfMissing();
        async Task<List<string>> ReadAsync(bool withFile, bool holds)
        {
            var person = await PersonAsync();
            Bank.Pages.Add((FakeFinTsBank.Mt940((Ago(6), -1m, FakeFinTsBank.Field86("Beispiel-Fueller", "Kleines"))), FakeFinTsBank.Mt940((Ago(2), -20m, FakeFinTsBank.Field86("Beispiel-Tankstelle", "Benzin")))));
            Bank.Pages.Add((FakeFinTsBank.Mt940((Ago(2), -20m, FakeFinTsBank.Field86("Beispiel-Tankstelle", "Benzin"))), null));
            var (id, account) = await LinkedAsync(person);
            if (withFile)
            {
                await ApplyAsync(person, Camt([(Ago(200), -99m, "Nur Datei", "x", "BOOK"), .. holds ? new[] { (Ago(2), -20m, "Beispiel-Tankstelle", "Benzin", "BOOK") } : []]), account);
                await app.Db.ExecAsync("update bookings set first_seen_at = first_seen_at - interval '1 day' where account_id = $1", None, account);
            }
            var states = new List<string>();
            for (var read = 0; read < 2; read++)
            {
                var s = await SyncAsync(person, id);
                states.Add(s.GetProperty("result").GetString() + " " + (Count(s, "new") + Count(s, "taken")) + " " + Count(s, "superseded") + " " + Count(s, "resolved"));
                states.AddRange((await RowsAsync(account)).Where(r => r.Amount != -99m).Select(r => $"{r.Status} {r.Amount}"));
            }
            return states;
        }
        Assert.Equal(await ReadAsync(false, false), await ReadAsync(true, fileHasThePayment));
    }

    [Fact]
    public async Task A_card_account_by_FinTS_takes_over_what_its_statement_brought()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        Bank.CashKind = "50";
        var to = Ago(20);
        await CardImportTests.ReadAsync(person, CardSample.Of(to.AddMonths(-1).AddDays(1), to, -1000m, -1240m, null, [CardSample.Row(to.AddDays(-4), "MOEBELHAUS BEISPIEL MUSTERSTADT DE", -240m)]));
        var account = await app.Db.ScalarAsync<Guid>("select id from accounts where user_id = $1", None, person.Id);
        var before = Assert.Single(await RowsAsync(account));
        Bank.Pages.Add((FakeFinTsBank.Mt940((to.AddDays(-4), -240m, FakeFinTsBank.Field86("Moebelhaus Beispiel", "Einkauf"))), null));
        var (id, chosen) = await LinkedAsync(person, account);
        Assert.Equal(account, chosen);

        await SyncAsync(person, id);

        var row = Assert.Single(await RowsAsync(account));
        Assert.Equal(before.Id, row.Id);
        Assert.StartsWith("fints:", row.Key);
    }
}
