using System.Globalization;
using System.Text.Json;
using Base.Web.Settings;
using Finance.Banks;
using Finance.Merchants;

namespace Finance.Rates;

public sealed record RateRow(DateOnly Day, string Currency, decimal Rate);

/// <summary>A failed fetch, as a code (<c>rates.unreachable</c>, <c>rates.unreadable</c>): never the text of the other side.</summary>
public sealed class RateException : Exception
{
    public RateException(string code) : base(code) => Code = code;
    public string Code { get; }
}

/// <summary>The pause between two requests of a tick (a second); a test makes it zero.</summary>
public sealed record RatePace(TimeSpan Gap);

public static class RateSettings
{
    public const string Enabled = "rates.enabled", BaseUrl = "rates.base_url", ReportCurrency = "report.currency";
    public const string DefaultBaseUrl = "https://api.frankfurter.dev/v1";

    public static IReadOnlyList<SettingRule> Rules(bool development) =>
    [
        SettingRule.Bool(Enabled, SettingScope.Instance),
        new(BaseUrl, SettingScope.Instance, v => v.ValueKind == JsonValueKind.String && v.GetString() is { } s && NormalizeBase(s, development) is { } plain ? JsonSerializer.Serialize(plain) : null),
        // the currency every total is shown in; empty means "derived" (ARCHITECTURE 15.2)
        new(ReportCurrency, SettingScope.Person, v => v.ValueKind == JsonValueKind.String && v.GetString()?.Trim() is { } s && (s.Length == 0 || s.Length == 3 && s.All(char.IsAsciiLetterUpper)) ? JsonSerializer.Serialize(s) : null),
    ];

    /// <summary>
    /// The address of the rate provider: https on its own port 443, a host name (no address literal), no user information, no query and no fragment; in development also http to
    /// any host (the fake). Empty (the default) is allowed and returned as "". The path (<c>/v1</c>) stays; a trailing slash goes. Null when not allowed.
    /// </summary>
    public static string? NormalizeBase(string value, bool development)
    {
        value = value.Trim();
        if (value.Length == 0) return "";
        if (value.Length > 200 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || value.Contains('?') || value.Contains('#')) return null;
        if (!development && (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || System.Net.IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out _))) return null;
        if (uri.Scheme is not ("https" or "http")) return null;
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }
}

/// <summary>The settings of the rates the job and the page read (ARCHITECTURE 15.2).</summary>
public sealed class RatesConfig(SettingsStore settings, bool development)
{
    public bool Development => development;

    /// <summary>On by default in production; <b>off by default in development</b>, so a plain development stack never calls the real provider: a script or a person switches it on and points it at the fake (docs/DEVELOPMENT.md).</summary>
    public async Task<bool> EnabledAsync(CancellationToken ct) =>
        (await settings.GetInstanceAsync(ct)).TryGetValue(RateSettings.Enabled, out var json) ? JsonSerializer.Deserialize<bool>(json) : !development;

    public async Task<string> BaseUrlAsync(CancellationToken ct) =>
        (await settings.GetInstanceAsync(ct)).TryGetValue(RateSettings.BaseUrl, out var json) && JsonSerializer.Deserialize<string>(json) is { Length: > 0 } own && RateSettings.NormalizeBase(own, development) is { Length: > 0 } ok
            ? ok : RateSettings.DefaultBaseUrl;
}

/// <summary>
/// The rates of the ECB through a Frankfurter-shaped provider (ARCHITECTURE 15.2). Only the date range and <c>base=EUR</c> go out: no list of currencies, so the provider
/// is never told which currencies a person holds, and no cookie, no credential, a fixed <c>User-Agent</c>. It goes through <see cref="PublicHttp"/> like the logo fetch
/// (public addresses only, checked where the connection is made; no redirect, no compression, no proxy) and answers are read through <see cref="BoundedBody"/>.
/// </summary>
public sealed class RateFetcher(PublicHttp http, RatesConfig config, TimeProvider time, ILogger<RateFetcher> log)
{
    public const int MaxBody = 2 * 1024 * 1024;
    public static readonly TimeSpan PerRequest = TimeSpan.FromSeconds(15);

    /// <summary>The rates that are plausible (units of a currency for one euro): anything outside is a broken or hostile answer, dropped and counted, never stored.</summary>
    public const decimal MinRate = 0.000001m, MaxRate = 10_000_000m;

    public async Task<(List<RateRow> Rows, int Dropped)> FetchAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        // a range needs two different days; one day is the day before and that day
        if (to <= from) from = to.AddDays(-1);
        var url = new Uri($"{await config.BaseUrlAsync(ct)}/{from:yyyy-MM-dd}..{to:yyyy-MM-dd}?base=EUR");
        // plain http (the fake of the dev stack) only in development; anything else goes through the guarded handler, so a test never reaches a real provider
        if (url.Scheme == Uri.UriSchemeHttp ? !config.Development : !url.IsDefaultPort) throw new RateException("rates.unreachable");
        try
        {
            using var client = new HttpClient(config.Development && url.Scheme == Uri.UriSchemeHttp ? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false } : http.Create(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            using var limit = new CancellationTokenSource(PerRequest, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", "Finanzen");
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            if (response.StatusCode != System.Net.HttpStatusCode.OK) throw new RateException("rates.unreachable");     // a redirect is wrong and is not followed
            var body = await BoundedBody.ReadAsync(response.Content, MaxBody, linked.Token) ?? throw new RateException("rates.unreadable");
            return Parse(body, from, to);
        }
        catch (RateException) { throw; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or System.Net.Sockets.SocketException)
        {
            ct.ThrowIfCancellationRequested();
            // counts only: neither the address nor the exception's text is kept
            log.LogInformation("The rates could not be fetched: {Kind}", e.GetType().Name);
            throw new RateException("rates.unreachable");
        }
    }

    /// <summary>
    /// The rows of an answer <c>{"rates": {"2026-03-02": {"USD": 1.1, …}, …}}</c>. Only a day inside the window, a three-letter upper-case currency that is not EUR and a rate between <see cref="MinRate"/> and <see cref="MaxRate"/> are
    /// kept; every other entry is counted and dropped. An answer that is not that shape is unreadable.
    /// </summary>
    public static (List<RateRow> Rows, int Dropped) Parse(byte[] body, DateOnly from, DateOnly to)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("rates", out var rates) || rates.ValueKind != JsonValueKind.Object) throw new RateException("rates.unreadable");
            var (rows, dropped) = (new List<RateRow>(), 0);
            foreach (var day in rates.EnumerateObject())
            {
                if (!DateOnly.TryParseExact(day.Name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) || d < from || d > to || day.Value.ValueKind != JsonValueKind.Object) { dropped++; continue; }
                foreach (var c in day.Value.EnumerateObject())
                {
                    if (c.Name.Length == 3 && c.Name != "EUR" && c.Name.All(char.IsAsciiLetterUpper) && c.Value.ValueKind == JsonValueKind.Number && c.Value.TryGetDecimal(out var rate) && rate is >= MinRate and <= MaxRate) rows.Add(new(d, c.Name, rate));
                    else dropped++;
                }
            }
            return (rows, dropped);
        }
        catch (JsonException) { throw new RateException("rates.unreadable"); }
    }
}
