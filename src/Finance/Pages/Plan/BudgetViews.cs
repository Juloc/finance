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
    private static readonly string[] Heights = [.. Enumerable.Range(0, 101).Select(n => "h-" + n.ToString(CultureInfo.InvariantCulture))];
    private static readonly string[] Bottoms = [.. Enumerable.Range(0, 101).Select(n => "b-" + n.ToString(CultureInfo.InvariantCulture))];
    private static readonly string[] Limits = [.. Enumerable.Range(0, 101).Select(n => "lim-" + n.ToString(CultureInfo.InvariantCulture))];

    private static int Percent(decimal value, decimal top) => value <= 0 || top <= 0 ? 0 : Math.Clamp((int)Math.Round(value * 100 / top, MidpointRounding.AwayFromZero), 1, 100);

    public static string Height(decimal value, decimal top) => Heights[Percent(value, top)];
    public static string Bottom(decimal value, decimal top) => Bottoms[Percent(value, top)];
    public static string Limit(decimal value, decimal top) => Limits[Percent(value, top)];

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
        Icon.Write(ref h, Badge.IconOf(tone)!);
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

    public static void Sign(ref Html h, string name, Guid id, BudgetSign sign) =>
        new Avatar(name) { IconName = sign.Icon is { } icon && IconSprite.Has(icon) ? icon : "chart", Cat = Colour(id, sign) }.Write(ref h);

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

/// <summary>One column of <see cref="LimitColumns"/>: its name under it, the limit of the period and what was spent.</summary>
internal readonly record struct LimitBar(string Name, decimal Limit, decimal Spent);

/// <summary>
/// Spent against the limit, one column a period: the limit pale behind, what was spent in front, the part over the limit red. A pointer on a column or a tap (focus, so no script) shows
/// its period and figures; a screen reader reads the same words.
/// </summary>
internal sealed class LimitColumns(IReadOnlyList<LimitBar> bars, string currency) : IComponent
{
    /// <summary>Columns of an amount alone, without a limit behind them (a month below zero has no column, its figure says it).</summary>
    public bool Plain { get; init; }

    public void Write(ref Html h)
    {
        var highest = bars.Max(b => Math.Max(b.Limit, b.Spent));
        var top = (decimal)ChartMath.TopWithRoom((double)highest, true);
        h.Open(Tag.Div); h.Class("lb"u8);
        h.Open(Tag.Div); h.Class("lb-y"u8); h.Set(Attr.Of("aria-hidden"), "true");
        foreach (var quarter in new[] { 3, 2, 1 }) { h.Open(Tag.Span); h.Text(PlanText.Number(h.Texts.Language == "de", top * quarter / 4, "#,##0")); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("lb-plot"u8);
        foreach (var bar in bars)
        {
            var words = Plain ? bar.Name + ": " + BudgetPieces.Short(h, bar.Spent, currency) : h.Plain(bar.Spent > bar.Limit ? "budget.tip_over" : "budget.tip").Replace("{period}", bar.Name, StringComparison.Ordinal)
                .Replace("{spent}", BudgetPieces.Short(h, bar.Spent, currency), StringComparison.Ordinal).Replace("{limit}", BudgetPieces.Short(h, bar.Limit, currency), StringComparison.Ordinal);
            h.Open(Tag.Span); h.Class("lb-col"u8); h.Set(Attr.Of("tabindex"), "0"); h.Set(Attr.AriaLabel, words);
            if (!Plain) { h.Open(Tag.I); h.Class("lb-limit"u8); h.Class(BudgetPieces.Height(bar.Limit, top)); h.Close(Tag.I); }
            var within = Plain ? bar.Spent : Math.Min(bar.Spent, bar.Limit);
            if (within > 0) { h.Open(Tag.I); h.Class("lb-out"u8); h.Class(BudgetPieces.Height(within, top)); h.Close(Tag.I); }
            if (!Plain && bar.Spent > bar.Limit) { h.Open(Tag.I); h.Class("lb-over"u8); h.Class(BudgetPieces.Bottom(within, top)); h.Class(BudgetPieces.Height(bar.Spent - within, top)); h.Close(Tag.I); }
            h.Open(Tag.Em); h.Class("lb-tip"u8); h.Set(Attr.Of("aria-hidden"), "true"); h.Text(words); h.Close(Tag.Em);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("lb-x"u8); h.Set(Attr.Of("aria-hidden"), "true");
        foreach (var bar in bars) { h.Open(Tag.Span); h.Text(bar.Name); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}

/// <summary>
/// Budgets (draft "Budgets A"): what is left of all budgets of one period large on top, the months of all monthly ones, a raised row per budget with its last periods, then the offers
/// and what others shared. Budgets of different periods or currencies are never added up: each group has its own figure and tray.
/// </summary>
internal sealed class BudgetsScreen(BudgetsView view, IReadOnlyList<BudgetOffer> offers, bool write) : IComponent
{
    private readonly record struct Group(string Period, string Currency, IReadOnlyList<BudgetRow> Items);

    public void Write(ref Html h)
    {
        h.Use(BudgetPieces.Css);
        var groups = view.Items.GroupBy(b => (b.Period, b.Currency)).OrderBy(g => Array.IndexOf(BudgetCycle.Periods, g.Key.Period)).ThenByDescending(g => g.Count())
            .Select(g => new Group(g.Key.Period, g.Key.Currency, [.. g])).ToList();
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
        else
        {
            new LimitColumns(bars, g.Currency).Write(ref h);
            h.Open(Tag.Div); h.Class("bg-legend"u8);
            foreach (var (cls, key) in new[] { ("bg-k-limit", "budget.legend_limit"), ("bg-k-out", "budget.legend_spent"), ("bg-k-over", "budget.legend_over") })
            {
                h.Open(Tag.Span); h.Open(Tag.I); h.Class(cls); h.Close(Tag.I); h.T(key); h.Close(Tag.Span);
            }
            h.Close(Tag.Div);
        }
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    private void Rows(ref Html h, Group g, bool several)
    {
        var months = g.Items.Select(b => view.Look!.Months.GetValueOrDefault(b.Id)).FirstOrDefault(m => m is { Count: > 0 });
        h.Open(Tag.Div); h.Class("bg-block"u8);
        Title(ref h, several ? h.Plain("budget.group." + g.Period) : h.Plain("budget.each"),
            months is null ? null : h.Plain("budget.columns").Replace("{from}", ColumnName(h, g.Period, months[0].Start), StringComparison.Ordinal).Replace("{to}", ColumnName(h, g.Period, months[^1].Start), StringComparison.Ordinal));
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
        BudgetPieces.Sign(ref h, b.Name, b.Id, sign);
        h.Open(Tag.Span); h.Class("bg-name"u8);
        h.Open(Tag.Span); h.Class("bg-who"u8); h.Text(b.Name); h.Close(Tag.Span);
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
        if (view.Look!.Months.TryGetValue(b.Id, out var months)) Mini(ref h, b, months, cat);
        h.Close(Tag.A);
        h.Close(Tag.Li);
    }

    /// <summary>The small columns of the last periods with the line of the limit; over it red.</summary>
    private static void Mini(ref Html h, BudgetRow b, IReadOnlyList<BudgetMonth> months, int cat)
    {
        var amount = PlanText.Num(b.Amount);
        var top = Math.Max(amount, months.Max(m => m.Spent));
        h.Open(Tag.Span); h.Class("bg-mini"u8); h.Class(PartCategory(cat)); h.Set(Attr.Of("aria-hidden"), "true");
        foreach (var m in months)
        {
            h.Open(Tag.Span); h.Class(BudgetPieces.Limit(amount, top));
            h.Open(Tag.I); h.Class(BudgetPieces.Height(m.Spent, top)); if (m.Spent > amount) h.Class("bg-over"u8); h.Close(Tag.I);
            h.Open(Tag.Em); h.Text(BudgetPieces.Initial(h, b.Period, m.Start)); h.Close(Tag.Em);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Span);
    }

    private static readonly string[] Categories = [.. Enumerable.Range(0, 10).Select(n => "cat-" + n.ToString(CultureInfo.InvariantCulture))];
    private static string PartCategory(int cat) => Categories[cat];

    private void Offers(ref Html h)
    {
        h.Open(Tag.Div); h.Class("bg-block"u8);
        Title(ref h, h.Plain("budget.proposals"));
        h.Open(Tag.Div); h.Class("bg-tray"u8);
        h.Open(Tag.Ul);
        foreach (var o in offers)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Div); h.Class("bg-offer"u8);
            BudgetPieces.Sign(ref h, o.Name, o.CategoryId, view.Look?.Categories.GetValueOrDefault(o.CategoryId) ?? new BudgetSign(null, null));
            h.Open(Tag.Span); h.Class("bg-name"u8);
            h.Open(Tag.Span); h.Class("bg-who"u8); h.Text(o.Name); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("bg-note"u8); h.T("budget.proposal_line", "amount", PlanText.Whole(h, o.Amount, o.Currency)); h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("bg-answers"u8);
            PostButton.Write(ref h, "/budgets", "budget.proposal_yes", ButtonKind.Tonal, Ic.Check, false, [("do", "accept"), ("categoryId", o.CategoryId.ToString("D"))]);
            PostButton.Write(ref h, "/budgets", "budget.proposal_no", ButtonKind.Quiet, Ic.X, false, [("do", "dismiss"), ("categoryId", o.CategoryId.ToString("D"))]);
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
