using Base.Core;
using Base.Service;
using Finance.Logic;
using Finance.Wealth;

namespace Finance.Services;

// The assets (M6a): what is owned and is no account. Reads are Op.Execute over AssetService (the equity needs the loans, which are read on their own connection until Start moves); writes are Op.Write over AssetStore in the call's
// transaction. A valuation names the day it is true for: the person types it, nothing stamps today on it.

public sealed record AssetChange(Guid Id, AssetRequest Fields);
public sealed record ValuationChange(Guid Id, ValuationRequest Fields);
public sealed record ValuationRef(Guid Id, Guid ValuationId);
public sealed record DebtsChange(Guid Id, DebtRequest[]? Debts);

/// <summary>The person's assets (a flat, a car, valuables) with the value that counts now (the newest valuation times the share), a mark when it is older than 12 months, and the equity where loans stand against it. At most 500, never paged.</summary>
// stopgap (move to base 1.0): the loans of the equity are read on their own connection; M7 (Start) makes this an Op.Read
[Tool]
public sealed class ReadAssets(AssetService assets) : StoreRead<None, List<AssetRow>>
{
    protected override async ValueTask<Result<List<AssetRow>>> Run(Call<None> c) => await assets.ListAsync(c.UserId, c.Ct);
}

/// <summary>One asset with its whole valuation history and the loans against it. Another person's asset is "not found".</summary>
// stopgap (move to base 1.0): see ReadAssets
[Tool]
public sealed class ReadAsset(AssetService assets) : StoreRead<ById, AssetRow>
{
    protected override async ValueTask<Result<AssetRow>> Run(Call<ById> c) => await assets.GetAsync(c.UserId, c.In.Id, c.Ct) is { } row ? row : Error.NotFound();
}

/// <summary>Writes down an asset, with its first value when an amount and the day it is true for come with it.</summary>
[Tool]
public sealed class CreateAsset(AssetStore assets, TimeProvider time) : Service<AssetRequest, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(AssetRequest input)
    {
        AssetInput.Create(input, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        return error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<AssetRequest> c)
    {
        var (fields, first) = AssetInput.Create(c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _);
        return await assets.CreateAsync(new TxDb(c.Tx), c.UserId, fields!, first, c.Ct);
    }
}

[Tool]
public sealed class UpdateAsset(AssetStore assets) : Service<AssetChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(AssetChange input)
    {
        AssetInput.Update(input.Fields, out var error);
        return error;
    }

    protected override async ValueTask<Result<None>> Run(Call<AssetChange> c)
    {
        var fields = AssetInput.Update(c.In.Fields, out _)!;
        // a change that does not say whether the thing counts keeps what was decided (the form has no switch)
        if (c.In.Fields.InNetWorth is null) fields = fields with { InNetWorth = (await c.Tx.QueryAsync("select in_net_worth from assets where user_id = $1 and id = $2", r => r.GetBoolean(0), c.Ct, c.UserId, c.In.Id)).FirstOrDefault() };
        var done = await assets.UpdateAsync(new TxDb(c.Tx), c.UserId, c.In.Id, fields, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

[Tool]
public sealed class DeleteAsset(AssetStore assets) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await assets.DeleteAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>A new value of an asset on a day the person names. The amount is in the asset's own currency (a value has none), so the asset is read first: another person's asset is "not found" before any field is judged.</summary>
[Tool]
public sealed class AddAssetValuation(AssetStore assets, TimeProvider time) : Service<ValuationChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ValuationChange> c)
    {
        var currency = (await c.Tx.QueryAsync("select currency from assets where user_id = $1 and id = $2", r => r.GetString(0), c.Ct, c.UserId, c.In.Id)).FirstOrDefault();
        if (currency is null) return Error.NotFound();
        if (AssetInput.Value(c.In.Fields, currency, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error) is not { } valuation) return error!;
        var done = await assets.AddValuationAsync(new TxDb(c.Tx), c.UserId, c.In.Id, valuation, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

[Tool]
public sealed class DeleteAssetValuation(AssetStore assets) : Service<ValuationRef, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ValuationRef> c)
    {
        var done = await assets.DeleteValuationAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.In.ValuationId, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>The loans this asset is the security of (each with the share of the debt it carries). A loan that is not the person's is "not found".</summary>
[Tool]
public sealed class SetAssetDebts(AssetStore assets) : Service<DebtsChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(DebtsChange input)
    {
        AssetInput.Debts(input.Debts, out var error);
        return error;
    }

    protected override async ValueTask<Result<None>> Run(Call<DebtsChange> c)
    {
        var done = await assets.SetDebtsAsync(new TxDb(c.Tx), c.UserId, c.In.Id, AssetInput.Debts(c.In.Debts, out _)!, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}
