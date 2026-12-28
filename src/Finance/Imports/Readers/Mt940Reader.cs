using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Base.Core;
using Finance.Bookings;

namespace Finance.Imports;

/// <summary>
/// The reader of SWIFT MT940 statements (ARCHITECTURE 5), ported from FullWorth's <c>BankStatementFile.Mt940</c> and <c>Mt940Information</c>, with
/// two changes: a <c>:61:</c> line that cannot be read refuses its row instead of disappearing, and the statements of one file are grouped by
/// their account (<c>:25:</c>), each with its opening and closing balance, for the balance check of ARCHITECTURE 4.
/// MT940 never groups digits and writes the decimal comma, so a lone separator is a decimal mark (<see cref="ImportNumber.ThreeDigitTail.Decimal"/>).
/// </summary>
public static partial class Mt940Reader
{
    /// <summary>
    /// <c>:61:</c>: value date, optional entry date, debit/credit mark, optional funds code, amount, type, then the references. D is money out, and a
    /// leading R (reversal) flips the mark.
    /// </summary>
    [GeneratedRegex(@"^(?<value>\d{6})(?<entry>\d{4})?(?<mark>[RE]?[CD])(?<funds>[A-Z])?(?<amount>[0-9][0-9,]{0,14})(?<type>[A-Z][A-Z0-9]{3})(?<rest>.*)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex LinePattern();

    /// <summary><c>:60F:</c>, <c>:62F:</c> and their intermediate forms: mark, date, currency, amount.</summary>
    [GeneratedRegex(@"^(?<mark>[CD])(?<date>\d{6})(?<currency>[A-Z]{3})(?<amount>[0-9][0-9,]{0,14})$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex BalancePattern();

    /// <summary>The SEPA labels inside a purpose; the purpose itself is the text after <c>SVWZ+</c>.</summary>
    [GeneratedRegex(@"(?<tag>EREF|KREF|MREF|CRED|DEBT|SVWZ|ABWA|ABWE|IBAN|BIC|COAM|OAMT)\+", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex SepaTag();

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Spaces();

    private sealed class Statement
    {
        public string Account = "";
        public string? Currency;
        public (decimal Amount, string Currency, string Date)? Opening, Closing;
        /// <summary>Set by the closing balance (and the available balances after it): a <c>:86:</c> after them is information for the account owner, not for the last statement line (IMP-6).</summary>
        public bool Ended;
        public List<(int Line, string Head, string? Info)> Entries { get; } = [];
    }

    public static Result<IReadOnlyList<SourceRows>> Read(string text, DateOnly today, IbanToken tokens)
    {
        var statements = new List<Statement>();
        Statement? current = null;
        foreach (var (line, tag, value) in Tags(text))
        {
            // :20: opens a statement; a file without one still has its first statement opened by whatever tag comes first
            if (tag == "20" || current is null) statements.Add(current = new Statement());
            switch (tag)
            {
                case "25":
                    current.Account = Reference(value);
                    break;
                case "60F" or "60M":
                    current.Opening = Figure(value, current);
                    break;
                case "62F" or "62M":
                    current.Closing = Figure(value, current);
                    current.Ended = true;
                    break;
                case "64" or "65":
                    current.Ended = true;
                    break;
                case "61":
                    current.Entries.Add((line, value, null));
                    break;
                case "86" when !current.Ended && current.Entries.Count > 0 && current.Entries[^1].Info is null:
                    // information belongs to the statement line above it
                    current.Entries[^1] = current.Entries[^1] with { Info = value };
                    break;
            }
        }
        if (statements.All(s => s.Entries.Count == 0 && s.Closing is null)) return Error.Invalid("import.empty", "The MT940 file holds no statement line and no balance.");
        if (statements.Sum(s => s.Entries.Count) > ImportFile.MaxRows) return Error.Invalid("import.too_many_rows", $"The file has more than {ImportFile.MaxRows} rows.");

        var byAccount = statements.GroupBy(s => s.Account, StringComparer.Ordinal).ToArray();
        if (byAccount.Length > ImportFile.MaxAccounts) return Error.Invalid("import.too_many_accounts", $"The file holds more than {ImportFile.MaxAccounts} accounts.");
        return byAccount.Select(account =>
        {
            var key = tokens.Of(account.Key);
            var candidates = new List<Candidate>();
            var refused = new List<RefusedRow>();
            foreach (var statement in account)
            {
                var first = candidates.Count;
                foreach (var (line, head, info) in statement.Entries)
                {
                    var raw = ":61:" + head + (info is null ? "" : "\n:86:" + info);
                    try { candidates.Add(Entry(key, head, info, statement.Currency, raw, today)); }
                    catch (ImportFile.Refusal r) { refused.Add(new(line, r.Reason, ImportFile.Clip(raw))); }
                }
                // the closing balance is the balance after the statement's last row; a statement without a readable row has nothing to hang it on
                if (candidates.Count > first && Balance(statement.Closing, today) is { } closing) candidates[^1] = candidates[^1] with { Balance = closing };
            }
            var currency = account.Select(s => s.Currency).FirstOrDefault(c => c is not null);
            var last4 = ImportFile.Last4(account.Key);
            return new SourceRows(key, last4 is null ? "MT940" : "…" + last4, currency, last4, candidates, Balance(account.First().Opening, today), refused, Iban: Finance.Accounts.AccountIds.IbanOf(account.Key));
        }).ToArray();
    }

    /// <summary>The account of <c>:25:</c> without the currency some banks append ("DE…000/EUR"): the same account is the same key either way.</summary>
    private static string Reference(string value)
    {
        var text = value.Trim();
        return text.Length > 4 && text[^4] == '/' && text[^3..].All(char.IsAsciiLetterUpper) ? text[..^4] : text;
    }

    /// <summary>A balance tag; the currency of the statement is the one its balances name. An unreadable balance is no balance (and so no anchor).</summary>
    private static (decimal, string, string)? Figure(string value, Statement statement)
    {
        if (BalancePattern().Match(value.Trim()) is not { Success: true } match) return null;
        decimal amount;
        try { amount = ImportNumber.Parse(Comma(match.Groups["amount"].Value), ImportNumber.ThreeDigitTail.Decimal); }
        catch (FormatException) { return null; }
        // a D balance is an overdrawn account
        if (match.Groups["mark"].Value == "D") amount = -amount;
        statement.Currency ??= match.Groups["currency"].Value;
        return (amount, match.Groups["currency"].Value, match.Groups["date"].Value);
    }

    private static ReportedBalance? Balance((decimal Amount, string Currency, string Date)? figure, DateOnly today) =>
        figure is { } f && Day(f.Date, today) is { } day && Money.Of(f.Amount, f.Currency) is { Ok: true } money ? new ReportedBalance(money.Value, day) : null;

    private static Candidate Entry(string key, string head, string? info, string? currency, string raw, DateOnly today)
    {
        if (LinePattern().Match(head.Split('\n')[0].Trim()) is not { Success: true } match) throw new ImportFile.Refusal(ImportFile.LineUnreadable);
        var mark = match.Groups["mark"].Value;
        var money = ImportFile.Money(Comma(match.Groups["amount"].Value), ImportNumber.ThreeDigitTail.Decimal, currency);
        if (mark.EndsWith('D') != mark.StartsWith('R')) money = Money.Of(-money.Amount, money.Currency).Value;
        var valueDay = Day(match.Groups["value"].Value, today) ?? throw new ImportFile.Refusal(ImportFile.DateUnreadable);
        var bookingDay = match.Groups["entry"].Success ? EntryDay(match.Groups["entry"].Value, valueDay) : valueDay;
        var (purpose, counterparty) = Information(info);
        return new(key, null, bookingDay, valueDay, money, ImportFile.Clean(counterparty, BookingLimits.Counterparty), ImportFile.Clean(purpose, BookingLimits.Purpose), Candidate.Booked, null, null, Encoding.UTF8.GetBytes(raw));
    }

    /// <summary>MT940 writes a round amount as "100,": the comma is always there, the digits after it are not.</summary>
    private static string Comma(string amount) => amount.EndsWith(',') ? amount + "0" : amount;

    /// <summary>
    /// YYMMDD. MT940 has no century; a statement this app reads is never from the 1900s, and never from more than a year ahead: a statement that says so
    /// is misread, and a date in a far future must not become a booking or an anchor.
    /// </summary>
    private static DateOnly? Day(string text, DateOnly today) =>
        DateOnly.TryParseExact("20" + text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day <= today.AddYears(1) ? day : null;

    /// <summary>The entry date is MMDD and lies within days of the value date, so a December entry on a January value date is of the year before.</summary>
    private static DateOnly EntryDay(string text, DateOnly valueDay)
    {
        var (month, day) = (int.Parse(text[..2], CultureInfo.InvariantCulture), int.Parse(text[2..], CultureInfo.InvariantCulture));
        var year = valueDay.Year + (month - valueDay.Month > 6 ? -1 : valueDay.Month - month > 6 ? 1 : 0);
        return month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new DateOnly(year, month, day) : throw new ImportFile.Refusal(ImportFile.DateUnreadable);
    }

    /// <summary>
    /// The purpose and the counterparty of <c>:86:</c> (FullWorth's <c>Mt940Information</c>): three digits of a transaction code, then fields
    /// <c>?NN</c>. <c>?00</c> is the posting text, <c>?20</c>–<c>?29</c> and <c>?60</c>–<c>?63</c> the purpose in pieces of 27 characters, <c>?32</c>/<c>?33</c>
    /// the name. The pieces join without a separator, and the field's hard wrap after 65 characters is not a space either: the bank cuts by count,
    /// not by word (a name cut as "Musterma nn" was the result of adding one). Without fields the whole text is the purpose.
    /// </summary>
    private static (string Purpose, string Counterparty) Information(string? field)
    {
        if (string.IsNullOrWhiteSpace(field)) return ("", "");
        var text = field.Replace("\r", "").Replace("\n", "").Trim();
        var start = text.IndexOf('?');
        if (start < 0 || start > 3 || !text[..start].All(char.IsAsciiDigit)) return (Clean(Sepa(text)), "");
        string posting = "";
        var purpose = new StringBuilder();
        var name = new StringBuilder();
        foreach (var part in text[(start + 1)..].Split('?'))
        {
            if (part.Length < 2 || !char.IsAsciiDigit(part[0]) || !char.IsAsciiDigit(part[1])) continue;
            switch (int.Parse(part[..2], CultureInfo.InvariantCulture))
            {
                case 0: posting = part[2..]; break;
                case >= 20 and <= 29 or >= 60 and <= 63: purpose.Append(part[2..]); break;
                case 32 or 33: name.Append(part[2..]); break;
            }
        }
        var readable = Clean(Sepa(purpose.ToString()));
        return (readable.Length > 0 ? readable : Clean(posting), Clean(name.ToString()));
    }

    /// <summary>The readable purpose of a text with SEPA labels: the part after <c>SVWZ+</c>, else the free text before the first label.</summary>
    private static string Sepa(string purpose)
    {
        var tags = SepaTag().Matches(purpose);
        if (tags.Count == 0) return purpose;
        var svwz = tags.FirstOrDefault(t => t.Groups["tag"].Value == "SVWZ");
        if (svwz is null) return purpose[..tags[0].Index];
        var next = tags.FirstOrDefault(t => t.Index > svwz.Index);
        return purpose[(svwz.Index + svwz.Length)..(next?.Index ?? purpose.Length)];
    }

    private static string Clean(string value) => Spaces().Replace(value.Trim(), " ");

    /// <summary>The tags of the text with the line each starts on. A tag's value goes on over the following lines until the next <c>:tag:</c>; a lone "-" ends a message.</summary>
    private static IEnumerable<(int Line, string Tag, string Value)> Tags(string text)
    {
        string? tag = null;
        var start = 0;
        var value = new StringBuilder();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Trim() == "-") continue;
            if (line.StartsWith(':') && line.IndexOf(':', 1) is var close and > 1)
            {
                if (tag is not null) yield return (start, tag, value.ToString());
                (tag, start) = (line[1..close], i + 1);
                value.Clear().Append(line[(close + 1)..]);
            }
            else if (tag is not null) value.Append('\n').Append(line);
        }
        if (tag is not null) yield return (start, tag, value.ToString());
    }
}
