using Base.Data;
using System.Text.Json;
using Finance.Tests.Fixtures;
using static Finance.Tests.Fixtures.RevolutWorkbook;

namespace Finance.Tests;

/// <summary>A Revolut statement uploaded: its account is proposed from the person's account at Revolut in the statement's currency, and no other (invented values).</summary>
public class RevolutImportTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_statement_goes_to_the_account_at_Revolut_with_the_same_currency()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        var usd = await person.AccountAsync("Dollar");
        var other = await person.AccountAsync("Girokonto");
        await app.Db.ExecAsync("update accounts set institution = 'Revolut', currency = 'USD' where id = $1", None, usd);
        await app.Db.ExecAsync("update accounts set institution = 'Beispielbank' where id = $1", None, other);
        var file = Csv(English,
            Row("CARD_PAYMENT", "Current", "2024-12-15 10:23:45", "2024-12-16 03:00:00", "Laden Beispiel", "-19.99", "0.0", "USD", "COMPLETED", "80.01"),
            Row("CARD_PAYMENT", "Current", "2024-12-16 10:23:45", "2024-12-16 10:23:50", "Laden Beispiel", "-4.0", "0.0", "GBP", "COMPLETED", "10.0"));

        var dry = await person.OkAsync(person.UploadAsync("revolut.csv", file));

        var accounts = dry.GetProperty("accounts").EnumerateArray().ToDictionary(a => a.GetProperty("name").GetString()!);
        Assert.Equal(usd, accounts["Revolut USD"].GetProperty("accountId").GetGuid());
        Assert.Equal("bank", accounts["Revolut USD"].GetProperty("matchedBy").GetString());
        Assert.False(accounts["Revolut GBP"].TryGetProperty("accountId", out _));       // no account at Revolut with this currency: a new one is proposed
        Assert.Equal("Revolut", accounts["Revolut GBP"].GetProperty("newInstitution").GetString());
    }
}
