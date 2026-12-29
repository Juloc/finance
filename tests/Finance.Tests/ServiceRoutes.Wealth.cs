using System.Collections.Specialized;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Service;
using Finance.Loans;
using Finance.Rates;
using Finance.Services;
using Finance.Wealth;

namespace Finance.Tests;

/// <summary>
/// The addresses of Vermögen (M6a): what the JSON of 0.x said about the net worth, assets, loans and rates, as the services the pages of 1.0 call. A write answers with what the endpoint answered with (the row as it is): the service makes or changes
/// it, a second call reads it, the way the page does after its redirect. The rules under the guard are the ones the endpoints had.
/// </summary>
public sealed partial class ServiceRoutes
{
    public static readonly string[] WealthAddresses =
    [
        "GET /api/wealth?currency", "GET /api/wealth/history?from&to&step&currency&parts", "GET /api/rates/status", "GET /api/rates?on&currencies",
        "GET /api/assets", "GET /api/assets/{id:guid}", "POST /api/assets", "PUT /api/assets/{id:guid}", "DELETE /api/assets/{id:guid}", "POST /api/assets/{id:guid}/valuations",
        "DELETE /api/assets/{id:guid}/valuations/{valuationId:guid}", "PUT /api/assets/{id:guid}/debts", "PUT /api/assets/{id:guid}/contracts",
        "GET /api/loans", "GET /api/loans/{id:guid}", "POST /api/loans", "PUT /api/loans/{id:guid}", "DELETE /api/loans/{id:guid}", "POST /api/loans/{id:guid}/balances", "GET /api/loans/{id:guid}/schedule", "POST /api/loans/{id:guid}/contract",
    ];

    private sealed record DebtsBody(DebtRequest[]? Debts);
    private sealed record ContractsBody(Guid[]? Contracts);

    [GeneratedRegex(@"^/api/(?:(wealth|rates)(?:/(history|status))?|(assets|loans)(?:/([0-9a-fA-F-]{36})(?:/(valuations|debts|contracts|balances|schedule|contract)(?:/([0-9a-fA-F-]{36}))?)?)?)$")]
    private static partial Regex WealthPath();

    private Task<(HttpStatusCode Status, JsonElement Body)>? TryWealth(string cookie, HttpMethod method, string path, NameValueCollection query, JsonElement b)
    {
        var m = WealthPath().Match(path);
        if (!m.Success) return null;
        T In<T>() => b.ValueKind == JsonValueKind.Undefined ? Activator.CreateInstance<T>() : b.Deserialize<T>(Json)!;
        DateOnly? Day(string name) => DateOnly.TryParse(query[name], out var d) ? d : null;
        var badDay = new[] { "from", "to", "on" }.FirstOrDefault(n => !string.IsNullOrEmpty(query[n]) && Day(n) is null);
        if (badDay is not null) return Failed(badDay);
        var id = m.Groups[4].Success ? Guid.Parse(m.Groups[4].Value) : (Guid?)null;
        var sub = m.Groups[5].Success ? m.Groups[5].Value : "";
        var area = m.Groups[1].Success ? m.Groups[1].Value + (m.Groups[2].Success ? "/" + m.Groups[2].Value : "") : m.Groups[3].Value;
        var key = $"{method.Method} {area}{(id is null ? "" : "/{id}")}{(sub == "" ? "" : "/" + sub)}{(m.Groups[6].Success ? "/{vid}" : "")}";
        return key switch
        {
            "GET wealth" => Call<ReadNetWorth, CurrencyQuery, WealthToday>(cookie, new(query["currency"]), t => t),
            "GET wealth/history" => Call<ReadNetWorthHistory, HistoryQuery, HistoryAnswer>(cookie, new(Day("from"), Day("to"), query["step"], query["currency"], query["parts"] is "1" or "true"), h => h),
            "GET rates" => Call<ReadRates, RatesQuery, RatesAnswer>(cookie, new(Day("on"), query["currencies"]), r => new { on = r.On, items = r.Items }),
            "GET rates/status" => Call<ReadRateStatus, None, RateStatus>(cookie, new(), s => s),

            "GET assets" => Call<ReadAssets, None, List<AssetRow>>(cookie, new(), items => new { items }),
            "GET assets/{id}" => Call<ReadAsset, ById, AssetRow>(cookie, new(id!.Value), a => a),
            "POST assets" => WriteThenRead<CreateAsset, AssetRequest, Guid, ReadAsset, ById, AssetRow>(cookie, In<AssetRequest>(), made => new(made)),
            "PUT assets/{id}" => WriteThenRead<UpdateAsset, AssetChange, None, ReadAsset, ById, AssetRow>(cookie, new(id!.Value, In<AssetRequest>()), _ => new(id.Value)),
            "DELETE assets/{id}" => Call<DeleteAsset, ById, None>(cookie, new(id!.Value), null),
            "POST assets/{id}/valuations" => WriteThenRead<AddAssetValuation, ValuationChange, None, ReadAsset, ById, AssetRow>(cookie, new(id!.Value, In<ValuationRequest>()), _ => new(id.Value)),
            "DELETE assets/{id}/valuations/{vid}" => WriteThenRead<DeleteAssetValuation, ValuationRef, None, ReadAsset, ById, AssetRow>(cookie, new(id!.Value, Guid.Parse(m.Groups[6].Value)), _ => new(id.Value)),
            "PUT assets/{id}/contracts" => WriteThenRead<SetAssetContracts, ContractsChange, None, ReadAsset, ById, AssetRow>(cookie, new(id!.Value, In<ContractsBody>().Contracts), _ => new(id.Value)),
            "PUT assets/{id}/debts" => WriteThenRead<SetAssetDebts, DebtsChange, None, ReadAsset, ById, AssetRow>(cookie, new(id!.Value, In<DebtsBody>().Debts), _ => new(id.Value)),

            "GET loans" => Call<ReadLoans, None, List<LoanRow>>(cookie, new(), items => new { items }),
            "GET loans/{id}" => Call<ReadLoan, ById, LoanRow>(cookie, new(id!.Value), l => l),
            "POST loans" => WriteThenRead<CreateLoan, LoanRequest, Guid, ReadLoan, ById, LoanRow>(cookie, In<LoanRequest>(), made => new(made)),
            "PUT loans/{id}" => WriteThenRead<UpdateLoan, LoanChange, None, ReadLoan, ById, LoanRow>(cookie, new(id!.Value, In<LoanRequest>()), _ => new(id.Value)),
            "DELETE loans/{id}" => Call<DeleteLoan, ById, None>(cookie, new(id!.Value), null),
            "POST loans/{id}/balances" => WriteThenRead<AddLoanFigure, FigureChange, None, ReadLoan, ById, LoanRow>(cookie, new(id!.Value, In<LoanFigureRequest>()), _ => new(id.Value)),
            "GET loans/{id}/schedule" => Call<ReadLoanSchedule, ById, ScheduleAnswer>(cookie, new(id!.Value), s => s),
            "POST loans/{id}/contract" => WriteThenRead<MakeLoanContract, ById, Guid, ReadLoan, ById, LoanRow>(cookie, new(id!.Value), _ => new(id.Value)),
            _ => null,
        };
    }
}
