using System.Net;
using System.Text;
using System.Text.Json;
using Base.Data;
using Finance.Tests.Fixtures;

namespace Finance.Tests;

/// <summary>
/// The upload of slice 1d on a real PostgreSQL (ARCHITECTURE 3.1, 5; TEST-01): a fixture is read, planned, applied, read again without changing
/// anything, and rolled back to nothing; the CSV column step, a new mapping, the pages of a dry run.
/// </summary>
public class UploadApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    public static TheoryData<string> Files => ["bookings.csv", "bookings-cp1252.csv", "statement.mt940", "statement.camt053.xml", "finanzguru.xlsx"];

    private static byte[] Fixture(string name) =>
        name == "finanzguru.xlsx" ? FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample) : File.ReadAllBytes(Path.Combine(Repository.Root, "dev", "fixtures", name));

    /// <summary>The dry run of a file as the page gets it; a CSV goes through its column step with the proposed roles first.</summary>
    private static async Task<JsonElement> DryRunAsync(Person person, string name, byte[] bytes, Guid? accountId = null)
    {
        (string, string)[] fields = accountId is { } id ? [("accountId", id.ToString())] : [];
        var answer = await person.OkAsync(person.UploadAsync(name, bytes, fields));
        if (answer.GetProperty("step").GetString() != "columns") return answer;
        var roles = string.Join(',', answer.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        return await person.OkAsync(person.UploadAsync(name, bytes, [.. fields, ("roles", roles)]));
    }

    /// <summary>Applies every account of a dry run as shown; the runs.</summary>
    private static async Task<Guid[]> ApplyAllAsync(Person person, JsonElement dryRun)
    {
        var runs = dryRun.GetProperty("accounts").EnumerateArray().Select(a => (Id: a.GetProperty("runId").GetGuid(), Digest: a.GetProperty("digest").GetString())).ToArray();
        foreach (var (id, digest) in runs) await person.OkAsync(person.Post($"/api/imports/{id}/apply", new { digest }));
        return [.. runs.Select(r => r.Id)];
    }

    private Task<Guid> AccountOfRunAsync(Guid userId, Guid runId) =>
        app.Db.ScalarAsync<Guid>("select account_id from import_runs where user_id = $1 and id = $2", None, userId, runId);

    /// <summary>Everything stored on an account (bookings with their lines, balances), as text to compare before and after.</summary>
    private async Task<string> StateAsync(Guid userId, Guid account)
    {
        var rows = new List<string>();
        foreach (var sql in new[]
        {
            "select row_to_json(b)::text from bookings b where user_id = $1 and account_id = $2",
            "select row_to_json(l)::text from booking_lines l join bookings b on b.id = l.booking_id where l.user_id = $1 and b.account_id = $2",
            "select row_to_json(x)::text from balances x where user_id = $1 and account_id = $2",
        })
            rows.AddRange((await app.Db.QueryAsync(sql, r => r.GetString(0), None, userId, account)).Order(StringComparer.Ordinal));
        return string.Join("\n", rows);
    }

    private static int Count(JsonElement dryRun, string name) => dryRun.GetProperty("counts").GetProperty(name).GetInt32();

    [Theory]
    [MemberData(nameof(Files))]
    public async Task Each_fixture_imported_twice_is_the_same_the_second_time_and_rolls_back_to_nothing(string file)
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var bytes = Fixture(file);
        // a CSV names no account, so the person chooses one; a statement and the export name theirs, and an unknown one is made on apply
        Guid? chosen = file.EndsWith(".csv", StringComparison.Ordinal) ? await anna.AccountAsync("Datei " + file) : null;
        var (rows, balances) = file switch { "statement.mt940" or "statement.camt053.xml" => (2, 1), "finanzguru.xlsx" => (4, 1), _ => (4, 0) };

        var first = await DryRunAsync(anna, file, bytes, chosen);
        var dryAccount = first.GetProperty("accounts").EnumerateArray().Single();
        Assert.Equal((rows, balances, 0), (Count(first, "new"), Count(first, "balances"), first.GetProperty("counts").GetProperty("refused").EnumerateObject().Count()));
        Assert.Equal(chosen, dryAccount.TryGetProperty("accountId", out var to) ? to.GetGuid() : null);
        Assert.Equal(rows, first.GetProperty("coming").GetProperty("items").GetArrayLength());
        if (balances == 1) Assert.Equal("new", dryAccount.GetProperty("balance").GetProperty("outcome").GetString());
        var firstRuns = await ApplyAllAsync(anna, first);
        var account = chosen ?? await AccountOfRunAsync(anna.Id, firstRuns[0]);
        var afterFirst = await StateAsync(anna.Id, account);

        var second = await DryRunAsync(anna, file, bytes, chosen);
        var secondAccount = second.GetProperty("accounts").EnumerateArray().Single();
        // the account is remembered for the source, and nothing of the file is new any more
        Assert.Equal(account, secondAccount.GetProperty("accountId").GetGuid());
        Assert.Equal((0, rows, 0), (Count(second, "new"), Count(second, "same"), Count(second, "balances")));
        if (balances == 1) Assert.Equal("same", secondAccount.GetProperty("balance").GetProperty("outcome").GetString());
        var secondRuns = await ApplyAllAsync(anna, second);
        Assert.Equal(afterFirst, await StateAsync(anna.Id, account));

        foreach (var run in secondRuns.Concat(firstRuns)) await anna.OkAsync(anna.Post($"/api/imports/{run}/rollback"));
        Assert.Equal("", await StateAsync(anna.Id, account));
        // the account the import made goes with it; the one the person chose stays
        var stillThere = await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1 and id = $2", None, anna.Id, account);
        Assert.Equal(chosen is null ? 0 : 1, stillThere);
    }

    [Fact]
    public async Task An_account_the_file_names_is_made_on_apply_in_the_default_group()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var dryRun = await DryRunAsync(anna, "auszug.sta", Fixture("statement.mt940"));
        var before = await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1", None, anna.Id);

        Assert.Equal(before, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1", None, anna.Id));     // the dry run makes nothing
        var run = (await ApplyAllAsync(anna, dryRun)).Single();
        var account = await AccountOfRunAsync(anna.Id, run);
        var made = await app.Db.QueryAsync(
            "select a.name, a.kind, a.source, a.currency, a.iban_last4, g.is_default from accounts a join account_groups g on g.id = a.group_id where a.user_id = $1 and a.id = $2",
            r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetBoolean(5)), None, anna.Id, account);
        Assert.Equal(("…3000", "current", "file", "EUR", "3000", true), made.Single());
        var listed = (await anna.OkAsync(anna.Get("/api/accounts"))).GetProperty("items").EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == account);
        Assert.Equal(("3912.20", "CLBD"), (listed.GetProperty("balance").GetProperty("amount").GetString(), listed.GetProperty("balance").GetProperty("type").GetString()));
        var rolledBack = await anna.OkAsync(anna.Post($"/api/imports/{run}/rollback"));
        Assert.True(rolledBack.GetProperty("accountDeleted").GetBoolean());
    }

    [Fact]
    public async Task A_rollback_keeps_the_account_it_made_when_a_budgets_scope_names_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("u" + Guid.NewGuid().ToString("N")[..8]);
        var run = (await ApplyAllAsync(p, await DryRunAsync(p, "auszug.sta", Fixture("statement.mt940")))).Single();
        var account = await AccountOfRunAsync(p.Id, run);
        var budget = (await p.OkAsync(p.Post("/api/budgets", new { name = "Giro", amount = 100m, currency = "EUR", period = "monthly", accounts = new[] { account } }))).GetProperty("id").GetGuid();

        var rolledBack = await p.OkAsync(p.Post($"/api/imports/{run}/rollback"));

        Assert.False(rolledBack.GetProperty("accountDeleted").GetBoolean());      // deleting it would have taken it out of the scope and made the budget count every account
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1 and id = $2", None, p.Id, account));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and account_id = $2", None, p.Id, account));
        Assert.Equal([account], (await p.OkAsync(p.Get($"/api/budgets/{budget}"))).GetProperty("scope").GetProperty("accounts").EnumerateArray().Select(a => a.GetGuid()));
        Assert.Equal("budget", await app.Db.ScalarAsync<string>("select detail ->> 'account_kept' from app_audit where user_id = $1 and action = 'import.rolled_back'", None, p.Id));
    }

    [Fact]
    public async Task A_new_mapping_plans_the_file_again_for_the_chosen_account_and_is_remembered()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var giro = await anna.AccountAsync("Giro für CAMT");
        await anna.BookingAsync(giro, "2026-08-30", -37.80m, "Anderer Laden");
        // an account of its own for this test (not the sample IBAN the other tests import), so what it remembers stays here
        var camt = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Fixture("statement.camt053.xml")).Replace("<IBAN>DE89370400440532013000</IBAN>", "<Othr><Id>KONTO-4711</Id></Othr>"));
        var dryRun = await DryRunAsync(anna, "auszug.xml", camt);
        var source = dryRun.GetProperty("accounts")[0].GetProperty("sourceKey").GetString();

        var mapped = await anna.OkAsync(anna.Put($"/api/imports/{dryRun.GetProperty("id").GetGuid()}/accounts", new { accounts = new[] { new { sourceKey = source, accountId = giro } } }));

        var account = mapped.GetProperty("accounts")[0];
        Assert.Equal(giro, account.GetProperty("accountId").GetGuid());
        Assert.Equal(dryRun.GetProperty("accounts")[0].GetProperty("runId").GetGuid(), account.GetProperty("runId").GetGuid());
        // on this account a payment of that amount is there already, three days earlier under another name: probably the same, shown with its reason
        Assert.Equal((1, 1), (Count(mapped, "new"), Count(mapped, "probablySame")));
        Assert.Equal("near_day", mapped.GetProperty("probablySame").GetProperty("items")[0].GetProperty("reason").GetString());
        await ApplyAllAsync(anna, mapped);
        var again = await DryRunAsync(anna, "auszug.xml", camt);
        Assert.Equal(giro, again.GetProperty("accounts")[0].GetProperty("accountId").GetGuid());

        var (status, body) = await anna.Put($"/api/imports/{dryRun.GetProperty("id").GetGuid()}/accounts", new { accounts = new[] { new { sourceKey = source, accountId = giro } } });
        Assert.Equal((HttpStatusCode.Conflict, "import.not_open"), (status, body.GetProperty("error").GetString()));
        var unknown = await anna.Put($"/api/imports/{again.GetProperty("id").GetGuid()}/accounts", new { accounts = new[] { new { sourceKey = "nicht-in-der-datei", accountId = giro } } });
        Assert.Equal((HttpStatusCode.BadRequest, "invalid"), (unknown.Status, unknown.Body.GetProperty("fields").GetProperty("accounts").GetString()));
    }

    [Fact]
    public async Task The_csv_column_step_proposes_roles_and_remembers_the_chosen_ones_with_the_account()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Spalten");
        var bytes = Encoding.UTF8.GetBytes("Datum;Text;Betrag;Notiz\n01.10.2026;Kiosk Beispiel;-2,00;egal\n02.10.2026;Bäckerei Beispiel;-3,00;egal\n");

        var columns = await anna.OkAsync(anna.UploadAsync("bank.csv", bytes));
        Assert.Equal(("columns", "utf-8", ";"), (columns.GetProperty("step").GetString(), columns.GetProperty("encoding").GetString(), columns.GetProperty("separator").GetString()));
        Assert.Equal(["booking_day", "purpose", "amount", "ignore"], columns.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(["01.10.2026", "Kiosk Beispiel", "-2,00", "egal"], columns.GetProperty("rows")[0].EnumerateArray().Select(c => c.GetString()));
        Assert.False(columns.TryGetProperty("accountId", out _));

        var noAmount = await anna.UploadAsync("bank.csv", bytes, ("roles", "booking_day,purpose,ignore,ignore"), ("accountId", account.ToString()));
        var noAccount = await anna.UploadAsync("bank.csv", bytes, ("roles", "booking_day,counterparty,amount,ignore"));
        var tooFew = await anna.UploadAsync("bank.csv", bytes, ("roles", "booking_day,amount"), ("accountId", account.ToString()));
        Assert.Equal("import.roles_amount", noAmount.Body.GetProperty("fields").GetProperty("roles").GetString());
        Assert.Equal("required", noAccount.Body.GetProperty("fields").GetProperty("accountId").GetString());
        Assert.Equal("import.roles_count", tooFew.Body.GetProperty("fields").GetProperty("roles").GetString());

        // the person says the second column is who was paid
        var dryRun = await anna.OkAsync(anna.UploadAsync("bank.csv", bytes, ("roles", "booking_day,counterparty,amount,ignore"), ("accountId", account.ToString())));
        Assert.Equal(["Bäckerei Beispiel", "Kiosk Beispiel"], dryRun.GetProperty("coming").GetProperty("items").EnumerateArray().Select(r => r.GetProperty("counterparty").GetString()));
        await ApplyAllAsync(anna, dryRun);

        var next = await anna.OkAsync(anna.UploadAsync("bank-november.csv", bytes));
        Assert.Equal(["booking_day", "counterparty", "amount", "ignore"], next.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(account, next.GetProperty("accountId").GetGuid());
    }

    [Fact]
    public async Task A_file_is_logged_when_read_planned_and_applied_with_counts_only()
    {
        FinanceApp.SkipIfMissing();
        var anna = await app.NewPersonAsync("l" + Guid.NewGuid().ToString("N")[..8]);
        var rows = FinanzguruWorkbook.Sample.Select(r => new Dictionary<string, string?>(r)).Append(
            FinanzguruWorkbook.Row("13.09.2026", 0m, "Kiosk Beispiel", "", "", "", "fg-0005")).ToArray();
        rows[^1]["Betrag"] = "viel";
        var before = app.Logs.Lines.Length;

        var dryRun = await DryRunAsync(anna, "finanzguru.xlsx", FinanzguruWorkbook.Create(rows));
        await ApplyAllAsync(anna, dryRun);

        var lines = app.Logs.Lines.Skip(before).Where(l => l.Contains("Import: ")).ToArray();
        Assert.Contains(lines, l => l.Contains("read a finanzguru file: 1 accounts, 4 rows read, 1 rows skipped (amount_unreadable=1)"));
        Assert.Contains(lines, l => l.Contains("dry run of a finanzguru file: 1 accounts (0 matched to an existing one, 1 to be made, 0 suggested by name)") && l.Contains("refused (amount_unreadable=1)"));
        Assert.Contains(lines, l => l.Contains("applied 1 accounts: new 4") && l.Contains("refused (amount_unreadable=1)"));
        // nothing of the file: no payee, purpose, file name, account name or amount
        var secrets = rows.SelectMany(r => r.Values).Where(v => v is { Length: > 4 } && v.Any(char.IsLetter)).Distinct().Append("finanzguru.xlsx").ToArray();
        Assert.NotEmpty(secrets);
        Assert.DoesNotContain(lines, l => secrets.Any(x => l.Contains(x!)));

    }

    [Fact]
    public async Task A_refused_row_shows_with_its_line_and_reason_and_the_lists_come_in_pages()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var rows = FinanzguruWorkbook.Sample.Select(r => new Dictionary<string, string?>(r)).Append(
            FinanzguruWorkbook.Row("13.09.2026", 0m, "Kiosk Beispiel", "", "", "", "fg-0005")).ToArray();
        rows[^1]["Betrag"] = "viel";

        var dryRun = await DryRunAsync(anna, "finanzguru.xlsx", FinanzguruWorkbook.Create(rows));
        var id = dryRun.GetProperty("id").GetGuid();

        Assert.Equal(1, dryRun.GetProperty("counts").GetProperty("refused").GetProperty("amount_unreadable").GetInt32());
        var refused = dryRun.GetProperty("refused").GetProperty("items").EnumerateArray().Single();
        Assert.Equal((8, "amount_unreadable"), (refused.GetProperty("line").GetInt32(), refused.GetProperty("reason").GetString()));
        Assert.Contains("viel", refused.GetProperty("text").GetString());
        var page1 = await anna.OkAsync(anna.Get($"/api/imports/{id}/rows?show=coming&limit=3"));
        var page2 = await anna.OkAsync(anna.Get($"/api/imports/{id}/rows?show=coming&limit=3&cursor={Uri.EscapeDataString(page1.GetProperty("next").GetString()!)}"));
        Assert.Equal(["2026-09-12", "2026-09-10", "2026-09-05", "2026-09-01"],
            page1.GetProperty("items").EnumerateArray().Concat(page2.GetProperty("items").EnumerateArray()).Select(r => r.GetProperty("day").GetString()));
        Assert.False(page2.TryGetProperty("next", out _));
        Assert.Equal(2, page1.GetProperty("items")[1].GetProperty("lines").GetInt32());
        var (status, body) = await anna.Get($"/api/imports/{id}/rows?show=alles");
        Assert.Equal((HttpStatusCode.BadRequest, "invalid"), (status, body.GetProperty("fields").GetProperty("show").GetString()));
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_is_refused_whole_with_its_code()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;

        var noFile = await anna.Post("/api/imports", new { });
        var dtd = await anna.UploadAsync("refused.xml", Encoding.UTF8.GetBytes("<!DOCTYPE x [<!ENTITY a \"a\">]><Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\"/>"));
        var bomb = await anna.UploadAsync("refused.xlsx", FinanzguruWorkbook.Zip(("xl/worksheets/sheet1.xml", new byte[8 * 1024 * 1024])));

        Assert.Equal((HttpStatusCode.BadRequest, "required"), (noFile.Status, noFile.Body.GetProperty("fields").GetProperty("file").GetString()));
        Assert.Equal((HttpStatusCode.BadRequest, "import.xml_refused"), (dtd.Status, dtd.Body.GetProperty("error").GetString()));
        Assert.Equal((HttpStatusCode.BadRequest, "import.zip_refused"), (bomb.Status, bomb.Body.GetProperty("error").GetString()));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from import_runs where user_id = $1 and file_name in ('refused.xml', 'refused.xlsx')", None, anna.Id));
    }
}
