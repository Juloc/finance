using Base.Core;
using Base.Service;
using Finance.Bookings;
using Finance.Overview;

namespace Finance.Services;

/// <summary>
/// The overview of a set of bookings: the months, the flows and a page of the rows, from the one condition of Buchungen (or from one booking: its contract's bookings, else the same provider's). Two trips at most (the first only
/// when a booking names the set, to find who is "the same"). Only the person's own rows: a person with a share reaches the owner's bookings through the shared views, never through this.
/// </summary>
[NoTool("feeds the page; read_bookings and the analysis tools give the rows and the sums")]
public sealed class ReadOverview(Finance.Budgets.BudgetStore budgets) : Service<OverviewQuery, OverviewView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override Error? Validate(OverviewQuery input) => input.Filter.Check();

    protected override async ValueTask<Result<OverviewView>> Run(Call<OverviewQuery> c) => await OverviewRead.LoadAsync(c.Sql, budgets, c.UserId, c.In, c.Ct);
}
