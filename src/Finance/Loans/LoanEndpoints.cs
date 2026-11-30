using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Finance.Loans;

public sealed record LoanRequest(string? Name, string? Kind, string? Currency, Guid? AccountId, Guid? ContractId, bool? InNetWorth, decimal? InterestRate, decimal? Payment, string? Cycle, int? Interval,
    DateOnly? FirstPaymentOn, DateOnly? EndsOn, decimal? Fees, bool? IsActive, string? Note, decimal? Amount, DateOnly? AsOf);
public sealed record LoanFigureRequest(decimal? Amount, DateOnly? AsOf, string? Note);
public sealed record ScheduleYear(int Year, string Interest, string Principal);
public sealed record ScheduleRowDto(int Number, DateOnly Day, string Payment, string Interest, string Principal, string Remaining);
public sealed record ScheduleAnswer(IReadOnlyList<ScheduleRowDto> Rows, DateOnly? PayoffOn, string TotalInterest, IReadOnlyList<ScheduleYear> Years);

/// <summary>The loans (ARCHITECTURE 15.5, 15.7).</summary>
internal static class LoanEndpoints
{
    public static void MapLoans(this IEndpointRouteBuilder app)
    {
        // a person's loans are a short list (at most 100) the page keeps whole, so it is not paged
        app.MapGet("/api/loans", async (HttpContext ctx, LoanStore loans) => Results.Ok(new { items = await loans.ListAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapGet("/api/loans/{id:guid}", async (Guid id, HttpContext ctx, LoanStore loans) =>
            await loans.GetAsync(ctx.Person().UserId, id, ctx.RequestAborted) is { } loan ? Results.Ok(loan) : Error.NotFound().ToHttp());

        app.MapPost("/api/loans", async (LoanRequest body, HttpContext ctx, LoanStore loans, TimeProvider time) =>
        {
            var v = new Validator();
            var fields = Fields(v, body);
            LoanFigure? first = null;
            if (body.Amount is not null || body.AsOf is not null || fields?.AccountId is null)
            {
                var money = MoneyJson.Read(v, body.Amount, body.Currency);
                if (body.Amount is < 0) v.Fail("amount", Validator.OutOfRange);
                if (body.AsOf is not { } day) v.Fail("asOf", Validator.Required);
                else if (day > DateOnly.FromDateTime(time.GetLocalNow().DateTime)) v.Fail("asOf", "balance.future");
                if (v.Ok) first = new(body.AsOf!.Value, money!.Amount);
            }
            if (v.Error is { } error || fields is null) return v.Error!.ToHttp();
            return (await loans.CreateAsync(ctx.Person().UserId, fields, first, ctx.RequestAborted)).ToHttp(l => Results.Ok(l));
        });

        app.MapPut("/api/loans/{id:guid}", async (Guid id, LoanRequest body, HttpContext ctx, LoanStore loans) =>
        {
            var v = new Validator();
            return Fields(v, body) is { } fields ? (await loans.UpdateAsync(ctx.Person().UserId, id, fields, ctx.RequestAborted)).ToHttp(l => Results.Ok(l)) : v.Error!.ToHttp();
        });

        app.MapDelete("/api/loans/{id:guid}", async (Guid id, HttpContext ctx, LoanStore loans) =>
            await loans.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp());

        // a new remaining debt (after a special repayment, a rate change): it re-bases the plan
        app.MapPost("/api/loans/{id:guid}/balances", async (Guid id, LoanFigureRequest body, HttpContext ctx, LoanStore loans, TimeProvider time) =>
        {
            var v = new Validator();
            if (await loans.RawsAsync(ctx.Person().UserId, ctx.RequestAborted, id) is not [{ } raw]) return Error.NotFound().ToHttp();
            var money = MoneyJson.Read(v, body.Amount, raw.Fields.Currency);
            if (body.Amount is < 0) v.Fail("amount", Validator.OutOfRange);
            if (body.AsOf is not { } asOf) v.Fail("asOf", Validator.Required);
            else if (asOf > DateOnly.FromDateTime(time.GetLocalNow().DateTime)) v.Fail("asOf", "balance.future");
            var note = v.OptionalText("note", body.Note, 500, multiline: true);
            if (v.Error is { } error) return error.ToHttp();
            return (await loans.AddFigureAsync(ctx.Person().UserId, id, new(body.AsOf!.Value, money!.Amount), note, ctx.RequestAborted)).ToHttp(l => Results.Ok(l));
        });

        app.MapGet("/api/loans/{id:guid}/schedule", async (Guid id, HttpContext ctx, LoanStore loans) =>
        {
            if (await loans.ScheduleAsync(ctx.Person().UserId, id, ctx.RequestAborted) is not { } answer) return Error.NotFound().ToHttp();
            return answer.ToHttp(s => Results.Ok(new ScheduleAnswer([.. s.Rows.Select(r => new ScheduleRowDto(r.Number, r.Day, MoneyJson.Text(r.Payment), MoneyJson.Text(r.Interest), MoneyJson.Text(r.Principal), MoneyJson.Text(r.Remaining)))], s.PayoffOn, MoneyJson.Text(s.TotalInterest),
                [.. s.Rows.GroupBy(r => r.Day.Year).Select(g => new ScheduleYear(g.Key, MoneyJson.Text(g.Sum(r => r.Interest)), MoneyJson.Text(g.Sum(r => r.Principal))))])));
        });

        app.MapPost("/api/loans/{id:guid}/contract", async (Guid id, HttpContext ctx, LoanService service) =>
            (await service.MakeContractAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp(l => Results.Ok(l)));
    }

    private static LoanFields? Fields(Validator v, LoanRequest b)
    {
        var name = v.Text("name", b.Name, 100);
        var kind = v.OneOf("kind", b.Kind ?? "installment", LoanStore.Kinds);
        var currency = MoneyJson.Currency(v, b.Currency);
        var planParts = new[] { b.InterestRate is not null, b.Payment is not null, b.Cycle is not null, b.FirstPaymentOn is not null };
        if (planParts.Any(x => x) && !planParts.All(x => x)) v.Fail("payment", "loan.plan_incomplete");
        if (b.InterestRate is < 0 or > 100) v.Fail("interestRate", Validator.OutOfRange);
        decimal? payment = null;
        if (b.Payment is not null)
        {
            payment = MoneyJson.Read(v, b.Payment, b.Currency)?.Amount;
            if (b.Payment <= 0) v.Fail("payment", Validator.OutOfRange);
        }
        var cycle = b.Cycle is null ? null : v.OneOf("cycle", b.Cycle, LoanStore.Cycles);
        var interval = v.Int("interval", b.Interval ?? 1, 1, 52);
        var fees = MoneyJson.Read(v, b.Fees ?? 0m, b.Currency)?.Amount ?? 0m;
        if (b.Fees is < 0) v.Fail("fees", Validator.OutOfRange);
        var note = v.OptionalText("note", b.Note, 2000, multiline: true);
        return v.Ok ? new LoanFields(name, kind, currency, b.AccountId, b.ContractId, b.InNetWorth ?? true, b.InterestRate, payment, cycle, interval, b.FirstPaymentOn, b.EndsOn, fees, b.IsActive ?? true, note) : null;
    }
}
