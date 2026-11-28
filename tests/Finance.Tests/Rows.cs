using System.Globalization;
using System.Text;
using Finance.Imports;
using Finance.Tests.Fixtures;

namespace Finance.Tests;

/// <summary>Invented candidates for the ingest tests (SEC-06): a bakery, a kiosk, a market; the account is the public sample IBAN.</summary>
internal static class Rows
{
    /// <summary>The day the readers and the plan are told it is.</summary>
    public static readonly DateOnly Today = new(2026, 11, 28);

    /// <summary>The key of the tests' server (the same value the test app is started with), for the tokens of accounts in files.</summary>
    public static readonly IbanToken Tokens = new(Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()));

    /// <summary>Candidates as a reader hands them over for one account: nothing refused, no opening balance.</summary>
    public static SourceRows Source(params Candidate[] rows) => new(FinanzguruWorkbook.SampleIban, "Girokonto", "EUR", null, rows, null, []);

    public static Candidate Row(string day, decimal amount, string counterparty = "Bäckerei Beispiel", string purpose = "Brötchen", string? id = null,
        CandidateLine[]? lines = null, decimal? balance = null)
    {
        var date = DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new(FinanzguruWorkbook.SampleIban, id, date, null, Money.Of(amount, "EUR").Value, counterparty, purpose, Candidate.Booked, lines,
            balance is { } b ? new ReportedBalance(Money.Of(b, "EUR").Value, date) : null,
            Encoding.UTF8.GetBytes(string.Join(';', day, amount.ToString(CultureInfo.InvariantCulture), counterparty, purpose)));
    }
}
