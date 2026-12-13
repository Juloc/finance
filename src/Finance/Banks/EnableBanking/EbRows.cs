using System.Text;
using System.Text.Json;
using Finance.Bookings;
using Finance.Imports;

namespace Finance.Banks.EnableBanking;

/// <summary>A transaction of the bank as the sync works with it: the candidate every source hands the ingest, and what only a bank gives.</summary>
public sealed record BankRow(Candidate Row, string? EntryReference, string? Mcc, byte[]? CounterIbanToken, string? CounterIbanLast4 = null);

/// <summary>The rows of one page that could be read, and the reasons of those that could not (counted, never guessed).</summary>
public sealed record ParsedPage(IReadOnlyList<BankRow> Rows, IReadOnlyDictionary<string, int> Refused, string? ContinuationKey);

/// <summary>A balance the bank lists, as it sends it: the ISO 20022 type verbatim (ARCHITECTURE 6.7).</summary>
public sealed record BankBalance(string Type, Money Money, DateOnly? AsOf);

public sealed record ParsedBalances(IReadOnlyList<BankBalance> Balances, int Unreadable);

/// <summary>
/// What a transaction and a balance of the provider look like, read in one place (ARCHITECTURE 6.5.2, 6.7). A field that is missing or odd is "not
/// there", never a guess: an amount that cannot be read refuses its row, a date that cannot be read refuses its row, and a row with no date at all stays
/// dateless (O-1). A bank's number is read with the decimal mark only: "1.234" in a JSON amount is one euro and some cents, and a currency has no third
/// digit, so it is refused instead of read as a thousand. Every shape is [unconfirmed] until the owner's sandbox application has seen it.
/// </summary>
public static class EbRows
{
    public const string StatusRefused = "status_refused", StatusUnreadable = "status_unreadable", DuplicateKey = "duplicate_key";

    /// <summary>The reasons of this reader that a file's readers do not have (the others are <see cref="ImportFile.Reasons"/>); each has its text <c>import.reason.&lt;code&gt;</c>.</summary>
    public static readonly string[] Reasons = [StatusRefused, StatusUnreadable, DuplicateKey];

    /// <summary>The body of one page of <c>GET /accounts/{uid}/transactions</c>. Null when it holds no list of transactions.</summary>
    public static ParsedPage? ParsePage(JsonElement body, string sourceAccount, string accountCurrency, IbanToken tokens)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("transactions", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var rows = new List<BankRow>();
        var refused = new Dictionary<string, int>();
        foreach (var t in list.EnumerateArray())
        {
            try { rows.Add(Row(t, sourceAccount, accountCurrency, tokens)); }
            catch (ImportFile.Refusal r) { refused[r.Reason] = refused.GetValueOrDefault(r.Reason) + 1; }
        }
        return new(rows, refused, body.TryGetProperty("continuation_key", out var key) && key.ValueKind == JsonValueKind.String && key.GetString() is { Length: > 0 } k ? k : null);
    }

    private static BankRow Row(JsonElement t, string sourceAccount, string accountCurrency, IbanToken tokens)
    {
        // an element of another kind (a text, a number, null) is one row that cannot be read, never a crash of the whole read (BANKS-7)
        if (t.ValueKind != JsonValueKind.Object) throw new ImportFile.Refusal(StatusUnreadable);
        var amount = t.TryGetProperty("transaction_amount", out var a) ? a : default;
        var money = ImportFile.Money(Raw(amount, "amount"), ImportNumber.ThreeDigitTail.Decimal, Text(amount, "currency") ?? accountCurrency);
        // the sign comes from the indicator when there is one: the sign of the number is then ignored
        var signed = Text(t, "credit_debit_indicator")?.ToUpperInvariant() switch
        {
            "DBIT" => Money.Of(-Math.Abs(money.Amount), money.Currency).Value,
            "CRDT" => Money.Of(Math.Abs(money.Amount), money.Currency).Value,
            _ => money,
        };
        var status = Text(t, "status")?.ToUpperInvariant() switch
        {
            "BOOK" => Candidate.Booked,
            "PDNG" or "HOLD" or "OTHR" or "SCHD" => Candidate.Pending,
            "CNCL" or "RJCT" => throw new ImportFile.Refusal(StatusRefused),     // a cancelled or rejected payment is not a booking
            _ => throw new ImportFile.Refusal(StatusUnreadable),
        };
        var (bookingDate, valueDate) = (Text(t, "booking_date"), Text(t, "value_date"));
        var debit = signed.Amount < 0;
        var counterparty = ImportFile.Clean(Name(t, debit ? "creditor" : "debtor") ?? Name(t, debit ? "debtor" : "creditor") ?? "", BookingLimits.Counterparty);
        var iban = Iban(t, debit ? "creditor_account" : "debtor_account") ?? Iban(t, debit ? "debtor_account" : "creditor_account");
        var candidate = new Candidate(sourceAccount, null, Day(bookingDate ?? Text(t, "transaction_date") ?? valueDate), Day(valueDate), signed, counterparty,
            ImportFile.Clean(Purpose(t, counterparty), BookingLimits.Purpose), status, null, null, Encoding.UTF8.GetBytes(t.GetRawText()));
        // the last four of the reference after the blanks are taken out: the raw text may be longer than what is left of it
        var shown = iban is null ? null : IbanToken.Normalise(iban);
        return new(candidate, Text(t, "entry_reference") is { Length: > 0 and <= 200 } reference ? reference.Trim() : null,
            Text(t, "merchant_category_code") is { Length: > 0 and <= 10 } mcc ? mcc : null, iban is null ? null : Convert.FromHexString(tokens.Of(iban)), shown is { Length: >= 4 } ? shown[^4..] : null);
    }

    /// <summary>A date of a day or of a moment: the first ten characters when the eleventh is the <c>T</c>; any other format is not guessed (O-1).</summary>
    private static DateOnly? Day(string? text) => ImportFile.Day(text is { Length: > 10 } && text[10] == 'T' ? text[..10] : text);

    /// <summary>The remittance lines joined, else the note, else the text of the transaction code, each through the purpose normaliser.</summary>
    private static string Purpose(JsonElement t, string counterparty)
    {
        var lines = t.TryGetProperty("remittance_information", out var r) && r.ValueKind == JsonValueKind.Array
            ? string.Join(" | ", r.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString())) : Text(t, "remittance_information");
        var code = t.TryGetProperty("bank_transaction_code", out var c) ? Text(c, "description") : null;
        return new[] { lines, Text(t, "note"), code }.Select(raw => TransactionPurpose.Normalize(raw, counterparty)).FirstOrDefault(p => p is not null) ?? "";
    }

    private static string? Name(JsonElement t, string party) => t.TryGetProperty(party, out var p) ? Text(p, "name") : null;

    private static string? Iban(JsonElement t, string account) => t.TryGetProperty(account, out var a) && Text(a, "iban") is { Length: > 0 } iban ? iban : null;

    private static string? Text(JsonElement o, string name) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>A number or a text as its own text: the bank's number is never turned into a binary floating point on the way.</summary>
    private static string? Raw(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) : null;

    /// <summary>
    /// The balances of <c>GET /accounts/{uid}/balances</c>. One without an amount or a currency (its own, else the account's) is counted, never 0.
    /// A reference date in the future is true now: it is stored as <paramref name="today"/>; none at all is <paramref name="today"/> too.
    /// </summary>
    public static ParsedBalances ParseBalances(JsonElement body, string accountCurrency, DateOnly today)
    {
        var balances = new List<BankBalance>();
        var unreadable = 0;
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("balances", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var b in list.EnumerateArray())
            {
                if (b.ValueKind != JsonValueKind.Object) { unreadable++; continue; }
                var amount = b.TryGetProperty("balance_amount", out var a) ? a : default;
                try
                {
                    var money = ImportFile.Money(Raw(amount, "amount"), ImportNumber.ThreeDigitTail.Decimal, Text(amount, "currency") ?? accountCurrency);
                    var type = new string((Text(b, "balance_type") ?? "").ToUpperInvariant().Where(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_').Take(12).ToArray());
                    var asOf = Day(Text(b, "reference_date")) is { } day && day <= today ? day : today;
                    balances.Add(new(type.Length == 0 ? "OTHR" : type, money, asOf));
                }
                catch (ImportFile.Refusal) { unreadable++; }
            }
        return new(balances, unreadable);
    }
}
