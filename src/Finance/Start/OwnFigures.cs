using Finance.Accounts;
using Finance.Balances;
using Finance.Budgets;
using Finance.Contracts;
using Finance.Depot;
using Finance.Goals;
using Finance.Logic;
using Finance.Rates;
using Finance.Wealth;

namespace Finance.Start;

/// <summary>
/// One part of a source of an own card (an account, a category, a budget, a goal ...). <see cref="Value"/> is today's figure in the report currency (null: it could not be converted or priced), <see cref="Reach"/> the figure to reach (a budget's limit, a goal's target).
/// <see cref="Months"/> are twelve, the running one last; null is a month nothing is known of. <see cref="Now"/> is what is compared with <see cref="ThenMonth"/> and <see cref="ThenYear"/>: for money held the figure today against the end of the month before and of January,
/// for money that flows this month so far against the same days of the month before and of January.
/// </summary>
public sealed record OwnPart(string Id, string? Name, string? NameKey, string Icon, int Colour, decimal? Value, decimal? Reach, IReadOnlyList<decimal?> Months, decimal? Now, decimal? ThenMonth, decimal? ThenYear)
{
    /// <summary>A part that "all" leaves out (an account that does not count in the sum); it can still be chosen.</summary>
    public bool InAll { get; init; } = true;
    /// <summary>A part that never had a figure (an account with no balance yet): it is named, adds nothing to a sum and is no missing figure.</summary>
    public bool Empty { get; init; }
    /// <summary>The group a single thing of the net worth belongs to; null for every other part.</summary>
    public string? Group { get; init; }
    /// <summary>The day of an old price today's figure was made with.</summary>
    public DateOnly? PriceOf { get; init; }
    /// <summary>A figure that should be there is not: today's, or a hole among the months.</summary>
    public bool Gap => !Empty && (Value is null || Months.SkipWhile(m => m is null).Any(m => m is null));
}

/// <summary>What one source answers: its parts, and whether a figure is missing somewhere (a rate, a price).</summary>
public sealed record OwnData(string What, IReadOnlyList<OwnPart> Parts)
{
    public bool Incomplete => Parts.Any(p => p.Gap);

    public static OwnData None(string what) => new(what, []);
}

/// <summary>The chosen parts of a source added up, as a card draws them. A sum with a part that has no figure is no figure, never a smaller one.</summary>
public sealed record OwnView(IReadOnlyList<OwnPart> Parts, bool All, decimal? Sum, decimal? Reach, IReadOnlyList<decimal?> Months, decimal? Difference)
{
    /// <summary>"Spending" of the source "income and spending" counts against the sum while both are chosen.</summary>
    public static int Sign(OwnCard card, OwnPart p, int chosen) => card.What == OwnCard.InOut && p.Id == "spending" && chosen > 1 ? -1 : 1;

    public static OwnView Of(OwnCard card, OwnData data)
    {
        // a single thing whose group is chosen is in it already: never twice
        var parts = card.Ids.Count == 0 ? data.Parts.Where(p => p.InAll).ToList() : data.Parts.Where(p => card.Ids.Contains(p.Id) && !(p.Group is { } g && card.Ids.Contains(g))).ToList();
        decimal? Add(Func<OwnPart, decimal?> of)
        {
            decimal sum = 0;
            var counted = false;
            foreach (var p in parts.Where(p => !p.Empty))
            {
                if (of(p) is not { } v) return null;
                sum += Sign(card, p, parts.Count) * v;
                counted = true;
            }
            return counted ? sum : null;
        }
        var first = parts.Select(p => p.Months.TakeWhile(m => m is null).Count()).ToList();
        var months = Enumerable.Range(0, 12).Select(i =>
        {
            decimal sum = 0;
            var known = false;
            for (var k = 0; k < parts.Count; k++)
            {
                // before its first month a part was nothing; a hole after it is a figure that is missing
                if (i < first[k]) continue;
                if (parts[k].Months[i] is not { } v) return (decimal?)null;
                sum += Sign(card, parts[k], parts.Count) * v;
                known = true;
            }
            return known ? sum : null;
        }).ToList();
        var then = card.Compare switch { "month" => Add(p => p.ThenMonth), "year" => Add(p => p.ThenYear), _ => null };
        var now = Add(p => p.Now);
        return new(parts, parts.Count == data.Parts.Count(p => p.InAll) && card.Ids.Count == 0, Add(p => p.Value), Add(p => p.Reach), months, then is { } t && now is { } n ? n - t : null);
    }
}

/// <summary>The months and days an own card compares, the same for every source.</summary>
internal sealed record OwnDays(DateOnly Today, DateOnly From, string Currency, RateBook Book)
{
    public const int Months = 12;

    public DateOnly Start(int i) => From.AddMonths(i);
    /// <summary>The last day of month <paramref name="i"/>, today for the running one.</summary>
    public DateOnly End(int i) => i == Months - 1 ? Today : From.AddMonths(i + 1).AddDays(-1);

    public (DateOnly From, DateOnly To) Before => Span(From.AddMonths(Months - 2));
    /// <summary>The same days of January; null in January itself.</summary>
    public (DateOnly From, DateOnly To)? January => Today.Month == 1 ? null : Span(new(Today.Year, 1, 1));
    private (DateOnly, DateOnly) Span(DateOnly month) => (month, month.AddDays(Math.Min(Today.Day, DateTime.DaysInMonth(month.Year, month.Month)) - 1));

    public decimal? Convert(decimal? amount, string currency, DateOnly day) => amount is { } a ? Book.Convert(a, currency, Currency, day).Value?.Amount : null;

    /// <summary>A part of money that is held: its twelve month ends, compared by the end of the month before and of January.</summary>
    public OwnPart Held(string id, string? name, string? key, string icon, int colour, decimal? value, decimal? reach, IReadOnlyList<decimal?> months) =>
        new(id, name, key, icon, colour, value, reach, months, value, months[Months - 2], Today.Month == 1 ? null : months[Months - Today.Month]);

    /// <summary>A part of money that flows: what <paramref name="of"/> says for a span of days (null: nothing is known of it).</summary>
    public OwnPart Flow(string id, string? name, string? key, string icon, int colour, Func<DateOnly, DateOnly, decimal?> of, decimal? value = null, decimal? reach = null)
    {
        var months = Enumerable.Range(0, Months).Select(i => of(Start(i), End(i))).ToList();
        var before = of(Before.From, Before.To);
        return new(id, name, key, icon, colour, value ?? months[^1], reach, months, months[^1], before, January is { } j ? of(j.From, j.To) : null);
    }
}

/// <summary>Each source of an own card from the rows its own function reads: nothing here is a second way to work out a figure.</summary>
internal static class OwnFigures
{
    /// <summary>The accounts as "Konten" shows them, a depot left out (it is a source of its own): the balance today and the balance walk at each month's end.</summary>
    public static OwnData Accounts(OwnDays d, IReadOnlyList<Account> all, IReadOnlyList<Balance> latest, IReadOnlyList<Balance> anchors, IEnumerable<(Guid AccountId, string Currency, DateOnly Day, decimal Sum)> sums,
        Func<Account, (string Icon, int Colour)> look)
    {
        var (byAnchor, bySum, byAccount) = (anchors.ToLookup(b => (b.AccountId, b.Currency)), sums.ToLookup(s => (s.AccountId, s.Currency)), latest.ToLookup(b => b.AccountId));
        var named = AccountStore.Named(all);
        var parts = new List<OwnPart>();
        foreach (var a in all.Where(a => a.IsActive && a.Kind != "depot").OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Id))
        {
            var walks = WealthService.Walks(a, byAccount[a.Id], byAnchor, bySum).Walks;
            decimal? At(DateOnly day)
            {
                decimal sum = 0;
                var known = false;
                foreach (var (currency, walk) in walks)
                {
                    if (walk.At(day) is not { } v) continue;
                    if (d.Convert(v, currency, day) is not { } c) return null;
                    sum += c;
                    known = true;
                }
                return known ? sum : null;
            }
            var now = CurrentBalance.Choose(byAccount[a.Id], a.Currency).PerCurrency;
            decimal? value = now.Count == 0 ? null : 0;
            foreach (var b in now) value += d.Convert(b.Amount, b.Currency, d.Today);
            var months = Enumerable.Range(0, OwnDays.Months).Select(i => i == OwnDays.Months - 1 ? value : At(d.End(i))).ToList();
            var (icon, colour) = look(a);
            parts.Add(d.Held(a.Id.ToString("D"), named(a), null, icon, colour, value, null, months) with { InAll = a.InSum, Empty = now.Count == 0 && walks.Count == 0 });
        }
        return new(OwnCard.Accounts, parts);
    }

    private static readonly (string Group, string Icon, int Colour)[] Groups = [("assets", "home", 3), ("accounts", "bank", 0), ("depots", "chart", 5), ("debts", "house-loan", 1)];

    /// <summary>The net worth by its groups and by each thing in them: today's as "Vermögen" adds it, the months from the history it keeps and works out (a debt is negative).</summary>
    public static OwnData Worth(OwnDays d, WealthToday now, HistoryAnswer history, IReadOnlyList<SourceValue> today, Func<SourceValue, (string Icon, int Colour)> look)
    {
        var at = history.Points.ToDictionary(p => p.Day);
        var parts = new List<OwnPart>();
        foreach (var (group, icon, colour) in Groups)
        {
            if (now.Parts.FirstOrDefault(p => p.Group == group) is not { } part) continue;
            decimal? value = part.Total.Complete ? Number(part.Total.Amount) : null;
            var months = Enumerable.Range(0, OwnDays.Months).Select(i => at.GetValueOrDefault(d.End(i))?.Parts?.GetValueOrDefault(group) is { } v ? Number(v) : (decimal?)null).ToList();
            // a group counts 0 before anything of it was there: that is not a figure to show
            for (var i = 0; i < months.Count && months[i] is null or 0; i++) months[i] = null;
            months[^1] = value;
            parts.Add(d.Held(group, null, "start.own.worth." + group, icon, colour, value, null, months) with { PriceOf = group == "depots" ? now.PriceOf : null });
        }
        var courses = history.Sources ?? new Dictionary<Guid, SourceCourse>();
        var live = today.ToLookup(s => s.Key.Id);
        var singles = new List<OwnPart>();
        foreach (var id in courses.Keys.Union(live.Select(g => g.Key)))
        {
            var rows = live[id].ToList();
            var course = courses.GetValueOrDefault(id);
            var thing = course?.Source ?? rows[0];
            decimal? value = rows.Count == 0 ? null : 0;
            foreach (var row in rows) value += d.Convert(row.Amount, row.Currency, d.Today);
            // a thing that is gone today (no row) has no figure to show
            if (rows.Count == 0) continue;
            var months = Enumerable.Range(0, OwnDays.Months).Select(i => i == OwnDays.Months - 1 ? value : course?.Days.GetValueOrDefault(d.End(i))).ToList();
            var (icon, colour) = look(thing);
            singles.Add(d.Held(id.ToString("D"), thing.Name, null, icon, colour, value, null, months) with { InAll = false, Group = thing.Group, PriceOf = rows.Min(r => r.PriceOf) });
        }
        var order = Groups.Select(g => g.Group).ToList();
        parts.AddRange(singles.OrderBy(p => order.IndexOf(p.Group!)).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Id, StringComparer.Ordinal));
        return new(OwnCard.Worth, parts);
    }

    /// <summary>Income and spending of each month, as the tiles and the chart of the start page add them.</summary>
    public static OwnData InOut(OwnDays d, Func<DateOnly, DateOnly, (decimal Income, decimal Spending)?> totals) => new(OwnCard.InOut,
    [
        d.Flow("income", null, "start.w.income", "arrow-down", 2, (a, b) => totals(a, b)?.Income),
        d.Flow("spending", null, "start.w.spending", "arrow-up", 5, (a, b) => totals(a, b)?.Spending),
    ]);

    /// <summary>One row of money of a category (at the top of its tree) on a day.</summary>
    public sealed record CategoryAmount(DateOnly Day, Guid? Category, string Currency, decimal Amount);

    /// <summary>Spending or income by main category. <paramref name="known"/> is the first day anything is known of; a part is a category with money in these months, or one a card asks for.</summary>
    public static OwnData Categories(string what, OwnDays d, IEnumerable<CategoryAmount> rows, DateOnly? known, Func<Guid?, (string? Name, string Icon, int Colour)> look)
    {
        var parts = new List<OwnPart>();
        foreach (var group in rows.GroupBy(r => r.Category))
        {
            var days = group.ToList();
            var (name, icon, colour) = look(group.Key);
            parts.Add(d.Flow(group.Key?.ToString("D") ?? "none", name, name is null ? "start.cat_without" : null, icon, colour, (a, b) => Sum(d, days, known, a, b)));
        }
        return new(what, [.. parts.OrderByDescending(p => p.Value ?? 0).ThenByDescending(p => p.Months.Sum(m => m ?? 0)).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)]);
    }

    private static decimal? Sum(OwnDays d, IEnumerable<CategoryAmount> rows, DateOnly? known, DateOnly from, DateOnly to)
    {
        // a span that ends before the first booking is not one with nothing spent: nothing is known of it
        if (known is not { } first || to < new DateOnly(first.Year, first.Month, 1)) return null;
        decimal sum = 0;
        foreach (var r in rows)
        {
            if (r.Day < from || r.Day > to) continue;
            if (d.Convert(r.Amount, r.Currency, r.Day) is not { } v) return null;
            sum += v;
        }
        return sum;
    }

    /// <summary>The active budgets: what the current period used of its limit, and what counted toward each in every calendar month.</summary>
    public static OwnData Budgets(OwnDays d, IEnumerable<StartBudgetLine> lines, Func<Guid, DateOnly, DateOnly, decimal?> spent, DateOnly? known) => new(OwnCard.Budgets,
    [
        .. lines.Select(line =>
        {
            var row = line.Row;
            return d.Flow(row.Id.ToString("D"), row.Name, null, line.Icon ?? "gauge", line.Colour,
                (a, b) => known is not { } first || b < new DateOnly(first.Year, first.Month, 1) ? null : d.Convert(spent(row.Id, a, b), row.Currency, b),
                d.Convert(Number(row.Spent), row.Currency, d.Today), d.Convert(Number(row.Effective), row.Currency, d.Today));
        }),
    ]);

    /// <summary>One payment of a contract: a booking that carries it.</summary>
    public sealed record Paid(Guid ContractId, DateOnly Day, string Currency, decimal Amount);

    /// <summary>The contracts that are paid for, by main category: what they cost a month, and in each month the payments booked for them.</summary>
    public static OwnData Contracts(OwnDays d, IReadOnlyList<ContractRow> contracts, IReadOnlyList<Paid> payments, DateOnly? known, Func<Guid?, Guid?> top, Func<Guid?, (string? Name, string Icon, int Colour)> look)
    {
        var expenses = contracts.Where(c => c.Direction == "expense").ToList();
        var category = expenses.ToDictionary(c => c.Id, c => top(c.CategoryId));
        var paid = payments.Where(p => category.ContainsKey(p.ContractId)).Select(p => new CategoryAmount(p.Day, category[p.ContractId], p.Currency, -p.Amount)).ToLookup(p => p.Category);
        var running = expenses.Where(c => !c.Ended).ToLookup(c => category[c.Id]);
        var parts = new List<OwnPart>();
        foreach (var key in running.Select(g => g.Key).Concat(paid.Select(g => g.Key)).Distinct())
        {
            decimal? monthly = 0;
            foreach (var c in running[key])
                monthly += d.Convert(ContractCycle.PerMonth(Number(c.Amount), c.Cycle, c.Interval, Money.Digits(c.Currency)), c.Currency, d.Today);
            var (name, icon, colour) = look(key);
            var rows = paid[key].ToList();
            var flow = d.Flow(key?.ToString("D") ?? "none", name, name is null ? "start.cat_without" : null, icon, colour, (a, b) => Sum(d, rows, known, a, b));
            parts.Add(flow with { Value = monthly });
        }
        return new(OwnCard.Contracts, [.. parts.OrderByDescending(p => p.Value ?? 0).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)]);
    }

    /// <summary>The savings goals: what is saved of each target, and at each month's end what its steps say.</summary>
    public static OwnData Goals(OwnDays d, IReadOnlyList<GoalRow> goals, IReadOnlyList<GoalStep> steps, IReadOnlyList<int> colours, Func<string?, string> icon)
    {
        var of = steps.ToLookup(s => s.GoalId);
        var colour = goals.OrderBy(g => g.Id).Select((g, i) => (g.Id, Cat: colours[i % colours.Count])).ToDictionary(x => x.Id, x => x.Cat);
        return new(OwnCard.Goals,
        [
            .. goals.Select(g =>
            {
                var course = of[g.Id].ToList();
                var saved = d.Convert(Number(g.Saved), g.Currency, d.Today);
                var months = Enumerable.Range(0, OwnDays.Months).Select(i => i == OwnDays.Months - 1 ? saved : d.Convert(GoalSteps.AtEndOf(course, d.Start(i)), g.Currency, d.End(i))).ToList();
                return d.Held(g.Id.ToString("D"), g.Name, null, icon(g.Icon), colour[g.Id], saved, d.Convert(Number(g.Target), g.Currency, d.Today), months);
            }),
        ]);
    }

    /// <summary>The securities held in the depots: what each was worth at each month's end, from the positions of that day (the bank's snapshots and the trades) and its price of that day.</summary>
    public static OwnData Depot(OwnDays d, DepotHoldings held, IReadOnlyCollection<Guid> depots)
    {
        var accounts = depots.Where(held.Has).Select(a =>
        {
            var (trades, snapshots) = (held.Trades[a].ToList(), held.Snapshots[a].ToList());
            var first = trades.Select(t => t.Day).Concat(snapshots.Select(s => s.AsOf)).Min();
            return (Trades: trades, Snapshots: snapshots, First: first);
        }).ToList();
        var parts = new List<OwnPart>();
        foreach (var id in accounts.SelectMany(a => DepotPositions.Securities(a.Trades, a.Snapshots)).Distinct())
        {
            if (!held.Known.TryGetValue(id, out var security)) continue;
            decimal? At(DateOnly day)
            {
                if (!accounts.Any(a => day >= a.First)) return null;
                decimal quantity = 0;
                foreach (var a in accounts.Where(a => day >= a.First))
                {
                    if (DepotPositions.QuantityAt(id, day, a.Trades, a.Snapshots) is not { } q) return null;
                    quantity += q;
                }
                if (quantity == 0) return 0;
                return held.Book.At(id, day) is { } price ? d.Convert(quantity * price.Price, price.Currency, day) : null;
            }
            var months = Enumerable.Range(0, OwnDays.Months).Select(i => At(d.End(i))).ToList();
            if (months.All(m => m == 0 || m is null) && months[^1] is not null) continue;
            var priced = held.Book.At(id, d.Today);
            parts.Add(d.Held(id.ToString("D"), SecurityName.Readable(security.Name), null, "chart", (id.GetHashCode() & 0x7fffffff) % 10, months[^1], null, months) with { PriceOf = priced is { Stale: true } && months[^1] > 0 ? priced.Day : null });
        }
        return new(OwnCard.Depot, [.. parts.OrderByDescending(p => p.Value ?? 0).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)]);
    }

    private static decimal Number(string text) => ImportNumber.Parse(text, ImportNumber.ThreeDigitTail.Decimal);
}
