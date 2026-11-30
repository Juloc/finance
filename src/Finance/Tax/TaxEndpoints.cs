using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Export;

namespace Finance.Tax;

public sealed record TaxSettingsRequest(bool? Enabled, bool? AutoSuggest);
public sealed record TaxChangeRequest(string? Status, string? TaxCode, decimal? EligiblePercent, string? Note, bool? Learn);
public sealed record TaxCandidateRequest(Guid? BookingId, Guid? LineId, string? TaxCode, decimal? EligiblePercent);
public sealed record TaxBulkRequest(Guid[]? Ids, string? Action);
public sealed record TaxExportRequest(string? Format, bool? WithSuggestions);

/// <summary>
/// The tax sorter's routes (ARCHITECTURE 20.6). All of them are the person's own rows only (a route that is not marked <c>SharedAction</c> never reaches a shared account), and all but the switches and the deletion answer
/// <c>404 tax.disabled</c> while the person has the assistant switched off: it then has no page, no job and no call, and its rows stay hidden.
/// </summary>
internal static class TaxEndpoints
{
    public const int PerHour = 10;

    public static void MapTax(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/tax/settings", async (HttpContext ctx, TaxStore tax, TimeProvider time) =>
        {
            var s = await tax.SettingsAsync(ctx.Person().UserId, ctx.RequestAborted);
            var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime).Year;
            return Results.Ok(new { enabled = s.Enabled, autoSuggest = s.AutoSuggest, years = GermanyTax.Years.Where(y => y <= today).OrderDescending().ToArray(), supportedYears = GermanyTax.Years });
        });

        app.MapPut("/api/tax/settings", async (TaxSettingsRequest body, HttpContext ctx, TaxStore tax) =>
        {
            if (body.Enabled is null && body.AutoSuggest is null) return new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["enabled"] = Validator.Required }).ToHttp();
            var s = await tax.SetSettingsAsync(ctx.Person().UserId, body.Enabled, body.AutoSuggest, ctx.RequestAborted);
            return Results.Ok(new { enabled = s.Enabled, autoSuggest = s.AutoSuggest });
        });

        app.MapGet("/api/tax/catalog", (int? year) => Year(year) is { } bad ? bad.ToHttp() : Results.Ok(new
        {
            year, ruleVersion = GermanyTax.RuleVersion(year!.Value),
            items = GermanyTax.Catalogue.Select(e => new { code = e.Code, parent = e.Parent, needsShare = e.NeedsShare }),
        }));

        app.MapGet("/api/tax/years/{year:int}", async (int year, HttpContext ctx, TaxStore tax, TaxService service) =>
            await Gate(ctx, tax) ?? (await service.OverviewAsync(ctx.Person().UserId, year, ctx.RequestAborted)).ToHttp(o => Results.Ok(o)));

        app.MapGet("/api/tax/candidates", async (int? year, string? code, string? status, string? cursor, int? limit, HttpContext ctx, TaxStore tax, TaxService service) =>
        {
            if (await Gate(ctx, tax) is { } off) return off;
            if (Year(year) is { } bad) return bad.ToHttp();
            if (code is not null && !GermanyTax.Knows(code)) return new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["code"] = Validator.NotValid }).ToHttp();
            if (status is not null && !TaxService.Statuses.Contains(status)) return new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["status"] = Validator.NotValid }).ToHttp();
            var page = PageRequest.From(limit, cursor);
            return Results.Ok(await service.ListAsync(ctx.Person().UserId, new TaxFilter(year!.Value, code, status is null ? null : [status]), page.Cursor, page.Limit, ctx.RequestAborted));
        });

        app.MapPost("/api/tax/years/{year:int}/analyse", async (int year, HttpContext ctx, TaxStore tax, TaxService service) =>
        {
            if (await Gate(ctx, tax) is { } off) return off;
            await using var hold = await Accounts.PersonLock.TryHoldScanAsync(ctx.RequestServices.GetRequiredService<Npgsql.NpgsqlDataSource>(), ctx.Person().UserId, ctx.RequestAborted, "tax");
            if (hold is null) return Error.Conflict("tax.running", "A tax run of yours is running.").ToHttp();
            return (await service.AnalyseAsync(ctx.Person().UserId, year, true, ctx.RequestAborted)).ToHttp(a => Results.Ok(new { @new = a.New, refreshed = a.Refreshed, removed = a.Removed, capped = a.Capped }));
        });

        app.MapPut("/api/tax/candidates/{id:guid}", async (Guid id, TaxChangeRequest body, HttpContext ctx, TaxStore tax, TaxService service) =>
        {
            if (await Gate(ctx, tax) is { } off) return off;
            var v = new Validator();
            var status = body.Status is null ? null : v.OneOf("status", body.Status, TaxService.Statuses);
            var code = Code(v, body.TaxCode, false);
            var percent = Percent(v, body.EligiblePercent, false);
            var note = body.Note is null ? null : v.OptionalText("note", body.Note, 500);
            if (v.Error is { } error) return error.ToHttp();
            var who = ctx.Person().UserId;
            var changed = await tax.ChangeAsync(who, id, new(status, code, percent, note, body.Learn == true), ctx.RequestAborted);
            return changed.Ok ? Results.Ok(new { candidate = await service.DtoAsync(who, changed.Value.Candidate, ctx.RequestAborted), learned = changed.Value.Learned }) : changed.Error!.ToHttp();
        });

        app.MapPost("/api/tax/candidates", async (TaxCandidateRequest body, HttpContext ctx, TaxStore tax, TaxService service) =>
        {
            if (await Gate(ctx, tax) is { } off) return off;
            var v = new Validator();
            if (body.BookingId is null) v.Fail("bookingId", Validator.Required);
            var code = Code(v, body.TaxCode, true);
            var percent = Percent(v, body.EligiblePercent, true);
            if (v.Error is { } error) return error.ToHttp();
            var who = ctx.Person().UserId;
            var made = await tax.AddManualAsync(who, body.BookingId!.Value, body.LineId, code!, percent!.Value, ctx.RequestAborted);
            return made.Ok ? Results.Ok(await service.DtoAsync(who, made.Value, ctx.RequestAborted)) : made.Error!.ToHttp();
        });

        app.MapPost("/api/tax/candidates/bulk", async (TaxBulkRequest body, HttpContext ctx, TaxStore tax) =>
        {
            if (await Gate(ctx, tax) is { } off) return off;
            var v = new Validator();
            var action = v.OneOf("action", body.Action, ["confirm", "reject"]);
            if (body.Ids is not { Length: > 0 } || body.Ids.Length > TaxStore.MaxBulk) v.Fail("ids", Validator.OutOfRange);
            if (v.Error is { } error) return error.ToHttp();
            var (changed, unchanged) = await tax.BulkAsync(ctx.Person().UserId, [.. body.Ids!.Distinct()], action == "confirm" ? "confirmed" : "rejected", ctx.RequestAborted);
            return Results.Ok(new { changed, unchanged });
        });

        app.MapGet("/api/tax/mappings", async (HttpContext ctx, TaxStore tax) =>
            await Gate(ctx, tax) ?? Results.Ok(new { items = await tax.MappingRowsAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapDelete("/api/tax/mappings/{id:guid}", async (Guid id, HttpContext ctx, TaxStore tax) =>
            await Gate(ctx, tax) ?? (await tax.DeleteMappingAsync(ctx.Person().UserId, id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp()));

        app.MapPost("/api/tax/years/{year:int}/export", async (int year, TaxExportRequest body, HttpContext ctx, TaxStore tax, TaxService service, ExportLimiter limiter, TimeProvider time) =>
        {
            var who = ctx.Person().UserId;
            if (await Gate(ctx, tax) is { } off) return off;
            var v = new Validator();
            var format = v.OneOf("format", body.Format, ["csv", "json"]);
            if (v.Error is { } error) return error.ToHttp();
            if (!GermanyTax.Supports(year)) return Error.Invalid("tax.year_unsupported", "There are no rules for this tax year.").ToHttp();
            if (limiter.Try(who, PerHour, "tax") is > 0 and var wait) return new Error(ErrorKind.TooMany, "tax.export_rate_limited", "Too many exports. Try again later.", RetryAfter: wait).ToHttp();
            var (lines, confirmed, suggested) = await service.ExportLinesAsync(who, year, body.WithSuggestions == true, ctx.RequestAborted);
            await tax.AuditAsync(who, "tax.exported", new Dictionary<string, string> { ["year"] = year.ToString(), ["format"] = format, ["rows"] = lines.Count.ToString() }, ctx.RequestAborted);
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            var name = $"steuern-{year}-{time.GetUtcNow():yyyy-MM-dd}";
            return format == "csv" ? Results.File(TaxExport.Csv(lines), "text/csv; charset=utf-8", name + ".csv") : Results.File(TaxExport.Json(year, lines, confirmed, suggested), "application/json", name + ".json");
        }).RequireStepUp("tax.export");

        // not behind the switch: it is how a person who switched the assistant off removes what it kept
        app.MapDelete("/api/tax/data", async (HttpContext ctx, TaxStore tax) =>
        {
            var (candidates, mappings) = await tax.DeleteAllAsync(ctx.Person().UserId, ctx.RequestAborted);
            return Results.Ok(new { candidates, mappings });
        }).RequireStepUp("tax.delete");
    }

    /// <summary>The 404 of a person who switched the assistant off, or null when it is on.</summary>
    private static async Task<IResult?> Gate(HttpContext ctx, TaxStore tax) =>
        (await tax.SettingsAsync(ctx.Person().UserId, ctx.RequestAborted)).Enabled ? null : Error.NotFound("tax.disabled", "The tax assistant is switched off.").ToHttp();

    private static Error? Year(int? year) =>
        year is null ? new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["year"] = Validator.Required })
        : GermanyTax.Supports(year.Value) ? null : Error.Invalid("tax.year_unsupported", "There are no rules for this tax year.");

    private static string? Code(Validator v, string? code, bool required)
    {
        if (code is null && !required) return null;
        if (!GermanyTax.Knows(code)) v.Fail("taxCode", code is null ? Validator.Required : Validator.NotValid);
        return code;
    }

    /// <summary>A share between 0 and 100 with at most two decimals.</summary>
    private static decimal? Percent(Validator v, decimal? percent, bool required)
    {
        if (percent is null) { if (required) v.Fail("eligiblePercent", Validator.Required); return null; }
        if (percent is < 0 or > 100 || decimal.Round(percent.Value, 2) != percent) v.Fail("eligiblePercent", Validator.OutOfRange);
        return percent;
    }
}
