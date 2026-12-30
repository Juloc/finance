using Base.Core;
using Base.Service;
using Finance.Forecast;

namespace Finance.Services;

public sealed record AccountReachView(AccountReach? Reach);

/// <summary>Whether one account of the person is enough until the next salary: the plan of the forecast for that account, and the lines the warning counts (<see cref="AccountAhead"/>).</summary>
[NoTool("feeds the line of an account's page; the warnings are in read_hints")]
public sealed class ReadAccountReach(ForecastService forecast, TimeProvider time) : Service<ById, AccountReachView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<AccountReachView>> Run(Call<ById> c)
    {
        var plan = await forecast.PlanAsync(c.Sql, c.UserId, new ForecastQuery(null, [c.In.Id], null, null, null, null), c.Ct);
        if (!plan.AccountsOwned) return Error.NotFound();
        return new AccountReachView(AccountAhead.Of(plan, plan.Expected, c.In.Id)?.Reach(DateOnly.FromDateTime(time.GetLocalNow().DateTime)));
    }
}
