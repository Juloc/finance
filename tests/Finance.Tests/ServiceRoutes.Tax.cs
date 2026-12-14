using System.Collections.Specialized;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Service;
using Finance.Jobs;
using Finance.Services;
using Finance.Tax;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The addresses of Steuern (M6c): what the JSON of 0.x said about the tax assistant, as the services the pages of 1.0 call. The check of a year is a job: the test host starts it as the page does and waits for it, then answers with what it
/// found. The export is made as a file kept under the id the answer names (the one address that sends it is held by ExportTests); a test reads it from there. The rules under the guard are the ones the endpoints had.
/// </summary>
public sealed partial class ServiceRoutes
{
    public static readonly string[] TaxAddresses =
    [
        "GET /api/tax/settings", "PUT /api/tax/settings", "GET /api/tax/catalog?year", "GET /api/tax/years/{year:int}", "GET /api/tax/candidates?year&code&status&cursor&limit", "POST /api/tax/years/{year:int}/analyse",
        "PUT /api/tax/candidates/{id:guid}", "POST /api/tax/candidates", "POST /api/tax/candidates/bulk", "GET /api/tax/mappings", "DELETE /api/tax/mappings/{id:guid}", "POST /api/tax/years/{year:int}/export", "DELETE /api/tax/data",
    ];

    [GeneratedRegex(@"^/api/tax/(settings|catalog|years/(-?[0-9]+)(?:/(analyse|export))?|candidates(?:/(bulk|[0-9a-fA-F-]{36}))?|mappings(?:/([0-9a-fA-F-]{36}))?|data)$")]
    private static partial Regex TaxPath();

    private Task<(HttpStatusCode Status, JsonElement Body)>? TryTax(string cookie, HttpMethod method, string path, NameValueCollection query, JsonElement body)
    {
        var m = TaxPath().Match(path);
        if (!m.Success) return null;
        T In<T>() => body.ValueKind == JsonValueKind.Undefined ? Activator.CreateInstance<T>() : body.Deserialize<T>(Json)!;
        var (what, year, tail, candidate, mapping) = (m.Groups[1].Value, m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : (int?)null, m.Groups[3].Value, m.Groups[4].Value, m.Groups[5].Value);
        var key = $"{method.Method} {(year is null ? what.Split('/')[0] : "years")}{(tail == "" ? "" : "/" + tail)}{(candidate is "" ? "" : candidate == "bulk" ? "/bulk" : "/{id}")}{(mapping == "" ? "" : "/{id}")}";
        Guid.TryParse(candidate, out var candidateId);
        Guid.TryParse(mapping, out var mappingId);
        return key switch
        {
            "GET settings" => Call<ReadTaxSettings, None, TaxSettingsView>(cookie, new None(), v => v),
            "PUT settings" => Call<SetTaxSettings, TaxSettingsChange, TaxSettingsView>(cookie, In<TaxSettingsChange>(), v => new { v.Enabled, v.AutoSuggest }),
            "GET catalog" => Call<ReadTaxCatalog, TaxYearQuery, TaxCatalog>(cookie, new(int.TryParse(query["year"], out var y) ? y : null), v => v),
            "GET years" => Call<ReadTaxYear, TaxYearQuery, TaxOverview>(cookie, new(year), v => v),
            "GET candidates" => Call<ReadTaxCandidates, TaxCandidatesQuery, Page<TaxCandidateDto>>(cookie, new(int.TryParse(query["year"], out var cy) ? cy : null, query["code"], query["status"], query["cursor"], int.TryParse(query["limit"], out var limit) ? limit : null), v => v),
            "POST years/analyse" => RunAsync(cookie, (scope, sp) => AnalyseTaxAsync(scope, sp, year!.Value)),
            "PUT candidates/{id}" => Call<ChangeTaxCandidate, TaxChange, TaxChanged>(cookie, In<TaxChange>() with { Id = candidateId }, v => v),
            "POST candidates" => Call<AddTaxCandidate, TaxAdd, TaxCandidateDto>(cookie, In<TaxAdd>(), v => v),
            "POST candidates/bulk" => Call<BulkTaxCandidates, TaxBulk, TaxBulkDone>(cookie, In<TaxBulk>(), v => v),
            "GET mappings" => Call<ReadTaxMappings, None, Finance.Services.TaxMappings>(cookie, new None(), v => v),
            "DELETE mappings/{id}" => Call<DeleteTaxMapping, ById, None>(cookie, new(mappingId), null),
            "POST years/export" => Call<ExportTaxYear, TaxExportAsk, TaxExported>(cookie, In<TaxExportAsk>() with { Year = year }, v => v),
            "DELETE data" => Call<DeleteTaxData, None, TaxDeleted>(cookie, new None(), v => v),
            _ => null,
        };
    }

    /// <summary>The check of a year as the page runs it: the service starts the job, the host waits for it and answers with what it found (or with the error that stopped it).</summary>
    private static async Task<(HttpStatusCode Status, JsonElement Body)> AnalyseTaxAsync(RequestScope scope, IServiceProvider sp, int year)
    {
        if (scope.Caller is not { } caller) return Fail(Error.Unauthorized());
        var started = await scope.Run(sp.GetRequiredService<StartTaxCheck>(), new TaxYearQuery(year), CancellationToken.None);
        if (!started.Ok) return Fail(started.Error!);
        var (view, failure) = await EndAsync(sp, caller.UserId, started.Value);
        return failure is not null ? Fail(failure) : (HttpStatusCode.OK, JsonSerializer.SerializeToElement(view.Result, Json));
    }
}
