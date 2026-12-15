using System.Text;
using Finance.Banks;
using Finance.Banks.FinTs;
using Finance.Imports;

namespace Finance.Tests;

/// <summary>The pure parts of a FinTS read (ARCHITECTURE 6.9): identities, rows and their keys, and what a failure comes to. No database, no bank.</summary>
public class FinTsRowsTests
{
    private static readonly IbanToken Tokens = new(Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()));

    private static FinTsTransaction Tx(string material, decimal amount = -10m, bool pending = false, string? counterparty = "Beispiel-Laden", string? account = null, string? description = "Einkauf") =>
        new(FinTsKeys.Key(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 1), amount, "EUR", "NTRFNONREF", material), new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 1), amount, "EUR", counterparty, description, ":61:" + material, pending, account);

    [Fact]
    public void The_identity_of_an_account_is_a_token_over_the_bank_and_the_iban_or_for_a_depot_its_number()
    {
        var cash = new FinTsAccount("DE89 3704 0044 0532 0130 00", "TESTDEFFXXX", "1234567", null, null, "Konto", "EUR");
        var same = cash with { Iban = "de89370400440532013000", ProductName = "another name" };
        var depot = new FinTsAccount("", "", "7654321", "00", null, "Depot", "EUR", IsDepot: true);

        Assert.Equal(FinTsRows.Identity(Tokens, cash), FinTsRows.Identity(Tokens, same));          // spaces and case are not part of it, the name is not either
        Assert.NotEqual(FinTsRows.Identity(Tokens, cash), FinTsRows.Identity(Tokens, depot));
        Assert.NotEqual(FinTsRows.Identity(Tokens, depot), FinTsRows.Identity(Tokens, depot with { SubAccount = "01" }));
        Assert.Matches("^[0-9a-f]{32}$", FinTsRows.Identity(Tokens, cash));
        Assert.DoesNotContain("0532", FinTsRows.Identity(Tokens, cash));
        Assert.True(FinTsRows.CanBeKeyed(depot));
        Assert.False(FinTsRows.CanBeKeyed(new FinTsAccount("", "", null, null, null, null, "EUR")));
    }

    [Fact]
    public void Identical_rows_count_up_across_pages_and_booked_ones_come_before_pending_ones()
    {
        var counter = new BankIngest.ReadState();
        var (first, _) = FinTsRows.Read([Tx("a", pending: true), Tx("a"), Tx("b")], "src", Tokens, counter);
        var (second, _) = FinTsRows.Read([Tx("a")], "src", Tokens, counter);

        // [a pending, a, b] is read as [a, b, a pending]: the booked rows first
        Assert.Equal(["booked", "booked", "pending"], first.Select(r => r.Row.Row.Status));
        Assert.Equal(["#1", "#1", "#2"], first.Select(r => r.Key[^2..]));
        Assert.Equal(first[0].Key[..^2], first[2].Key[..^2]);
        Assert.NotEqual(first[0].Key[..^2], first[1].Key[..^2]);
        Assert.Equal("#3", second[0].Key[^2..]);                                         // the next page goes on counting
        Assert.All(first.Concat(second), r => Assert.Null(r.AltKey));
    }

    [Fact]
    public void A_row_becomes_a_candidate_with_its_text_cleaned_its_day_and_the_mt940_as_raw_and_only_an_iban_becomes_a_token()
    {
        var (rows, refused) = FinTsRows.Read([Tx("a", -12.5m, counterparty: "Beispiel\nLaden", account: "DE89370400440532013000"), Tx("b", account: "1234567")], "src", Tokens, new BankIngest.ReadState());

        Assert.Empty(refused);
        var (iban, number) = (rows.Single(r => r.Row.Row.Money.Amount == -12.5m).Row, rows.Single(r => r.Row.Row.Money.Amount == -10m).Row);
        Assert.Equal(("Beispiel Laden", "Einkauf", new DateOnly(2026, 11, 1)), (iban.Row.Counterparty, iban.Row.Purpose, iban.Row.BookingDay));
        Assert.Equal(Convert.FromHexString(Tokens.Of("DE89370400440532013000")), iban.CounterIbanToken);
        Assert.Null(number.CounterIbanToken);                                           // an account number is no IBAN
        Assert.Equal(":61:a", Encoding.UTF8.GetString(iban.Row.Raw));
        Assert.Null(iban.EntryReference);
    }

    [Fact]
    public void An_amount_that_is_not_money_is_refused_with_the_reason_of_the_file_readers_and_never_guessed()
    {
        var (rows, refused) = FinTsRows.Read([Tx("a", 1.005m), Tx("b", 2m) with { Currency = "ZZZ" }, Tx("c", 3m)], "src", Tokens, new BankIngest.ReadState());

        Assert.Single(rows);
        Assert.Equal(new Dictionary<string, int> { [ImportFile.AmountTooPrecise] = 1, [ImportFile.CurrencyUnknown] = 1 }, refused);
    }

    [Theory]
    [InlineData("pin_wrong", "bank.fints_pin_wrong", true)]
    [InlineData("access_locked", "bank.fints_access_locked", true)]
    [InlineData("renew_at_bank", "bank.fints_renew_at_bank", true)]
    [InlineData("bank_error", "bank.fints_bank_error", false)]
    [InlineData("transport_http", "bank.provider_unavailable", false)]
    [InlineData("wire_segment", "bank.fints_sync_failed", false)]
    public void A_failure_of_the_dialog_has_our_code_and_only_a_wrong_PIN_or_a_locked_access_needs_a_person(string exceptionCode, string code, bool needsPerson)
    {
        var failure = FinTsFailure.From(new FinTsException("the bank's text", exceptionCode, bankCode: "9942x!"));

        Assert.Equal((code, needsPerson), (failure.Code, failure.NeedsPerson));
        Assert.True(failure.BankCode is null || failure.BankCode.All(char.IsAsciiLetterOrDigit));       // the bank's code only ever as letters and digits, never its text
        Assert.DoesNotContain("text", failure.ToError().Message);
    }
}
