using Base.Core;
using Base.Service;
using Finance.Logic;
using Finance.Wealth;

namespace Finance.Services;

// The contracts of a property and what its page reads of them (ARCHITECTURE 15.13). The asset itself is read by ReadAsset; another person's asset has nothing here and is "not found" there.

public sealed record ContractsChange(Guid Id, Guid[]? Contracts);

/// <summary>The linked contracts with their counted bookings of the last 12 full months, and the loans against the property with theirs.</summary>
public sealed class ReadHouse(TimeProvider time) : Service<ById, HouseData>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<HouseData>> Run(Call<ById> c)
    {
        var (from, to) = HouseMath.Window(DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        return await HouseStore.ReadAsync(c.Sql, c.UserId, c.In.Id, from, to, c.Ct);
    }
}

/// <summary>The contracts that can be linked to a property, each with whether it is.</summary>
public sealed class ReadHouseChoices : Service<ById, List<HouseChoice>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<List<HouseChoice>>> Run(Call<ById> c) => await HouseStore.ChoicesAsync(c.Sql, c.UserId, c.In.Id, c.Ct);
}

/// <summary>Replaces the contracts of a property (its costs and income are read from their bookings).</summary>
public sealed class SetAssetContracts(TimeProvider time) : Service<ContractsChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(ContractsChange input) =>
        (input.Contracts?.Length ?? 0) > HouseStore.MaxContracts ? Error.Invalid("asset.too_many_contracts", "There are too many contracts.") : null;

    protected override async ValueTask<Result<None>> Run(Call<ContractsChange> c)
    {
        var done = await HouseStore.SetAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.In.Contracts ?? [], time.GetUtcNow(), c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}
