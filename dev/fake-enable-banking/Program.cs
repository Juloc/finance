using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FakeEnableBanking;

// The fake Enable Banking of development (ARCHITECTURE 6.10): the provider's side of the calls the app makes, in memory, with invented data. It proves
// only the app's side. It has no key: dev/smoke-bank.sh makes one per run and hands the public half over (POST /fake/setup). The calls under /fake
// are not part of the real API; everything else is signed by the application's key and refused (401) otherwise.
var builder = WebApplication.CreateSlimBuilder(args);
var app = builder.Build();
var bank = new Bank();

app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/fake")) { await next(); return; }
    var (status, retryAfter) = bank.Gate(ctx.Request.Method, ctx.Request.Path + ctx.Request.QueryString, ctx.Request.Headers.Authorization.ToString());
    if (status is { } code)
    {
        ctx.Response.StatusCode = code;
        if (retryAfter is { } seconds) ctx.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        await ctx.Response.WriteAsJsonAsync(new { error_code = code == 401 ? "UNAUTHORIZED" : code == 429 ? "ASPSP_RATE_LIMIT_EXCEEDED" : "UPSTREAM_FAILURE" });
        return;
    }
    await next();
});

// ---- the control calls (development only)
app.MapPost("/fake/setup", (SetupRequest r) => bank.Setup(r));
app.MapPost("/fake/scenario", (ScenarioRequest r) => bank.Scenario(r) ? Results.Ok(new { done = r.Name }) : Results.BadRequest(new { error = "unknown scenario or row" }));
app.MapGet("/fake/log", () => Results.Json(bank.Log));
// ---- the exchange-rate source of development (ARCHITECTURE 15.2): the shape of the ECB table, invented numbers, weekdays only; the app's rates.base_url names /fake/rates
app.MapGet("/fake/rates/{range}", (string range) =>
{
    var parts = range.Split("..");
    if (parts.Length != 2 || !DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", out var from) || !DateOnly.TryParseExact(parts[1], "yyyy-MM-dd", out var to) || to < from || to.DayNumber - from.DayNumber > 120)
        return Results.BadRequest();
    var rates = new JsonObject();
    for (var d = from; d <= to; d = d.AddDays(1))
        if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            rates[d.ToString("yyyy-MM-dd")] = new JsonObject { ["USD"] = 1.05m + d.DayNumber % 10 * 0.005m, ["GBP"] = 0.85m, ["JPY"] = 160m };
    return Results.Json(new JsonObject { ["amount"] = 1.0, ["base"] = "EUR", ["rates"] = rates });
});
// ---- the price source of development (ARCHITECTURE 15.4): the shape of the two answers, invented prices, never the last two days (so a price typed for yesterday stays the newest)
app.MapGet("/fake/prices/v1/finance/search", (string q) => Results.Json(new JsonObject { ["quotes"] = new JsonArray(new JsonObject { ["symbol"] = "BSPL.AS" }) }));
app.MapGet("/fake/prices/v8/finance/chart/{symbol}", (string symbol, long period1, long period2) =>
{
    var (stamps, closes) = (new JsonArray(), new JsonArray());
    var last = DateTimeOffset.UtcNow.AddDays(-2).Date;
    for (var d = DateTimeOffset.FromUnixTimeSeconds(period1).UtcDateTime.Date; d <= last && d <= DateTimeOffset.FromUnixTimeSeconds(period2).UtcDateTime.Date; d = d.AddDays(1))
    {
        if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
        stamps.Add(new DateTimeOffset(d, TimeSpan.Zero).ToUnixTimeSeconds());
        closes.Add(100m + d.DayNumberOf() % 12);
    }
    return Results.Json(new JsonObject { ["chart"] = new JsonObject { ["result"] = new JsonArray(new JsonObject
    {
        ["meta"] = new JsonObject { ["currency"] = "EUR" }, ["timestamp"] = stamps,
        ["indicators"] = new JsonObject { ["quote"] = new JsonArray(new JsonObject { ["close"] = closes }) },
    }) } });
});
app.MapGet("/fake/authorize", (string state) => bank.Authorize(state) is { } to ? Results.Redirect(to) : Results.NotFound());

// ---- the provider's API, as far as the app uses it
app.MapGet("/application", () => Results.Json(bank.Application()));
app.MapGet("/aspsps", () => Results.Json(new { aspsps = new object[]
{
    new { name = "Beispielbank", country = "DE", psu_types = new[] { "personal", "business" }, maximum_consent_validity = 90 * 24 * 3600 },
    // a bank that wants its sign-in typed into the app (ARCHITECTURE 6.1): one way with two fields (the PIN is a secret), one hidden way
    new { name = "Anmeldebank", country = "DE", psu_types = new[] { "personal" }, maximum_consent_validity = 90 * 24 * 3600, auth_methods = new object[]
    {
        new { name = "APP", title = "Mit der App", psu_type = "personal", hidden_method = false, credentials = new object[]
        {
            new { name = "user_id", title = "Benutzerkennung", description = "Die Kennung aus dem Brief.", required = true, template = "[0-9]{4,8}" },
            new { name = "app_pin", title = "PIN", required = true },
        } },
        new { name = "OLD", title = "Altes Verfahren", psu_type = "personal", hidden_method = true, credentials = new object[0] },
    } },
} }));
app.MapPost("/auth", (JsonObject body) => Results.Json(bank.StartAuth(body)));
app.MapPost("/sessions", (JsonObject body) => bank.CreateSession(body["code"]?.GetValue<string>() ?? "") is { } session ? Results.Json(session) : Results.Json(new { error_code = "INVALID_CODE" }, statusCode: 400));
app.MapGet("/sessions/{id}", (string id) => bank.Session(id) is { } session ? Results.Json(session) : Results.Json(new { error_code = "SESSION_NOT_FOUND" }, statusCode: 404));
app.MapDelete("/sessions/{id}", (string id) => { bank.Close(id); return Results.Json(new { }); });
app.MapGet("/accounts/{uid}/details", (string uid) => bank.Details(uid) is { } d ? Results.Json(d) : Results.Json(new { error_code = "ACCOUNT_NOT_FOUND" }, statusCode: 404));
app.MapGet("/accounts/{uid}/balances", (string uid) => bank.Balances(uid) is { } b ? Results.Json(b) : Results.Json(new { error_code = "ACCOUNT_NOT_FOUND" }, statusCode: 404));
app.MapGet("/accounts/{uid}/transactions", (string uid, string? strategy, string? date_from, string? date_to, string? continuation_key) =>
    bank.Transactions(uid, strategy, date_from, date_to, continuation_key) is { } t ? Results.Json(t) : Results.Json(new { error_code = "ACCOUNT_NOT_FOUND" }, statusCode: 404));

app.Run();

namespace FakeEnableBanking
{
    public sealed record SetupRequest(string? PublicKey, string? AppId, string? RedirectUrl, string? PublicUrl);

    /// <summary>A scenario of the provider: its name and the row it is about, by entry reference (some take a second value).</summary>
    public sealed record ScenarioRequest(string Name, string? Ref = null, string? NewRef = null, decimal? Amount = null, string? Counterparty = null, int? Status = null, int? Count = null, int? Days = null);

    /// <summary>One transaction of an account. A row without a reference is one of the banks that give none.</summary>
    public sealed class Row
    {
        public string? Ref;
        public DateOnly Day;
        public string Status = "BOOK";
        public decimal Amount;
        public string Counterparty = "";
        public string Purpose = "";
        public string? Mcc;
        public JsonObject Json()
        {
            var o = new JsonObject();
            if (Ref is not null) o["entry_reference"] = Ref;
            o["transaction_amount"] = new JsonObject { ["currency"] = "EUR", ["amount"] = Math.Abs(Amount).ToString("F2", CultureInfo.InvariantCulture) };
            o["credit_debit_indicator"] = Amount < 0 ? "DBIT" : "CRDT";
            o["status"] = Status;
            if (Status == "BOOK") o["booking_date"] = Day.ToString("yyyy-MM-dd");
            o["value_date"] = Day.ToString("yyyy-MM-dd");
            o["transaction_date"] = Day.ToString("yyyy-MM-dd");
            o[Amount < 0 ? "creditor" : "debtor"] = new JsonObject { ["name"] = Counterparty };
            o["remittance_information"] = new JsonArray(Purpose);
            if (Mcc is not null) o["merchant_category_code"] = Mcc;
            return o;
        }
    }

    public sealed class Account(string key, string hash, string product, string type, string? iban)
    {
        public readonly string Key = key, Hash = hash, Product = product, Type = type;
        public readonly string? Iban = iban;
        public readonly List<Row> Rows = [];
    }

    /// <summary>The provider's state. Invented data only; the one IBAN is the public sample IBAN.</summary>
    public sealed class Bank
    {
        private const int PageSize = 20;
        private readonly object _gate = new();
        private readonly List<string> _log = [];
        private readonly Dictionary<string, string> _states = [];          // state -> redirect address it came with
        private readonly Dictionary<string, string> _codes = [];           // code -> state, valid once
        private readonly Dictionary<string, (string Status, DateTimeOffset ValidUntil)> _sessions = [];
        private readonly Dictionary<string, Account> _uids = [];           // the uid of an account is new with every session; its hash is not
        private RSA? _key;
        private string _appId = "", _redirect = "", _publicUrl = "http://localhost:8090";
        private int _rateLimits, _failures, _failureStatus = 503, _counter, _advance;
        private List<Account> _accounts = [];

        public string[] Log { get { lock (_gate) return [.. _log]; } }
        private DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(_advance));

        public IResult Setup(SetupRequest r)
        {
            lock (_gate)
            {
                if (string.IsNullOrEmpty(r.PublicKey) || string.IsNullOrEmpty(r.AppId) || string.IsNullOrEmpty(r.RedirectUrl)) return Results.BadRequest(new { error = "public_key, app_id and redirect_url are needed" });
                _key = RSA.Create();
                _key.ImportFromPem(r.PublicKey);
                (_appId, _redirect, _publicUrl) = (r.AppId, r.RedirectUrl, r.PublicUrl ?? _publicUrl);
                _states.Clear(); _codes.Clear(); _sessions.Clear(); _uids.Clear(); _log.Clear();
                (_rateLimits, _failures, _advance) = (0, 0, 0);
                _accounts = Fixtures(Today);
                return Results.Ok(new { accounts = _accounts.Count });
            }
        }

        private static readonly string[] Names = ["Bäckerei Beispiel", "Supermarkt Muster", "Stadtwerke Beispielstadt", "Kiosk am Eck", "Vermieter Muster GmbH", "Café Probe", "Buchhandlung Muster"];

        /// <summary>Two accounts; the first has 60 booked rows over 90 days (two thirds with a reference, two identical rows on one day) and three pending ones.</summary>
        private static List<Account> Fixtures(DateOnly today)
        {
            var giro = new Account("giro", "hash-giro", "Girokonto Beispiel", "CACC", "DE89370400440532013000");
            for (var i = 0; i < 60; i++)
                giro.Rows.Add(new Row
                {
                    Ref = i % 3 == 2 ? null : $"ER-{i}", Day = today.AddDays(-(1 + i * 3 / 2)),
                    Amount = i % 10 == 9 ? 2500m : -(5m + i * 1.37m), Counterparty = i % 10 == 9 ? "Arbeitgeber Beispiel AG" : Names[i % Names.Length],
                    Purpose = i % 10 == 9 ? "Gehalt" : $"Einkauf Nr. {i}",
                });
            giro.Rows.Add(new Row { Day = today.AddDays(-5), Amount = -2.50m, Counterparty = "Kiosk am Eck", Purpose = "Zeitung", Mcc = "5994" });
            giro.Rows.Add(new Row { Day = today.AddDays(-5), Amount = -2.50m, Counterparty = "Kiosk am Eck", Purpose = "Zeitung", Mcc = "5994" });
            giro.Rows.Add(new Row { Ref = "ER-P1", Day = today.AddDays(-1), Status = "PDNG", Amount = -45.10m, Counterparty = "Tankstelle Muster", Purpose = "Kartenzahlung" });
            giro.Rows.Add(new Row { Ref = "ER-P2", Day = today, Status = "PDNG", Amount = -12.00m, Counterparty = "Kino Beispiel", Purpose = "Kartenzahlung" });
            giro.Rows.Add(new Row { Ref = "ER-P3", Day = today.AddDays(-1), Status = "PDNG", Amount = -8.50m, Counterparty = "Apotheke Muster", Purpose = "Kartenzahlung" });
            var spar = new Account("spar", "hash-spar", "Tagesgeld Beispiel", "SVGS", null);
            for (var i = 0; i < 6; i++) spar.Rows.Add(new Row { Ref = $"ER-S{i}", Day = today.AddDays(-(10 + i * 30)), Amount = 100m, Counterparty = "Eigene Überweisung", Purpose = "Sparen" });
            return [giro, spar];
        }

        // ---- the gate every call of the provider's API passes: the signature, then the scenarios of a failing provider

        public (int? Status, int? RetryAfter) Gate(string method, string path, string authorization)
        {
            lock (_gate)
            {
                _log.Add($"{DateTime.UtcNow:O} {method} {path}");
                if (!TokenIsGood(authorization)) return (401, null);
                if (_rateLimits > 0) { _rateLimits--; return (429, 120); }
                if (_failures > 0) { _failures--; return (_failureStatus, 1); }
                return (null, null);
            }
        }

        /// <summary>RS256 against the application's public key, <c>kid</c>, <c>aud</c> and <c>exp</c>: what the provider checks.</summary>
        private bool TokenIsGood(string authorization)
        {
            var parts = authorization.StartsWith("Bearer ", StringComparison.Ordinal) ? authorization[7..].Split('.') : [];
            if (_key is null || parts.Length != 3) return false;
            static byte[] B64(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/').PadRight((s.Length + 3) / 4 * 4, '='));
            try
            {
                if (!_key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), B64(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return false;
                using var header = JsonDocument.Parse(B64(parts[0]));
                using var claims = JsonDocument.Parse(B64(parts[1]));
                return header.RootElement.GetProperty("alg").GetString() == "RS256" && header.RootElement.GetProperty("kid").GetString() == _appId
                    && claims.RootElement.GetProperty("aud").GetString() == "api.enablebanking.com" && claims.RootElement.GetProperty("exp").GetInt64() > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
            catch (Exception e) when (e is FormatException or JsonException or KeyNotFoundException or CryptographicException) { return false; }
        }

        // ---- connecting

        public object Application() => new { kid = _appId, environment = "SANDBOX", services = new[] { "AIS" }, active = true, redirect_urls = new[] { _redirect } };

        public object StartAuth(JsonObject body)
        {
            lock (_gate)
            {
                var state = body["state"]?.GetValue<string>() ?? "";
                _states[state] = body["redirect_url"]?.GetValue<string>() ?? _redirect;
                return new { url = $"{_publicUrl}/fake/authorize?state={Uri.EscapeDataString(state)}", authorization_id = "fake-authorization" };
            }
        }

        /// <summary>The bank's own page, in one step: the person allows the access, and the browser goes back with a code that works once.</summary>
        public string? Authorize(string state)
        {
            lock (_gate)
            {
                if (!_states.TryGetValue(state, out var redirect)) return null;
                var code = "fake-code-" + ++_counter;
                _codes[code] = state;
                return $"{redirect}?code={code}&state={Uri.EscapeDataString(state)}";
            }
        }

        public object? CreateSession(string code)
        {
            lock (_gate)
            {
                if (!_codes.Remove(code)) return null;
                var id = "fake-session-" + ++_counter + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
                _sessions[id] = ("AUTHORIZED", DateTimeOffset.UtcNow.AddDays(90));
                foreach (var a in _accounts) _uids[$"{a.Key}-{_counter}"] = a;
                return SessionBody(id);
            }
        }

        private JsonObject SessionBody(string id)
        {
            var uids = _uids.Where(u => u.Key.EndsWith("-" + id.Split('-')[2], StringComparison.Ordinal)).ToArray();
            return new JsonObject
            {
                ["session_id"] = id, ["status"] = _sessions[id].Status, ["access"] = new JsonObject { ["valid_until"] = _sessions[id].ValidUntil.ToString("O") },
                ["accounts_data"] = new JsonArray(uids.Select(u => (JsonNode)DetailsOf(u.Key, u.Value)).ToArray()), ["accounts"] = new JsonArray(uids.Select(u => (JsonNode)u.Key).ToArray()),
            };
        }

        private static JsonObject DetailsOf(string uid, Account a)
        {
            var o = new JsonObject { ["uid"] = uid, ["identification_hash"] = a.Hash, ["product"] = a.Product, ["currency"] = "EUR", ["cash_account_type"] = a.Type };
            if (a.Iban is not null) o["account_id"] = new JsonObject { ["iban"] = a.Iban };
            return o;
        }

        public object? Session(string id) { lock (_gate) return _sessions.ContainsKey(id) ? SessionBody(id) : null; }

        public void Close(string id) { lock (_gate) if (_sessions.TryGetValue(id, out var s)) _sessions[id] = ("CLOSED", s.ValidUntil); }

        // ---- the accounts

        public object? Details(string uid) { lock (_gate) return _uids.TryGetValue(uid, out var a) ? DetailsOf(uid, a) : null; }

        public object? Balances(string uid)
        {
            lock (_gate)
            {
                if (!_uids.TryGetValue(uid, out var a)) return null;
                var booked = 1000m + a.Rows.Where(r => r.Status == "BOOK").Sum(r => r.Amount);
                var available = booked + a.Rows.Where(r => r.Status != "BOOK").Sum(r => r.Amount);
                string Money(decimal v) => v.ToString("F2", CultureInfo.InvariantCulture);
                return new
                {
                    balances = new[]
                    {
                        new { name = "Booked", balance_type = "CLBD", balance_amount = new { currency = "EUR", amount = Money(booked) }, reference_date = Today.ToString("yyyy-MM-dd") },
                        new { name = "Available", balance_type = "ITAV", balance_amount = new { currency = "EUR", amount = Money(available) }, reference_date = Today.ToString("yyyy-MM-dd") },
                    },
                };
            }
        }

        /// <summary>Newest first, 20 to a page, with an empty page after the first (a bank that answers one is not an error); the default strategy honours the window, the longest ignores it.</summary>
        public object? Transactions(string uid, string? strategy, string? from, string? to, string? key)
        {
            lock (_gate)
            {
                if (!_uids.TryGetValue(uid, out var a)) return null;
                var rows = a.Rows.Where(r => strategy == "longest" || ((from is null || r.Day >= DateOnly.Parse(from)) && (to is null || r.Day <= DateOnly.Parse(to))))
                    .OrderByDescending(r => r.Day).ThenBy(r => r.Status == "BOOK" ? 0 : 1).ToArray();
                var page = int.TryParse(key, out var p) ? p : 0;
                var slice = page == 1 ? [] : rows.Skip(page == 0 ? 0 : (page - 1) * PageSize).Take(PageSize).ToArray();
                var more = page == 0 ? rows.Length > PageSize : page == 1 || page * PageSize < rows.Length;
                var body = new JsonObject { ["transactions"] = new JsonArray(slice.Select(r => (JsonNode)r.Json()).ToArray()) };
                if (more) body["continuation_key"] = (page + 1).ToString(CultureInfo.InvariantCulture);
                return body;
            }
        }

        // ---- what a provider and a bank do that a client has to live with

        public bool Scenario(ScenarioRequest r)
        {
            lock (_gate)
            {
                var rows = _accounts.Count > 0 ? _accounts[0].Rows : [];
                var row = rows.FirstOrDefault(x => x.Ref == (r.Ref ?? "ER-P1"));
                switch (r.Name)
                {
                    case "book_pending" when row is not null: (row.Status, row.Day) = ("BOOK", Today); return true;
                    // the pending row is gone and the booking has a reference of its own
                    case "book_pending_new_key" when row is not null: rows.Remove(row); rows.Add(Booked(row, r.NewRef)); return true;
                    // the booking has a reference of its own, and the bank keeps reporting the pending row (what FullWorth saw from a real bank)
                    case "book_pending_ghost" when row is not null: rows.Add(Booked(row, r.NewRef)); return true;
                    case "pending_vanishes" when row is not null: rows.Remove(row); return true;
                    case "add_pending": rows.Add(new Row { Ref = r.Ref, Day = Today, Status = "PDNG", Amount = r.Amount ?? -3m, Counterparty = r.Counterparty ?? "Imbiss Beispiel", Purpose = "Kartenzahlung" }); return true;
                    case "change_amount" when row is not null: row.Amount += r.Amount ?? 1m; return true;
                    case "entry_reference_appears": foreach (var x in rows.Where(x => x.Ref is null)) x.Ref = "ER-LATE-" + rows.IndexOf(x); return true;
                    case "rate_limit_next": _rateLimits = r.Count ?? 1; return true;
                    case "fail_next": (_failures, _failureStatus) = (r.Count ?? 1, r.Status ?? 503); return true;
                    case "end_consent": foreach (var s in _sessions.Keys.ToArray()) _sessions[s] = ("EXPIRED", _sessions[s].ValidUntil); return true;
                    case "advance": _advance += r.Days ?? 1; return true;
                    default: return false;
                }
            }
        }

        private Row Booked(Row pending, string? newRef) => new()
        {
            Ref = newRef ?? "ER-B-" + pending.Ref, Day = Today, Status = "BOOK", Amount = pending.Amount, Counterparty = pending.Counterparty, Purpose = pending.Purpose,
        };
    }
}

static class DateExtensions
{
    public static int DayNumberOf(this DateTime d) => DateOnly.FromDateTime(d).DayNumber;
}
