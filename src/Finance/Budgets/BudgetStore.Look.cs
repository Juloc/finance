using Base.Core;
using Base.Data;
using Finance.Bookings;
using Finance.Logic;

namespace Finance.Budgets;

/// <summary>The sign a budget wears: the symbol and colour of the first category of its scope; a budget over no category has none.</summary>
public sealed record BudgetSign(string? Icon, int? Cat);

/// <summary>One period of a budget for its columns: what was spent and whether the budget ran then (its own start and end), so its limit counts for that period.</summary>
public sealed record BudgetMonth(DateOnly Start, decimal Spent, bool Ran);

/// <summary>What Budgets draws beside the figures: per budget its sign and its last periods (the current one last), and the signs of the categories.</summary>
public sealed record BudgetsLook(IReadOnlyDictionary<Guid, BudgetSign> Signs, IReadOnlyDictionary<Guid, IReadOnlyList<BudgetMonth>> Months, IReadOnlyDictionary<Guid, BudgetSign> Categories)
{
    /// <summary>The faces of the person's accounts, for the signs of a budget's accounts.</summary>
    public IReadOnlyDictionary<Guid, Finance.Accounts.AccountFace> Faces { get; init; } = Finance.Accounts.AccountFaces.None;
}

/// <summary>A booking a budget counts and the part of it that counts, in the budget's currency (negative: spent).</summary>
public sealed record CountedBooking(BookingDto Booking, decimal Amount);

/// <summary>
/// The current period of one budget as its page draws it: its sign, its last periods, the spending added up day by day (up to today), and the newest bookings it counts
/// (at most <see cref="BudgetStore.MostBookings"/> of <see cref="Count"/>).
/// </summary>
public sealed record BudgetPeriodLook(BudgetSign Sign, IReadOnlyList<BudgetMonth> Months, IReadOnlyList<(DateOnly Day, decimal Spent)> Days, IReadOnlyList<CountedBooking> Bookings, int Count)
{
    public IReadOnlyDictionary<Guid, Finance.Accounts.AccountFace> Faces { get; init; } = Finance.Accounts.AccountFaces.None;
}

public sealed partial class BudgetStore
{
    /// <summary>The closed periods before the current one a tool's answer carries, and those the columns of the pages show.</summary>
    internal const int ApiHistory = 5, PageHistory = 6;

    public const int MostBookings = 200;

    internal static SqlBatch.Rows<(Guid Id, BudgetSign Sign)> AddSigns(SqlBatch batch, Guid userId) => batch.Add(
        "select c.id, coalesce(c.icon, p.icon), coalesce(c.color, p.color) from categories c left join categories p on p.user_id = c.user_id and p.id = c.parent_id where c.user_id = $1",
        r => (Id: r.GetGuid(0), Sign: new BudgetSign(r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetInt16(2))), userId);

    internal static BudgetSign SignOf(BudgetScope scope, IReadOnlyDictionary<Guid, BudgetSign> categories) =>
        scope.Categories.Select(c => categories.GetValueOrDefault(c.Id)).FirstOrDefault(s => s is not null) ?? new BudgetSign(null, null);

    private static List<BudgetMonth> MonthsOf(Raw raw, Frame frame, Ledger ledger, ScopeSet scope)
    {
        var f = raw.Fields;
        return [.. FiguresOf(raw, frame, scope, ledger, false).History.Select(h => new BudgetMonth(h.Period.Start, h.Spent,
            (f.StartsOn is not { } s || s <= h.Period.End) && (f.EndsOn is not { } e || e >= h.Period.Start)))];
    }

    private static BudgetsLook LookOf(Snapshot snapshot, IReadOnlyList<(Guid Id, BudgetSign Sign)> signs)
    {
        var categories = signs.ToDictionary(s => s.Id, s => s.Sign);
        return new(snapshot.Items.ToDictionary(i => i.Raw.Id, i => SignOf(i.Raw.Fields.Scope, categories)),
            snapshot.Items.ToDictionary(i => i.Raw.Id, i => (IReadOnlyList<BudgetMonth>)MonthsOf(i.Raw, i.Frame, snapshot.Ledger, i.Scope)), categories);
    }

    /// <summary>One more trip than the figures: the rows of the bookings that count.</summary>
    private static async Task<BudgetPeriodLook> PeriodLookAsync(SqlScope sql, Guid userId, Raw raw, Frame frame, ScopeSet scope, Ledger ledger, DateOnly day, IReadOnlyList<(Guid Id, BudgetSign Sign)> signs, CancellationToken ct)
    {
        var (f, current) = (raw.Fields, frame.Current);
        var from = f.StartsOn is { } s && s > current.Start ? s : current.Start;
        var to = f.EndsOn is { } e && e < current.End ? e : current.End;
        var digits = Money.Digits(f.Currency);
        var sums = ledger.DaySums(scope, f.Currency, frame.First, current.End, false);
        var days = new List<(DateOnly, decimal)>();
        for (var d = from; d <= to && d <= day; d = d.AddDays(1)) days.Add((d, Math.Round(Math.Max(0m, -sums.Sum(from, d)), digits, MidpointRounding.AwayFromZero)));
        var counted = ledger.Amounts(scope, f.Currency, from, to);
        var bookings = counted.Count == 0 ? new Page<BookingDto>([], null)
            : await BookingsRead.ByIdsAsync(sql, userId, [.. counted.Keys], PageRequest.From(MostBookings, null), ct);
        var categories = signs.ToDictionary(x => x.Id, x => x.Sign);
        return new(SignOf(f.Scope, categories), MonthsOf(raw, frame, ledger, scope), days,
            [.. bookings.Items.Select(b => new CountedBooking(b, Math.Round(counted[b.Id], digits, MidpointRounding.AwayFromZero)))], counted.Count);
    }
}
