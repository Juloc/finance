using System.Collections.Specialized;
using System.Net;
using System.Text.Json;
using Base.Service;
using Finance.Services;

namespace Finance.Tests;

/// <summary>The addresses of the hints and of Start (M7): what the JSON of 0.x said, as the services the page of 1.0 calls. The rules under the guard of a service are the ones the endpoints had.</summary>
public sealed partial class ServiceRoutes
{
    public static readonly string[] StartAddresses = ["GET /api/hints?limit&cursor", "POST /api/hints/dismiss", "GET /api/start"];

    private Task<(HttpStatusCode Status, JsonElement Body)>? TryStart(string cookie, HttpMethod method, string path, NameValueCollection query, JsonElement b)
    {
        T In<T>() => b.ValueKind == JsonValueKind.Undefined ? Activator.CreateInstance<T>() : b.Deserialize<T>(Json)!;
        return $"{method.Method} {path}" switch
        {
            "GET /api/hints" => Call<ReadHints, HintsQuery, HintsPage>(cookie, new(int.TryParse(query["limit"], out var limit) ? limit : null, query["cursor"]), p => new { items = p.Items, next = p.Next, incomplete = p.Incomplete }),
            "POST /api/hints/dismiss" => Call<DismissHint, HintDismiss, None>(cookie, In<HintDismiss>(), null),
            "GET /api/own-charts" => Call<ReadOwnCharts, OwnChartsAsk, OwnChartsView>(cookie, new(), v => v.Charts),
            "POST /api/own-charts" => Call<EditOwnCharts, OwnChartsEdit, OwnChartsEdited>(cookie, In<OwnChartsEdit>(), v => v),
            "GET /api/start" => Call<ReadStart, StartAsk, Finance.Start.StartAnswer>(cookie, new(), v => v),
            // the layout (16.11) never had a JSON address: these are the test host's own doors to its services, not routes of the app
            "GET /api/start/layout" => Call<ReadStartLayout, None, StartLayoutView>(cookie, new(), v => v),
            "POST /api/start/layout" => Call<EditStartLayout, StartLayoutEdit, StartLayoutView>(cookie, In<StartLayoutEdit>(), v => v),
            "PUT /api/start/layout-setting" => Call<Base.Web.Settings.SaveSettings, Base.Web.Settings.SaveSettingsInput, None>(cookie, new([new(query["key"] ?? Finance.Start.BoardLayout.Key, b.GetRawText())]), null),
            _ => null,
        };
    }
}
