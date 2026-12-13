using System.Collections.Specialized;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Service;
using Finance.Depot;
using Finance.Jobs;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The addresses of the depot (M6b): what the JSON of 0.x said about depots, their ledger, proposals, performance, securities and prices, as the services the pages of 1.0 call. A write answers with the row as it is (the service
/// makes it, a second call reads it, as the page does after its redirect); "Kurse aktualisieren" is started and waited for (the page shows its progress; a test wants its outcome).
/// </summary>
public sealed partial class ServiceRoutes
{
    public static readonly string[] DepotAddresses =
    [
        "GET /api/depots?currency", "GET /api/depots/{accountId:guid}?on&currency", "GET /api/depots/{accountId:guid}/trades?limit&cursor", "POST /api/depots/{accountId:guid}/trades", "PUT /api/depots/{accountId:guid}/trades/{id:guid}",
        "DELETE /api/depots/{accountId:guid}/trades/{id:guid}", "GET /api/depots/{accountId:guid}/proposals", "POST /api/depots/{accountId:guid}/proposals/accept", "POST /api/depots/{accountId:guid}/proposals/dismiss",
        "GET /api/depots/{accountId:guid}/performance?from&to&securityId", "GET /api/securities", "PUT /api/securities/{id:guid}", "DELETE /api/securities/{id:guid}", "POST /api/securities/{id:guid}/prices", "POST /api/depots/prices/refresh",
    ];

    private sealed record DismissBody(Guid[]? BookingIds);

    [GeneratedRegex(@"^/api/(?:depots(?:/(prices/refresh)|/([0-9a-fA-F-]{36})(?:/(trades|proposals|performance)(?:/([0-9a-fA-F-]{36}|accept|dismiss))?)?)?|securities(?:/([0-9a-fA-F-]{36})(?:/(prices))?)?)$")]
    private static partial Regex DepotPath();

    private Task<(HttpStatusCode Status, JsonElement Body)>? TryDepot(string cookie, HttpMethod method, string path, NameValueCollection query, JsonElement b)
    {
        var m = DepotPath().Match(path);
        if (!m.Success) return null;
        T In<T>() => b.ValueKind == JsonValueKind.Undefined ? Activator.CreateInstance<T>() : b.Deserialize<T>(Json)!;
        DateOnly? Day(string name) => DateOnly.TryParse(query[name], out var d) ? d : null;
        var badDay = new[] { "from", "to", "on" }.FirstOrDefault(n => !string.IsNullOrEmpty(query[n]) && Day(n) is null);
        if (badDay is not null) return Failed(badDay);
        if (!string.IsNullOrEmpty(query["securityId"]) && !Guid.TryParse(query["securityId"], out _)) return Failed("securityId");
        var depot = m.Groups[2].Success ? Guid.Parse(m.Groups[2].Value) : (Guid?)null;
        var security = m.Groups[5].Success ? Guid.Parse(m.Groups[5].Value) : (Guid?)null;
        var sub = m.Groups[3].Success ? m.Groups[3].Value : "";
        var tail = m.Groups[4].Success ? m.Groups[4].Value : "";
        var trade = tail.Length == 36 ? Guid.Parse(tail) : (Guid?)null;
        var key = $"{method.Method} {(m.Groups[1].Success ? "refresh" : security is not null || path.StartsWith("/api/securities") ? "securities" : "depots")}{(depot is null && security is null ? "" : "/{id}")}{(sub == "" ? "" : "/" + sub)}{(trade is not null ? "/{tid}" : tail == "" ? "" : "/" + tail)}{(m.Groups[6].Success ? "/prices" : "")}";
        return key switch
        {
            "POST refresh" => Refresh(cookie),
            "GET depots" => Call<ReadDepots, DepotsQuery, List<DepotSummary>>(cookie, new(query["currency"]), items => new { items }),
            "GET depots/{id}" => Call<ReadDepot, DepotQuery, DepotView>(cookie, new(depot!.Value, Day("on"), query["currency"]), v => v),
            "GET depots/{id}/trades" => Call<ReadTrades, TradesQuery, Base.Core.Page<TradeDto>>(cookie, new(depot!.Value, int.TryParse(query["limit"], out var limit) ? limit : null, query["cursor"]), p => p),
            "POST depots/{id}/trades" => WriteThenRead<AddTrade, TradeAdd, Guid, ReadTrade, TradeRef, TradeDto>(cookie, new(depot!.Value, In<TradeRequest>()), made => new(depot.Value, made)),
            "PUT depots/{id}/trades/{tid}" => WriteThenRead<UpdateTrade, TradeUpdate, None, ReadTrade, TradeRef, TradeDto>(cookie, new(depot!.Value, trade!.Value, In<TradeRequest>()), _ => new(depot.Value, trade.Value)),
            "DELETE depots/{id}/trades/{tid}" => Call<DeleteTrade, TradeRef, None>(cookie, new(depot!.Value, trade!.Value), null),
            "GET depots/{id}/proposals" => Call<ReadProposals, ById, Proposals>(cookie, new(depot!.Value), p => new { items = p.Items }),
            "POST depots/{id}/proposals/accept" => Call<AcceptProposals, ProposalsAccept, int>(cookie, new(depot!.Value, In<AcceptRequest>().Items), n => new { made = n }),
            "POST depots/{id}/proposals/dismiss" => Call<DismissProposals, ProposalsDismiss, None>(cookie, new(depot!.Value, In<DismissBody>().BookingIds), null),
            "GET depots/{id}/performance" => Call<ReadPerformance, PerformanceQuery, PerformanceDto>(cookie, new(depot!.Value, Day("from"), Day("to"), Guid.TryParse(query["securityId"], out var sec) ? sec : null), p => p),
            "GET securities" => Call<ReadSecurities, None, List<SecurityDto>>(cookie, new(), items => new { items }),
            "PUT securities/{id}" => WriteThenRead<UpdateSecurity, SecurityChange, None, ReadSecurities, None, List<SecurityDto>>(cookie, new(security!.Value, In<SecurityRequest>()), _ => new(), all => all.Single(s => s.Id == security.Value)),
            "DELETE securities/{id}" => Call<DeleteSecurity, ById, None>(cookie, new(security!.Value), null),
            "POST securities/{id}/prices" => Call<AddSecurityPrice, PriceChange, None>(cookie, new(security!.Value, In<ManualPriceRequest>()), null),
            _ => null,
        };
    }

    /// <summary>"Kurse aktualisieren" as <c>POST /api/depots/prices/refresh</c> answered it: started and waited for.</summary>
    private Task<(HttpStatusCode Status, JsonElement Body)> Refresh(string cookie) =>
        RunAsync(cookie, async (scope, sp) =>
        {
            var started = await scope.Run(sp.GetRequiredService<StartPriceRefresh>(), new None(), CancellationToken.None);
            if (!started.Ok) return Fail(started.Error!);
            for (var i = 0; i < 3000; i++)
            {
                var view = await scope.Run(sp.GetRequiredService<ReadJob>(), new ById(started.Value), CancellationToken.None);
                if (!view.Ok) return Fail(view.Error!);
                if (view.Value.State == "failed") return Fail(scope.Caller is { } who ? sp.GetRequiredService<JobRegistry>().Failure(who.UserId, started.Value)! : Error.NotFound());
                if (view.Value.State == "done") return (HttpStatusCode.OK, JsonSerializer.SerializeToElement(view.Value.Result, Json));
                await Task.Delay(20);
            }
            return Fail(Error.Conflict("prices.timeout", "The refresh did not end."));
        });
}
