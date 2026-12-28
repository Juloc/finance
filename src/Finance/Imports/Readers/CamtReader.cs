using System.Text;
using System.Xml;
using System.Xml.Linq;
using Base.Core;
using Finance.Bookings;

namespace Finance.Imports;

/// <summary>
/// The reader of ISO 20022 CAMT statements (.053) and reports (.052) (ARCHITECTURE 5), ported from FullWorth's <c>BankStatementFile.Camt</c>.
/// Elements are matched by their local name, so every version of the schema reads without one. The document is streamed (an entry at a time) and
/// never resolves anything: a DTD is refused (<see cref="ImportFile.Xml"/>). Like MT940 it never groups digits (<see cref="ImportNumber.ThreeDigitTail.Decimal"/>).
/// Changed from FullWorth: an entry without an amount or a date refuses its row instead of disappearing, the opening balance (OPBD, else PRCD) is
/// read for the balance check of ARCHITECTURE 4, and the statements of one file are grouped by their account.
/// </summary>
public static class CamtReader
{
    private sealed class Statement
    {
        public string Account = "", Key = "";
        public string? Currency;
        public ReportedBalance? Opening, Closing;
        public List<Candidate> Candidates { get; } = [];
        public List<RefusedRow> Refused { get; } = [];
    }

    public static Result<IReadOnlyList<SourceRows>> Read(byte[] bytes, IbanToken tokens)
    {
        var statements = new List<Statement>();
        var rows = 0;
        try
        {
            // from the bytes, not from decoded text: a CAMT document declares its own encoding
            using var xml = XmlReader.Create(new MemoryStream(bytes), ImportFile.Xml);
            xml.MoveToContent();
            if (!xml.NamespaceURI.Contains("camt.05", StringComparison.Ordinal))
                return Error.Invalid("import.format_unknown", "The XML is not a CAMT statement.");
            while (!xml.EOF)
            {
                if (xml.NodeType != XmlNodeType.Element) { xml.Read(); continue; }
                var line = ((IXmlLineInfo)xml).LineNumber;
                switch (xml.LocalName)
                {
                    case "Stmt" or "Rpt":
                        statements.Add(new Statement { Key = tokens.Of("") });
                        xml.Read();
                        break;
                    // the account and the balances stand before the entries in every version of the schema
                    case "Acct" when statements.Count > 0:
                        var account = (XElement)XNode.ReadFrom(xml);
                        var s = statements[^1];
                        s.Account = Value(Child(Child(account, "Id"), "IBAN")) ?? Value(Child(Child(Child(account, "Id"), "Othr"), "Id")) ?? "";
                        s.Key = tokens.Of(s.Account);
                        s.Currency = Value(Child(account, "Ccy"));
                        break;
                    case "Bal" when statements.Count > 0:
                        Balance(statements[^1], (XElement)XNode.ReadFrom(xml));
                        break;
                    case "Ntry" when statements.Count > 0:
                        var entry = (XElement)XNode.ReadFrom(xml);
                        var statement = statements[^1];
                        if (rows++ >= ImportFile.MaxRows)
                            return Error.Invalid("import.too_many_rows", $"The file has more than {ImportFile.MaxRows} rows.");
                        try { statement.Candidates.Add(Entry(statement, entry)); }
                        catch (ImportFile.Refusal r) { statement.Refused.Add(new(line, r.Reason, ImportFile.Clip(Text(entry)))); }
                        break;
                    default:
                        xml.Read();
                        break;
                }
            }
        }
        catch (XmlException) { return Error.Invalid("import.xml_refused", "The XML cannot be read, or it holds a DTD."); }
        if (statements.All(s => s.Candidates.Count == 0 && s.Refused.Count == 0 && s.Closing is null))
            return Error.Invalid("import.empty", "The CAMT document holds no entry and no balance.");

        var byAccount = statements.GroupBy(s => s.Account, StringComparer.Ordinal).ToArray();
        if (byAccount.Length > ImportFile.MaxAccounts) return Error.Invalid("import.too_many_accounts", $"The file holds more than {ImportFile.MaxAccounts} accounts.");
        return byAccount.Select(account =>
        {
            var candidates = new List<Candidate>();
            foreach (var statement in account)
            {
                // the closing balance is the balance after the statement's last row
                if (statement.Candidates.Count > 0 && statement.Closing is { } closing) statement.Candidates[^1] = statement.Candidates[^1] with { Balance = closing };
                candidates.AddRange(statement.Candidates);
            }
            var first = account.First();
            var last4 = ImportFile.Last4(account.Key);
            return new SourceRows(first.Key, last4 is null ? "CAMT" : "…" + last4, account.Select(s => s.Currency).FirstOrDefault(c => c is not null), last4,
                candidates, first.Opening, [.. account.SelectMany(s => s.Refused)], Iban: Finance.Accounts.AccountIds.IbanOf(account.Key));
        }).ToArray();
    }

    /// <summary>
    /// CLBD, the booked closing balance, is the only figure that can anchor an account (CLAV includes what is not settled). OPBD is the opening
    /// balance, and PRCD (the previous statement's close) stands for it where a bank sends that instead. An unreadable balance is no balance.
    /// </summary>
    private static void Balance(Statement statement, XElement balance)
    {
        var code = Value(Child(Child(Child(balance, "Tp"), "CdOrPrtry"), "Cd"));
        if (code is not ("CLBD" or "OPBD" or "PRCD")) return;
        ReportedBalance figure;
        try
        {
            var amount = Child(balance, "Amt");
            var money = ImportFile.Money(amount?.Value, ImportNumber.ThreeDigitTail.Decimal, Attribute(amount, "Ccy") ?? statement.Currency);
            if (Value(Child(balance, "CdtDbtInd")) == "DBIT") money = Money.Of(-money.Amount, money.Currency).Value;
            figure = new(money, Day(Child(balance, "Dt")) ?? throw new ImportFile.Refusal(ImportFile.DateMissing));
        }
        catch (ImportFile.Refusal) { return; }
        if (code == "CLBD") statement.Closing = figure;
        else statement.Opening ??= figure;
    }

    private static Candidate Entry(Statement statement, XElement entry)
    {
        var amount = Child(entry, "Amt");
        var money = ImportFile.Money(amount?.Value, ImportNumber.ThreeDigitTail.Decimal, Attribute(amount, "Ccy") ?? statement.Currency);
        var debit = Value(Child(entry, "CdtDbtInd")) == "DBIT";
        if (debit) money = Money.Of(-money.Amount, money.Currency).Value;
        var (booking, value) = (Day(Child(entry, "BookgDt")), Day(Child(entry, "ValDt")));
        if (booking is null && value is null) throw new ImportFile.Refusal(ImportFile.DateMissing);

        var ustrd = Descendants(entry, "Ustrd").Select(u => u.Value.Trim()).Where(u => u.Length > 0).ToArray();
        var purpose = ustrd.Length > 0 ? string.Join(' ', ustrd) : Value(Child(entry, "AddtlNtryInf")) ?? "";
        // the counterparty is the party that is not the account holder, which the direction of the entry tells
        var parties = Child(Descendants(entry, "TxDtls").FirstOrDefault(), "RltdPties");
        var party = Child(parties, debit ? "Cdtr" : "Dbtr");
        var counterparty = Value(Child(party, "Nm")) ?? Value(Child(Child(party, "Pty"), "Nm")) ?? "";
        // a report (.052) also carries what is not booked yet
        var status = Value(Child(entry, "Sts"))?.Contains("PDNG", StringComparison.Ordinal) == true ? Candidate.Pending : Candidate.Booked;
        return new(statement.Key, null, booking, value, money, ImportFile.Clean(counterparty, BookingLimits.Counterparty), ImportFile.Clean(purpose, BookingLimits.Purpose), status, null, null,
            Encoding.UTF8.GetBytes(entry.ToString(SaveOptions.DisableFormatting)));
    }

    /// <summary>A date element holds <c>Dt</c> or <c>DtTm</c> (or the date itself in older versions); a time is cut off by <see cref="ImportDate"/>.</summary>
    private static DateOnly? Day(XElement? element) =>
        element is null ? null : ImportFile.Day(Value(Child(element, "Dt")) ?? Value(Child(element, "DtTm")) ?? Value(element));

    /// <summary>The text of an entry as a refusal shows it: its values, one space between them.</summary>
    private static string Text(XElement entry) =>
        string.Join(' ', entry.DescendantNodes().OfType<XText>().Select(t => t.Value.Trim()).Where(t => t.Length > 0));

    private static IEnumerable<XElement> Descendants(XElement? root, string name) => root?.Descendants().Where(e => e.Name.LocalName == name) ?? [];

    private static XElement? Child(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    private static string? Value(XElement? element) => element?.Value.Trim() is { Length: > 0 } text ? text : null;

    private static string? Attribute(XElement? element, string name) => element?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value.Trim();
}
