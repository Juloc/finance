using Base.Core;
using Base.Service;

namespace Finance.Services;

/// <summary>
/// A service whose work the stores below still commit themselves (they own their connections, and the background jobs share them): <see cref="Op.Execute"/>, so the framework opens no transaction and the trip budget
/// cannot count what the store does (PERF-01: the scope cannot see it). It tells the live listeners after a change, as a write service is told. The page's own reads are real reads (<see cref="Op.Read"/>) and are not this.
/// Stopgap of the move (docs/MOVE-1.0.md decision 3): the stores become Logic that takes the call's transaction, area by area, and these become <see cref="Op.Write"/> services.
/// </summary>
public abstract class StoreWrite<TIn, TOut> : Service<TIn, TOut>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected abstract ValueTask<Result<TOut>> Write(Call<TIn> c);

    protected sealed override async ValueTask<Result<TOut>> Run(Call<TIn> c)
    {
        var result = await Write(c);
        if (result.Ok) c.Wrote();
        return result;
    }
}

/// <summary>
/// A read the store makes on its own connection (see <see cref="StoreWrite{TIn, TOut}"/>). It is an <see cref="Op.Read"/> for the framework (AI-2): the tool gate frees only reads, a read-only token lists it and the client is told <c>readOnlyHint</c>.
/// The statements the store makes on its own connections are still counted for the page (<c>RequestDb</c> counts every pool), so nothing is hidden from the trip budget.
/// </summary>
public abstract class StoreRead<TIn, TOut> : Service<TIn, TOut>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);
}
