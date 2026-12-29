using Finance.Accounts;
using Finance.Expected;
using Finance.Forecast;
using Finance.Goals;
using Finance.Transfers;

namespace Finance.Free;

/// <summary>One thing that is taken off or still comes in until the end: a contract, a budget, a goal. <see cref="Amount"/> is signed, in the report currency; <see cref="Times"/>: how often it falls due until then.</summary>
public sealed record FreeLine(string Id, string Name, DateOnly Day, decimal Amount, bool On, bool Late, int Times);

/// <summary>The lines of one kind and what the counted ones come to.</summary>
public sealed record FreeGroup(string Kind, bool On, decimal Sum, IReadOnlyList<FreeLine> Lines);

/// <summary>An account the money can lie on, with its bank: what it holds (null: nothing is known) and whether it counts.</summary>
public sealed record FreeAccount(Guid Id, string Name, string Bank, decimal? Amount, bool On, string? Digits = null, string Kind = "current");

/// <summary>The day on which the least is left, and how much.</summary>
public sealed record FreeLow(DateOnly Day, decimal Amount);

/// <summary>One payment of the calculation on its day; what has no day of its own (a budget, a goal) stands on the last one. The steps add up to <see cref="FreeMoney.Free"/> from what is held less what is kept.</summary>
public sealed record FreeStep(DateOnly Day, string Kind, string Id, string Name, decimal Amount);

/// <summary>Money that is expected and does not count yet: the salary the figure reaches up to (<c>salary</c>), one that is due and has not come (<c>late</c>), or what comes after the end (<c>after</c>).</summary>
public sealed record FreeWait(string Id, string Name, DateOnly Day, decimal Amount, string Why);

/// <summary>A savings goal that wants something every month, with its steps.</summary>
public sealed record FreeGoal(Guid Id, string Name, string Currency, decimal PerMonth, IReadOnlyList<GoalStep> Steps);

/// <summary>
/// "Frei bis zum Gehalt" (ARCHITECTURE 16.12): what lies on the accounts that are there to be spent from, less all that is known to go off or to be put aside until the day before the next salary. Pure: it takes the plan of the forecast (14.4, 16.3), so a figure here is never a second
/// opinion about a contract or a budget. Every line is rounded to the cent and the lines add up to <see cref="Free"/> exactly.
/// </summary>
/// <param name="End">How the end was found: <c>salary</c>, <c>late</c> (the salary is due and has not come), <c>none</c> (no salary is known, so the month's end), <c>month</c> or <c>day</c>.</param>
/// <param name="Payday">The day the next salary is expected; null while a late one is waited for (the plan has it on today).</param>
/// <param name="Lowest">The day before the end on which less is left than at the end, when there is one.</param>
public sealed record FreeMoney(string Currency, DateOnly Today, DateOnly Until, string End, DateOnly? Payday, decimal Free, decimal Held, decimal Keep, IReadOnlyList<FreeGroup> Groups, IReadOnlyList<FreeAccount> Accounts,
    FreeLow? Lowest, IReadOnlyList<string> Missing)
{
    public const string Income = "income", Noted = "noted", Contracts = "contracts", Cards = "cards", Planned = "planned", Saving = "saving", Budgets = "budgets", Goals = "goals";
    /// <summary>The kinds in the order the calculation has them.</summary>
    public static readonly string[] Kinds = [Income, Noted, Contracts, Cards, Planned, Saving, Budgets, Goals];

    /// <summary>How far ahead a salary is looked for, and how long a late one is waited for.</summary>
    public const int SalaryDays = 62, LateDays = 3;

    /// <summary>The same calculation in the order it happens, only what counts.</summary>
    public IReadOnlyList<FreeStep> Course { get; init; } = [];

    /// <summary>What comes in next and is not in the figure, so nobody misses it: the next time of each contract, up to a month after the end.</summary>
    public IReadOnlyList<FreeWait> Waits { get; init; } = [];

    /// <summary>The days from today to the end, both counted.</summary>
    public int Days => Until.DayNumber - Today.DayNumber + 1;

    /// <summary>What can be spent a day, rounded down so that it lasts; 0 when nothing is free.</summary>
    public decimal PerDay => Free <= 0 ? 0 : decimal.Floor(Free / Days * 100) / 100;

    /// <summary>What still comes in until the end.</summary>
    public decimal In => Groups.Where(g => g.Sum > 0).Sum(g => g.Sum);

    /// <summary>The accounts whose money is there to be spent. A person without a current account who has said nothing has the purse, and without one what there is.</summary>
    private static List<Account> Counted(List<Account> liquid)
    {
        var free = liquid.Where(AccountCounting.InFree).ToList();
        if (free.Count > 0 || liquid.Any(a => a.InFree is not null)) return free;
        var purse = liquid.Where(a => a.Kind is "cash" or "wallet").ToList();
        return purse.Count > 0 ? purse : liquid;
    }

    private static string Kind(Move m) => m.Source switch
    {
        ExpectedGenerator.PendingSource => Noted,
        ExpectedGenerator.ContractSource => m.Amount > 0 ? Income : Contracts,
        ExpectedGenerator.CardSource => Cards,
        ExpectedGenerator.BudgetSource => Budgets,
        _ => m.Amount > 0 ? Income : Planned,
    };

    /// <summary>The figure from a plan over the liquid accounts that reaches at least <see cref="SalaryDays"/> ahead; null when no account that counts has a balance.</summary>
    internal static FreeMoney? Of(ForecastPlan plan, IReadOnlyList<FreeGoal> goals, IReadOnlyList<FreeTransfer> transfers, FreeChoice choice)
    {
        var (today, book, currency) = (plan.Today, plan.Book, plan.Currency);
        var liquid = plan.All.Where(ForecastService.Liquid).ToList();
        var counted = Counted(liquid).Select(a => a.Id).ToHashSet();

        var missing = new SortedSet<string>(StringComparer.Ordinal);
        decimal? Worth(decimal amount, string from)
        {
            var c = book.Convert(amount, from, currency, today);
            if (c.Value is { } v) return Cent(v.Amount);
            missing.Add(c.MissingCurrency!);
            return null;
        }
        var held = plan.Starts.GroupBy(s => s.AccountId).ToDictionary(g => g.Key, g => g.Select(s => counted.Contains(s.AccountId) ? Worth(s.Amount, s.Currency) : book.Convert(s.Amount, s.Currency, currency, today).Value is { } v ? Cent(v.Amount) : null)
            .Aggregate((decimal?)null, (sum, x) => x is null ? sum : (sum ?? 0) + x));
        if (!held.Any(h => counted.Contains(h.Key) && h.Value is not null)) return null;

        var moves = plan.Moves.Where(m => m.Source != TransferOutlook.Source && (m.AccountId is not { } a || counted.Contains(a))).ToList();
        var (until, end, payday, salary) = Reach(moves, choice, today, plan.To);
        List<FreeWait> waits = [.. moves.Where(m => m.Source == ExpectedGenerator.ContractSource && m.Amount > 0 && (m.RefId == salary || m.Day > until) && m.Day <= until.AddMonths(1))
            .GroupBy(m => m.RefId).Select(g => g.OrderByDescending(m => m.Late).ThenBy(m => m.Day).First()).Where(m => m.RefId == salary || !moves.Any(x => x.RefId == m.RefId && x.InPlan && x.Day >= today && x.Day <= until))
            .Select(m => (Move: m, Amount: Worth(m.Amount, m.Currency))).Where(m => m.Amount is not null)
            .Select(m => new FreeWait(m.Move.RefId.ToString("D"), m.Move.Label, m.Move.Day, m.Amount!.Value, m.Move.RefId != salary ? "after" : end == "late" ? "late" : "salary")).OrderBy(w => w.Day).ThenByDescending(w => w.Amount)];
        // a salary that is due counts only when it is there
        moves.RemoveAll(m => m.Source == ExpectedGenerator.ContractSource && m.RefId == salary);

        var lines = new Dictionary<string, List<FreeLine>>();
        var course = new List<FreeStep>();
        void Add(string kind, FreeLine line) { if (!lines.TryGetValue(kind, out var list)) lines[kind] = list = []; list.Add(line); }
        bool On(string kind, string id) => choice.Takes(kind) && choice.Takes(id);
        foreach (var g in moves.Where(m => m.InPlan && m.Day >= today && (m.SpreadFrom ?? m.Day) <= until).GroupBy(m => (Kind: Kind(m), m.RefId)))
        {
            var id = g.Key.RefId.ToString("D");
            foreach (var m in g) if (book.Convert(m.Amount, m.Currency, currency, today).Value is null) missing.Add(m.Currency);
            var amount = Cent(g.Sum(m => ForecastPlay.InSpan(m, today, until, book, currency)));
            if (amount == 0) continue;
            Add(g.Key.Kind, new(id, g.First().Label, g.Min(m => m.SpreadFrom is null ? m.Day : until), amount, On(g.Key.Kind, id), g.Any(m => m.Late), g.Count(m => m.SpreadFrom is null)));
            if (!On(g.Key.Kind, id)) continue;
            // each on its own day, rounded to the cent; the last takes what the rounding of the line leaves, so the steps come to the line
            var days = g.Where(m => m.SpreadFrom is null).OrderBy(m => m.Day).ToList();
            var open = amount;
            for (var i = 0; i < days.Count; i++)
            {
                var one = i == days.Count - 1 && days.Count == g.Count() ? open : Cent(book.Convert(days[i].Amount, days[i].Currency, currency, today).Value?.Amount ?? 0);
                open -= one;
                if (one != 0) course.Add(new(days[i].Day, g.Key.Kind, id, days[i].Label, one));
            }
            if (open != 0) course.Add(new(until, g.Key.Kind, id, g.First().Label, open));
        }
        // money that goes to an own account that does not count is put aside: it is not free any more
        var aside = new List<(DateOnly Day, decimal Amount)>();
        // a planned transfer takes the place of what would be guessed between the same two accounts (14.17)
        var coveredPairs = plan.Transfers.Covered();
        foreach (var g in transfers.Where(t => !coveredPairs.Contains((t.From, t.To))).Concat(PlannedPuts(plan)).Where(t => t.Day <= until && counted.Contains(t.From) && !counted.Contains(t.To)).GroupBy(t => t.To))
        {
            var id = g.Key.ToString("D");
            var parts = g.Select(t => (t.Day, Amount: Worth(-t.Amount, t.Currency) ?? 0)).Where(t => t.Amount != 0).ToList();
            if (parts.Count == 0) continue;
            Add(Saving, new(id, g.First().Name, parts.Min(p => p.Day), parts.Sum(p => p.Amount), On(Saving, id), false, parts.Count));
            if (!On(Saving, id)) continue;
            aside.AddRange(parts);
            course.AddRange(parts.Select(p => new FreeStep(p.Day, Saving, id, g.First().Name, p.Amount)));
        }
        // the same money is not put aside twice: what is transferred for saving goes towards the goals
        var covered = -aside.Sum(a => a.Amount);
        var since = until.AddDays(1).AddMonths(-1);
        foreach (var g in goals)
        {
            if (Rest(g, since) is not (> 0 and var rest) || Worth(-rest, g.Currency) is not { } wanted) continue;
            var amount = Math.Min(0, wanted + covered);
            covered = Math.Max(0, covered + wanted);
            if (amount == 0) continue;
            Add(Goals, new(g.Id.ToString("D"), g.Name, until, amount, On(Goals, g.Id.ToString("D")), false, 1));
            if (On(Goals, g.Id.ToString("D"))) course.Add(new(until, Goals, g.Id.ToString("D"), g.Name, amount));
        }

        List<FreeGroup> groups = [.. Kinds.Where(lines.ContainsKey).Select(k =>
        {
            List<FreeLine> mine = [.. lines[k].OrderBy(l => l.Day).ThenBy(l => l.Amount).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)];
            return new FreeGroup(k, choice.Takes(k), mine.Where(l => l.On).Sum(l => l.Amount), mine);
        })];
        var start = held.Where(h => counted.Contains(h.Key)).Sum(h => h.Value ?? 0);
        var free = start - choice.Keep + groups.Sum(g => g.Sum);

        // on the way: what counts, day by day, without the shares of the budgets and goals that have no day of their own
        var running = start - choice.Keep + groups.Where(g => g.Kind is Budgets or Goals).Sum(g => g.Sum);
        FreeLow? lowest = null;
        var dated = moves.Where(m => m.InPlan && m.SpreadFrom is null && m.Day >= today && On(Kind(m), m.RefId.ToString("D"))).Select(m => (m.Day, Amount: book.Convert(m.Amount, m.Currency, currency, today).Value?.Amount ?? 0));
        foreach (var day in dated.Concat(aside).Where(m => m.Day < until).GroupBy(m => m.Day).OrderBy(g => g.Key))
        {
            running += day.Sum(m => m.Amount);
            if (running < (lowest?.Amount ?? free)) lowest = new(day.Key, Cent(running));
        }
        return new(currency, today, until, end, payday, free, start, choice.Keep, groups, [.. liquid.Select(a => new FreeAccount(a.Id, a.Name, a.Institution, held.GetValueOrDefault(a.Id), counted.Contains(a.Id), a.IbanLast4, a.Kind))], lowest, [.. missing])
        { Course = [.. course.OrderBy(x => x.Day).ThenBy(x => Array.IndexOf(Kinds, x.Kind)).ThenBy(x => x.Amount)], Waits = waits };
    }

    /// <summary>The open parts of the planned transfers, as what goes from one account to another on a day.</summary>
    private static IEnumerable<FreeTransfer> PlannedPuts(ForecastPlan plan) =>
        from alone in new[] { Finance.Accounts.AccountStore.Alone(plan.All) }
        from run in plan.Transfers.Runs
        where run.Day >= plan.Today.AddDays(-TransferOutlook.CountsFor)
        from p in run.Parts
        where p.State == TransferRunPart.Open && p.Amount > 0
        select new FreeTransfer(run.Plan.From, p.To, plan.All.FirstOrDefault(a => a.Id == p.To) is { } to ? alone(to) : run.Plan.Name, run.Day < plan.Today ? plan.Today : run.Day, p.Amount!.Value, run.Plan.Currency);

    private static decimal Cent(decimal v) => decimal.Round(v, 2, MidpointRounding.AwayFromZero);

    /// <summary>The last day that is looked at. The salary is the largest income expected in the next weeks; one that is due and not there is waited for a few days instead of a whole month.</summary>
    private static (DateOnly Until, string End, DateOnly? Payday, Guid? Salary) Reach(List<Move> moves, FreeChoice choice, DateOnly today, DateOnly most)
    {
        DateOnly Capped(DateOnly d) => d < today ? today : d > most ? most : d;
        var month = new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(-1);
        if (choice.Until == FreeChoice.Month) return (month, "month", null, null);
        if (choice.Until == FreeChoice.OwnDay)
        {
            // the day before the next such day; a month without it ends on its last
            DateOnly On(DateOnly first) => first.AddDays(Math.Min(choice.Day, DateTime.DaysInMonth(first.Year, first.Month)) - 1);
            var first = new DateOnly(today.Year, today.Month, 1);
            var next = On(first) > today ? On(first) : On(first.AddMonths(1));
            return (Capped(next.AddDays(-1)), "day", null, null);
        }
        var pay = moves.Where(m => m.Source == ExpectedGenerator.ContractSource && m.Amount > 0 && m.Day <= today.AddDays(SalaryDays)).OrderByDescending(m => m.Amount).ThenBy(m => m.Day).FirstOrDefault();
        if (pay is null) return (month, "none", null, null);
        var comes = moves.Where(m => m.Source == pay.Source && m.RefId == pay.RefId).OrderByDescending(m => m.Late).ThenBy(m => m.Day).First();
        return comes.Late || comes.Day <= today ? (Capped(today.AddDays(LateDays)), "late", null, pay.RefId) : (Capped(comes.Day.AddDays(-1)), "salary", comes.Day, pay.RefId);
    }

    /// <summary>The day the next salary of a plan is expected, whatever account it goes to; null when none is known or the last one has not come yet.</summary>
    internal static DateOnly? NextSalary(ForecastPlan plan) => Reach([.. plan.Moves], new FreeChoice(), plan.Today, plan.To).Payday;

    /// <summary>The contract the salary comes from, also while it is late; null: none is known.</summary>
    internal static Guid? SalaryContract(ForecastPlan plan) => Reach([.. plan.Moves], new FreeChoice(), plan.Today, plan.To).Salary;

    /// <summary>What a goal still wants of this month's money: its amount a month less what was put aside since <paramref name="since"/>.</summary>
    internal static decimal Rest(FreeGoal g, DateOnly since)
    {
        if (g.Steps.Count == 0) return g.PerMonth;
        var before = g.Steps.LastOrDefault(s => DateOnly.FromDateTime(s.At.LocalDateTime) < since)?.Saved ?? g.Steps[0].Saved;
        return g.PerMonth - Math.Max(0, g.Steps[^1].Saved - before);
    }
}
