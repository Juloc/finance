using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Finance.Imports;

public sealed record ApplyRequest(string? Digest, int[]? Keep);

/// <summary>A row of a dry run as the page shows it: what the file says and what will happen to it. Never the raw row.</summary>
public sealed record PlanRowDto(
    int Row, string Outcome, string? Reason, IReadOnlyList<Guid> Matches, DateOnly? Day, string Amount, string Currency, string Counterparty, string Purpose, int Lines);

public sealed record PlanDto(Guid Id, string Digest, ImportCounts Counts, string? Balance, string? BalanceReason, IReadOnlyList<PlanRowDto> Rows);

/// <summary>The answer when the plan changed before it was applied: the usual error shape (code and message) and the new plan to look at.</summary>
public sealed record ChangedBody(string Error, string Message, PlanDto Plan);

/// <summary>
/// The import runs of the person: the list, apply and rollback. A plan is made from a file by the upload of slice 1d. Same pattern as the other
/// endpoints: the person from the session, an id of somebody else is "not found".
/// </summary>
internal static class ImportEndpoints
{
    public static void MapImports(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/imports", async (int? limit, string? cursor, HttpContext ctx, ImportStore imports) =>
            await imports.ListAsync(ctx.Person().UserId, PageRequest.From(limit, cursor), ctx.RequestAborted));

        app.MapPost("/api/imports/{id:guid}/apply", async (Guid id, ApplyRequest body, HttpContext ctx, ImportStore imports) =>
        {
            var v = new Validator();
            byte[] digest = [];
            if (string.IsNullOrEmpty(body.Digest)) v.Fail("digest", Validator.Required);
            else if (body.Digest.Length != 64 || !body.Digest.All(char.IsAsciiHexDigit)) v.Fail("digest", Validator.NotValid);
            else digest = Convert.FromHexString(body.Digest);
            if (v.Error is { } error) return error.ToHttp();
            return (await imports.ApplyAsync(ctx.Person().UserId, id, digest, (body.Keep ?? []).ToHashSet(), ctx.RequestAborted)).ToHttp(outcome => outcome switch
            {
                Changed changed => Changed(changed.Run),
                Applied applied => Results.Ok(applied.Counts),
                _ => throw new InvalidOperationException("An apply ends applied or changed."),
            });
        });

        app.MapPost("/api/imports/{id:guid}/rollback", async (Guid id, HttpContext ctx, ImportStore imports) =>
            (await imports.RollbackAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp(rolledBack => Results.Ok(rolledBack)));
    }

    /// <summary>The new plan, answered as a conflict: the person looks at it and applies again with its digest.</summary>
    private static IResult Changed(PlannedRun run)
    {
        var error = Error.Conflict("import.changed", "The account changed since the dry run; look at the new plan.");
        var plan = new PlanDto(run.Id, run.Digest, run.Plan.Counts(), run.Plan.Balance?.Outcome, run.Plan.Balance?.Reason, [.. run.Plan.Rows.Select(r =>
        {
            var c = run.Candidates[r.Row];
            return new PlanRowDto(r.Row, r.Outcome, r.Reason, r.Matches, c.Day, MoneyJson.Text(c.Money.Amount), c.Money.Currency, c.Counterparty, c.Purpose, c.Lines?.Count ?? 0);
        })]);
        return Results.Json(new ChangedBody(error.Code, error.Message, plan), statusCode: error.Status);
    }
}
