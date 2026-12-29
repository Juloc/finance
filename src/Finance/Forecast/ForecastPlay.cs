using System.Globalization;
using Finance.Bookings;
using Finance.Expected;
using Finance.Rates;
using Finance.Transfers;

namespace Finance.Forecast;

/// <summary>One line of a kind: a contract, a budget, a goal, a noted booking, a habit or a one-off payment. <see cref="Figure"/> is what it counts with (without a sign, in its own currency), <see cref="Was"/> what it is without the change.</summary>
public sealed record PlayItem(string Id, string Name, bool On, decimal Figure, decimal Was, string Currency, bool Income, DateOnly Day, string? Cycle = null, int Interval = 1, bool Late = false, decimal? Left = null, decimal? Usual = null, DateOnly? Until = null, decimal? PerMonth = null)
{
    /// <summary>A payment the person planned and that is stored (14.13), not one played through in the address.</summary>
    public bool Planned { get; init; }

    /// <summary>The debits of a card (14.15): the id is its account's.</summary>
    public bool Card { get; init; }

    /// <summary>A budget of which the accounts looked at take only a part: how many percent of it.</summary>
    public int? Share { get; init; }

    public bool Changed => Figure != Was;
}

/// <summary>
/// One kind of money that is counted in: its lines and what they add up to from today to the end of the span (<see cref="Whole"/> in whole units, so that all kinds add up to the figure that is shown at the end). <see cref="Monthly"/> is what
/// the lines that are on come to in a month, in the report currency (null for a kind that has no rhythm), and <see cref="Day"/> the day of the month when all of them are a monthly salary on the same day.
/// </summary>
public sealed record PlayGroup(string Kind, bool On, decimal Sum, long Whole, IReadOnlyList<PlayItem> Items, decimal? Monthly = null, int? Day = null);

/// <summary>
/// "Eingerechnet": what the forecast is made of, kind by kind, and what a person plays through (a kind or a line left out, another figure, a one-off payment). Pure: the moves come in, the moves that count and the sums go out. Nothing here is
/// saved. A contract that is left out or costs another amount moves the figure at the end by exactly that amount: a budget that covers it does not take up the difference.
/// </summary>
public static class ForecastPlay
{
    public const string Noted = "noted", Salary = "salary", Contracts = "contracts", Budgets = "budgets", Rest = "rest", Saving = "saving", Transfers = "transfers", Once = "once";
    public const string Spend = "spend", Income = "income";
    public const string GoalSource = "goal", ExtraSource = "extra";
    /// <summary>The kinds in the order the page shows them.</summary>
    public static readonly string[] Kinds = [Noted, Salary, Contracts, Budgets, Rest, Saving, Transfers, Once];

    /// <summary>Whether a text of the address can name something that is counted: a kind, a habit, or an id.</summary>
    public static bool IsId(string text) => Guid.TryParseExact(text, "D", out _) || Kinds.Contains(text) || text is Spend or Income;

    /// <summary>An amount as the address writes it (<c>MoneyJson.Text</c>), or null; larger than any sum of money is none.</summary>
    public static decimal? Figure(string text) => ImportNumber.TryParse(text, ImportNumber.ThreeDigitTail.Decimal, out var v) && Math.Abs(v) <= Money.Limit ? v : null;

    public static string Kind(Move m) => m.Source switch
    {
        ExpectedGenerator.PendingSource or ExpectedGenerator.CardSource => Noted,
        ExpectedGenerator.ContractSource => m.Amount > 0 ? Salary : Contracts,
        ExpectedGenerator.BudgetSource => Budgets,
        ForecastSeries.BehaviourSource => Rest,
        GoalSource => Saving,
        TransferOutlook.Source => Transfers,
        _ => Once,
    };

    public static string Id(Move m) => m.Source == ForecastSeries.BehaviourSource ? m.Amount > 0 ? Income : Spend : m.RefId.ToString("D");

    /// <summary>The id of the n-th one-off payment (it has none of its own: it lives in the address).</summary>
    public static Guid OnceId(int n) => new(n + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    public static IEnumerable<Move> Extras(ForecastAddress a, DateOnly today, DateOnly cap, string currency) =>
        (a.Extra ?? []).Select((x, n) => (x, n)).Where(p => p.x.Day >= today && p.x.Day <= cap)
            .Select(p => new Move(ExtraSource, OnceId(p.n), p.x.Day, p.x.Name, Figure(p.x.Amount) ?? 0, currency, false, true, true));

    /// <summary>What is put aside each month for a goal that has a day: on the first of each month, from the next one to the month it falls due.</summary>
    public static IEnumerable<Move> Goal(Guid id, string name, decimal perMonth, string currency, DateOnly due, DateOnly today, DateOnly to)
    {
        for (var day = new DateOnly(today.Year, today.Month, 1).AddMonths(1); day <= to && day <= due; day = day.AddMonths(1))
            yield return new(GoalSource, id, day, name, -perMonth, currency, false, true, false);
    }

    /// <summary>Whether a move counts in what is played through.</summary>
    public static bool Counts(ForecastAddress a, Move m)
    {
        var kind = Kind(m);
        if (kind == Saving ? !a.Saving : a.IsOff(kind)) return false;
        if (m.Source == ExtraSource) return a.Extra is not { } extra || Enumerable.Range(0, extra.Count).All(n => OnceId(n) != m.RefId || !extra[n].Off);
        return !a.IsOff(Id(m));
    }

    /// <summary>The move with the figure of the address (<paramref name="factor"/>: how often the figure stands in the move, the months of a habit). A budget is not here: its rows are worked out anew.</summary>
    public static Move With(ForecastAddress a, Move m, decimal factor = 1) =>
        m.Source is ExpectedGenerator.ContractSource or ForecastSeries.BehaviourSource or GoalSource && Amount(a, Id(m)) is { } figure ? m with { Amount = Math.Sign(m.Amount) * figure * factor } : m;

    public static decimal? Amount(ForecastAddress a, string id) => a.Amounts?.Where(x => x.Key == id).Select(x => Figure(x.Value)).FirstOrDefault();

    /// <summary>What a move adds from today to <paramref name="to"/>, in the report currency; 0 when it is not in the plan or has no rate.</summary>
    public static decimal InSpan(Move m, DateOnly today, DateOnly to, RateBook book, string currency)
    {
        if (!m.InPlan || m.Day < today || book.Convert(m.Amount, m.Currency, currency, today).Value is not { } v) return 0;
        if (m.SpreadFrom is not { } from) return m.Day <= to ? v.Amount : 0;
        var first = from < today ? today : from;
        var days = (m.Day < to ? m.Day : to).DayNumber - first.DayNumber + 1;
        return days <= 0 ? 0 : v.Amount / (m.Day.DayNumber - first.DayNumber + 1) * days;
    }

    /// <summary>
    /// The groups of the page. <paramref name="items"/> are the lines there can be (what does not touch the span is left out: its switch would do nothing), <paramref name="moves"/> all moves with the figures of the address, counted or not;
    /// <paramref name="start"/> and <paramref name="end"/> are the figures the page shows, which the whole sums lead from and to.
    /// </summary>
    public static IReadOnlyList<PlayGroup> Groups(ForecastAddress a, IReadOnlyList<PlayItem> items, IReadOnlyList<Move> moves, DateOnly today, DateOnly to, RateBook book, string currency, decimal start, decimal end)
    {
        var touched = moves.Where(m => m.Day >= today && (m.SpreadFrom ?? m.Day) <= to).Select(m => (Kind(m), Id(m))).ToHashSet();
        var kindOf = moves.GroupBy(Id).ToDictionary(g => g.Key, g => Kind(g.First()));
        var sums = Kinds.Select(k => moves.Where(m => Kind(m) == k && Counts(a, m)).Sum(m => InSpan(m, today, to, book, currency))).ToArray();
        static long Whole(decimal v) => (long)decimal.Round(v, 0, MidpointRounding.AwayFromZero);
        var whole = ForecastMath.WholeParts(sums, Whole(end) - Whole(start));
        PlayGroup Group(string k, int i)
        {
            PlayItem[] mine = [.. items.Where(x => kindOf.GetValueOrDefault(x.Id) == k && touched.Contains((k, x.Id)))];
            PlayItem[] on = [.. mine.Where(x => x.On && x.PerMonth is not null)];
            decimal? monthly = on.Length == 0 ? null : Math.Abs(on.Sum(x => (x.Income ? 1 : -1) * (book.Convert(x.PerMonth!.Value, x.Currency, currency, today).Value?.Amount ?? 0)));
            int? day = k == Salary && on.Length > 0 && on.All(x => x.Cycle == "monthly" && x.Interval == 1 && x.Day.Day == on[0].Day.Day) ? on[0].Day.Day : null;
            return new(k, k == Saving ? a.Saving : !a.IsOff(k), sums[i], whole[i], mine, monthly, day);
        }
        return [.. Kinds.Select(Group).Where(g => g.Items.Count > 0 || g.Kind == Once)];
    }

    /// <summary>The address after the switches of the page were sent: <paramref name="shown"/> are the ids that had a switch, <paramref name="on"/> those that are on. What had no switch keeps what the address says of it.</summary>
    public static ForecastAddress Switched(ForecastAddress a, IReadOnlyCollection<string> shown, IReadOnlyCollection<string> on)
    {
        bool Left(string x) => x != Saving && IsId(x) && !on.Contains(x) && !(Guid.TryParseExact(x, "D", out var g) && IsOnce(g));
        var off = (a.Off ?? []).Where(x => !shown.Contains(x)).Concat(shown.Where(Left)).Distinct(StringComparer.Ordinal).ToList();
        var extra = a.Extra?.Select((x, n) => shown.Contains(OnceId(n).ToString("D")) ? x with { Off = !on.Contains(OnceId(n).ToString("D")) } : x).ToList();
        return a with { Off = off.Count > 0 ? off : null, Saving = shown.Contains(Saving) ? on.Contains(Saving) : a.Saving, Extra = extra };
    }

    private static bool IsOnce(Guid g) => g.ToString("D").EndsWith("-0000-0000-0000-000000000000", StringComparison.Ordinal);
}
