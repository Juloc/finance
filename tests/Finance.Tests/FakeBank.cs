using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Finance.Tests.Fixtures;

namespace Finance.Tests;

/// <summary>One call the app made to the provider: what it asked, and with which token.</summary>
public sealed record BankCall(HttpMethod Method, string Path, string Body, string? Token, IReadOnlyDictionary<string, string> Headers);

/// <summary>
/// The provider's side, in memory (TEST-01, ARCHITECTURE 6.2): it checks the JWT the way the provider does (RS256 against the application's public key,
/// <c>kid</c>, <c>aud</c>, <c>exp</c>), serves the calls connecting needs, and keeps every call. A test changes what it answers with <see cref="Override"/>.
/// All data is invented; the IBAN is the public sample one.
/// </summary>
public sealed class FakeBank : HttpMessageHandler
{
    public const string SessionId = "SESSION-ID-SECRET-0001", Code = "CODE-SECRET-0001";

    private readonly object _gate = new();
    private readonly List<BankCall> _calls = [];

    public string AppId { get; } = Guid.NewGuid().ToString("D");   // the id of an application is a UUID; the setup reads it from the key file's name
    public RSA Key { get; } = RSA.Create(2048);
    public string PrivateKeyPem => Key.ExportPkcs8PrivateKeyPem();
    public string Redirect { get; set; } = "http://localhost/bank/callback";
    public string Environment { get; set; } = "SANDBOX";
    /// <summary>The address of the bank's own authorization page that /auth answers with; the default is a loopback address, the one kind a test host may be sent to (BankUrls.AuthHosts).</summary>
    public string AuthUrl { get; set; } = "http://127.0.0.1:9/authorize?ref=1";
    public bool Active { get; set; } = true;
    public long? MaxConsentSeconds { get; set; } = 2 * 365 * 24 * 3600;
    public string[] RequiredHeaders { get; set; } = [];
    public Func<BankCall, HttpResponseMessage?>? Override { get; set; }
    public JsonObject? SessionBody { get; set; }
    /// <summary>What <c>GET /sessions/{id}</c> says: <c>AUTHORIZED</c> while the consent lives.</summary>
    public string SessionStatus { get; set; } = "AUTHORIZED";
    /// <summary>The rows of each account by its uid, newest first as a bank gives them, and how many a page holds.</summary>
    public Dictionary<string, List<JsonObject>> Transactions { get; } = [];
    public Dictionary<string, JsonArray> Balances { get; } = [];
    public int PageSize { get; set; } = 2;

    public BankCall[] Calls { get { lock (_gate) return [.. _calls]; } }
    public string? LastState { get; private set; }
    public JsonElement LastAuth { get; private set; }

    public void Reset() { lock (_gate) _calls.Clear(); Override = null; AuthUrl = "http://127.0.0.1:9/authorize?ref=1"; SessionBody = null; SessionStatus = "AUTHORIZED"; Transactions.Clear(); Balances.Clear(); PageSize = 2; Active = true; Environment = "SANDBOX"; Redirect = "http://localhost/bank/callback"; RequiredHeaders = []; MaxConsentSeconds = 2 * 365 * 24 * 3600; }

    private static HttpResponseMessage Json(HttpStatusCode status, object body, params (string, string)[] headers)
    {
        var r = new HttpResponseMessage(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        foreach (var (k, v) in headers) r.Headers.TryAddWithoutValidation(k, v);
        return r;
    }

    private bool TokenIsGood(string? token)
    {
        var parts = token?.Split('.');
        if (parts is not { Length: 3 }) return false;
        static byte[] B64(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/').PadRight((s.Length + 3) / 4 * 4, '='));
        try
        {
            if (!Key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), B64(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return false;
            using var header = JsonDocument.Parse(B64(parts[0]));
            using var claims = JsonDocument.Parse(B64(parts[1]));
            return header.RootElement.GetProperty("alg").GetString() == "RS256" && header.RootElement.GetProperty("kid").GetString() == AppId
                && claims.RootElement.GetProperty("aud").GetString() == "api.enablebanking.com" && claims.RootElement.GetProperty("exp").GetInt64() > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
        catch (Exception e) when (e is FormatException or JsonException or KeyNotFoundException or CryptographicException) { return false; }
    }

    private static object Account(string uid, string hash, string? product, string? currency, bool iban) => new
    {
        uid, identification_hash = hash, product, details = (string?)null, currency, cash_account_type = "CACC",
        account_id = iban ? new { iban = FinanzguruWorkbook.SampleIban } : null,
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var headers = request.Headers.Where(h => h.Key.StartsWith("Psu-", StringComparison.OrdinalIgnoreCase)).ToDictionary(h => h.Key, h => string.Join(",", h.Value));
        var call = new BankCall(request.Method, request.RequestUri!.PathAndQuery, body, request.Headers.Authorization?.Parameter, headers);
        lock (_gate) _calls.Add(call);
        if (Override?.Invoke(call) is { } custom) return custom;
        if (!TokenIsGood(call.Token)) return Json(HttpStatusCode.Unauthorized, new { error = "UNAUTHORIZED" });

        var path = call.Path;
        if (request.Method == HttpMethod.Get && path == "/application")
            return Json(HttpStatusCode.OK, new { kid = AppId, environment = Environment, active = Active, redirect_urls = new[] { Redirect } });
        if (request.Method == HttpMethod.Get && path.StartsWith("/aspsps"))
            return Json(HttpStatusCode.OK, new { aspsps = new object[]
            {
                new { name = "Beispielbank", country = "DE", psu_types = new[] { "personal", "business" }, maximum_consent_validity = MaxConsentSeconds, required_psu_headers = RequiredHeaders },
                new { name = "Nur Firmen Bank", country = "DE", psu_types = new[] { "business" } },
                // a bank that wants its sign-in typed into the app: one way with fields (one a secret), one hidden way
                new { name = "Anmeldebank", country = "DE", psu_types = new[] { "personal" }, auth_methods = new object[]
                {
                    new { name = "APP", title = "Mit der App", psu_type = "personal", hidden_method = false, credentials = new object[]
                    {
                        new { name = "user_id", title = "Benutzerkennung", description = "Die Kennung aus dem Brief.", required = true, template = "[0-9]{4,8}" },
                        new { name = "app_pin", title = "PIN", required = true },
                    } },
                    new { name = "OLD", title = "Altes Verfahren", psu_type = "personal", hidden_method = true, credentials = new object[0] },
                } },
            } });
        if (request.Method == HttpMethod.Post && path == "/auth")
        {
            LastAuth = JsonDocument.Parse(body).RootElement.Clone();
            LastState = LastAuth.GetProperty("state").GetString();
            return Json(HttpStatusCode.OK, new { url = AuthUrl });
        }
        if (request.Method == HttpMethod.Post && path == "/sessions")
        {
            if (JsonDocument.Parse(body).RootElement.GetProperty("code").GetString() != Code) return Json(HttpStatusCode.BadRequest, new { error_code = "INVALID_CODE" });
            return Json(HttpStatusCode.OK, SessionBody ?? new JsonObject
            {
                ["session_id"] = SessionId,
                ["access"] = new JsonObject { ["valid_until"] = DateTimeOffset.UtcNow.AddDays(180).ToString("O") },
                ["accounts_data"] = JsonSerializer.SerializeToNode(new[] { Account("uid-1", "hash-1", "Girokonto", "EUR", true), Account("uid-2", "hash-2", "Fremdwährung", "XXX", false) }),
                ["accounts"] = new JsonArray("uid-bare-1", "uid-bare-bad"),
            });
        }
        if (request.Method == HttpMethod.Get && path.StartsWith("/sessions/"))
            return Json(HttpStatusCode.OK, new { session_id = path["/sessions/".Length..], status = SessionStatus, access = new { valid_until = DateTimeOffset.UtcNow.AddDays(180).ToString("O") } });
        if (request.Method == HttpMethod.Get && path.EndsWith("/balances") && path.StartsWith("/accounts/"))
            return Json(HttpStatusCode.OK, new { balances = Balances.GetValueOrDefault(path.Split('/')[2]) ?? [] });
        if (request.Method == HttpMethod.Get && path.Contains("/transactions") && path.StartsWith("/accounts/"))
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var rows = Transactions.GetValueOrDefault(path.Split('/')[2]) ?? [];
            var offset = int.TryParse(query["continuation_key"], out var o) ? o : 0;
            var page = new JsonObject { ["transactions"] = new JsonArray(rows.Skip(offset).Take(PageSize).Select(r => (JsonNode)r.DeepClone()).ToArray()) };
            if (offset + PageSize < rows.Count) page["continuation_key"] = (offset + PageSize).ToString();
            return Json(HttpStatusCode.OK, page);
        }
        if (request.Method == HttpMethod.Get && path == "/accounts/uid-bare-1/details") return Json(HttpStatusCode.OK, Account("uid-bare-1", "hash-3", "Tagesgeld", "EUR", false));
        if (request.Method == HttpMethod.Get && path.StartsWith("/accounts/")) return Json(HttpStatusCode.NotFound, new { error_code = "ACCOUNT_NOT_FOUND" });
        if (request.Method == HttpMethod.Delete && path.StartsWith("/sessions/")) return Json(HttpStatusCode.OK, new { });
        return Json(HttpStatusCode.NotFound, new { error = "NOT_FOUND" });
    }
}
