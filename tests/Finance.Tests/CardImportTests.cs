using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Banks;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>A credit card statement on the whole way: the PDF uploaded, its dry run, the apply, and what stands on the accounts then (ARCHITECTURE 5.2). Every value is invented.</summary>
public class CardImportTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly string[] Files = ["march", "april", "june"];

    private Task<Person> PersonAsync() => app.NewPersonAsync("card-" + Guid.NewGuid().ToString("N")[..8]);

    private static DateOnly D(int month, int day) => new(2025, month, day);

    /// <summary>Three statements that follow one another (May is not among them): -100 → -140 → -90, and June begins with another figure than April ends with.</summary>
    private static string Statement(string name) => name switch
    {
        "march" => CardSample.Of(D(2, 24), D(3, 23), -100m, -140m, [CardSample.Paid(D(3, 3), 100m)], [CardSample.Row(D(3, 5), "LADEN BEISPIEL MUSTERSTADT DE", -140m)]),
        "april" => CardSample.Of(D(3, 24), D(4, 23), -140m, -90m, [CardSample.Paid(D(4, 2), 140m)], [CardSample.Row(D(3, 24), "CAFE BEISPIEL MUSTERSTADT DE", -45m), CardSample.Row(D(3, 24), "CAFE BEISPIEL MUSTERSTADT DE", -45m)], debit: (D(5, 2), 90m)),
        _ => CardSample.Of(D(5, 24), D(6, 23), -60m, -75m, null, [CardSample.Row(D(6, 1), "KIOSK BEISPIEL MUSTERSTADT DE", -15m)]),
    };

    internal static async Task<JsonElement> ReadAsync(Person p, string statement)
    {
        var dry = await p.OkAsync(p.UploadAsync("abrechnung.pdf", CardSample.Pdf(statement)));
        var run = dry.GetProperty("accounts")[0];
        return await p.OkAsync(p.Post($"/api/imports/{run.GetProperty("runId").GetGuid()}/apply", new { digest = run.GetProperty("digest").GetString() }));
    }

    private async Task<List<string>> RowsAsync(Person p) => await app.Db.QueryAsync(
        "select b.day::text || ' ' || b.amount::text || ' ' || b.counterparty from bookings b join accounts a on a.id = b.account_id where b.user_id = $1 and a.kind = 'credit_card' order by b.day, b.amount, b.counterparty", r => r.GetString(0), None, p.Id);

    private async Task<decimal> BalanceAsync(Person p) => decimal.Parse((await p.OkAsync(p.Get("/api/accounts"))).GetProperty("items").EnumerateArray()
        .Single(a => a.GetProperty("kind").GetString() == "credit_card").GetProperty("balances")[0].GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_statement_makes_a_card_account_that_is_right_to_the_cent_and_the_same_file_again_changes_nothing()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();

        var first = await ReadAsync(p, Statement("april"));
        var rows = await RowsAsync(p);
        var again = await ReadAsync(p, Statement("april"));

        Assert.Equal((3, 1), (first.GetProperty("new").GetInt32(), first.GetProperty("balances").GetInt32()));
        Assert.Equal(["2025-03-24 -45.00 CAFE BEISPIEL", "2025-03-24 -45.00 CAFE BEISPIEL", "2025-04-02 140.00 Ikano Bank"], rows);
        Assert.Equal((0, 3), (again.GetProperty("new").GetInt32(), again.GetProperty("same").GetInt32()));
        Assert.Equal(rows, await RowsAsync(p));
        Assert.Equal(-90m, await BalanceAsync(p));
        var account = (await app.Db.QueryAsync("select kind, institution, iban_last4 from accounts where user_id = $1", r => (r.GetString(0), r.GetString(1), r.GetString(2)), None, p.Id)).Single();
        Assert.Equal(("credit_card", "Ikano Bank", "0001"), account);
    }

    [Theory]
    [InlineData("march,april,june")]
    [InlineData("june,march,april")]
    [InlineData("april,june,march")]
    public async Task The_order_in_which_statements_are_read_makes_no_difference(string order)
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();

        foreach (var name in order.Split(',')) await ReadAsync(p, Statement(name));

        Assert.Equal(["2025-03-03 100.00 Ikano Bank", "2025-03-05 -140.00 LADEN BEISPIEL", "2025-03-24 -45.00 CAFE BEISPIEL", "2025-03-24 -45.00 CAFE BEISPIEL", "2025-04-02 140.00 Ikano Bank", "2025-06-01 -15.00 KIOSK BEISPIEL"], await RowsAsync(p));
        Assert.Equal(-75m, await BalanceAsync(p));                 // the newest statement's, whatever was read last
        Assert.Equal(Files.Length, await app.Db.ScalarAsync<long>("select count(*) from balances where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task The_debit_of_the_bank_and_the_payment_on_the_card_are_one_transfer_so_a_purchase_counts_once_on_its_day()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var current = await p.AccountAsync("Girokonto");
        await app.Db.ExecAsync("update accounts set iban_token = $2, iban_last4 = '3000' where id = $1", None, current, Convert.FromHexString(app.Services.GetRequiredService<IbanToken>().Of(CardSample.Iban)));
        var debit = await p.BookingAsync(current, "2025-04-03", -140m, "Ikano Bank");

        await ReadAsync(p, Statement("march"));
        await ReadAsync(p, Statement("april"));

        var partner = await app.Db.QueryAsync("select x.amount, x.day::text from bookings b join bookings x on x.transfer_id = b.transfer_id and x.id <> b.id where b.user_id = $1 and b.id = $2", r => (r.GetDecimal(0), r.GetString(1)), None, p.Id, debit);
        Assert.Equal([(140m, "2025-04-02")], partner);
        var counted = await app.Db.QueryAsync("select day::text, amount from counted_rows where user_id = $1 order by day, amount", r => (r.GetString(0), r.GetDecimal(1)), None, p.Id);
        Assert.Equal([("2025-03-05", -140m), ("2025-03-24", -45m), ("2025-03-24", -45m)], counted);
    }

    [Fact]
    public async Task The_whole_example_is_read_out_of_a_real_pdf_with_its_text_layer()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();

        await ReadAsync(p, CardSample.Full.Replace("2031", "2025").Replace(".31  ", ".25  "));

        Assert.Equal(["2025-03-30 20.00 WWW.BUCHLADEN.EXAMPLE", "2025-04-01 50.00 Ikano Bank", "2025-04-19 -240.00 MOEBELHAUS BEISPIEL", "2025-04-20 -21.00 Lampenladen"], await RowsAsync(p));
        Assert.Equal(-1391m, await BalanceAsync(p));
    }

    [Fact]
    public async Task Nothing_is_taken_from_a_statement_that_does_not_add_up()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();

        var (status, body) = await p.UploadAsync("abrechnung.pdf", CardSample.Pdf(CardSample.Of(D(3, 24), D(4, 23), -140m, -90.01m, [CardSample.Paid(D(4, 2), 140m)], [CardSample.Row(D(3, 24), "CAFE BEISPIEL MUSTERSTADT DE", -90m)])));

        Assert.Equal((HttpStatusCode.BadRequest, "import.card_sum"), (status, body.GetProperty("error").GetString()));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task A_statement_without_a_booking_still_gives_the_account_and_what_is_owed_and_goes_with_its_rollback()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();

        await ReadAsync(p, CardSample.Of(D(3, 24), D(4, 23), -200m, -200m, financed: [CardSample.Row(D(4, 23), "RATE MOEBELHAUS BEISPIEL (002/004)", 100m, sign: false)]));

        Assert.Equal(-200m, await BalanceAsync(p));
        var run = await app.Db.ScalarAsync<Guid>("select id from import_runs where user_id = $1", None, p.Id);
        await p.OkAsync(p.Post($"/api/imports/{run}/rollback", new { }));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1", None, p.Id));
    }
}
