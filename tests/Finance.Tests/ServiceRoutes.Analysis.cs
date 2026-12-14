using System.Collections.Specialized;
using System.Net;
using System.Text.Json;
using Finance.Analysis;
using Finance.Services;

namespace Finance.Tests;

/// <summary>The address of Auswertung (M6c): what the JSON of 0.x said about the analysis, as the service the page of 1.0 calls. A wrong value of the query is named as the endpoint named it.</summary>
public sealed partial class ServiceRoutes
{
    public static readonly string[] AnalysisAddresses = ["GET /api/analysis?period&at&from&to&accounts&collection&compare&currency"];

    private Task<(HttpStatusCode Status, JsonElement Body)>? TryAnalysis(string cookie, HttpMethod method, string path, NameValueCollection query)
    {
        if (path != "/api/analysis" || method != HttpMethod.Get) return null;
        DateOnly? Day(string name) => DateOnly.TryParse(query[name], out var d) ? d : null;
        var badDay = new[] { "at", "from", "to" }.FirstOrDefault(n => !string.IsNullOrEmpty(query[n]) && Day(n) is null);
        if (badDay is not null) return Failed(badDay);
        if (query["compare"] is not (null or "" or "0" or "1" or "true" or "false")) return Failed("compare");
        if (!string.IsNullOrEmpty(query["collection"]) && !Guid.TryParse(query["collection"], out _)) return Failed("collection");
        Guid[]? accounts = null;
        if (!string.IsNullOrEmpty(query["accounts"])) accounts = [.. query["accounts"]!.Split(',', 50).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct()];
        var ask = new AnalysisAsk(query["period"], Day("at"), Day("from"), Day("to"), accounts, Guid.TryParse(query["collection"], out var col) ? col : null, query["compare"] is not ("0" or "false"), query["currency"]);
        return Call<ReadAnalysis, AnalysisAsk, AnalysisAnswer>(cookie, ask, a => a);
    }
}
