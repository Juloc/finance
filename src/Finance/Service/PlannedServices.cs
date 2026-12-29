using Base.Core;
using Base.Service;
using Finance.Hints;
using Finance.Logic;
using Finance.Planned;

namespace Finance.Services;

// Geplante Zahlungen (ARCHITECTURE 14.13): one single payment a person knows of before it is on a statement. Every statement names the person (DATA-03); a guest of a shared account sees none.

/// <summary>A planned payment as a page or a tool reads it. <see cref="CountsOn"/> is the day it counts on (none: it does not count any more), <see cref="Status"/>: open, late, missing, met or dropped.</summary>
public sealed record PlannedView(Guid Id, string Direction, string Name, string Amount, string Currency, bool About, DateOnly? Day, DateOnly? Month, Guid? AccountId, Guid? CategoryId, Guid? ContractId, string Note, string Status,
    DateOnly? CountsOn, Guid? BookingId)
{
    public static PlannedView Of(PlannedPayment p, DateOnly today)
    {
        var f = p.Fields;
        var missing = PlannedRules.Missing(f, today);
        var status = !p.Open ? p.State : missing ? "missing" : PlannedRules.Late(f, today) ? "late" : "open";
        return new(p.Id, f.Direction, f.Name, MoneyJson.Text(f.Amount), f.Currency, f.About, f.Day, f.Month, f.AccountId, f.CategoryId, f.ContractId, f.Note, status, !p.Open || missing ? null : status == "late" ? today : PlannedRules.DueOn(f, today), p.BookingId);
    }
}

/// <summary>A booking beside a planned payment: the one that met it, or the one the app asks about.</summary>
public sealed record PlannedBooking(Guid Id, DateOnly? Day, string Amount, string Currency, string Counterparty, string Account)
{
    [System.Text.Json.Serialization.JsonIgnore] public Finance.Accounts.AccountFace? Face { get; init; }
}

/// <summary>One planned payment for its page: the names of what it points at, the booking that met it and the one the app asks about.</summary>
public sealed record PlannedPageView(PlannedView Payment, string? Account, string? Category, string? Contract, PlannedBooking? Booking, bool ByHand, PlannedBooking? Asked)
{
    [System.Text.Json.Serialization.JsonIgnore] public Finance.Accounts.AccountFace? Face { get; init; }
}

public sealed record PlannedQuery(Guid? ContractId = null, bool? Open = null);
public sealed record PlannedList(IReadOnlyList<PlannedView> Items);
public sealed record PlannedAnswer(Guid Id, Guid? BookingId, bool? Yes);
public sealed record PlannedState(Guid Id, bool? Dropped);

[Tool]
public sealed class ReadPlannedPayments(TimeProvider time) : Service<PlannedQuery, PlannedList>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<PlannedList>> Run(Call<PlannedQuery> c)
    {
        var batch = c.Sql.Batch();
        var rows = PlannedStore.AddList(batch, c.UserId, c.In.ContractId, c.In.Open ?? true);
        await batch.RunAsync(c.Ct);
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        return new PlannedList([.. rows.Items.Select(p => PlannedView.Of(p, today))]);
    }
}

/// <summary>One planned payment. Another person's is "not found".</summary>
[NoTool("read_planned_payments answers with the same payments; this one feeds the page")]
public sealed class ReadPlannedPayment(TimeProvider time) : Service<ById, PlannedPageView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<PlannedPageView>> Run(Call<ById> c)
    {
        var batch = c.Sql.Batch();
        var one = PlannedStore.AddOne(batch, c.UserId, c.In.Id);
        var open = PlannedStore.AddOpen(batch, c.UserId);
        var bookings = PlannedStore.AddCandidates(batch, c.UserId);
        var refused = HintStore.AddAnswers(batch, c.UserId, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        var names = batch.Add(
            """
            select (select name from accounts x where x.user_id = $1 and x.id = p.account_id), (select name from categories x where x.user_id = $1 and x.id = p.category_id), (select name from contracts x where x.user_id = $1 and x.id = p.contract_id)
            from planned_payments p where p.user_id = $1 and p.id = $2
            """, r => (Account: r.IsDBNull(0) ? null : r.GetString(0), Category: r.IsDBNull(1) ? null : r.GetString(1), Contract: r.IsDBNull(2) ? null : r.GetString(2)), c.UserId, c.In.Id);
        var faces = Finance.Accounts.AccountFaces.Add(batch, c.UserId);
        var met = batch.Add(
            """
            select b.id, b.day, b.amount, b.currency, b.counterparty, a.name, a.id from planned_payments p join bookings b on b.user_id = p.user_id and b.id = p.booking_id join accounts a on a.user_id = b.user_id and a.id = b.account_id
            where p.user_id = $1 and p.id = $2
            """, r => (Booking: new PlannedBooking(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), MoneyJson.Text(r.GetDecimal(2)), r.GetString(3), r.GetString(4), r.GetString(5)), Account: r.GetGuid(6)), c.UserId, c.In.Id);
        var accounts = batch.Add("select id, name from accounts where user_id = $1", r => (Id: r.GetGuid(0), Name: r.GetString(1)), c.UserId);
        await batch.RunAsync(c.Ct);
        if (one.Items.Count == 0) return Error.NotFound();
        var p = one.Items[0];
        var asked = PlannedRules.Find(open.Items, bookings.Items, refused.Keys()).FirstOrDefault(f => f.Payment.Id == p.Id)?.Booking;
        var known = faces.Faces;
        var done = met.Items.Count == 0 ? null : met.Items[0].Booking with { Face = known.GetValueOrDefault(met.Items[0].Account) };
        return new PlannedPageView(PlannedView.Of(p, DateOnly.FromDateTime(time.GetLocalNow().DateTime)), names.Items[0].Account, names.Items[0].Category, names.Items[0].Contract, done, p.MetByHand,
            asked is null ? null : new PlannedBooking(asked.Id, asked.Day, MoneyJson.Text(asked.Amount), asked.Currency, asked.Counterparty, accounts.Items.First(a => a.Id == asked.AccountId).Name) { Face = known.GetValueOrDefault(asked.AccountId) })
        { Face = p.Fields.AccountId is { } own ? known.GetValueOrDefault(own) : null };
    }
}

/// <summary>Plans one single payment. It moves no money: the app only counts it in what is coming.</summary>
[Tool]
public sealed class PlanPayment(TimeProvider time) : Service<PlannedRequest, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(PlannedRequest input)
    {
        PlannedInput.Fields(input, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        return error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<PlannedRequest> c) =>
        await PlannedStore.CreateAsync(new TxDb(c.Tx), time, c.UserId, PlannedInput.Fields(c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _)!, c.Ct);
}

/// <summary>Changes a planned payment: every field is replaced by what is sent.</summary>
[Tool]
public sealed class UpdatePlannedPayment(TimeProvider time) : Service<PlannedUpdate, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(PlannedUpdate input)
    {
        PlannedInput.Fields(input.Request, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        return error;
    }

    protected override async ValueTask<Result<None>> Run(Call<PlannedUpdate> c)
    {
        var done = await PlannedStore.UpdateAsync(new TxDb(c.Tx), time, c.UserId, c.In.Id, PlannedInput.Fields(c.In.Request, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _)!, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>"Kommt nicht mehr" (<c>dropped</c> true) and "Kommt doch" (false).</summary>
[Tool]
public sealed class DropPlannedPayment(TimeProvider time) : Service<PlannedState, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<PlannedState> c)
    {
        var done = await PlannedStore.DropAsync(new TxDb(c.Tx), time, c.UserId, c.In.Id, c.In.Dropped ?? true, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>The answer to "is this the planned payment?"; without an answer a "no" is taken back and the question comes again.</summary>
[Tool]
public sealed class AnswerPlannedPayment(TimeProvider time) : Service<PlannedAnswer, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(PlannedAnswer input)
    {
        var v = new Validator();
        if (input.BookingId is null) v.Fail("bookingId", Validator.Required);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<PlannedAnswer> c)
    {
        var db = new TxDb(c.Tx);
        var done = c.In.Yes is { } yes ? await PlannedStore.AnswerAsync(db, time, c.UserId, c.In.Id, c.In.BookingId!.Value, yes, c.Ct) : await PlannedStore.AskAgainAsync(db, c.UserId, c.In.Id, c.In.BookingId!.Value, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>Takes the link between a planned payment and its booking back; the booking stays as it is.</summary>
[Tool]
public sealed class UnlinkPlannedPayment(TimeProvider time) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await PlannedStore.UnlinkAsync(new TxDb(c.Tx), time, c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

[Tool]
public sealed class DeletePlannedPayment : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await PlannedStore.DeleteAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}
