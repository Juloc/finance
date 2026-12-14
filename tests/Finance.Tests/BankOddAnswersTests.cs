using System.Text.Json;
using Finance.Banks.EnableBanking;

namespace Finance.Tests;

/// <summary>An answer of the provider of the wrong shape is a refused row or an unreadable balance, never a crash of the read (BANKS-7). Pure.</summary>
public class BankOddAnswersTests
{
    private const string Debit = """{"transaction_amount": {"amount": "12.50", "currency": "EUR"}, "credit_debit_indicator": "DBIT", "status": "BOOK", "booking_date": "2026-11-20", "creditor": {"name": "Kiosk Beispiel"}}""";

    private static ParsedPage Page(string json) => EbRows.ParsePage(JsonDocument.Parse($$"""{"transactions": {{json}}}""").RootElement, "src", "EUR", Rows.Tokens)!;

    [Theory]
    [InlineData("""["x"]""")]
    [InlineData("[5]")]
    [InlineData("[null]")]
    [InlineData("[[]]")]
    public void A_transaction_that_is_not_an_object_is_one_refused_row(string list)
    {
        var page = Page(list);

        Assert.Empty(page.Rows);
        Assert.Equal(1, page.Refused[EbRows.StatusUnreadable]);
    }

    [Fact]
    public void The_good_rows_beside_an_odd_one_are_read()
    {
        var page = Page($"""[null, {Debit}]""");

        Assert.Single(page.Rows);
        Assert.Equal(1, page.Refused[EbRows.StatusUnreadable]);
    }

    [Fact]
    public void A_counter_account_that_is_shorter_than_four_characters_once_the_blanks_are_gone_is_a_row_without_its_last_four()
    {
        var page = Page("[" + Debit.Replace("\"creditor\"", "\"creditor_account\": {\"iban\": \"DE 1\"}, \"creditor\"") + "]");

        Assert.Empty(page.Refused);
        Assert.Null(page.Rows.Single().CounterIbanLast4);
    }

    [Theory]
    [InlineData("""["x"]""")]
    [InlineData("[7, null]")]
    public void A_balance_that_is_not_an_object_is_counted_as_unreadable(string list)
    {
        var parsed = EbRows.ParseBalances(JsonDocument.Parse($$"""{"balances": {{list}}}""").RootElement, "EUR", Rows.Today);

        Assert.Empty(parsed.Balances);
        Assert.True(parsed.Unreadable > 0);
    }
}
