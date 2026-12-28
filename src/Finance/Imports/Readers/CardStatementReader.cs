using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Ocr;
using Finance.Bookings;

namespace Finance.Imports;

/// <summary>
/// The reader of a credit card's monthly statement as a PDF (Ikano Bank; ARCHITECTURE 5.2). Pure: the lines of <see cref="IOcr"/> in, one card account out. The text is walked from the top through its blocks: the payments under
/// "Gesamtsaldo alt", "Umsätze" with the purchases under each card, "Buchungen … % Finanzierung" with the instalments.
/// <para>A sign stands behind its amount: "-" is debt, "+" is money for the person. <b>Nothing is guessed</b>: a row of a block that holds an amount and is not understood, or a total that does not come out
/// (before + payments + refunds − purchases = "Saldo gesamt", to the cent), refuses the whole file. The two "Saldo" of the blocks are only shown sums, the bank's own corrections move between the blocks, so they are not checked.</para>
/// </summary>
public static partial class CardStatementReader
{
    public const string Bank = "Ikano Bank", AccountName = "Ikano Kreditkarte";

    /// <summary>A plan longer than this is no instalment purchase but a row misread.</summary>
    private const int MaxMonths = 240;
    private const string Eur = "EUR";

    private enum Block { Head, Payments, Sales, Between, Financing, End }

    private sealed class Unknown(string row) : Exception { public string Row => row; }

    public static CardRead Read(IEnumerable<OcrLine> lines, IbanToken tokens)
    {
        var rows = PdfText.Rows(lines).Select(r => Plain(r.Text)).ToList();
        if (rows.Count == 0) return Refuse("import.pdf_no_text", "The PDF holds no text.");
        var text = string.Join(' ', rows);
        if (!text.Contains("ikano", StringComparison.OrdinalIgnoreCase) || PeriodRow().Match(text) is not { Success: true } period) return Refuse("import.pdf_unknown", "The PDF is no statement this app reads.");
        try
        {
            var (from, to) = (Day(period.Groups[1].Value, ""), Day(period.Groups[2].Value, ""));
            if (from > to || ContractRow().Match(text) is not { Success: true } contract) return Refuse("import.card_head", "The period or the contract number of the statement cannot be read.");
            return new Walk(from, to, Debit(text, tokens)).Run(rows, contract.Groups[1].Value, tokens);
        }
        catch (Unknown u) { return new(null, Error.Invalid("import.card_row", "A row of the statement is not understood."), new(Row: ImportFile.Clip(u.Row))); }
        catch (ImportFile.Refusal) { return Refuse("import.card_head", "The period or the contract number of the statement cannot be read."); }
    }

    private static CardRead Refuse(string code, string message) => new(null, Error.Invalid(code, message));

    /// <summary>The walk through the rows of one statement.</summary>
    private sealed class Walk(DateOnly from, DateOnly to, CardDebit? debit)
    {
        private readonly List<Candidate> _bookings = [];
        private readonly List<CardRate> _rates = [];
        private readonly List<CardPlanStart> _starts = [];
        private Block _block = Block.Head;
        private bool _card;
        private decimal? _before, _after, _interest;
        private string _key = "";

        public CardRead Run(List<string> rows, string contract, IbanToken tokens)
        {
            _key = tokens.Of(contract);
            foreach (var row in rows) Row(row);
            if (_before is not { } before || _after is not { } after) return Refuse("import.card_totals", "The statement's totals cannot be read.");
            var computed = before + _bookings.Sum(b => b.Money.Amount);
            if (computed != after) return new(null, Error.Invalid("import.card_sum", "The statement does not add up."), new(computed, after));
            // oldest first, as every reader hands its rows over; the balance of the statement's day is the one after its last row
            var ordered = _bookings.OrderBy(b => b.BookingDay).ToList();
            if (ordered.Count > 0) ordered[^1] = ordered[^1] with { Balance = new(Of(after), to) };
            return new(new SourceRows(_key, AccountName, Eur, ImportFile.Last4(contract), ordered, new(Of(before), from), [], MadeKind: "credit_card", MadeInstitution: Bank,
                Card: new(from, to, Eur, before, after, _rates, _starts, debit)));
        }

        private void Row(string row)
        {
            if (_block == Block.End) return;
            if (TotalBefore().Match(row) is { Success: true } b) { _before = Signed(b, row); _block = Block.Payments; return; }
            if (TotalAfter().Match(row) is { Success: true } a) { _after = Signed(a, row); _block = Block.End; return; }
            if (_block == Block.Head) return;
            if (FinancingRow().Match(row) is { Success: true } f) { _block = Block.Financing; _interest = ImportNumber.Parse(f.Groups[1].Value, ImportNumber.ThreeDigitTail.Decimal); return; }
            if (row.StartsWith("Umsätze", StringComparison.OrdinalIgnoreCase) && !AmountRow().IsMatch(row)) { _block = Block.Sales; _card = false; return; }
            if (BlockBalance().Match(row) is { Success: true } balance)
            {
                if (balance.Groups[1].Value.StartsWith("n", StringComparison.OrdinalIgnoreCase)) _block = Block.Between;
                return;
            }
            if (HeadRow().IsMatch(row)) return;     // the head of the first page stands on the next one too
            if (_block == Block.Sales && CardRow().IsMatch(row)) { _card = true; return; }
            // a row without a day and without an amount is no booking: the heads of the columns, "Seite 1 von 2", the foot of the page
            if (!DayRow().IsMatch(row) && !AmountRow().IsMatch(row)) return;
            switch (_block)
            {
                case Block.Payments: Payment(row); break;
                case Block.Sales: Sale(row); break;
                case Block.Financing: Financed(row); break;
                default: throw new Unknown(row);
            }
        }

        private void Payment(string row)
        {
            if (One().Match(row) is not { Success: true } m || !PaymentWords().IsMatch(m.Groups[2].Value) || m.Groups[4].Length == 0) throw new Unknown(row);
            // a payment moves money between the person's own accounts; the bank collects it from the account it names for the next debit, which is what finds the other half
            var collected = m.Groups[2].Value.Contains("lastschrift", StringComparison.OrdinalIgnoreCase);
            Add(row, Day(m.Groups[1].Value, row), null, Signed(m.Groups[3], m.Groups[4], row), Bank, m.Groups[2].Value, !m.Groups[2].Value.StartsWith("Gutschrift", StringComparison.OrdinalIgnoreCase), collected ? debit : null);
        }

        private void Sale(string row)
        {
            var m = Two().Match(row);
            if (!m.Success || m.Groups[5].Length == 0) throw new Unknown(row);
            var text = m.Groups[3].Value;
            if (Correction().IsMatch(text) || Rebooked().IsMatch(NoDash(text))) return;
            var (day, booked, amount) = (Day(m.Groups[1].Value, row), Day(m.Groups[2].Value, row), Signed(m.Groups[4], m.Groups[5], row));
            if (!_card)
            {
                if (!CostWords().IsMatch(text)) throw new Unknown(row);
                Add(row, day, booked, amount, Bank, text);
                return;
            }
            var foreign = "";
            if (Foreign().Match(text) is { Success: true } fx) (text, foreign) = (fx.Groups[1].Value, $"{fx.Groups[3].Value} {fx.Groups[2].Value}, Kurs {fx.Groups[4].Value}");
            var (name, place, klarna) = Merchant(text);
            Add(row, day, booked, amount, name, string.Join(" · ", new[] { klarna ? "über Klarna" : "", place, foreign }.Where(x => x.Length > 0)));
        }

        private void Financed(string row)
        {
            var m = Two().Match(row);
            if (!m.Success) throw new Unknown(row);
            var (text, sign) = (NoDash(m.Groups[3].Value), m.Groups[5]);
            if (Rate().Match(text) is { Success: true } r && sign.Value != "+")
            {
                var (paid, of) = (Number(r.Groups[2].Value), Number(r.Groups[3].Value));
                if (paid < 1 || of < paid || of > MaxMonths) throw new Unknown(row);
                _rates.Add(new(r.Groups[1].Value, Positive(m.Groups[4], row), paid, of, _interest));
                return;
            }
            if (sign.Length == 0) throw new Unknown(row);
            if (Start().Match(text) is { Success: true } s && Number(s.Groups[1].Value) is > 0 and <= MaxMonths and var months)
            {
                if (sign.Value == "-") _starts.Add(new(s.Groups[2].Value, Positive(m.Groups[4], row), months, Day(m.Groups[1].Value, row), _interest));
                return;
            }
            if (Correction().IsMatch(text)) return;
            if (!CostWords().IsMatch(text)) throw new Unknown(row);
            Add(row, Day(m.Groups[1].Value, row), Day(m.Groups[2].Value, row), Signed(m.Groups[4], sign, row), Bank, text);
        }

        private void Add(string row, DateOnly day, DateOnly? booked, decimal amount, string who, string purpose, bool transfer = false, CardDebit? other = null) =>
            _bookings.Add(new(_key, null, day, booked, Of(amount), ImportFile.Clean(who, BookingLimits.Counterparty), ImportFile.Clean(purpose, BookingLimits.Purpose), Candidate.Booked, null, null,
                Encoding.UTF8.GetBytes(row), IsTransfer: transfer) { CounterToken = other?.Token, CounterLast4 = other?.Last4 });
    }

    // ---- figures and days: only through the readers of money and dates

    private static Money Of(decimal amount) => Money.Of(amount, Eur).Value;

    private static decimal Positive(Group amount, string row)
    {
        try { return ImportFile.Money(amount.Value, ImportNumber.ThreeDigitTail.Grouping, Eur).Amount; }
        catch (ImportFile.Refusal) { throw new Unknown(row); }
    }

    private static decimal Signed(Group amount, Group sign, string row) => Positive(amount, row) * (sign.Value == "-" ? -1 : 1);

    /// <summary>A total: without a sign it can only be nothing.</summary>
    private static decimal Signed(Match total, string row) =>
        Signed(total.Groups[1], total.Groups[2], row) is var amount && amount != 0 && total.Groups[2].Length == 0 ? throw new Unknown(row) : amount;

    /// <summary>A day with a year of two digits is one of this century.</summary>
    private static DateOnly Day(string text, string row)
    {
        try { return ImportDate.Parse(text.Length == 8 ? text[..6] + "20" + text[6..] : text); }
        catch (FormatException) { throw new Unknown(row); }
    }

    private static int Number(string digits) => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>One kind of space and of minus, so the patterns below need to know one of each; and no comma of the text that landed alone between an amount and its sign.</summary>
    private static string Plain(string text) => Stray().Replace(Spaces().Replace(text.Replace('−', '-').Replace('–', '-').Replace('\u00a0', ' '), " ").Trim(), "");

    /// <summary>
    /// The text without a dash that stands alone. The PDF holds the dash of "RATENKAUF, 003 MONATE - NAME" as a piece of its own, so where in the text it comes back is only near its place (<see cref="PdfText.Rows"/>).
    /// </summary>
    private static string NoDash(string text) => Spaces().Replace(Dash().Replace(text, " "), " ").Trim();

    // ---- words

    /// <summary>
    /// The shop of a purchase apart from its place and country: "NAME PLACE CC" ends with the country's two letters and the place before them. The place is taken off only where it is a plain word and something is left for the name;
    /// what is taken off stands in the purpose, so nothing of the row is lost. "Klarna*Name" is a purchase at Name.
    /// </summary>
    internal static (string Name, string Place, bool Klarna) Merchant(string text)
    {
        var klarna = KlarnaRow().Match(text) is { Success: true } k;
        var name = klarna ? KlarnaRow().Replace(text, "") : text;
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2 || words[^1] is not { Length: 2 } country || !country.All(char.IsAsciiLetterUpper) || country is "AG" or "KG" or "EG") return (name.Trim(), "", klarna);
        var keep = words.Length - 1;
        if (keep >= 2 && words[keep - 1] is { Length: >= 3 } place && place.All(c => char.IsLetter(c) || c == '-') && !NoPlace.Contains(place.ToUpperInvariant()))
        {
            keep--;
            if (keep >= 2 && PlacePrefix.Contains(words[keep - 1].ToUpperInvariant())) keep--;
        }
        return (string.Join(' ', words[..keep]), string.Join(' ', words[keep..]), klarna);
    }

    private static readonly HashSet<string> NoPlace = new(StringComparer.Ordinal) { "GMBH", "OHG", "MBH", "INC", "LTD", "LLC", "PLC", "SARL", "MARKT", "SHOP", "STORE", "ONLINE" };
    private static readonly HashSet<string> PlacePrefix = new(StringComparer.Ordinal) { "BAD", "SANKT", "ST.", "NEW", "LOS", "LAS", "SAN", "DEN" };

    /// <summary>"ziehen wir den Betrag von … Euro am … von Deinem Konto IBAN …": null when the person pays by themselves.</summary>
    private static CardDebit? Debit(string text, IbanToken tokens)
    {
        if (DebitRow().Match(text) is not { Success: true } m) return null;
        var amount = Positive(m.Groups[1], m.Value);
        var iban = IbanToken.Normalise(m.Groups[3].Value);
        return amount == 0 ? null : new(Day(m.Groups[2].Value, m.Value), amount, iban.Length is >= 15 and <= 34 && !iban.Contains('*') && !iban[4..].Contains('X') ? tokens.Of(iban) : null, ImportFile.Last4(iban));
    }

    private const string D = @"(\d{2}\.\d{2}\.(?:\d{4}|\d{2}))", A = @"(\d[\d.]*,\d{2}) ?([+-])?";

    // the totals are set in a wide bold type, and the text layer then holds "Saldo gesa m t :": a space can stand between any two of their letters
    private const string SALDO = "S ?a ?l ?d ?o ?";

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"(?<=\d,\d{2}) [,.](?= ?[+-]?$)")] private static partial Regex Stray();
    [GeneratedRegex(@"(?<= )-(?= )|^- | -$")] private static partial Regex Dash();
    [GeneratedRegex(@"Abrechnung vom " + D + " bis " + D, RegexOptions.IgnoreCase)] private static partial Regex PeriodRow();
    [GeneratedRegex(@"Vertrags-?ID: ?(\d[\d ]{5,33}\d)", RegexOptions.IgnoreCase)] private static partial Regex ContractRow();
    [GeneratedRegex(@"Betrag von (\d[\d.]*,\d{2}) ?(?:Euro|EUR|€) am " + D + @" von \w+ Konto,?(?: mit der)? IBAN:? ?([A-Z]{2}[\dX*]{2}[\dA-Z* ]{6,36}?)(?= ein\b| [a-zäöü]|[.,]|$)")] private static partial Regex DebitRow();
    [GeneratedRegex("G ?e ?s ?a ?m ?t ?" + SALDO + "a ?l ?t ?: ?" + A, RegexOptions.IgnoreCase)] private static partial Regex TotalBefore();
    [GeneratedRegex(SALDO + "g ?e ?s ?a ?m ?t ?: ?" + A, RegexOptions.IgnoreCase)] private static partial Regex TotalAfter();
    [GeneratedRegex(@"\b" + SALDO + @"(a ?l ?t|n ?e ?u) ?: ?\d[\d.]*,\d{2}", RegexOptions.IgnoreCase)] private static partial Regex BlockBalance();
    [GeneratedRegex(@"^Buchungen (\d{1,2}(?:,\d{1,3})?) ?% Finanzierung", RegexOptions.IgnoreCase)] private static partial Regex FinancingRow();
    [GeneratedRegex(@"^(?:Abrechnung vom|Kreditkartennummer|Vertrags-?ID|Datum:|Abrechnungsmonat|Kreditrahmen|Verfügbarer Betrag|Belegdatum)", RegexOptions.IgnoreCase)] private static partial Regex HeadRow();
    [GeneratedRegex(@"^(?:Visa|Mastercard)\b.*[\dX*]{4} ?[\dX*]{4} ?\d{4}$", RegexOptions.IgnoreCase)] private static partial Regex CardRow();
    [GeneratedRegex(@"^\d{2}\.\d{2}\.\d{2}")] private static partial Regex DayRow();
    [GeneratedRegex(@"\d,\d{2}(?: ?[+-])?$")] private static partial Regex AmountRow();
    [GeneratedRegex("^" + D + " (.+?) " + A + "$")] private static partial Regex One();
    [GeneratedRegex("^" + D + " " + D + " (.+?) " + A + "$")] private static partial Regex Two();
    [GeneratedRegex(@"^(?:Lastschrift|Zahlung|Überweisung|Gutschrift|Rücklastschrift|Rückzahlung)", RegexOptions.IgnoreCase)] private static partial Regex PaymentWords();
    [GeneratedRegex(@"^(?:\w*zins\w*|\w*gebühr\w*|\w*gebuehr\w*|\w*entgelt\w*)\b", RegexOptions.IgnoreCase)] private static partial Regex CostWords();
    [GeneratedRegex(@"^Automatische Saldenkorrektur\b", RegexOptions.IgnoreCase)] private static partial Regex Correction();
    [GeneratedRegex(@"^Umbuchung in Ratenkauf\b", RegexOptions.IgnoreCase)] private static partial Regex Rebooked();
    [GeneratedRegex(@"^Ratenkauf, ?(\d{1,3}) Monate? ?(?:- ?)?(.+?)(?: -)?$", RegexOptions.IgnoreCase)] private static partial Regex Start();
    [GeneratedRegex(@"^Rate (.+?) ?\((\d{1,3}) ?/ ?(\d{1,3})\)$", RegexOptions.IgnoreCase)] private static partial Regex Rate();
    [GeneratedRegex(@"^(.+?) ([A-Z]{3}) (\d[\d.]*,\d{2})(?: ?[+-])? (\d[\d.]*,\d+)$")] private static partial Regex Foreign();
    [GeneratedRegex(@"^Klarna ?\* ?", RegexOptions.IgnoreCase)] private static partial Regex KlarnaRow();
}
