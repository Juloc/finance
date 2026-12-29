using Finance.Bookings;

namespace Finance.Overview;

/// <summary>
/// What an overview asks for: the bookings of a set, named by the address of Buchungen (<see cref="Filter"/>, the same filters the list and the analysis use), or by one booking (<see cref="BookingId"/>: its contract's bookings, else those of
/// the same counterparty), or by one budget (<see cref="BudgetId"/>: the bookings it counts in its current period). <see cref="After"/> is the place in the list (a cursor), <see cref="All"/> asks the chart for the whole range instead of the last twelve months.
/// </summary>
public sealed record OverviewQuery(BookingsQuery Filter, Guid? BookingId = null, string? After = null, bool All = false, Guid? BudgetId = null);

/// <summary>The sum and the number of the booked rows of one month in one currency (the day of the month is the first).</summary>
public sealed record OverviewMonth(DateOnly Month, string Currency, decimal Sum, long Count);

/// <summary>One line of a flow: the name of an account, a category or a counterparty with what it holds of the set.</summary>
public sealed record FlowItem(string Name, decimal Sum, long Count)
{
    /// <summary>The account of a line of the accounts' flow, for its sign.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public Guid? Account { get; init; }
}

/// <summary>What an overview shows besides its list: the months, the flows, the names the filters carry, and what the set is called.</summary>
public sealed record OverviewView(
    IReadOnlyList<OverviewMonth> Months, IReadOnlyList<FlowItem> Counterparties, IReadOnlyList<FlowItem> Accounts, IReadOnlyList<FlowItem> Categories,
    IReadOnlyList<BookingDto> Rows, string? Older, BookingsNames? Named, string? ContractName, bool ByContract)
{
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyDictionary<Guid, Finance.Accounts.AccountFace> Faces { get; init; } = Finance.Accounts.AccountFaces.None;
}
