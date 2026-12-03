using System.Collections.Specialized;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Service;
using Finance.Expected;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Contracts;
using Finance.Forecast;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The addresses of Planung (M5): what the JSON of 0.x said about budgets, contracts, the future and the forecast, as the services the pages of 1.0 call. A write answers with what the endpoint answered with: the service makes or changes the
/// row, a second call reads it (the way the page does after its redirect). The rules under the guard are the ones the endpoints had.
/// </summary>
public sealed partial class ServiceRoutes
{
    public static readonly string[] PlanAddresses =
    [
        "GET /api/contracts?state", "GET /api/contracts/summary", "GET /api/contracts/{id:guid}", "POST /api/contracts", "PUT /api/contracts/{id:guid}", "DELETE /api/contracts/{id:guid}",
        "GET /api/contracts/proposals", "POST /api/contracts/proposals/accept", "POST /api/contracts/proposals/dismiss", "POST /api/contracts/merge",
        "GET /api/contracts/price-changes", "POST /api/contracts/price-changes/{id:guid}/confirm", "POST /api/contracts/price-changes/{id:guid}/ignore", "PUT /api/bookings/{id:guid}/contract",
        "GET /api/budgets?at", "GET /api/budgets/{id:guid}?at", "POST /api/budgets", "PUT /api/budgets/{id:guid}", "DELETE /api/budgets/{id:guid}", "POST /api/budgets/suggest",
        "GET /api/budgets/{id:guid}/bookings?at&limit&cursor",
        "GET /api/forecast?to&accounts&skip&extra&step&currency", "GET /api/forecast/day?day&to&accounts&skip&extra&currency",
        "GET /api/bookings/ahead?from&accountId&q&direction&categoryIds&contractId&limit&cursor",
    ];

    [GeneratedRegex(@"^/api/(?:(budgets|contracts|forecast)(?:/([0-9a-fA-F-]{36}|proposals/accept|proposals/dismiss|proposals|price-changes|summary|merge|suggest|day))?(?:/(bookings|confirm|ignore))?|bookings/(ahead)|bookings/([0-9a-fA-F-]{36})/(contract)|contracts/price-changes/([0-9a-fA-F-]{36})/(confirm|ignore))$")]
    private static partial Regex PlanPath();

    private static Task<(HttpStatusCode Status, JsonElement Body)> Failed(string field) =>
        Task.FromResult(Fail(Error.Invalid("invalid", "Some fields are not valid.") with { Fields = new Dictionary<string, string> { [field] = Validator.NotValid } }));

    private Task<(HttpStatusCode Status, JsonElement Body)>? TryPlan(string cookie, HttpMethod method, string path, NameValueCollection query, JsonElement b)
    {
        var m = PlanPath().Match(path);
        if (!m.Success) return null;
        T In<T>() => b.ValueKind == JsonValueKind.Undefined ? Activator.CreateInstance<T>() : b.Deserialize<T>(Json)!;
        DateOnly? Day(string name) => DateOnly.TryParse(query[name], out var d) ? d : null;
        var badDay = new[] { "at", "to", "day", "from" }.FirstOrDefault(n => !string.IsNullOrEmpty(query[n]) && Day(n) is null);
        if (badDay is not null) return Failed(badDay);
        var badGuid = new[] { "accountId", "contractId" }.FirstOrDefault(n => !string.IsNullOrEmpty(query[n]) && !Guid.TryParse(query[n], out _));
        if (badGuid is not null) return Failed(badGuid);
        Guid? Id(string name) => Guid.TryParse(query[name], out var g) ? g : null;
        int? Number(string name) => int.TryParse(query[name], out var n) ? n : null;
        var verb = method.Method;

        if (m.Groups[4].Success) return Call<ReadAhead, AheadQuery, AheadPage>(cookie, new(Day("from"), Id("accountId"), query["q"], query["direction"], query["categoryIds"], Id("contractId"), Number("limit"), query["cursor"]), p => p);
        if (m.Groups[6].Success && verb == "PUT")
        {
            var body = In<BookingContractRequest>();
            return Call<SetBookingContract, BookingContractChange, None>(cookie, new(Guid.Parse(m.Groups[5].Value), body), null);
        }
        if (m.Groups[8].Success && verb == "POST") return Call<ResolvePriceChange, PriceChangeAnswer, None>(cookie, new(Guid.Parse(m.Groups[7].Value), m.Groups[8].Value == "confirm"), null);

        var kind = m.Groups[1].Value;
        var what = m.Groups[2].Success ? m.Groups[2].Value : "";
        var id = Guid.TryParse(what, out var guid) ? guid : (Guid?)null;
        var key = $"{verb} {kind}{(id is null ? (what == "" ? "" : "/" + what) : "/{id}")}{(m.Groups[3].Success ? "/" + m.Groups[3].Value : "")}";
        return key switch
        {
            "GET budgets" => Call<ReadBudgets, BudgetsQuery, BudgetsView>(cookie, new(Day("at")), v => new { items = v.Items, shared = v.Shared }),
            "GET budgets/{id}" => Call<ReadBudget, BudgetQuery, BudgetRow>(cookie, new(id!.Value, Day("at")), r => r),
            "GET budgets/{id}/bookings" => Call<ReadBudgetBookings, BudgetRowsQuery, Page<BookingDto>>(cookie, new(id!.Value, Day("at"), Number("limit"), query["cursor"]), p => p),
            "POST budgets" => WriteThenRead<CreateBudget, BudgetRequest, Guid, ReadBudget, BudgetQuery, BudgetRow>(cookie, In<BudgetRequest>(), made => new(made, null)),
            "PUT budgets/{id}" => WriteThenRead<UpdateBudget, BudgetChange, None, ReadBudget, BudgetQuery, BudgetRow>(cookie, new(id!.Value, In<BudgetRequest>()), _ => new(id.Value, null)),
            "DELETE budgets/{id}" => Call<DeleteBudget, ById, None>(cookie, new(id!.Value), null),
            "POST budgets/suggest" => Call<SuggestBudget, SuggestRequest, SuggestionRow>(cookie, In<SuggestRequest>(), s => s),

            "GET contracts" => Call<ReadContracts, ContractsQuery, ContractsView>(cookie, new(query["state"]), v => new { items = v.Items, shared = v.Shared }),
            "GET contracts/summary" => Call<ReadContracts, ContractsQuery, ContractsView>(cookie, new(null), v => new { items = v.Summary }),
            "GET contracts/proposals" => Call<ReadContracts, ContractsQuery, ContractsView>(cookie, new(null), v => new { items = v.Proposals }),
            "GET contracts/price-changes" => Call<ReadContracts, ContractsQuery, ContractsView>(cookie, new(null), v => new { items = v.PriceChanges }),
            "GET contracts/{id}" => Call<ReadContract, ById, ContractDetail>(cookie, new(id!.Value), d => d.Contract),
            "POST contracts" => WriteThenRead<CreateContract, ContractRequest, Guid, ReadContract, ById, ContractDetail>(cookie, In<ContractRequest>(), made => new(made), d => d.Contract),
            "PUT contracts/{id}" => WriteThenRead<UpdateContract, ContractChange, None, ReadContract, ById, ContractDetail>(cookie, new(id!.Value, In<ContractRequest>()), _ => new(id.Value), d => d.Contract),
            "DELETE contracts/{id}" => Call<DeleteContract, ById, None>(cookie, new(id!.Value), null),
            "POST contracts/proposals/accept" => WriteThenRead<AcceptProposal, ProposalRequest, Guid, ReadContract, ById, ContractDetail>(cookie, In<ProposalRequest>(), made => new(made), d => d.Contract),
            "POST contracts/proposals/dismiss" => Call<DismissProposal, ProposalRequest, None>(cookie, In<ProposalRequest>(), null),
            "POST contracts/merge" => Call<MergeContracts, MergeRequest, MergePreview>(cookie, In<MergeRequest>(), p => p),

            "GET forecast" => Call<ReadForecast, ForecastAsk, ForecastView>(cookie, new(Day("to"), query["accounts"], query["skip"], query["extra"], query["step"], query["currency"]), v => v.Answer),
            "GET forecast/day" => Call<ReadForecast, ForecastAsk, ForecastView>(cookie, new(Day("to"), query["accounts"], query["skip"], query["extra"], null, query["currency"], Day("day")), v => new { day = v.Day, items = v.Moves }),
            _ => null,
        };
    }

    /// <summary>A change and then the row as it is: the service makes (or changes) it, the answer of the endpoint was the row, which a second call reads, as the page does after its redirect.</summary>
    private Task<(HttpStatusCode Status, JsonElement Body)> WriteThenRead<TWrite, TIn, TOut, TRead, TReadIn, TRow>(string cookie, TIn input, Func<TOut, TReadIn> read, Func<TRow, object?>? shape = null)
        where TWrite : Service<TIn, TOut> where TRead : Service<TReadIn, TRow> =>
        RunAsync(cookie, async (scope, sp) =>
        {
            var done = await scope.Run(sp.GetRequiredService<TWrite>(), input, CancellationToken.None);
            if (!done.Ok) return Fail(done.Error!);
            var row = await scope.Run(sp.GetRequiredService<TRead>(), read(done.Value), CancellationToken.None);
            return row.Ok ? (HttpStatusCode.OK, JsonSerializer.SerializeToElement(shape is null ? row.Value : shape(row.Value), Json)) : Fail(row.Error!);
        });
}
