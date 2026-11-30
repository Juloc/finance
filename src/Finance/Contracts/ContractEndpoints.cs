using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Shares;

namespace Finance.Contracts;

public sealed record ContractRequest(string? Direction, string? Name, decimal? Amount, string? Currency, string? Cycle, int? Interval, DateOnly? AnchorOn, DateOnly? EndsOn, Guid? AccountId, Guid? CategoryId,
    bool? IsActive, bool? CountsAsFixedCost, DateOnly? MinTermEndsOn, int? NoticeValue, string? NoticeUnit, bool? AutoRenews, string? CancelState, DateOnly? CancelSentOn, DateOnly? CancelConfirmedOn,
    string? CustomerNumber, string? Contact, string? Note, string? MatchText = null);
public sealed record ProposalDto(string ProviderKey, string Name, string Direction, string Currency, string Cycle, int Interval, string Amount, decimal Confidence, bool Sure, int Payments, DateOnly FirstDay, DateOnly LastDay, DateOnly NextDay, Guid? CategoryId, Guid? AccountId);
public sealed record ProposalRequest(string? ProviderKey, string? Currency, string? Direction, string? Cycle, int? Interval, decimal? Amount = null);
public sealed record MergeRequest(Guid? SurvivorId, Guid[]? AbsorbedIds, bool? Preview);
public sealed record BookingContractRequest(Guid? ContractId, bool? None);

/// <summary>The contracts (ARCHITECTURE 14.6). The payments of a contract are the list of bookings with its <c>contractId</c> filter.</summary>
internal static class ContractEndpoints
{
    private const int MaxKey = 200;

    public static void MapContracts(this IEndpointRouteBuilder app)
    {
        // a person's contracts are a short list (at most 500) the page keeps whole, so it is not paged
        app.MapGet("/api/contracts", async (string? state, HttpContext ctx, ContractStore contracts, SharedPlanning shared) =>
        {
            var v = new Validator();
            if (state is not null) v.OneOf("state", state, ContractStore.States);
            // beside the person's own: the contracts of other people paid from accounts shared with them, full or partial (ARCHITECTURE 17.4)
            return v.Error is { } error ? error.ToHttp() : Results.Ok(new { items = await contracts.ListAsync(ctx.Person().UserId, state, ctx.RequestAborted), shared = await shared.ContractsAsync(ctx.Person().UserId, ctx.RequestAborted) });
        }).SharedAction(SharedAction.Read);

        app.MapGet("/api/contracts/summary", async (HttpContext ctx, ContractStore contracts) => Results.Ok(new { items = await contracts.SummaryAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapGet("/api/contracts/{id:guid}", async (Guid id, HttpContext ctx, ContractStore contracts) =>
            await contracts.GetAsync(ctx.Person().UserId, id, ctx.RequestAborted) is { } c ? Results.Ok(c) : Error.NotFound().ToHttp());

        app.MapPost("/api/contracts", async (ContractRequest body, HttpContext ctx, ContractStore contracts, TimeProvider time) =>
            Fields(body, Day(time), out var error) is not { } fields ? error!.ToHttp() : (await contracts.CreateAsync(ctx.Person().UserId, fields, ctx.RequestAborted)).ToHttp(c => Results.Ok(c)));

        app.MapPut("/api/contracts/{id:guid}", async (Guid id, ContractRequest body, HttpContext ctx, ContractStore contracts, TimeProvider time) =>
            Fields(body, Day(time), out var error) is not { } fields ? error!.ToHttp() : (await contracts.UpdateAsync(ctx.Person().UserId, id, fields, ctx.RequestAborted)).ToHttp(c => Results.Ok(c)));

        app.MapDelete("/api/contracts/{id:guid}", async (Guid id, HttpContext ctx, ContractStore contracts) =>
            await contracts.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp());

        app.MapGet("/api/contracts/proposals", async (HttpContext ctx, ContractStore contracts) =>
            Results.Ok(new { items = (await contracts.ProposalsAsync(ctx.Person().UserId, ctx.RequestAborted)).Select(p => new ProposalDto(p.ProviderKey, p.Name, p.Direction, p.Currency, p.Cycle, p.Interval, MoneyJson.Text(p.Amount), p.Confidence,
                p.Confidence >= ContractDetection.Sure, p.Payments, p.FirstDay, p.LastDay, p.NextDay, p.CategoryId, p.AccountId)) }));

        app.MapPost("/api/contracts/proposals/accept", async (ProposalRequest body, HttpContext ctx, ContractStore contracts) =>
            Proposal(body, true, out var error) is not { } p ? error!.ToHttp()
                : (await contracts.AcceptProposalAsync(ctx.Person().UserId, p.ProviderKey!, p.Currency!, p.Direction!, p.Cycle!, p.Interval!.Value, p.Amount!.Value, ctx.RequestAborted)).ToHttp(c => Results.Ok(c)));

        app.MapPost("/api/contracts/proposals/dismiss", async (ProposalRequest body, HttpContext ctx, ContractStore contracts) =>
        {
            if (Proposal(body, false, out var error) is not { } p) return error!.ToHttp();
            return (await contracts.DismissProposalAsync(ctx.Person().UserId, p.ProviderKey!, p.Currency!, ctx.RequestAborted)).ToHttp();
        });

        app.MapPost("/api/contracts/merge", async (MergeRequest body, HttpContext ctx, ContractStore contracts) =>
        {
            var v = new Validator();
            if (body.SurvivorId is null) v.Fail("survivorId", Validator.Required);
            if (body.AbsorbedIds is not { Length: > 0 and <= 20 }) v.Fail("absorbedIds", body.AbsorbedIds is null ? Validator.Required : Validator.OutOfRange);
            if (v.Error is { } error) return error.ToHttp();
            return (await contracts.MergeAsync(ctx.Person().UserId, body.SurvivorId!.Value, body.AbsorbedIds!, body.Preview ?? true, ctx.RequestAborted)).ToHttp(m => Results.Ok(m));
        });

        app.MapGet("/api/contracts/price-changes", async (HttpContext ctx, ContractStore contracts) => Results.Ok(new { items = await contracts.PriceChangesAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapPost("/api/contracts/price-changes/{id:guid}/confirm", async (Guid id, HttpContext ctx, ContractStore contracts) =>
            (await contracts.ResolvePriceChangeAsync(ctx.Person().UserId, id, true, ctx.RequestAborted)).ToHttp());

        app.MapPost("/api/contracts/price-changes/{id:guid}/ignore", async (Guid id, HttpContext ctx, ContractStore contracts) =>
            (await contracts.ResolvePriceChangeAsync(ctx.Person().UserId, id, false, ctx.RequestAborted)).ToHttp());

        // by hand: a contract (manual), "not a payment of any contract" (none), or back to what the app judges (neither)
        app.MapPut("/api/bookings/{id:guid}/contract", async (Guid id, BookingContractRequest body, HttpContext ctx, ContractStore contracts) =>
        {
            if (body.ContractId is not null && body.None == true) { var v = new Validator(); v.Fail("none", Validator.NotValid); return v.Error!.ToHttp(); }
            return (await contracts.SetBookingContractAsync(ctx.Person().UserId, id, body.ContractId, body.None ?? false, ctx.RequestAborted)).ToHttp();
        });
    }

    private static ProposalRequest? Proposal(ProposalRequest b, bool full, out Error? error)
    {
        var v = new Validator();
        if (string.IsNullOrWhiteSpace(b.ProviderKey)) v.Fail("providerKey", Validator.Required);
        else if (b.ProviderKey.Length > MaxKey) v.Fail("providerKey", Validator.TooLong);
        MoneyJson.Currency(v, b.Currency);
        if (full)
        {
            v.OneOf("direction", b.Direction, ContractStore.Directions);
            v.OneOf("cycle", b.Cycle, ContractCycle.Cycles);
            if (b.Interval is not > 0) v.Fail("interval", Validator.Required);
            if (b.Amount is not > 0) v.Fail("amount", Validator.Required);
        }
        error = v.Error;
        return v.Ok ? b : null;
    }

    private static DateOnly Day(TimeProvider time) => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    private static ContractFields? Fields(ContractRequest b, DateOnly today, out Error? error)
    {
        var v = new Validator();
        var direction = v.OneOf("direction", b.Direction ?? "expense", ContractStore.Directions);
        var name = v.Text("name", b.Name, 100);
        var money = MoneyJson.Read(v, b.Amount, b.Currency);
        if (b.Amount is <= 0) v.Fail("amount", "contract.amount");
        var cycle = v.OneOf("cycle", b.Cycle ?? "monthly", ContractCycle.Cycles);
        var interval = v.Int("interval", b.Interval ?? 1, 1, 52);
        if (b.AnchorOn is null) v.Fail("anchorOn", Validator.Required);
        PlanDates.Check(v, "anchorOn", b.AnchorOn, today);
        PlanDates.Check(v, "endsOn", b.EndsOn, today);
        var state = v.OneOf("cancelState", b.CancelState ?? "none", ContractStore.CancelStates);
        // a confirmed cancellation ends the contract: without the day it ends on, it would be expected for ever
        if (state == "confirmed" && b.EndsOn is null) v.Fail("endsOn", "contract.cancel_needs_end");
        if ((b.NoticeValue is null) != string.IsNullOrEmpty(b.NoticeUnit)) v.Fail(b.NoticeValue is null ? "noticeValue" : "noticeUnit", Validator.Required);
        if (b.NoticeValue is not null)
        {
            v.Int("noticeValue", b.NoticeValue, 0, 3650);
            v.OneOf("noticeUnit", b.NoticeUnit, ContractStore.NoticeUnits);
        }
        var customer = v.OptionalText("customerNumber", b.CustomerNumber, 100);
        var contact = v.OptionalText("contact", b.Contact, 300);
        var note = v.OptionalText("note", b.Note, 2000, multiline: true);
        var matchText = v.OptionalText("matchText", b.MatchText, 100);
        error = v.Error;
        return v.Ok
            ? new ContractFields(direction, name, money!.Amount, money.Currency, cycle, interval, b.AnchorOn!.Value, b.EndsOn, b.AccountId, b.CategoryId, b.IsActive ?? true, b.CountsAsFixedCost ?? true, b.MinTermEndsOn,
                b.NoticeValue, b.NoticeValue is null ? null : b.NoticeUnit, b.AutoRenews ?? false, state, b.CancelSentOn, b.CancelConfirmedOn, customer, contact, note, MatchText: matchText)
            : null;
    }
}
