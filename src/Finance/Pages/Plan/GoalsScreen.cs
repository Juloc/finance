using System.Globalization;
using Base.Ui;
using Finance.Goals;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Sparziele as the accepted draft draws it: a band of figures per currency, on a wide screen a column per goal (its card with the course of six months and under it what was put aside lately),
/// on a phone the course of all goals stacked, a short row per goal and what was put aside lately. A month before a goal's first step has no column (<see cref="GoalSteps"/>).
/// </summary>
internal sealed class GoalsScreen(GoalsView view, DateOnly today) : IComponent
{
    private const int LastPerGoal = 3, LastOfAll = 3;

    public void Write(ref Html h)
    {
        h.Use(BudgetPieces.Css);
        h.Use("p/GoalPages.css");
        h.Open(Tag.Div); h.Class("gz"u8);
        var currencies = view.Goals.GroupBy(g => g.Currency).ToList();
        foreach (var currency in currencies) Band(ref h, currency.Key, [.. currency]);
        foreach (var currency in currencies) Since(ref h, currency.Key, [.. currency], currencies.Count > 1);
        h.Open(Tag.Div); h.Class("bg-block"u8);
        h.Open(Tag.H2); h.Class("bg-title"u8); h.Class("gz-phone"u8); h.Open(Tag.Span); h.T("goal.goals"); h.Close(Tag.Span); h.Close(Tag.H2);
        h.Open(Tag.Div); h.Class("gz-cards"u8);
        foreach (var g in view.Goals) Goal(ref h, g);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        LastAll(ref h);
        h.Close(Tag.Div);
    }

    private GoalCourse Course(GoalRow g) => view.Courses.GetValueOrDefault(g.Id) ?? new GoalCourse([], [], null, null);

    // the picture colours of goals in the order they are given out: neighbours look different, and none is the red that says "over" elsewhere
    internal static readonly int[] Colours = [1, 3, 4, 0, 6, 2, 7, 5, 9];
    private readonly Dictionary<Guid, int> _cats = view.Goals.OrderBy(g => g.Id).Select((g, i) => (g.Id, Cat: Colours[i % Colours.Length])).ToDictionary(x => x.Id, x => x.Cat);

    /// <summary>The colour of a goal: by the order the goals were made in (their ids grow with time), so two goals share one only from the tenth on.</summary>
    private int Cat(GoalRow g) => _cats[g.Id];

    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static string Fill(string words, string name, string value) => words.Replace("{" + name + "}", value, StringComparison.Ordinal);

    private static string MonthYear(in Html h, DateOnly month) => BudgetPieces.Month(h, month) + " " + Text(month.Year);

    /// <summary>The sign of a goal in its colour (the page of one goal has the same as the list).</summary>
    internal Avatar Sign(GoalRow g, string? icon = null, AvatarSize size = AvatarSize.Tray) => new(g.Name) { IconName = icon ?? (g.Icon is { } sign && IconSprite.Has(sign) ? sign : "piggy"), Cat = Cat(g), Size = size };

    /// <summary>How far one goal is and its columns, for its own page.</summary>
    internal void CourseOf(ref Html h, GoalRow g)
    {
        var target = PlanText.Num(g.Target);
        new Meter((double)Math.Min(PlanText.Num(g.Saved), target), (double)target) { Cat = Cat(g), LabelKey = "goal.saved_sum" }.Write(ref h);
        Columns(ref h, "gz-one", [g], 240, target, onCard: true);
    }

    internal string Day(in Html h, DateOnly day) => day.Year == today.Year ? BudgetPieces.Day(h, day) : BudgetPieces.Day(h, day) + " " + Text(day.Year);

    private void Band(ref Html h, string currency, List<GoalRow> goals)
    {
        var saved = goals.Sum(g => PlanText.Num(g.Saved));
        var target = goals.Sum(g => PlanText.Num(g.Target));
        var needed = goals.Sum(g => g.PerMonth is { } m ? PlanText.Num(m) : 0);
        var open = goals.Count(g => g.PerMonth is not null);
        var put = view.Savings.FirstOrDefault(s => s.Currency == currency)?.PerMonth;
        var free = view.OnSavings.TryGetValue(currency, out var balance) ? balance - saved : (decimal?)null;
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("gz-band"u8);
        h.Class((2 + (put is null ? 0 : 1) + (free is null ? 0 : 1)) switch { 4 => "gz-n4", 3 => "gz-n3", _ => "gz-n2" });
        Figure(ref h, h.Plain("goal.saved_sum"), BudgetPieces.Short(h, saved, currency), Fill(h.Plain("goal.target_sum"), "target", BudgetPieces.Short(h, target, currency)));
        Figure(ref h, h.Plain("goal.month_needed"), BudgetPieces.Short(h, needed, currency), Fill(h.Plain(open == 1 ? "goal.open_one" : "goal.open_other"), "n", Text(open)));
        if (put is { } average)
        {
            var missing = needed - average;
            Figure(ref h, h.Plain("goal.you_put"), BudgetPieces.Short(h, average, currency),
                missing > 0 ? Fill(h.Plain("goal.too_little"), "amount", BudgetPieces.Short(h, missing, currency)) : h.Plain("goal.put_from"));
        }
        if (free is { } left) Figure(ref h, h.Plain("goal.free"), BudgetPieces.Short(h, left, currency), Fill(h.Plain("goal.of_balance"), "balance", BudgetPieces.Short(h, balance, currency)), left < 0);
        h.Close(Tag.Section);
    }

    private static void Figure(ref Html h, string word, string value, string under, bool red = false)
    {
        h.Open(Tag.Div);
        h.Open(Tag.Span); h.Text(word); h.Close(Tag.Span);
        h.Open(Tag.B); if (red) h.Class("bg-red"u8); h.Text(value); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(under); h.Close(Tag.Span);
        h.Close(Tag.Div);
    }

    /// <summary>The columns of six months, one series a goal (with a target it is the card of one goal; without, all goals stacked). A month no goal knows of has the value "not a number", a goal that has none while another does "minus zero": neither is drawn, and both read as "–".</summary>
    private void Columns(ref Html h, string id, IReadOnlyList<GoalRow> goals, int height, decimal? target, bool onCard = false)
    {
        var months = GoalSteps.LastMonths(today);
        var courses = goals.Select(Course).ToList();
        var points = new List<Base.Ui.ChartPoint>(months.Count);
        for (var i = 0; i < months.Count; i++)
        {
            var known = courses.Any(c => c.MonthEnds.Count > i && c.MonthEnds[i] is not null);
            var values = courses.Select(c => c.MonthEnds.Count > i && c.MonthEnds[i] is { } v ? (double)v : known ? -0.0 : double.NaN).ToArray();
            points.Add(new Base.Ui.ChartPoint(BudgetPieces.ShortMonth(h, months[i]), values, MonthYear(h, months[i])));
        }
        var german = h.Texts.Language == "de";
        var series = goals.Count == 1 && target is not null
            ? [ChartSeries.Keyed("goal.saved_sum") with { Cat = Cat(goals[0]) }]
            : goals.Select(g => new ChartSeries(g.Name) { Cat = Cat(g) }).ToList();
        new Chart(id, series, points)
        {
            Bare = onCard, Legend = onCard ? ChartLegend.None : ChartLegend.Over, Kind = target is null ? ChartKind.BarsStacked : ChartKind.Bars, Form = PartForm.B, Height = height, Targets = target is { } t ? [ChartTarget.Keyed("goal.target", (double)t)] : null,
            Format = v => double.IsNaN(v) || double.IsNegative(v) ? "–" : PlanText.Number(german, (decimal)v, "#,##0"),
        }.Write(ref h);
    }

    /// <summary>A phone: what was saved month by month, over all goals of a currency.</summary>
    private void Since(ref Html h, string currency, List<GoalRow> goals, bool several)
    {
        var months = GoalSteps.LastMonths(today);
        var first = Enumerable.Range(0, months.Count).FirstOrDefault(i => goals.Any(g => Course(g).MonthEnds.ElementAtOrDefault(i) is not null), months.Count - 1);
        h.Open(Tag.Div); h.Class("bg-block"u8); h.Class("gz-phone"u8);
        h.Open(Tag.H2); h.Class("bg-title"u8); h.Open(Tag.Span);
        h.Text(Fill(h.Plain("goal.since"), "month", BudgetPieces.Month(h, months[first])) + (several ? " · " + currency : ""));
        h.Close(Tag.Span); h.Close(Tag.H2);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("gz-all"u8);
        Columns(ref h, "gz-all-" + currency, goals, 170, null);
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    private void Goal(ref Html h, GoalRow g)
    {
        var (saved, target, currency) = (PlanText.Num(g.Saved), PlanText.Num(g.Target), g.Currency);
        var cat = Cat(g);
        var course = Course(g);
        var reached = g.Percent >= 100;
        var due = g.Due is { } d ? Fill(h.Plain("goal.due"), "day", BudgetPieces.ShortMonth(h, d) + " " + Text(d.Year)) : h.Plain("goal.no_day");
        var month = g.PerMonth is { } m ? PlanText.Num(m) : 0;
        h.Open(Tag.Div); h.Class("gz-col"u8);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("gz-goal"u8);
        h.Open(Tag.A); h.Class("gz-open"u8); h.SetUrl(Attr.Href, "/goals/", g.Id);
        h.Open(Tag.Div); h.Class("gz-top"u8);
        Sign(g).Write(ref h);
        h.Open(Tag.Div); h.Class("gz-who"u8);
        h.Open(Tag.H2); h.Text(g.Name); h.Close(Tag.H2);
        h.Open(Tag.Span); h.Class("muted"u8);
        if (reached)
        {
            h.Open(Tag.Span); h.Class("gz-large"u8); h.T("goal.done"); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("gz-small"u8); h.Text(course.Reached is { } when ? Fill(h.Plain("goal.reached_in"), "month", MonthYear(h, when)) : h.Plain("goal.done")); h.Close(Tag.Span);
        }
        else
        {
            h.Text(due);
            if (g.PerMonth is not null)
            {
                h.Open(Tag.Span); h.Class("gz-small"u8); h.Text(" · "); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("gz-small"u8); h.Class("gz-whole"u8);
                if (course.PerMonth is { } put) h.T("goal.put_of", ("put", PlanText.Number(h.Texts.Language == "de", Math.Round(put, 0, MidpointRounding.AwayFromZero), "#,##0")), ("need", BudgetPieces.Short(h, month, currency)));
                else h.T("goal.per_month", "amount", BudgetPieces.Short(h, month, currency));
                h.Close(Tag.Span);
            }
        }
        h.Close(Tag.Span);
        h.Close(Tag.Div);
        if (reached) BudgetPieces.Tag(ref h, "ok", h.Plain("goal.reached"));
        else if (g.Behind is > 0 and var behind) BudgetPieces.Tag(ref h, "warn", Fill(h.Plain("goal.behind"), "amount", BudgetPieces.Short(h, behind, currency)));
        else if (g.Behind is not null) BudgetPieces.Tag(ref h, "ok", h.Plain("goal.on_way"));
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("bg-big"u8); h.Class("gz-wide"u8);
        h.Open(Tag.B); h.Text(BudgetPieces.Short(h, saved, currency)); h.Close(Tag.B);
        h.Open(Tag.Span); h.T("goal.of_target", "target", BudgetPieces.Short(h, target, currency)); h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("gz-small"u8); h.Class("gz-of"u8); h.T("goal.of", ("saved", BudgetPieces.Short(h, saved, currency)), ("target", BudgetPieces.Short(h, target, currency))); h.Close(Tag.Div);
        new Meter((double)Math.Min(saved, target), (double)target)
        {
            Cat = cat, LabelKey = "goal.saved_sum", Text = Math.Floor(g.Percent).ToString(CultureInfo.InvariantCulture) + " %",
        }.Write(ref h);
        h.Open(Tag.Div); h.Class("bo-two"u8); h.Class("gz-wide"u8);
        Two(ref h, BudgetPieces.Short(h, month, currency), h.Plain("goal.need_month"));
        if (reached) Two(ref h, course.Reached is { } at ? MonthYear(h, at) : BudgetPieces.Short(h, saved, currency), h.Plain("goal.reached"));
        else if (course.PerMonth is { } average) Two(ref h, BudgetPieces.Short(h, average, currency), h.Plain("goal.put_mine"));
        else Two(ref h, BudgetPieces.Short(h, target - saved, currency), h.Plain("goal.still_missing"));
        h.Close(Tag.Div);
        h.Close(Tag.A);
        h.Open(Tag.Div); h.Class("gz-course"u8);
        Columns(ref h, "gz-" + g.Id.ToString("N"), [g], 120, target);
        h.Close(Tag.Div);
        h.Close(Tag.Section);
        Last(ref h, g, course, reached);
        h.Close(Tag.Div);
    }

    private static void Two(ref Html h, string value, string word)
    {
        h.Open(Tag.Div); h.Open(Tag.B); h.Text(value); h.Close(Tag.B); h.Open(Tag.Span); h.Class("muted"u8); h.Text(word); h.Close(Tag.Span); h.Close(Tag.Div);
    }

    /// <summary>A wide screen: under a goal's card what was put aside lately, or that it is done.</summary>
    private void Last(ref Html h, GoalRow g, GoalCourse course, bool reached)
    {
        if (!reached && course.Moves.Count == 0) return;
        var cat = Cat(g);
        var href = "/goals/" + g.Id;
        List<ListRow> rows;
        if (reached)
        {
            var saved = PlanText.Num(g.Saved);
            rows =
            [
                new ListRow(new Avatar(g.Name) { IconName = Ic.Check, Cat = cat },
                    new Piece((ref Html w) => w.Text(course.Reached is { } when ? Fill(w.Plain("goal.reached_row"), "month", MonthYear(w, when)) : w.Plain("goal.reached_word"))),
                    new Piece((ref Html w) => w.T("goal.nothing_more")),
                    [new Piece((ref Html w) => w.Text(PlanText.Money(w, saved, g.Currency)))]) { Href = href },
            ];
        }
        else
            rows = [.. course.Moves.Take(LastPerGoal).Select(move => new ListRow(new Avatar(g.Name) { IconName = move.Amount > 0 ? Ic.Plus : Ic.Minus, Cat = cat },
                new Piece((ref Html w) => w.Text(Day(w, move.Day))),
                new Piece((ref Html w) => w.T("goal.by_you")),
                [new Piece((ref Html w) => MoneyText.Write(ref w, move.Amount, g.Currency, plusSign: true))]) { Href = href })];
        Tray(ref h, reached ? "goal.ready" : "goal.last", rows, "gz-last");
    }

    /// <summary>A phone: what was put aside lately over all goals, a row per day and currency.</summary>
    private void LastAll(ref Html h)
    {
        var days = view.Goals.SelectMany(g => Course(g).Moves.Select(m => (Goal: g, Move: m)))
            .GroupBy(x => (x.Move.Day, x.Goal.Currency)).OrderByDescending(x => x.Key.Day).ThenBy(x => x.Key.Currency, StringComparer.Ordinal)
            .Select(x => (x.Key.Day, x.Key.Currency, Parts: x.GroupBy(y => y.Goal.Id).Select(y => (y.First().Goal, Amount: y.Sum(z => z.Move.Amount))).Where(y => y.Amount != 0).ToList()))
            .Where(x => x.Parts.Count > 0).Take(LastOfAll).ToList();
        if (days.Count == 0) return;
        List<ListRow> rows = [.. days.Select(day =>
        {
            var sum = day.Parts.Sum(p => p.Amount);
            var most = day.Parts.MaxBy(p => Math.Abs(p.Amount)).Goal;
            return new ListRow(new Avatar(most.Name) { IconName = sum >= 0 ? Ic.Plus : Ic.Minus, Cat = Cat(most) },
                new Piece((ref Html w) => w.Text(Day(w, day.Day))),
                new Piece((ref Html w) =>
                {
                    var words = new List<string>(day.Parts.Count);
                    foreach (var p in day.Parts) words.Add(p.Goal.Name + " " + BudgetPieces.Short(w, p.Amount, day.Currency));
                    w.Text(string.Join(" · ", words));
                }),
                [new Piece((ref Html w) => MoneyText.Write(ref w, sum, day.Currency, plusSign: true))]) { Href = "/goals/" + most.Id };
        })];
        Tray(ref h, "goal.latest", rows, "gz-phone");
    }

    private static void Tray(ref Html h, string title, List<ListRow> rows, string cls)
    {
        h.Open(Tag.Div); h.Class("bg-block"u8); h.Class(cls);
        h.Open(Tag.H2); h.Class("bg-title"u8); h.Open(Tag.Span); h.T(title); h.Close(Tag.Span); h.Close(Tag.H2);
        h.Open(Tag.Div); h.Class("bg-tray"u8); h.Class("gz-moves"u8);
        new RowList([.. rows]).Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}
