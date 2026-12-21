using System.Globalization;
using Finance.Banks.FinTs;
using Finance.Tests.FinTs;

namespace Finance.Tests;

/// <summary>
/// The bank's side of FinTS, in memory (TEST-01, ARCHITECTURE 6.9): an <see cref="IFinTsTransport"/> that reads the app's messages with the app's own
/// parser and answers the way a bank does, in the messages' own wire format. It knows a login and a PIN, a cash account and a depot, pages of MT940
/// with a touchdown, an MT535, and a TAN (typed, or approved in an app) that the bank asks for when the test says so. Every name, number and text is
/// invented; the IBAN is the public sample one. Nothing real is ever called: the app's HTTP transport is replaced by this.
/// </summary>
public sealed class FakeFinTsBank : IFinTsTransport
{
    public const string Login = "testlogin", FirstPin = "wPx97531q", ChangedPin = "wPx86420q", TanCode = "wTx802468q", SampleIban = "DE89370400440532013000";

    private readonly object _gate = new();
    private int _dialogs;

    public string Pin { get; set; } = FirstPin;
    /// <summary>The login the bank accepts (a test that counts its own requests sets its own).</summary>
    public string LoginName { get; set; } = Login;
    /// <summary>The bank has locked the access (9931): whatever the PIN.</summary>
    /// <summary>The Kontoart the bank reports for the cash account (HIUPD), "1" is a Girokonto.</summary>
    public string CashKind { get; set; } = "1";
    /// <summary>The bank leaves the Kontoart out of HIUPD, as what a connection stored before 1.0.3 knows.</summary>
    public bool OmitKinds { get; set; }
    /// <summary>The version of the account list (UPD): a client that names an older one gets the list again at the dialog start, as a real bank does.</summary>
    public int UpdVersion { get; set; } = 3;
    public bool Locked { get; set; }
    /// <summary>The bank answers the login with the text ING sends when it wants one login on its website first (9942, the PIN is not what is wrong).</summary>
    public bool RenewAtBank { get; set; }
    /// <summary>ING's way: a dialog start without HKTAN (also the one-step 999 synchronisation) is answered 9800 + 9942 "renew your authentication".</summary>
    public bool RenewWithoutHktan { get; set; }
    public const string RenewText = "Bitte erneuern Sie ihre Authentifizierung. Einfach unter ING.de einloggen.";
    /// <summary>The first dialog of a login wants a TAN (an HKTAN for the identification), until one was given.</summary>
    public bool TanAtOpen { get; set; }
    /// <summary>The transactions need a TAN (HKTAN for HKKAZ), until one was given.</summary>
    public bool TanAtTransactions { get; set; }
    /// <summary>The TAN is an approval in the bank's app (3955/3956) to be polled, not a number to type.</summary>
    public bool Decoupled { get; set; }
    /// <summary>What the person did in the app.</summary>
    public bool Approved { get; set; }
    /// <summary>The person refused in the app: the poll is answered with an error.</summary>
    public bool Refused { get; set; }
    /// <summary>A TAN has been given: no later dialog asks for one (the bank's exemption).</summary>
    public bool ScaValid { get; set; }
    public decimal Balance { get; set; } = 1234.56m;
    /// <summary>The next messages fail on the way (a network hiccup) instead of being answered: how many are left to fail.</summary>
    public int FailNext { get; set; }
    /// <summary>The pages of the cash account: booked MT940 and, perhaps, the unbooked one. The second page is asked for with the touchdown of the first.</summary>
    public List<(string Booked, string? Pending)> Pages { get; } = [];
    public string DepotReport { get; set; } = Mt535(new DateOnly(2026, 11, 20));

    /// <summary>The segment types of each message the app sent, in order: what it asked.</summary>
    public List<string[]> Requests { get; } = [];
    /// <summary>The window of each HKKAZ: from, to, touchdown.</summary>
    public List<(DateOnly From, DateOnly To, string Touchdown)> Windows { get; } = [];
    /// <summary>The number of messages that carried a PIN the bank did not accept.</summary>
    public int WrongPins { get; private set; }
    private readonly Dictionary<string, int> _wrongBy = [], _askedBy = [];
    /// <summary>The messages that carried one of these PINs, right or wrong: a test that counts its own requests uses a PIN nobody else has, so a read of another test that outlives it does not count.</summary>
    public int RequestsOf(params string[] pins) { lock (_gate) return pins.Sum(p => _askedBy.GetValueOrDefault(p)); }
    /// <summary>The wrong-PIN messages that carried one of these PINs. A read that outlives its test (the wait for an approval polls minutes later) still sends its own old PIN, so a test that counts uses PINs nobody else has.</summary>
    public int WrongPinsOf(params string[] pins) { lock (_gate) return pins.Sum(p => _wrongBy.GetValueOrDefault(p)); }

    public void Reset()
    {
        lock (_gate)
        {
            (CashKind, OmitKinds) = ("1", false);
            (Pin, LoginName, Locked, RenewAtBank, RenewWithoutHktan, TanAtOpen, TanAtTransactions, Decoupled, Approved, Refused, ScaValid, Balance) = (FirstPin, Login, false, false, false, false, false, false, false, false, false, 1234.56m);
            Pages.Clear();
            FailNext = 0;
            Requests.Clear();
            Windows.Clear();
            WrongPins = 0;
            _wrongBy.Clear();
            _askedBy.Clear();
            DepotReport = Mt535(new DateOnly(2026, 11, 20));
        }
    }

    // ---- what the tests put on the bank's side

    /// <summary>An MT940 of booked rows, dated by the test (a day, a signed amount, the :86: field). Invented in every part.</summary>
    public static string Mt940(params (DateOnly Day, decimal Amount, string Field86)[] rows)
    {
        var text = new System.Text.StringBuilder(":20:STARTUMS\r\n:25:12345678/1234567\r\n:60F:C260101EUR0,00\r\n");
        foreach (var (day, amount, field) in rows)
            text.Append($":61:{day:yyMMdd}{day:MMdd}{(amount < 0 ? 'D' : 'C')}{Math.Abs(amount).ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',')}NTRFNONREF\r\n:86:{field}\r\n");
        return text.Append(":62F:C260101EUR0,00").ToString();
    }

    /// <summary>The field :86: of a row: a posting text, a purpose and a name, in the structured form German banks use.</summary>
    public static string Field86(string name, string purpose) => $"166?00Lastschrift?20SVWZ+{purpose}?32{name}";

    public static string Mt535(DateOnly day) => string.Join("\r\n",
        ":16R:GENL", ":28E:1/ONLY", $":98A::STAT//{day:yyyyMMdd}", ":16S:GENL",
        ":16R:FIN", ":35B:ISIN DE000EXMPL01", "/DE/EXM001", "BEISPIEL-ETF EINS", ":93B::AGGR//UNIT/12,5", ":90B::MRKT//ACTU/EUR20,", $":98A::PRIC//{day:yyyyMMdd}", ":19A::HOLD//EUR250,", ":70E::HOLD//Einstandskurs EUR 123,45", ":16S:FIN");

    // ---- the bank

    public Task<byte[]> SendAsync(Uri endpoint, byte[] message, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (FailNext > 0) { FailNext--; throw new HttpRequestException("the network failed (test)"); }
            var request = FinTsResponseParser.Parse(message);
            Requests.Add([.. request.Segments.Select(s => s.Type).Where(t => t.StartsWith("HK", StringComparison.Ordinal))]);
            var incoming = request.Find("HNHBK")!.GetText(3, 0);
            var dialog = incoming == "0" ? "DLG" + ++_dialogs : incoming;
            var codes = new List<FinTsGroup>();
            var body = new List<FinTsSegment>();

            var sign = request.Find("HNSHA");
            var (pin, tan) = (sign?.GetText(3, 0) ?? "", sign?.GetText(3, 1) ?? "");
            var login = request.Find("HKIDN")?.GetText(2, 0) ?? Login;
            _askedBy[pin] = _askedBy.GetValueOrDefault(pin) + 1;
            if (Locked) codes.Add(Code("9931", "Zugang gesperrt."));
            else if (RenewAtBank || (RenewWithoutHktan && request.Find("HKIDN") is not null && request.Find("HKTAN") is null)) codes.Add(Code("9942", RenewText));
            else if (pin != Pin || login != LoginName) codes.Add(Code("9942", "PIN falsch."));
            if (codes.Count > 0)
            {
                if (!Locked && !RenewAtBank && !RenewWithoutHktan) { WrongPins++; _wrongBy[pin] = _wrongBy.GetValueOrDefault(pin) + 1; }
                return Task.FromResult(Reply(dialog, [Code("9800", "Der Dialog wurde abgebrochen."), .. codes], []));
            }

            codes.Add(Code("0010", "Nachricht entgegengenommen."));
            if (request.Find("HKSYN") is not null) body.AddRange(Announcement(codes));
            else if (int.TryParse(request.Find("HKVVB")?.GetText(2, 0), out var upd) && upd < UpdVersion)   // an older UPD: the bank sends the accounts again
            {
                body.Add(new([Header("HIUPA", 3), G(UpdVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))]));
                body.AddRange(AccountSegments());
            }

            var hktan = request.Find("HKTAN");
            var asksForTan = hktan?.GetText(1, 0) == "4" && !ScaValid && (hktan.GetText(2, 0) == "HKIDN" ? TanAtOpen : hktan.GetText(2, 0) == "HKKAZ" && TanAtTransactions);
            if (hktan?.GetText(1, 0) == "2") { if (tan == TanCode) ScaValid = true; else return Task.FromResult(Reply(dialog, [Code("9941", "TAN ungueltig.")], [])); }
            if (hktan?.GetText(1, 0) == "S")
            {
                if (Refused) return Task.FromResult(Reply(dialog, [Code("9955", "Freigabe abgelehnt.")], []));
                if (!Approved) return Task.FromResult(Reply(dialog, [Code("3956", "Freigabe noch nicht erteilt.")], []));
                ScaValid = true;
            }
            if (asksForTan)
            {
                codes.Add(Decoupled ? Code("3955", "Bitte in der App freigeben.") : Code("0030", "Auftrag empfangen, TAN erforderlich."));
                body.Add(Challenge());
                return Task.FromResult(Reply(dialog, codes, body));
            }

            foreach (var segment in request.Segments)
                switch (segment.Type)
                {
                    case "HKSAL":
                        body.Add(new([Header("HISAL", 7), G(SampleIban, "TESTDEFFXXX"), G("Girokonto Beispiel"), G("EUR"), G("C", Balance.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ','), "EUR", $"{DateTime.Now:yyyyMMdd}")]));
                        break;
                    case "HKKAZ":
                        var (from, to, touchdown) = (segment.GetText(3, 0), segment.GetText(4, 0), segment.GetText(6, 0));
                        Windows.Add((DateOnly.ParseExact(from, "yyyyMMdd", CultureInfo.InvariantCulture), DateOnly.ParseExact(to, "yyyyMMdd", CultureInfo.InvariantCulture), touchdown));
                        var page = touchdown.StartsWith("TD", StringComparison.Ordinal) ? int.Parse(touchdown[2..], CultureInfo.InvariantCulture) : 0;
                        if (page < Pages.Count)
                        {
                            var (booked, pending) = Pages[page];
                            var groups = new List<FinTsGroup> { Header("HIKAZ", 7), FinTsGroup.Of(FinTsValue.B(System.Text.Encoding.Latin1.GetBytes(booked))) };
                            if (pending is not null) groups.Add(FinTsGroup.Of(FinTsValue.B(System.Text.Encoding.Latin1.GetBytes(pending))));
                            body.Add(new(groups));
                            if (page + 1 < Pages.Count) codes.Add(FinTsGroup.Of(FinTsValue.T("3040"), FinTsValue.T("-"), FinTsValue.T("Weitere Daten folgen."), FinTsValue.T("TD" + (page + 1))));
                        }
                        break;
                    case "HKWPD":
                        body.Add(new([Header("HIWPD", 6), FinTsGroup.Of(FinTsValue.B(System.Text.Encoding.Latin1.GetBytes(DepotReport)))]));
                        break;
                }
            return Task.FromResult(Reply(dialog, codes, body));
        }
    }

    // ---- wire

    private static FinTsGroup Header(string type, int version) => FinTsGroup.Of(FinTsValue.T(type), FinTsValue.T("5"), FinTsValue.T(version.ToString(CultureInfo.InvariantCulture)));

    private static FinTsGroup G(params string[] values) => FinTsGroup.Of([.. values.Select(v => v.Length == 0 ? FinTsValue.E() : FinTsValue.T(v))]);

    private static FinTsGroup Code(string code, string text) => FinTsGroup.Of(FinTsValue.T(code), FinTsValue.T("-"), FinTsValue.T(text));

    private FinTsSegment Challenge() => new([Header("HITAN", 6), G("4"), G(""), G("TASK-1"), G(Decoupled ? "Bitte die Anmeldung in der App der Bank freigeben." : "Bitte die TAN aus der App der Bank eingeben.")]);

    private static byte[] Reply(string dialog, IEnumerable<FinTsGroup> codes, IEnumerable<FinTsSegment> body)
    {
        List<FinTsSegment> segments =
        [
            new([FinTsGroup.Of(FinTsValue.T("HNHBK"), FinTsValue.T("1"), FinTsValue.T("3")), G("000000000300"), G("300"), G(dialog), G("1")]),
            new([Header("HIRMG", 2), .. codes]),
            .. body,
        ];
        return FinTsWire.Serialize(segments);
    }

    /// <summary>The HIUPD of the two accounts; without <see cref="OmitKinds"/> with their Kontoart.</summary>
    private IEnumerable<FinTsSegment> AccountSegments()
    {
        yield return new([Header("HIUPD", 6), G("1234567", "", "280", "12345678"), G(SampleIban), G("kunde1"), G(OmitKinds ? "" : CashKind), G("EUR"), G("Erika Musterfrau"), G(""), G("Girokonto Beispiel")]);
        yield return new([Header("HIUPD", 5), G("7654321", "", "280", "12345678"), G("kunde1"), G(OmitKinds ? "" : "33"), G("EUR"), G("Erika Musterfrau"), G(""), G("Depot Beispiel")]);
    }

    /// <summary>What the bank announces about itself in the synchronisation: its data version, the TAN methods, what needs a TAN, the versions, a system id and the accounts.</summary>
    private IEnumerable<FinTsSegment> Announcement(List<FinTsGroup> codes)
    {
        codes.Add(FinTsGroup.Of(FinTsValue.T("3920"), FinTsValue.T("-"), FinTsValue.T("Zugelassene Verfahren"), FinTsValue.T("942")));
        yield return new([Header("HIBPA", 3), G("5")]);
        yield return new([Header("HIUPA", 3), G(UpdVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
        yield return new([Header("HISYN", 4), G("SYSTEM-ID-1")]);
        foreach (var account in AccountSegments()) yield return account;
        yield return new([Header("HIPINS", 1), G("1"), G("2"), G("HKKAZ", TanAtTransactions ? "J" : "N", "HKSAL", "N", "HKWPD", "N")]);
        yield return Decoupled ? HitansFixture.Segment(7, HitansFixture.Method(7, "942", "App-Freigabe", "Decoupled", polls: (3, 1, 1))) : HitansFixture.Segment(6, HitansFixture.Method(6, "942", "TAN-Eingabe"));
        yield return new([Header("HISALS", 7), G("1")]);
        yield return new([Header("HIKAZS", 7), G("1")]);
        yield return new([Header("HIWPDS", 6), G("1")]);
    }
}
