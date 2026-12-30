using System.Globalization;
using Base.Core;
using Base.Ui;
using Finance.Budgets;
using Finance.Shares;

namespace Finance.Pages;

/// <summary>The words and small pieces the pages of the budgets share (the accepted drafts "Budgets A" and "Budget A").</summary>
internal static class BudgetPieces
{
    public const string Css = "p/BudgetPages.css";
    /// <summary>A large figure in whole units ("52 €"); a sum under one unit keeps its cents, so it never reads as nothing.</summary>
    public static string Short(in Html h, decimal amount, string currency) =>
        amount != 0 && Math.Abs(amount) < 1 ? PlanText.Money(h, amount, currency) : PlanText.Whole(h, amount, currency);

    public static string Month(in Html h, DateOnly day) => h.Plain("booking.month." + day.Month.ToString(CultureInfo.InvariantCulture));

    /// <summary>"Aug.", "Juni": a month under a column.</summary>
    public static string ShortMonth(in Html h, DateOnly day)
    {
        var full = Month(h, day);
        return full.Length <= 4 ? full : full[..3] + ".";
    }

    /// <summary>What stands for a period under a column: its month, or its first day for periods that are no months.</summary>
    public static string PeriodName(in Html h, string period, DateOnly start) =>
        period is "monthly" ? ShortMonth(h, start) : period is "yearly" ? start.Year.ToString(CultureInfo.InvariantCulture)
        : start.Day.ToString(CultureInfo.InvariantCulture) + "." + start.Month.ToString(CultureInfo.InvariantCulture) + ".";

    public static string Initial(in Html h, string period, DateOnly start) =>
        period is "monthly" ? Month(h, start)[..1] : period is "yearly" ? (start.Year % 100).ToString("00", CultureInfo.InvariantCulture) : start.Day.ToString(CultureInfo.InvariantCulture);

    public static string Day(in Html h, DateOnly day) =>
        h.Plain("booking.short_day").Replace("{day}", day.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{month}", ShortMonth(h, day), StringComparison.Ordinal);

    /// <summary>"1. bis 31. Dezember", or with both months when the period spans two.</summary>
    public static string Span(in Html h, DateOnly from, DateOnly to)
    {
        var first = from.Month == to.Month && from.Year == to.Year ? from.Day.ToString(CultureInfo.InvariantCulture) + "."
            : from.Day.ToString(CultureInfo.InvariantCulture) + ". " + Month(h, from);
        return h.Plain("budget.span").Replace("{from}", first, StringComparison.Ordinal).Replace("{to}", to.Day.ToString(CultureInfo.InvariantCulture) + ". " + Month(h, to), StringComparison.Ordinal);
    }

    public static void Tag(ref Html h, string tone, string words)
    {
        h.Open(Base.Ui.Tag.Span); h.Class("badge"u8); h.Class(tone);
        Icon.Write(ref h, tone == "ok" ? Ic.Check : Badge.IconOf(tone)!);
        h.Text(words);
        h.Close(Base.Ui.Tag.Span);
    }

    /// <summary>"drüber", "knapp", "gut" from the state the app has; none while a rate is missing.</summary>
    public static void State(ref Html h, string state)
    {
        if (state == "over") Tag(ref h, "danger", h.Plain("budget.state_over"));
        else if (state == "near") Tag(ref h, "warn", h.Plain("budget.state_near"));
        else if (state == "ok") Tag(ref h, "ok", h.Plain("budget.state_ok"));
    }

    public static void Sign(ref Html h, string name, Guid id, BudgetSign sign, AvatarSize size = AvatarSize.Tray) =>
        new Avatar(name) { IconName = sign.Icon is { } icon && IconSprite.Has(icon) ? icon : "chart", Cat = Colour(id, sign), Size = size }.Write(ref h);

    public static int Colour(Guid id, BudgetSign sign) => sign.Cat ?? (id.GetHashCode() & 0x7fffffff) % 10;

    /// <summary>What a budget says beside its figure: the carry, what was left out, a missing rate.</summary>
    public static void Notes(ref Html h, BudgetRow b)
    {
        var carried = PlanText.Num(b.CarriedIn);
        if (carried == 0 && b.OtherCurrencies.Count == 0 && b.State != "unknown" && b.IsActive) return;
        h.Open(Base.Ui.Tag.Span); h.Class("bg-note"u8);
        var first = true;
        if (!b.IsActive) { PlanText.Dot(ref h, ref first); h.T("budget.paused"); }
        if (carried != 0) { PlanText.Dot(ref h, ref first); h.T("budget.carry_in", "amount", PlanText.Money(h, carried, b.Currency)); }
        foreach (var o in b.OtherCurrencies) { PlanText.Dot(ref h, ref first); h.T(o.Bookings == 1 ? "budget.other.one" : "budget.other.other", ("n", o.Bookings.ToString(CultureInfo.InvariantCulture)), ("currency", o.Currency)); }
        if (b.State == "unknown") { PlanText.Dot(ref h, ref first); h.T("budget.unknown"); }
        h.Close(Base.Ui.Tag.Span);
    }

    public static void Meter(ref Html h, BudgetRow b, int cat)
    {
        var (spent, effective) = (PlanText.Num(b.Spent), PlanText.Num(b.Effective));
        new Meter((double)spent, effective > 0 ? (double)effective : 1)
        {
            Cat = cat, Tone = b.State == "over" ? "danger" : "", LabelKey = "budget.used",
            Text = h.Plain("budget.of").Replace("{spent}", Short(h, spent, b.Currency), StringComparison.Ordinal).Replace("{effective}", Short(h, effective, b.Currency), StringComparison.Ordinal),
        }.Write(ref h);
    }
}

/// <summary>One column of <see cref="LimitChart"/>: its name under it, the limit of the period (zero: there was none) and what was spent.</summary>
internal readonly record struct LimitBar(string Name, decimal Limit, decimal Spent);

/// <summary>The name of the dashed line of a chart, at the right above it.</summary>
internal static class LineName
{
    public static void Write(ref Html h, string name)
    {
        h.Use("p/LineName.css");
        h.Open(Tag.P); h.Class("ln-name"u8); h.Set(Attr.AriaHidden, "true"); h.Text(name); h.Close(Tag.P);
    }
}

/// <summary>
/// Spent against the limit, one column a period, drawn by the base's chart: what was spent, what was over the limit red on top of it, and the limit of the latest period as a line across.
/// </summary>
internal sealed class LimitChart(string id, IReadOnlyList<LimitBar> bars, int height, int? cat = null) : IComponent
{
    public void Write(ref Html h)
    {
        var points = new Base.Ui.ChartPoint[bars.Count];
        var limit = 0m;
        for (var i = 0; i < points.Length; i++)
        {
            var bar = bars[i];
            var within = bar.Limit > 0 ? Math.Min(bar.Spent, bar.Limit) : bar.Spent;
            points[i] = new(bar.Name, [(double)Math.Max(0, within), (double)Math.Max(0, bar.Spent - within)]);
            if (bar.Limit > 0) limit = bar.Limit;
        }
        var german = h.Texts.Language == "de";
        h.Open(Tag.Div); h.Class("bg-chart"u8);
        // the name of the line stands above the chart: on it, it would cover the first column
        if (limit > 0) LineName.Write(ref h, h.Plain("budget.legend_limit") + " " + PlanText.Number(german, limit, "#,##0"));
        new Chart(id, [ChartSeries.Keyed("budget.legend_spent") with { Cat = cat ?? 5 }, ChartSeries.Keyed("budget.legend_over", -1, "danger")], points)
        {
            Bare = true, Kind = ChartKind.BarsStacked, Form = PartForm.B, Height = height, Targets = limit > 0 ? [ChartTarget.Keyed("budget.legend_limit", (double)limit)] : null,
            Format = v => PlanText.Number(german, (decimal)v, "#,##0"),
        }.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>
/// Budgets (draft "Budgets A"): what is left of all budgets of one period large on top, the months of all monthly ones, a raised row per budget with its last periods, then the offers
/// and what others shared. Budgets of different periods or currencies are never added up: each group has its own figure and tray.
/// </summary>
internal sealed class BudgetsScreen(BudgetsView view, IReadOnlyList<BudgetOffer> offers, bool write, Finance.Banks.BankPictures pictures) : IComponent
{
    private readonly record struct Group(string Period, string Currency, IReadOnlyList<BudgetRow> Items);

    public void Write(ref Html h)
    {
        h.Use(BudgetPieces.Css);
        var groups = view.Items.GroupBy(b => (b.Period, b.Currency)).OrderBy(g => Array.IndexOf(BudgetCycle.Periods, g.Key.Period)).ThenByDescending(g => g.Count())
            .Select(g => new Group(g.Key.Period, g.Key.Currency, BudgetOrder.ByUrgency(g))).ToList();
        h.Open(Tag.Div); h.Class("bg"u8); if (groups.Count == 0) h.Class("bg-one"u8);
        if (groups.Count > 0)
        {
            h.Open(Tag.Div); h.Class("bg-col"u8); h.Class("bg-head"u8);
            foreach (var g in groups) if (g.Items.Any(b => b.IsActive)) Total(ref h, g, groups.Count > 1);
            if (groups.FirstOrDefault(g => g.Period == "monthly") is { Items: not null } monthly) Months(ref h, monthly);
            h.Close(Tag.Div);
        }
        h.Open(Tag.Div); h.Class("bg-col"u8); h.Class("bg-list"u8);
        foreach (var g in groups) Rows(ref h, g, groups.Count > 1);
        if (write && offers.Count > 0) Offers(ref h);
        if (view.Shared.Count > 0) Shared(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private static void Title(ref Html h, string title, string? right = null)
    {
        h.Open(Tag.H2); h.Class("bg-title"u8);
        h.Open(Tag.Span); h.Text(title); h.Close(Tag.Span);
        if (right is not null) { h.Open(Tag.Span); h.Class("bg-right"u8); h.Text(right); h.Close(Tag.Span); }
        h.Close(Tag.H2);
    }

    private void Total(ref Html h, Group g, bool several)
    {
        var items = g.Items.Where(b => b.IsActive).ToList();
        var limit = items.Sum(b => PlanText.Num(b.Effective));
        var spent = items.Sum(b => PlanText.Num(b.Spent));
        var left = limit - spent;
        var days = items.Select(b => b.DaysLeft).Distinct().Count() == 1 ? items[0].DaysLeft : (int?)null;
        h.Open(Tag.Div); h.Class("bg-block"u8);
        Title(ref h, g.Period == "monthly" && !several ? BudgetPieces.Month(h, items[0].PeriodStart)
            : h.Plain("budget.group." + g.Period) + (view.Items.Select(b => b.Currency).Distinct().Count() > 1 ? " · " + g.Currency : ""));
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("bg-total"u8);
        h.Open(Tag.Div); h.Class("bg-big"u8);
        h.Open(Tag.B); if (left < 0) h.Class("bg-red"u8); h.Text(BudgetPieces.Short(h, Math.Abs(left), g.Currency)); h.Close(Tag.B);
        h.Open(Tag.Span);
        if (left < 0) { h.Class("bg-red"u8); h.T("budget.over_word"); }
        else if (days is null or <= 0) h.T("budget.left_word");
        else
        {
            h.T(days == 1 ? "budget.left_one" : "budget.left_days", "days", days.Value.ToString(CultureInfo.InvariantCulture));
            if (left > 0) { h.Text(", "); h.T("budget.per_day_short", "amount", BudgetPieces.Short(h, Math.Round(left / days.Value, 2, MidpointRounding.AwayFromZero), g.Currency)); }
        }
        h.Close(Tag.Span);
        h.Close(Tag.Div);
        new Meter((double)Math.Max(0, spent), limit > 0 ? (double)limit : 1)
        {
            Tone = left < 0 ? "danger" : "", LabelText = items.Count == 1 ? h.Plain("budget.used") : h.Plain("budget.used_all").Replace("{n}", items.Count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
            Text = h.Plain("budget.of").Replace("{spent}", BudgetPieces.Short(h, spent, g.Currency), StringComparison.Ordinal).Replace("{effective}", BudgetPieces.Short(h, limit, g.Currency), StringComparison.Ordinal),
        }.Write(ref h);
        h.Open(Tag.Div); h.Class("bg-tags"u8);
        foreach (var (state, tone, key) in new[] { ("over", "danger", "budget.tag_over"), ("near", "warn", "budget.tag_near"), ("ok", "ok", "budget.tag_ok") })
            if (items.Count(b => b.State == state) is var n && n > 0) BudgetPieces.Tag(ref h, tone, h.Plain(key).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        if (items.Any(b => b.State == "unknown" || b.OtherCurrencies.Count > 0)) { h.Open(Tag.Span); h.Class("bg-note"u8); h.T("budget.unknown"); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    /// <summary>The monthly budgets added up per month, the current one last.</summary>
    private void Months(ref Html h, Group g)
    {
        var items = g.Items.Where(b => b.IsActive && view.Look!.Months.ContainsKey(b.Id)).ToList();
        if (items.Count == 0) return;
        var current = items.Max(b => b.PeriodStart);
        List<LimitBar> bars = [];
        for (var i = BudgetStore.PageHistory; i >= 0; i--)
        {
            var start = current.AddMonths(-i);
            var (limit, spent) = (0m, 0m);
            foreach (var b in items)
                if (view.Look!.Months[b.Id].FirstOrDefault(m => m.Start == start) is { Ran: true } month) { limit += PlanText.Num(b.Amount); spent += month.Spent; }
            bars.Add(new(BudgetPieces.ShortMonth(h, start), limit, spent));
        }
        h.Open(Tag.Div); h.Class("bg-block"u8);
        Title(ref h, h.Plain("budget.history_all"));
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8);
        if (bars.All(b => b.Spent == 0)) new EmptyState(Ic.Clock, "budget.history_none") { Compact = true }.Write(ref h);
        else new LimitChart("budget-months-" + g.Currency, bars, 200).Write(ref h);
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    private void Rows(ref Html h, Group g, bool several)
    {
        var months = g.Items.Select(b => view.Look!.Months.GetValueOrDefault(b.Id)).FirstOrDefault(m => m is { Count: > 0 });
        h.Open(Tag.Div); h.Class("bg-block"u8);
        Title(ref h, several ? h.Plain("budget.group." + g.Period) : h.Plain("budget.each"),
            months is null || g.Period == "project" ? null : h.Plain("budget.columns").Replace("{from}", ColumnName(h, g.Period, months[0].Start), StringComparison.Ordinal).Replace("{to}", ColumnName(h, g.Period, months[^1].Start), StringComparison.Ordinal));
        h.Open(Tag.Div); h.Class("bg-tray"u8);
        h.Open(Tag.Ul);
        foreach (var b in g.Items) Row(ref h, b);
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private static string ColumnName(in Html h, string period, DateOnly start) => period == "monthly" ? BudgetPieces.Month(h, start) : BudgetPieces.PeriodName(h, period, start);

    private void Row(ref Html h, BudgetRow b)
    {
        var sign = view.Look!.Signs.GetValueOrDefault(b.Id) ?? new BudgetSign(null, null);
        var cat = BudgetPieces.Colour(b.Id, sign);
        var left = PlanText.Num(b.Left);
        h.Open(Tag.Li);
        h.Open(Tag.A); h.Class("bg-row"u8); h.SetUrl(Attr.Href, "/budgets/", b.Id);
        h.Open(Tag.Span); h.Class("bg-sign"u8); BudgetPieces.Sign(ref h, b.Name, b.Id, sign); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("bg-name"u8);
        h.Open(Tag.Span); h.Class("bg-who"u8); h.Text(b.Name); new AccountMarks(b.Scope.Accounts, view.Look!.Faces, pictures).Write(ref h); h.Close(Tag.Span);
        BudgetPieces.State(ref h, b.State);
        BudgetPieces.Notes(ref h, b);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("bg-rest"u8);
        h.Open(Tag.B); if (left < 0) h.Class("bg-red"u8);
        h.T(left < 0 ? "budget.row_over" : "budget.row_left", "amount", BudgetPieces.Short(h, Math.Abs(left), b.Currency));
        h.Close(Tag.B);
        if (b.PerDay is { } perDay) { h.Open(Tag.Span); h.T("budget.per_day_short", "amount", PlanText.Money(h, PlanText.Num(perDay), b.Currency)); h.Close(Tag.Span); }
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("bg-bar"u8); BudgetPieces.Meter(ref h, b, cat); h.Close(Tag.Span);
        // a project has no earlier periods: its span stands where the others show them
        if (b.Period == "project") { h.Open(Tag.Span); h.Class("bg-mini"u8); h.Class("bg-note"u8); h.Text(BudgetPieces.Span(h, b.PeriodStart, b.PeriodEnd)); h.Close(Tag.Span); }
        else if (view.Look!.Months.TryGetValue(b.Id, out var months)) Mini(ref h, b, months, cat);
        h.Close(Tag.A);
        h.Close(Tag.Li);
    }

    /// <summary>The small columns of the last periods, in the colour of the budget; what is over the limit the tag and the figure beside them say.</summary>
    private static void Mini(ref Html h, BudgetRow b, IReadOnlyList<BudgetMonth> months, int cat)
    {
        var values = new double[months.Count];
        var moments = new SparkMoment[months.Count];
        for (var i = 0; i < values.Length; i++)
        {
            var m = months[i];
            values[i] = (double)m.Spent;
            var at = b.Period is "monthly" or "pay_cycle" ? BudgetPieces.ShortMonth(h, m.Start) : BudgetPieces.Initial(h, b.Period, m.Start);
            moments[i] = new(at, PlanText.Money(h, m.Spent, b.Currency), ColumnName(h, b.Period, m.Start));
        }
        h.Open(Tag.Span); h.Class("bg-mini"u8);
        new Spark(values) { Form = PartForm.B, Cat = cat, LabelKey = "budget.spark_label", Moments = moments }.Write(ref h);
        h.Close(Tag.Span);
    }

    private void Offers(ref Html h)
    {
        h.Open(Tag.Div); h.Class("bg-block"u8);
        Title(ref h, h.Plain(offers.Count == 1 ? "budget.proposal_one" : "budget.proposals"));
        h.Open(Tag.Div); h.Class("bg-tray"u8);
        h.Open(Tag.Ul);
        foreach (var o in offers)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Div); h.Class("bg-offer"u8);
            BudgetPieces.Sign(ref h, o.Name, o.CategoryId, o.Sign);
            h.Open(Tag.Span); h.Class("bg-name"u8);
            h.Open(Tag.Span); h.Class("bg-who"u8); h.Text(o.Name); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("bg-note"u8); h.T("budget.proposal_line", ("amount", PlanText.Whole(h, o.Amount, o.Currency)), ("usual", PlanText.Whole(h, o.Usual, o.Currency))); h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("bg-answers"u8);
            new PostButton("/budgets", "budget.proposal_yes") { IconName = Ic.Check, Mini = true, Fields = [("do", "accept"), ("categoryId", o.CategoryId.ToString("D"))] }.Write(ref h);
            new PostButton("/budgets", "budget.proposal_no") { Kind = ButtonKind.Quiet, IconName = Ic.X, Mini = true, Fields = [("do", "dismiss"), ("categoryId", o.CategoryId.ToString("D"))] }.Write(ref h);
            h.Close(Tag.Span);
            h.Close(Tag.Div);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    /// <summary>"Geteilt mit mir": a full budget of somebody else with what is left (read only), a partial one with its name and period only.</summary>
    private void Shared(ref Html h)
    {
        h.Open(Tag.Div); h.Class("bg-block"u8);
        Title(ref h, h.Plain("accounts.shared"));
        h.Open(Tag.Div); h.Class("bg-tray"u8);
        h.Open(Tag.Ul);
        foreach (var b in view.Shared)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Div); h.Class("bg-offer"u8);
            BudgetPieces.Sign(ref h, b.Name, b.Id, new BudgetSign(null, null));
            h.Open(Tag.Span); h.Class("bg-name"u8);
            h.Open(Tag.Span); h.Class("bg-who"u8); h.Text(b.Name); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("bg-note"u8);
            h.T("accounts.shared_by", "name", b.Owner); h.Text(" · "); h.T("budget.period." + b.Period);
            if (b.Visibility != "full") { h.Text(" · "); h.T("share.partial_plan"); }
            h.Close(Tag.Span);
            h.Close(Tag.Span);
            if (b.Visibility == "full" && b.Left is { } left && b.Currency is { } currency)
            {
                h.Open(Tag.Span); h.Class("bg-rest"u8); h.Open(Tag.B); h.Text(PlanText.Money(h, PlanText.Num(left), currency)); h.Close(Tag.B); h.Close(Tag.Span);
            }
            h.Close(Tag.Div);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}
