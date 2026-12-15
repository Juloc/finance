using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Finance.Banks.FinTs;

/// <summary>
/// The dialogs with the bank. One instance serves one read at a time: it remembers the shape of the last message it sent and of the last depot
/// answer for the log (never a value), so it is created for a read and not shared. The clock is only for the time the two message headers carry.
/// </summary>
public sealed class FinTsClient(IFinTsTransport transport, TimeProvider time, ILogger<FinTsClient>? log = null)
{
    public async Task<FinTsBankParameters> SynchronizeAsync(
        FinTsBankProfile bank,
        FinTsCredentials credentials,
        CancellationToken cancellationToken = default)
    {
        credentials.Validate();
        ValidateBank(bank);
        var parameters = EmptyParameters();
        var session = new FinTsSessionState("0", 1, parameters);
        LogDiagnostics("synchronize", bank, parameters, null);
        var response = await SendAsync(bank, credentials, session,
            [FinTsMessages.Identify(bank, credentials.UserId, "0"), FinTsMessages.ProcessPrep(parameters, credentials.ProductId), FinTsMessages.Sync()],
            null, cancellationToken);
        response.ThrowOnError(lastSentShape);
        var merged = FinTsResponseParser.MergeParameters(parameters, response);
        var dialogId = FinTsResponseParser.DialogId(response);
        var syncedSession = new FinTsSessionState(dialogId, 2, merged);
        if (dialogId != "0")
        {
            try { await SendAsync(bank, credentials, syncedSession, [FinTsMessages.End(dialogId)], null, cancellationToken); }
            catch { }
        }
        return merged;
    }

    public async Task<FinTsOpenResult> OpenAsync(
        FinTsBankProfile bank,
        FinTsCredentials credentials,
        FinTsBankParameters parameters,
        CancellationToken cancellationToken = default)
    {
        credentials.Validate();
        ValidateBank(bank);
        var session = new FinTsSessionState("0", 1, parameters);
        var segments = new List<FinTsSegment>
        {
            FinTsMessages.Identify(bank, credentials.UserId, parameters.SystemId),
            FinTsMessages.ProcessPrep(parameters, credentials.ProductId)
        };
        var tanVersion = TanVersion(parameters) ?? DialogInitFallback(parameters);
        LogDiagnostics("open", bank, parameters, tanVersion);
        if (tanVersion is { } version)
            segments.Add(FinTsMessages.TanProcess4("HKIDN", version, parameters.TanMedium));

        var response = await SendAsync(bank, credentials, session, segments, null, cancellationToken);
        var merged = FinTsResponseParser.MergeParameters(parameters, response);
        var opened = new FinTsSessionState(FinTsResponseParser.DialogId(response), 2, merged);
        if (response.NeedsTan)
        {
            var challenge = FinTsResponseParser.Challenge(response, merged)
                            ?? throw new FinTsException("Bank requires TAN but returned no HITAN challenge.", "tan_challenge_missing");
            return new FinTsOpenResult(challenge.IsDecoupled ? FinTsResultKind.TanPending : FinTsResultKind.TanRequired, opened, challenge);
        }
        response.ThrowOnError(lastSentShape);
        return new FinTsOpenResult(FinTsResultKind.Success, opened);
    }

    public Task<FinTsOpenResult> SubmitDialogTanAsync(
        FinTsBankProfile bank,
        FinTsCredentials credentials,
        FinTsSessionState session,
        FinTsTanChallenge challenge,
        string tan,
        CancellationToken cancellationToken = default)
        => ContinueDialogAsync(bank, credentials, session, challenge, tan, false, cancellationToken);

    public Task<FinTsOpenResult> PollDialogTanAsync(
        FinTsBankProfile bank,
        FinTsCredentials credentials,
        FinTsSessionState session,
        FinTsTanChallenge challenge,
        CancellationToken cancellationToken = default)
        => ContinueDialogAsync(bank, credentials, session, challenge, string.Empty, true, cancellationToken);

    public async Task<FinTsResult<FinTsBalance>> GetBalanceAsync(
        FinTsBankProfile bank,
        FinTsCredentials credentials,
        FinTsSessionState session,
        FinTsAccount account,
        CancellationToken cancellationToken = default)
    {
        var version = AccountVersion(session.Parameters, "HISALS", 7, 5, account);
        var segments = BusinessWithTan(session.Parameters, "HKSAL", FinTsMessages.Balance(account, version));
        var response = await SendAsync(bank, credentials, session, segments, null, cancellationToken);
        var next = Advance(session, response);
        if (response.NeedsTan) return TanResult<FinTsBalance>(response, next);
        response.ThrowOnError(lastSentShape);
        return FinTsResponseParser.Balance(response) is { } balance ? FinTsResult<FinTsBalance>.Success(balance, next) : FinTsResult<FinTsBalance>.Empty(next);
    }

    public async Task<FinTsResult<IReadOnlyList<FinTsTransaction>>> GetTransactionsAsync(
        FinTsBankProfile bank,
        FinTsCredentials credentials,
        FinTsSessionState session,
        FinTsAccount account,
        DateOnly from,
        DateOnly to,
        string? touchdown = null,
        CancellationToken cancellationToken = default)
    {
        if (to < from) throw new ArgumentException("FinTS transaction end date must be >= start date.");
        var version = AccountVersion(session.Parameters, "HIKAZS", 7, 5, account);
        var request = FinTsMessages.Transactions(account, version, from, to, touchdown);
        IReadOnlyList<FinTsSegment> segments = touchdown is null ? BusinessWithTan(session.Parameters, "HKKAZ", request) : [request];
        var response = await SendAsync(bank, credentials, session, segments, null, cancellationToken);
        var next = Advance(session, response);
        if (response.NeedsTan) return TanResult<IReadOnlyList<FinTsTransaction>>(response, next);
        response.ThrowOnError(lastSentShape);
        LastStatementRaw = FinTsResponseParser.StatementsRaw(response);
        return FinTsResult<IReadOnlyList<FinTsTransaction>>.Success(FinTsResponseParser.Transactions(response), next, response.Touchdown);
    }

    public async Task<FinTsResult<IReadOnlyList<FinTsHolding>>> GetPortfolioAsync(
        FinTsBankProfile bank,
        FinTsCredentials credentials,
        FinTsSessionState session,
        FinTsAccount depot,
        string? touchdown = null,
        CancellationToken cancellationToken = default)
    {
        // Nennt die Bank keine Version, wird 6 angenommen und nicht 7: HKWPD gibt es in
        // den Versionen 5 und 6. Eine 7 zu schicken heisst, eine Nachricht zu behaupten, die es nicht
        // gibt - die Bank lehnt sie ab, und der Fehler sieht aus, als koenne sie keine Depots.
        var version = AccountVersion(session.Parameters, "HIWPDS", 6, 5, depot);
        var request = FinTsMessages.Portfolio(depot, version, touchdown);
        IReadOnlyList<FinTsSegment> segments = touchdown is null ? BusinessWithTan(session.Parameters, "HKWPD", request) : [request];
        var response = await SendAsync(bank, credentials, session, segments, null, cancellationToken);
        var next = Advance(session, response);
        if (response.NeedsTan) return TanResult<IReadOnlyList<FinTsHolding>>(response, next);
        response.ThrowOnError(lastSentShape);
        var holdings = FinTsResponseParser.Holdings(response);
        LastPortfolioShape = FinTsResponseParser.HoldingsShape(response, holdings.Count);
        LastPortfolioNarrative = FinTsResponseParser.HoldingsNarrative(response);
        LastPortfolioRaw = FinTsResponseParser.HoldingsRaw(response);
        return holdings.Count == 0 && response.Touchdown is null
            ? FinTsResult<IReadOnlyList<FinTsHolding>>.Empty(next)
            : FinTsResult<IReadOnlyList<FinTsHolding>>.Success(holdings, next, response.Touchdown);
    }

    public async Task EndAsync(FinTsBankProfile bank, FinTsCredentials credentials, FinTsSessionState session, CancellationToken cancellationToken = default)
    {
        if (session.DialogId == "0") return;
        try { await SendAsync(bank, credentials, session, [FinTsMessages.End(session.DialogId)], null, cancellationToken); }
        catch { }
    }

    private async Task<FinTsOpenResult> ContinueDialogAsync(FinTsBankProfile bank, FinTsCredentials credentials, FinTsSessionState session, FinTsTanChallenge challenge, string tan, bool poll, CancellationToken cancellationToken)
    {
        var segment = poll
            ? FinTsMessages.TanPoll(challenge.TaskReference, TanVersion(session.Parameters) ?? LowestTanVersion, session.Parameters.TanMedium)
            : FinTsMessages.TanProcess2(challenge.TaskReference, TanVersion(session.Parameters) ?? LowestTanVersion, session.Parameters.TanMedium);
        var response = await SendAsync(bank, credentials, session, [segment], poll ? string.Empty : tan, cancellationToken);
        var next = Advance(session, response);
        if (response.DecoupledPending)
            return new FinTsOpenResult(FinTsResultKind.TanPending, next, FinTsResponseParser.Challenge(response, next.Parameters) ?? challenge);
        if (response.NeedsTan)
            return new FinTsOpenResult(FinTsResultKind.TanRequired, next, FinTsResponseParser.Challenge(response, next.Parameters) ?? challenge);
        response.ThrowOnError(lastSentShape);
        return new FinTsOpenResult(FinTsResultKind.Success, next);
    }

    /// <summary>
    /// Der Bauplan der zuletzt gesendeten Nachricht: Segmentart, Version, Anzahl der
    /// Datenelemente. Keine Werte - die Nachricht selbst traegt im PIN/TAN-Verfahren die PIN.
    /// </summary>
    /// <summary>
    /// Wie die Antwort auf den letzten Depotabruf AUSSAH - Segmente, erkanntes MT535, Zahl der
    /// Bestaende. Keine Namen, keine Kennungen, keine Betraege.
    ///
    /// Die gesendete Form (<c>SentShape</c>) hat drei Protokollfehler hintereinander erklaert. Fuer
    /// die Antwort gab es nichts Vergleichbares, und deshalb war "null Bestaende" nicht von "die
    /// Bank hat nichts geschickt" zu unterscheiden.
    ///
    /// FinTS-Antworten werden bewusst nie im Klartext protokolliert; ein Depotauszug ist der Inhalt
    /// eines Vermoegens. Die FORM zu beschreiben verraet davon nichts.
    /// </summary>
    public string LastPortfolioShape { get; private set; } = string.Empty;

    /// <summary>Der Aufbau der Fliesstexte der letzten Depotantwort, Ziffern und Buchstaben maskiert; nur fuer das Log auf der Stufe Debug.</summary>
    public string LastPortfolioNarrative { get; private set; } = string.Empty;

    /// <summary>
    /// Die letzte Depotantwort im Klartext. Gehoert in den verschluesselten Rohspeicher und
    /// NIRGENDWO sonst hin - sie enthaelt Namen, Kennnummern und Betraege des Eigentuemers.
    /// </summary>
    public IReadOnlyList<string> LastPortfolioRaw { get; private set; } = [];

    /// <summary>The statements of the last transactions answer as they arrived (see <see cref="FinTsResponseParser.StatementsRaw"/>): for the sealed store of originals only, never for a log.</summary>
    public string LastStatementRaw { get; private set; } = "";

    private IReadOnlyList<FinTsSegmentShape> lastSentShape = [];

    private async Task<FinTsResponse> SendAsync(FinTsBankProfile bank, FinTsCredentials credentials, FinTsSessionState session, IEnumerable<FinTsSegment> segments, string? tan, CancellationToken cancellationToken)
    {
        var sent = segments as IReadOnlyList<FinTsSegment> ?? [.. segments];
        var message = FinTsMessages.Build(bank, credentials, session, sent, time.GetLocalNow().DateTime, tan);
        // Der Bauplan kommt aus der Nachricht, die wirklich rausgeht - samt Umschlag und
        // Signaturblock. Vorher standen nur die Geschaeftssegmente darin, und bei
        // "9010 Ungueltiger Signaturaufbau" zeigte er auf alles ausser die Stelle, um die es ging.
        // Werte stehen nicht drin: Art, Version und Zahl der Datenelemente, sonst nichts - im
        // PIN/TAN-Verfahren traegt der Signaturabschluss die PIN.
        var parsed = FinTsResponseParser.Parse(message);
        lastSentShape = [.. parsed.Segments.Select(Shape)];
        var logger = log ?? NullLogger<FinTsClient>.Instance;
        // the owner's order (15 Dec): every message to the bank and every answer in the log, so a failed read says at once why; the PIN, the TAN and
        // the login are never written (Redacted), the rest is the bank's own words
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("FinTS sent to {Bank}, message {Number}: {Segments}", bank.Blz, session.MessageNumber, string.Join(" | ", parsed.Segments.Select(x => Redacted(x, credentials.UserId, session.Parameters.SystemId))));
        var bytes = await transport.SendAsync(bank.Endpoint, message, cancellationToken);
        var answer = FinTsResponseParser.Parse(bytes);
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("FinTS answer from {Bank}, message {Number}: segments {Segments}; codes {Codes}", bank.Blz, session.MessageNumber,
                string.Join(" ", answer.Segments.Select(x => Shape(x) is var h ? h.Type + ":v" + h.Version : "?")),
                string.Join("; ", answer.Codes.Select(c => c.Code + (c.SegmentNumber is { } n ? "@" + n.ToString(CultureInfo.InvariantCulture) : "") + " " + c.Text + (c.Parameters.Count > 0 ? " [" + string.Join(",", c.Parameters) + "]" : ""))));
        return answer;
    }

    /// <summary>
    /// A segment as it went out, readable for the log: type, version and every value, except what identifies the person or opens the access.
    /// The signature footer (HNSHA) carries the PIN and the TAN and is left out; the login, wherever it stands (HKIDN, HNSHK, HNVSK), shows only
    /// its length and last two characters; the system id the bank gave this app shows as &lt;system id&gt; (it stands for this app at the bank);
    /// binary parts show only their length.
    /// </summary>
    private static string Redacted(FinTsSegment segment, string login, string systemId)
    {
        var head = Shape(segment);
        var b = new StringBuilder().Append(head.Type).Append(":v").Append(head.Version.ToString(CultureInfo.InvariantCulture));
        if (head.Type == "HNSHA") return b.Append(" [PIN/TAN hidden]").ToString();
        for (var g = 1; g < segment.Groups.Count; g++)
        {
            b.Append(g == 1 ? " " : "+");
            var values = segment.Groups[g].Values;
            for (var v = 0; v < values.Count; v++)
            {
                if (v > 0) b.Append(':');
                var text = values[v] switch
                {
                    FinTsValue.Text t => t.Value,
                    FinTsValue.Binary bin => "<" + bin.Value.Length.ToString(CultureInfo.InvariantCulture) + " bytes>",
                    _ => ""
                };
                b.Append(text.Length > 0 && text == login ? new string('*', Math.Max(0, text.Length - 2)) + text[Math.Max(0, text.Length - 2)..]
                    : text.Length > 1 && text == systemId ? "<system id>" : text);
            }
        }
        return b.ToString();
    }

    /// <summary>
    /// Art, Nummer, Version und Zahl der Datenelemente eines Segments - alles aus dem Kopf, kein Inhalt.
    ///
    /// Die Nummer ist der Schluessel zur Fehlermeldung: die Bank bezieht sich in HIRMS auf genau sie.
    /// </summary>
    private static FinTsSegmentShape Shape(FinTsSegment segment)
    {
        var header = segment.Groups.Count > 0 ? segment.Groups[0] : null;
        var type = HeaderText(header, 0) ?? "?";
        return new FinTsSegmentShape(type, HeaderNumber(header, 2), segment.Groups.Count - 1, HeaderNumber(header, 1));
    }

    private static string? HeaderText(FinTsGroup? header, int index)
        => header is not null && header.Values.Count > index && header.Values[index] is FinTsValue.Text value ? value.Value : null;

    private static int HeaderNumber(FinTsGroup? header, int index)
        => int.TryParse(HeaderText(header, index), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;

    private static FinTsSessionState Advance(FinTsSessionState session, FinTsResponse response)
    {
        var parameters = FinTsResponseParser.MergeParameters(session.Parameters, response);
        var dialog = FinTsResponseParser.DialogId(response);
        if (string.IsNullOrWhiteSpace(dialog) || dialog == "0") dialog = session.DialogId;
        return new FinTsSessionState(dialog, session.MessageNumber + 1, parameters);
    }

    /// <summary>
    /// Der Auftrag, und daneben die TAN-Ankuendigung - wenn HIPINS eine verlangt UND die Bank ein
    /// HKTAN ankuendigt, das dieser Code schreiben kann.
    ///
    /// Kann er es nicht, geht der Auftrag allein hinaus. Ein HKTAN in einer Version, die die Bank
    /// nicht kennt, macht aus einem Auftrag, der vielleicht durchgegangen waere, sicher einen
    /// abgelehnten.
    /// </summary>
    /// <summary>
    /// Die Version eines kontobezogenen Geschaeftsvorfalls - begrenzt auf das, was das Konto hergibt.
    ///
    /// Erst ab Version 7 traegt die Nachricht die internationale Kontoverbindung, in der IBAN und BIC
    /// stehen. Ein Depot hat keine IBAN, es wird ueber seine Depotnummer angesprochen - eine Version 7
    /// waere fuer es eine Nachricht ohne Konto. Bis Version 6 steht dort die klassische
    /// Kontoverbindung aus Kontonummer und Bankleitzahl, und die hat es.
    ///
    /// Die Grenze stand hier bei 5, weil sie in FinTsMessages.AccountGroup auch bei 6 stand. Sie war
    /// an beiden Stellen um eins zu tief.
    /// </summary>
    private static int AccountVersion(FinTsBankParameters parameters, string parameterSegment, int fallback, int minimum, FinTsAccount account)
    {
        var announced = parameters.VersionFor(parameterSegment, fallback, minimum);
        return string.IsNullOrWhiteSpace(account.Iban) ? Math.Min(announced, 6) : announced;
    }

    private static IReadOnlyList<FinTsSegment> BusinessWithTan(FinTsBankParameters parameters, string requestType, FinTsSegment business)
        => parameters.RequiresTan(requestType) && TanVersion(parameters) is { } version
            ? [business, FinTsMessages.TanProcess4(requestType, version, parameters.TanMedium)]
            : [business];

    private static FinTsResult<T> TanResult<T>(FinTsResponse response, FinTsSessionState session, FinTsTanChallenge? fallback = null)
    {
        var challenge = FinTsResponseParser.Challenge(response, session.Parameters) ?? fallback
                        ?? throw new FinTsException("Bank requires TAN but returned no challenge.", "tan_challenge_missing");
        return challenge.IsDecoupled ? FinTsResult<T>.TanPending(session, challenge) : FinTsResult<T>.TanRequired(session, challenge);
    }

    /// <summary>
    /// Die aelteste Segmentversion, in der es die starke Kundenauthentifizierung bei der
    /// Dialoginitialisierung ueberhaupt gibt.
    ///
    /// FinTS 3.0, Security - Sicherheitsverfahren PIN/TAN, B.4.2: "Unterstuetzt ein Kreditinstitut die
    /// starke Kundenauthentifizierung mithilfe von HKTAN ab #6, so sollte ein Kundenprodukt in die
    /// Segmentfolge der Dialoginitialisierung grundlegend ein HKTAN-Segment ab #6 einstellen."
    ///
    /// Die Bedingung steht im ersten Halbsatz und wurde bisher ueberlesen: kuendigt die Bank HITANS
    /// nur in einer aelteren Version an, gibt es diesen Ablauf bei ihr nicht. Und dieselbe Grenze gilt
    /// technisch: <see cref="FinTsMessages.TanProcess4"/> baut den Aufbau ab Version 6 - Segmentkennung
    /// an Stelle 2, TAN-Medium an Stelle 11. Darunter steht an Stelle 2 der Auftrags-Hashwert.
    /// </summary>
    private const int LowestTanVersion = 6;

    /// <summary>
    /// Die Segmentversion, in der HKTAN zu bauen ist - oder <c>null</c>, wenn es nicht mitgeschickt
    /// werden darf.
    ///
    /// Genommen wird, was die Bank in HITANS ankuendigt: die Version des gewaehlten Verfahrens, sonst
    /// die hoechste angekuendigte HITANS-Version ueberhaupt.
    ///
    /// Hier stand eine feste Untergrenze, die aus JEDER Ankuendigung eine 6 machte. Diese Bank kuendigt eine
    /// aeltere Version an und kennt HKTAN #6 nicht; die Bank antwortete entsprechend
    /// "9050 Nachricht teilweise fehlerhaft" mit "9010@5 HKTAN Der gewuenschte Geschaeftsvorfall wird
    /// nicht unterstuetzt" - und sie hatte recht. Wer keine starke Authentifizierung bei der
    /// Anmeldung anbietet, bekommt auch kein HKTAN.
    /// </summary>
    private static int? TanVersion(FinTsBankParameters parameters)
    {
        var announced = parameters.TanMethods
            .Where(x => x.SecurityFunction == parameters.SecurityFunction)
            .Select(x => x.SegmentVersion)
            .DefaultIfEmpty(parameters.SegmentVersions.TryGetValue("HITANS", out var value) ? value : 0)
            .Max();
        return announced >= LowestTanVersion ? announced : null;
    }

    /// <summary>
    /// The dialog start of a two-step login when the stored parameters say nothing about TAN at all (no method for the function, no HITANS version):
    /// HKTAN goes out at <see cref="LowestTanVersion"/>, as the PSD2 rule asks. ING answers a start without HKTAN with 9942. When the bank announced
    /// a lower HITANS version, <see cref="TanVersion"/> is null and this is too: that bank gets no HKTAN (see there).
    /// </summary>
    private static int? DialogInitFallback(FinTsBankParameters parameters)
        => parameters.SecurityFunction != FinTsMessages.OneStepSecurityFunction
           && !parameters.TanMethods.Any(x => x.SecurityFunction == parameters.SecurityFunction)
           && !parameters.SegmentVersions.ContainsKey("HITANS")
            ? LowestTanVersion
            : null;

    /// <summary>One line per dialog start: what the stored parameters say about the TAN and what is sent. Nothing secret: no login, PIN, system id or medium name.</summary>
    private void LogDiagnostics(string step, FinTsBankProfile bank, FinTsBankParameters p, int? hktan)
    {
        if (log is null || !log.IsEnabled(LogLevel.Information)) return;
        var methods = string.Join(",", p.TanMethods.Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.SecurityFunction}:v{m.SegmentVersion}:{(m.IsDecoupled ? "decoupled" : "notdecoupled")}:{m.TanProcess}")));
        var hitans = p.SegmentVersions.TryGetValue("HITANS", out var v) ? v.ToString(CultureInfo.InvariantCulture) : "none";
        var chosen = TanVersion(p) is { } t ? t.ToString(CultureInfo.InvariantCulture) : "none";
        log.LogInformation("FinTS dialog start ({Step}) {Blz}: security function {Function}, BPD {Bpd}, UPD {Upd}, HITANS {Hitans}, TAN methods [{Methods}], TAN version {Chosen}, HKTAN {Sent}, TAN medium {Medium}",
            step, bank.Blz, p.SecurityFunction, p.BpdVersion, p.UpdVersion, hitans, methods, chosen,
            hktan is { } sent ? "sent v" + sent.ToString(CultureInfo.InvariantCulture) : "not sent", string.IsNullOrEmpty(p.TanMedium) ? "absent" : "present");
    }

    private static FinTsBankParameters EmptyParameters()
        => new(0, 0, "0", FinTsMessages.OneStepSecurityFunction, null,
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
            [], []);

    private static void ValidateBank(FinTsBankProfile bank)
    {
        if (bank.Endpoint.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("FinTS bank endpoint must use HTTPS.");
        if (string.IsNullOrWhiteSpace(bank.Blz)) throw new ArgumentException("FinTS bank BLZ is required.");
    }
}
