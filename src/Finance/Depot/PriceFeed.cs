using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Web.Settings;
using Finance.Banks;
using Finance.Merchants;
using Finance.Rates;

namespace Finance.Depot;

/// <summary>A failed price fetch as a code (<c>prices.not_found</c>, <c>prices.unreachable</c>, <c>prices.unreadable</c>, <c>prices.currency_unknown</c>): never the text of the other side.</summary>
public sealed class PriceException : Exception
{
    public PriceException(string code) : base(code) => Code = code;
    public string Code { get; }
}

/// <summary>The pause between two requests (a second); a test makes it zero.</summary>
public sealed record PricePace(TimeSpan Gap);

public static class PriceSettings
{
    public const string Source = "depot.price_source", Person = "depot.prices", BaseUrl = "depot.price_base_url";
    public const string Yahoo = "yahoo", None = "none", YahooHost = "https://query1.finance.yahoo.com";

    public static IReadOnlyList<SettingRule> Rules(bool development) =>
    [
        SettingRule.OneOf(Source, SettingScope.Instance, Yahoo, None),
        SettingRule.Bool(Person, SettingScope.Person),
        // development only (the fake of the dev stack): in production the host is fixed in code and this setting is refused
        new(BaseUrl, SettingScope.Instance, v => v.ValueKind == JsonValueKind.String && v.GetString() is { } s && (s.Trim().Length == 0 || development && RateSettings.NormalizeBase(s, true) is not null)
            ? JsonSerializer.Serialize(s.Trim().Length == 0 ? "" : RateSettings.NormalizeBase(s, true)) : null),
    ];
}

public sealed class PriceConfig(SettingsStore settings, bool development)
{
    public bool Development => development;

    /// <summary>
    /// The price source: the owner asked for a free one (decision of 2026-11-28), so Yahoo is the default in production; <b>in development the default is <c>none</c></b>, so a plain development stack never calls the
    /// real source (docs/DEVELOPMENT.md). <c>none</c> leaves prices to the bank's report and to the person.
    /// </summary>
    public async Task<string> SourceAsync(CancellationToken ct) =>
        (await settings.GetInstanceAsync(ct)).TryGetValue(PriceSettings.Source, out var json) && JsonSerializer.Deserialize<string>(json) is { } s ? s : development ? PriceSettings.None : PriceSettings.Yahoo;

    /// <summary>The host is fixed in code: no free address. Only in development a setting may name the fake.</summary>
    public async Task<string> BaseUrlAsync(CancellationToken ct) =>
        development && (await settings.GetInstanceAsync(ct)).TryGetValue(PriceSettings.BaseUrl, out var json) && JsonSerializer.Deserialize<string>(json) is { Length: > 0 } own ? own : PriceSettings.YahooHost;

    /// <summary>The index fund the person compares their depots with; null when none is chosen.</summary>
    public async Task<IndexFund?> IndexFundAsync(Guid userId, CancellationToken ct) =>
        (await settings.GetAllAsync(userId, ct)).TryGetValue(IndexFunds.Setting, out var json) ? IndexFunds.Find(JsonSerializer.Deserialize<string>(json)) : null;

    public async Task<bool> PersonWantsAsync(Guid userId, CancellationToken ct) =>
        !(await settings.GetAllAsync(userId, ct)).TryGetValue(PriceSettings.Person, out var json) || JsonSerializer.Deserialize<bool>(json);
}

/// <summary>
/// The free price source, by ISIN only (ARCHITECTURE 15.4, the owner's decision of 2026-11-28; FullWorth's Yahoo preset): <c>v1/finance/search?q=ISIN</c> gives the symbol, once per security, and
/// <c>v8/finance/chart/SYMBOL?period1&amp;period2&amp;interval=1d&amp;events=split</c> gives the days, the plain closes and the splits. <b>Only what the source needs goes out:</b> the ISIN, then the symbol, two timestamps and the constant <c>events=split</c>. Never a
/// quantity, a value, an account, a name, the person or any other holding in the same request. It follows the rules of the other outbound calls (<see cref="PublicHttp"/>: https, 443, public addresses at
/// the connection, no redirect; 15 s; a body of at most 1 MB). The endpoint is unofficial and may change or refuse: that is a code and the positions stay priced with the newest price there is.
/// </summary>
public sealed class PriceFeed(PublicHttp http, PriceConfig config, TimeProvider time, ILogger<PriceFeed> log)
{
    public const int MaxBody = 1024 * 1024;
    public static readonly TimeSpan PerRequest = TimeSpan.FromSeconds(15);
    private static readonly Regex SymbolShape = new(@"^(?!.*\.\.)[A-Za-z0-9.\-=^]{1,24}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsSymbol(string? text) => text is not null && SymbolShape.IsMatch(text);

    private async Task<byte[]> GetAsync(string pathAndQuery, CancellationToken ct)
    {
        var url = new Uri((await config.BaseUrlAsync(ct)).TrimEnd('/') + pathAndQuery);
        if (url.Scheme == Uri.UriSchemeHttp ? !config.Development : !url.IsDefaultPort) throw new PriceException("prices.unreachable");
        try
        {
            using var client = new HttpClient(config.Development && url.Scheme == Uri.UriSchemeHttp ? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false } : http.Create(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            using var limit = new CancellationTokenSource(PerRequest, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", "Finanzen");
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) throw new PriceException("prices.not_found");
            if (response.StatusCode != System.Net.HttpStatusCode.OK) throw new PriceException("prices.unreachable");
            return await BoundedBody.ReadAsync(response.Content, MaxBody, linked.Token) ?? throw new PriceException("prices.unreadable");
        }
        catch (PriceException) { throw; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or System.Net.Sockets.SocketException)
        {
            ct.ThrowIfCancellationRequested();
            log.LogInformation("A price could not be fetched: {Kind}", e.GetType().Name);      // the address names a holding: not logged
            throw new PriceException("prices.unreachable");
        }
    }

    /// <summary>The symbol of an ISIN, once per security; <c>prices.not_found</c> when the source knows none.</summary>
    public async Task<string> FindSymbolAsync(string isin, CancellationToken ct)
    {
        var body = await GetAsync($"/v1/finance/search?q={Uri.EscapeDataString(isin)}&quotesCount=1", ct);
        return ParseSymbol(body) ?? throw new PriceException("prices.not_found");
    }

    public static string? ParseSymbol(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("quotes", out var quotes) || quotes.ValueKind != JsonValueKind.Array || quotes.GetArrayLength() == 0 || quotes[0].ValueKind != JsonValueKind.Object) return null;
            return quotes[0].TryGetProperty("symbol", out var symbol) && symbol.ValueKind == JsonValueKind.String && IsSymbol(symbol.GetString()) ? symbol.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new PriceException("prices.unreadable"); }
    }

    public async Task<IReadOnlyList<(DateOnly Day, decimal Price, string Currency)>> ChartAsync(string symbol, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (!IsSymbol(symbol)) throw new PriceException("prices.not_found");
        long Unix(DateOnly d) => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        var body = await GetAsync($"/v8/finance/chart/{Uri.EscapeDataString(symbol)}?period1={Unix(from)}&period2={Unix(to.AddDays(1))}&interval=1d&events=split", ct);
        var (rows, dropped) = ParseChart(body, from, to);
        if (dropped > 0) log.LogInformation("{Dropped} price entries were out of bounds and dropped", dropped);      // counts only: the symbol names a holding
        return rows;
    }

    /// <summary>The first and the last second of the days a timestamp may name (2000 to 2100): anything else is a hostile or broken answer.</summary>
    private const long MinSeconds = 946_684_800, MaxSeconds = 4_102_444_800, MaxOffset = 14 * 3600;

    /// <summary>
    /// The days with their <b>plain closes</b> and the quote currency in major units, and how many entries were dropped. The plain close is split-adjusted by the source but not dividend-adjusted, so a past value stays
    /// what it was on its day (ARCHITECTURE 15.4); the splits come with the answer (<c>events.splits</c>) and every day <b>before</b> a split is multiplied back by its ratio, so the price is the one that was quoted on that
    /// day and the ledger's own split trade explains the quantity. The day is the exchange's (the timestamp plus <c>meta.gmtoffset</c>, bounded). A day without a price, a timestamp outside 2000 to 2100 and a
    /// price outside 0 to 1e9 are dropped and counted; an unknown currency string is refused; any answer that is not the shape (a value that is no object, an array of the wrong kind) is unreadable, never an exception.
    /// </summary>
    public static (IReadOnlyList<(DateOnly Day, decimal Price, string Currency)> Rows, int Dropped) ParseChart(byte[] body, DateOnly from, DateOnly to)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("chart", out var chart) || chart.ValueKind != JsonValueKind.Object
                || !chart.TryGetProperty("result", out var results) || results.ValueKind != JsonValueKind.Array || results.GetArrayLength() == 0) throw new PriceException("prices.not_found");
            var result = results[0];
            if (result.ValueKind != JsonValueKind.Object) throw new PriceException("prices.unreadable");
            var meta = result.TryGetProperty("meta", out var m) && m.ValueKind == JsonValueKind.Object ? m : default;
            var raw = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("currency", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (QuoteCurrency.Read(raw) is not { } quote) throw new PriceException("prices.currency_unknown");
            if (!result.TryGetProperty("timestamp", out var stamps) || stamps.ValueKind != JsonValueKind.Array) return ([], 0);
            var offset = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("gmtoffset", out var g) && g.ValueKind == JsonValueKind.Number && g.TryGetInt64(out var o) && Math.Abs(o) <= MaxOffset ? o : 0;
            JsonElement closes = default;
            if (result.TryGetProperty("indicators", out var indicators) && indicators.ValueKind == JsonValueKind.Object
                && indicators.TryGetProperty("quote", out var q) && q.ValueKind == JsonValueKind.Array && q.GetArrayLength() > 0 && q[0].ValueKind == JsonValueKind.Object && q[0].TryGetProperty("close", out var cl)) closes = cl;
            if (closes.ValueKind != JsonValueKind.Array) throw new PriceException("prices.unreadable");
            var splits = ReadSplits(result, offset);
            var (rows, dropped) = (new List<(DateOnly, decimal, string)>(), 0);
            for (var n = 0; n < Math.Min(stamps.GetArrayLength(), closes.GetArrayLength()); n++)
            {
                if (closes[n].ValueKind == JsonValueKind.Null) continue;      // a day the market did not quote
                if (stamps[n].ValueKind != JsonValueKind.Number || !stamps[n].TryGetInt64(out var seconds) || seconds is < MinSeconds or > MaxSeconds || closes[n].ValueKind != JsonValueKind.Number || !closes[n].TryGetDecimal(out var price)) { dropped++; continue; }
                var day = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(seconds + offset).UtcDateTime);
                if (day < from || day > to) continue;
                if (price is <= 0m or >= 1e15m) { dropped++; continue; }      // before the splits multiply it
                foreach (var (splitDay, ratio) in splits) if (splitDay > day) price *= ratio;
                price = Math.Round(price / quote.Divisor, 8, MidpointRounding.AwayFromZero);
                if (price is <= 0m or >= 1_000_000_000m) { dropped++; continue; }
                rows.Add((day, price, quote.Currency));
            }
            return (rows, dropped);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException) { throw new PriceException("prices.unreadable"); }
    }

    /// <summary>The splits of an answer as the day and the ratio (new pieces per old): <c>numerator / denominator</c>, both above 0, the ratio between 1/10 000 and 10 000; anything else is not a split.</summary>
    private static List<(DateOnly Day, decimal Ratio)> ReadSplits(JsonElement result, long offset)
    {
        var splits = new List<(DateOnly, decimal)>();
        if (!result.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Object || !events.TryGetProperty("splits", out var list) || list.ValueKind != JsonValueKind.Object) return splits;
        foreach (var split in list.EnumerateObject())
        {
            if (split.Value.ValueKind != JsonValueKind.Object || !Number(split.Value, "date", out var date) || !Number(split.Value, "numerator", out var numerator) || !Number(split.Value, "denominator", out var denominator)
                || date is < MinSeconds or > MaxSeconds || numerator <= 0m || denominator <= 0m || numerator / denominator is < 0.0001m or > 10_000m) continue;
            splits.Add((DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds((long)date + offset).UtcDateTime), numerator / denominator));
        }
        return splits;

        static bool Number(JsonElement parent, string name, out decimal value)
        {
            value = 0m;
            return parent.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetDecimal(out value);
        }
    }
}
