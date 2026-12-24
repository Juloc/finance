using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Analysis;
using Finance.Bookings;
using Finance.Categories;
using Finance.Rates;
using Finance.Services;

namespace Finance.Pages;

/// <summary>Analyse is one place with three pages: Auswertung, Sammlungen and Steuern. The capsule on top of each says which one this is (the draft, M6 of docs/MOVE-1.0.md). Steuern is always in it; the page itself says when the assistant is off.</summary>
public sealed class AnalysisCapsule(string current) : IComponent
{
    public void Write(ref Html h) =>
        new Capsule("analysis.title", new NavLink("/analysis", "analysis.tab", current == "analysis"), new NavLink("/collections", "collections.title", current == "collections"), new NavLink("/tax", "tax.title", current == "tax")).Write(ref h);
}

/// <summary>
/// Analyse › Auswertung (PAGES.md, the accepted draft): the month with what is left over, the sentence against the month before, twelve months as a picture, what it went on by category (a row opens in place), the largest bookings and what
/// differs from the month before. The period, the accounts and the collection are in the address. A heavy page by the owner's choice (decision 7): it computes everything for the request and shows it at once, never cached; it declares the budget below.
/// </summary>
// the trips are the stopgap of the wrappers: the categories, the rows, the rate book, the accounts and the names are read on connections of their own (every one counts); M7 brings it to a handful
[Page("/analysis/{q?}", FinanzenHost.Perm.Read)]
[Budget(Calls = 1, Trips = 20, Kb = 150, Ms = 150)]
public sealed class AnalysisPage(ReadAnalysisView read, TimeProvider time) : Page
{
    private AnalysisAddress _address = new();
    private AnalysisView _view = null!;
    private DateOnly _today;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _address = AnalysisAddress.Read(c.Route("q"));
        _today = AnalysisService.Today(time);
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, _address.Ask());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("analysis.title").HeadUnseen().Layout("stack");
        page.Add(new AnalysisCapsule("analysis"));
        var choose = "?q=" + Uri.EscapeDataString(_address.Segment());
        var keys = new List<IComponent>();
        if (_write) keys.Add(new LinkButton("/analysis/choose/export" + choose, "analysis.export", ButtonKind.Primary) { IconName = "download", Dialog = true });
        keys.Add(new LinkButton("/analysis/choose/period" + choose, "analysis.period_label", ButtonKind.Quiet) { IconName = Ic.Calendar, Dialog = true });
        page.Add(new ActionBar(null, null, [.. keys]));
        if (_view.Look is not { } look)
        {
            page.Add(new Notice("warn", new T("err.analysis.no_pay_day")));
            return;
        }
        if (look.Months.All(m => m.N == 0) && look.Categories.Count == 0 && look.Pending == 0 && look.Figures.Income.Amount == 0)
        {
            page.Add(new Card(null, new EmptyState(Ic.Search, "analysis.empty.title", "analysis.empty.text")));
            return;
        }
        page.Add(new AnalysisBody(look, _view, _address, _today));
    }
}

/// <summary>The three columns: the month, what it went on, and what stands out. One under the other on a phone.</summary>
internal sealed class AnalysisBody(AnalysisLookData look, AnalysisView view, AnalysisAddress address, DateOnly today) : IComponent
{
    public void Write(ref Html h)
    {
        var words = new AnalysisWords(h.Texts.Language == "de", look, view);
        h.Open(Tag.Div); h.Class("an-grid"u8);
        new AnalysisMonthCard(look, view, address, today, words).Write(ref h);
        h.Open(Tag.Div); h.Class("an-col"u8);
        new AnalysisWhat(look, address, words).Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("an-col"u8); h.Class("an-right"u8);
        new AnalysisLargest(look, address, words).Write(ref h);
        new AnalysisDiffers(look, words).Write(ref h);
        new AnalysisMerchants(look, address, words).Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}

/// <summary>The names and the look of what the page shows: categories with their mark and colour, merchants, months and days in words, money.</summary>
internal sealed class AnalysisWords(bool german, AnalysisLookData look, AnalysisView view)
{
    private readonly Dictionary<Guid, Category> _categories = view.Categories.ToDictionary(c => c.Id);
    private readonly Dictionary<Guid, string> _merchants = view.Merchants.ToDictionary(m => m.Id, m => m.Name);

    public string Currency => look.Currency;

    public string Whole(decimal amount) => PlanText.Whole(german ? "de" : "en", amount, look.Currency);

    public string Exact(decimal amount, string? currency = null) => PlanText.Money(german, amount, currency ?? look.Currency);

    public Category? CategoryOf(Guid? id) => id is { } g && _categories.TryGetValue(g, out var c) ? c : null;

    public string? Merchant(Guid? id) => id is { } g && _merchants.TryGetValue(g, out var n) ? n : null;

    public void CategoryName(ref Html h, Guid? id)
    {
        if (CategoryOf(id) is { } c) h.Text(c.Name); else h.T("analysis.no_category");
    }

    public void Mark(ref Html h, Guid? id)
    {
        var c = CategoryOf(id);
        var parent = c is { ParentId: { } p } ? CategoryOf(p) : null;
        var icon = c?.Icon ?? parent?.Icon ?? Sym.Tag;
        new Avatar(c?.Name ?? "") { IconName = IconSprite.Has(icon) ? icon : Sym.Tag, Cat = c?.Color ?? parent?.Color ?? 0, Square = true }.Write(ref h);
    }

    public int Color(Guid? id)
    {
        var c = CategoryOf(id);
        return c?.Color ?? (c is { ParentId: { } p } ? CategoryOf(p)?.Color : null) ?? 0;
    }

    public static string Month(in Html h, int month) => h.Plain("analysis.month" + month.ToString(CultureInfo.InvariantCulture));

    public static string Short(in Html h, int month) => h.Plain("analysis.mon" + month.ToString(CultureInfo.InvariantCulture));

    /// <summary>"1. Dez." ("1 Dec").</summary>
    public static string Day(in Html h, DateOnly day) => h.Plain("analysis.day").Replace("{day}", day.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{month}", Short(h, day.Month), StringComparison.Ordinal);

    /// <summary>How the change against the time before reads: an arrow and "25 € mehr", or "wie im Nov.".</summary>
    public void Word(ref Html h, decimal now, decimal before)
    {
        var diff = now - before;
        h.Open(Tag.Span); h.Class("an-word"u8);
        if (Math.Abs(diff) < 0.5m)
        {
            h.Class("an-same"u8);
            if (look.Previous is { Kind: "month" } p) h.T("analysis.same_month", "month", Short(h, p.From.Month)); else h.T("analysis.same_before");
        }
        else
        {
            h.Class(diff > 0 ? "an-bad" : "an-good");
            Icon.Write(ref h, diff > 0 ? "arrow-up" : "arrow-down");
            h.T(diff > 0 ? "analysis.more" : "analysis.less", "amount", Whole(Math.Abs(diff)));
        }
        h.Close(Tag.Span);
    }
}

/// <summary>Opens and closes a part of the right columns: its name above a set-in tray of raised rows.</summary>
internal static class AnalysisTray
{
    public static void Open(ref Html h, string titleKey)
    {
        h.Open(Tag.Section); h.Class("an-part"u8);
        h.Open(Tag.H2); h.Class("an-h"u8); h.T(titleKey); h.Close(Tag.H2);
        h.Open(Tag.Ul); h.Class("an-tray"u8);
    }

    public static void Close(ref Html h, string? moreHref = null, string? moreKey = null)
    {
        h.Close(Tag.Ul);
        if (moreHref is not null) { h.Open(Tag.A); h.Class("an-more"u8); h.Set(Attr.Href, moreHref); h.T(moreKey!); Icon.Write(ref h, Ic.Right); h.Close(Tag.A); }
        h.Close(Tag.Section);
    }
}

/// <summary>The first card: the period with its arrows, what is left over, the sentence against the time before, three figures and the twelve months.</summary>
internal sealed class AnalysisMonthCard(AnalysisLookData look, AnalysisView view, AnalysisAddress a, DateOnly today, AnalysisWords words) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8); h.Class("an-held"u8);
        Head(ref h);
        Big(ref h);
        Sentence(ref h);
        Figures(ref h);
        new AnalysisPicture(look, a, today, words).Write(ref h);
        Notes(ref h);
        h.Close(Tag.Section);
    }

    /// <summary>‹ December 2026 ›: the arrows lead to the period before and after; the one after is off while the period is not over. A rolling or own period has none.</summary>
    private void Head(ref Html h)
    {
        var p = look.Period;
        var stepping = a.Period is "month" or "quarter" or "year" or "pay_cycle";
        h.Open(Tag.Div); h.Class("an-step"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "analysis.period_label");
        if (stepping) AnalysisControls.Arrow(ref h, (a with { At = p.From.AddDays(-1) }).Href(), "analysis.previous", Ic.Left);
        h.Open(Tag.B);
        switch (a.Period)
        {
            case "month": h.Text(AnalysisWords.Month(h, p.From.Month)); h.Text(" "); h.Number(p.From.Year); break;
            case "quarter": h.T("period.quarter_short", ("q", (p.From.Month - 1) / 3 + 1), ("year", p.From.Year)); break;
            case "year": h.Number(p.From.Year); break;
            default: h.Text(PlanText.Period(p.From, p.To)); break;
        }
        h.Close(Tag.B);
        if (stepping) AnalysisControls.Arrow(ref h, p.To < today ? (a with { At = p.To.AddDays(1) }).Href() : null, "analysis.next", Ic.Right);
        h.Close(Tag.Div);
        if (a.Collection is not null || a.Accounts is { Length: > 0 })
        {
            var chips = new List<Chip>();
            if (a.Accounts is { Length: var n and > 0 }) chips.Add(new Chip("/analysis/choose/period?q=" + Uri.EscapeDataString(a.Segment()), null, true, h.Plain(n == 1 ? "analysis.accounts.one" : "analysis.accounts.other").Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), Ic.Sliders));
            if (a.Collection is not null) chips.Add(new Chip((a with { Collection = null }).Href(), null, true, view.CollectionName ?? "?", Ic.X));
            new Chips("analysis.period_label", [.. chips]).Write(ref h);
        }
    }

    private void Big(ref Html h)
    {
        var left = look.Figures.Saved;
        var short_ = left.Amount < 0;
        h.Open(Tag.Div); h.Class("an-big"u8); h.Class(short_ ? "an-bad" : "an-good");
        h.Open(Tag.B); h.Text(left.Complete ? words.Whole(Math.Abs(left.Amount)) : "–"); h.Close(Tag.B);
        h.Open(Tag.Span); h.T(short_ ? "analysis.over" : "analysis.left"); h.Close(Tag.Span);
        h.Close(Tag.Div);
    }

    /// <summary>"Ausgegeben 1.486 €, das sind 172 € weniger als im November bis zum 24.": a running period is compared with the same days of the one before, and the words say so.</summary>
    private void Sentence(ref Html h)
    {
        var spent = look.Figures.Spending;
        h.Open(Tag.P); h.Class("an-sentence"u8);
        h.T("analysis.spent", "amount", words.Whole(spent.Amount));
        if (look.Previous is { } before && look.Before is { } was && spent.Complete && was.Spending.Complete)
        {
            var diff = spent.Amount - was.Spending.Amount;
            h.Text(", ");
            if (Math.Abs(diff) < 0.5m) h.T("analysis.as_much");
            else
            {
                h.T("analysis.that_is"); h.Text(" ");
                h.Open(Tag.B); h.Class(diff > 0 ? "an-bad" : "an-good"); h.T(diff > 0 ? "analysis.more" : "analysis.less", "amount", words.Whole(Math.Abs(diff))); h.Close(Tag.B);
            }
            h.Text(" ");
            var kind = look.Period.Kind;
            var more = Math.Abs(diff) >= 0.5m;
            if (kind == "month") h.T(more ? "analysis.than_month" : "analysis.as_month", "month", AnalysisWords.Month(h, before.From.Month));
            else h.T((more ? "analysis.than." : "analysis.as.") + kind);
            if (look.Period.Partial)
            {
                h.Text(" ");
                if (kind == "month") h.T("analysis.upto_day", "day", before.Through.Day.ToString(CultureInfo.InvariantCulture)); else h.T("analysis.upto_same");
            }
        }
        if (!(look.Period.Partial && look.Period.Kind == "month" && look.Previous is not null && h.Texts.Language == "de")) h.Text(".");      // "bis zum 24." has its dot already
        h.Close(Tag.P);
    }

    private void Figures(ref Html h)
    {
        var f = look.Figures;
        h.Open(Tag.Div); h.Class("an-three"u8);
        Figure(ref h, "analysis.income", words.Whole(f.Income.Amount), AnalysisLinks.Bookings(look.Period, a, "in"));
        Figure(ref h, "analysis.spending", words.Whole(f.Spending.Amount), AnalysisLinks.Bookings(look.Period, a, "out", notSavings: true));
        if (a.Period == "month")
        {
            // the other months of the picture that are over and hold something
            var shown = new DateOnly(look.Period.From.Year, look.Period.From.Month, 1);
            var others = look.Months.Where(m => m.N > 0 && m.Month != shown && m.Month < new DateOnly(today.Year, today.Month, 1)).ToList();
            if (others.Count > 0) Figure(ref h, "analysis.usual", words.Whole(others.Average(m => m.Spending)), null);
        }
        else if (look.Period.Through.DayNumber - look.Period.From.DayNumber >= 59)
            Figure(ref h, "analysis.a_month", words.Whole(f.Spending.Amount * 30.4375m / (look.Period.Through.DayNumber - look.Period.From.DayNumber + 1)), null);
        h.Close(Tag.Div);
    }

    private static void Figure(ref Html h, string labelKey, string amount, string? href)
    {
        if (href is null) h.Open(Tag.Div); else { h.Open(Tag.A); h.Set(Attr.Href, href); }
        h.Open(Tag.Span); h.T(labelKey); h.Close(Tag.Span);
        h.Open(Tag.B); h.Text(amount); h.Close(Tag.B);
        h.Close(href is null ? Tag.Div : Tag.A);
    }

    /// <summary>What was put aside and the rate, what loans were paid down by, and what the figures leave out.</summary>
    private void Notes(ref Html h)
    {
        var f = look.Figures;
        h.Open(Tag.Div); h.Class("an-notes"u8);
        if (f.SetAside.Complete && f.SetAside.Amount != 0)
        {
            h.Open(Tag.P); h.T("analysis.set_aside"); h.Text(" "); h.Text(words.Whole(f.SetAside.Amount)); h.Close(Tag.P);
        }
        if (f.Rate is { } r && r >= -1m && r > 0) { h.Open(Tag.P); h.T("analysis.rate"); h.Text(" "); h.Percent((double)r); h.Close(Tag.P); }
        if (f.Debt is { } debt) { h.Open(Tag.P); h.T("analysis.debt_paid"); h.Text(" "); h.Text(words.Whole(debt.Amount)); h.Close(Tag.P); }
        if (look.Missing.Count > 0) { h.Open(Tag.P); h.T("analysis.incomplete", "what", WealthText.Missing(h.Texts, look.Missing.ToDictionary(m => m, _ => 1))); h.Close(Tag.P); }
        if (look.Pending > 0) { h.Open(Tag.P); h.Plural("analysis.pending", (int)Math.Min(look.Pending, int.MaxValue)); h.Close(Tag.P); }
        h.Close(Tag.Div);
    }
}

/// <summary>
/// The twelve months: income as the pale column, spending in front of it, what went out beyond the income red. Each month is a link that opens it; a pointer (and with script a finger) shows its name and figures. Drawn by the server, so it
/// stands without script.
/// </summary>
internal sealed class AnalysisPicture(AnalysisLookData look, AnalysisAddress a, DateOnly today, AnalysisWords words) : IComponent
{
    private static readonly Attr Anchor = Attr.Of("text-anchor"), Baseline = Attr.Of("dominant-baseline");

    public void Write(ref Html h)
    {
        var highest = look.Months.Max(m => Math.Max(m.Income, m.Spending));
        var step = Step(highest / 4m);
        var top = step * 4;
        var german = h.Texts.Language == "de";
        h.Open(Tag.Figure); h.Class("an-pic"u8);
        h.Open(Tag.Div); h.Class("an-in"u8);
        h.Open(Tag.Svg); h.Class("an-axis"u8); h.Set(Attr.AriaHidden, "true");
        for (var i = 1; i <= 3; i++)
        {
            h.Open(Tag.SvgText); h.Set(Attr.X, "100%"); h.Set(Attr.Y, Pct(100 - i * 25)); h.Set(Anchor, "end"); h.Set(Baseline, "middle");
            h.Text(PlanText.Number(german, step * i, "#,##0")); h.Close(Tag.SvgText);
        }
        h.Close(Tag.Svg);
        h.Open(Tag.Div); h.Class("an-plot"u8);
        h.Open(Tag.Div); h.Class("an-months"u8);
        for (var i = 0; i < look.Months.Count; i++) Month(ref h, look.Months[i], i, top);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("an-x"u8); h.Set(Attr.AriaHidden, "true");
        foreach (var m in look.Months) { h.Open(Tag.Span); if (Shown(m)) h.Class("an-on"u8); h.Text(AnalysisWords.Short(h, m.Month.Month)); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Close(Tag.Figure);
        h.Open(Tag.Div); h.Class("an-legend"u8);
        Key(ref h, "an-k-in", "analysis.income");
        Key(ref h, "an-k-out", "analysis.spending");
        Key(ref h, "an-k-over", "analysis.over_legend");
        h.Close(Tag.Div);
    }

    private static void Key(ref Html h, string kind, string textKey)
    {
        h.Open(Tag.Span); h.Open(Tag.I); h.Class(kind); h.Close(Tag.I); h.T(textKey); h.Close(Tag.Span);
    }

    private bool Shown(LookMonth m) => m.Month <= look.Period.Through && m.Month.AddMonths(1) > look.Period.From;

    private void Month(ref Html h, LookMonth m, int index, decimal top)
    {
        var name = AnalysisWords.Month(h, m.Month.Month) + " " + m.Month.Year.ToString(CultureInfo.InvariantCulture);
        var income = h.Plain("analysis.income") + " " + words.Whole(m.Income);
        var spending = h.Plain("analysis.spending") + " " + words.Whole(m.Spending);
        var future = m.Month > today;
        h.Open(future ? Tag.Span : Tag.A);
        h.Class("an-month"u8);
        if (index < 3) h.Class("an-first"u8); else if (index > 8) h.Class("an-last"u8);
        if (!future) { h.Set(Attr.Href, (a with { Period = "month", At = m.Month, From = null, To = null }).Href()); h.Set(Attr.AriaLabel, name + ": " + income + ", " + spending); }
        h.Open(Tag.Svg); h.Set(Attr.AriaHidden, "true");
        Bar(ref h, "an-in-bar", 8, 84, m.Income, 0, top);
        Bar(ref h, "an-out-bar", 24, 52, m.Spending, 0, top);
        if (m.Spending > m.Income) Bar(ref h, "an-over-bar", 24, 52, m.Spending, m.Income, top);
        h.Close(Tag.Svg);
        h.Open(Tag.Span); h.Class("an-tip"u8); h.Set(Attr.AriaHidden, "true");
        h.Open(Tag.B); h.Text(name); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(income); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Text(spending); h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Close(future ? Tag.Span : Tag.A);
    }

    /// <summary>A column from <paramref name="from"/> up to <paramref name="to"/> of the plot, as parts of its height.</summary>
    private static void Bar(ref Html h, string kind, int x, int width, decimal to, decimal from, decimal top)
    {
        if (to <= from) return;
        var high = (double)(to / top) * 100;
        var low = (double)(from / top) * 100;
        h.Open(Tag.Rect); h.Class(kind); h.Set(Attr.X, Pct(x)); h.Set(Attr.Y, Pct(100 - high)); h.Set(Attr.Width, Pct(width)); h.Set(Attr.Height, Pct(high - low)); h.Set(Attr.Rx, "5"); h.Close(Tag.Rect);
    }

    internal static string Pct(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "%";

    /// <summary>A round step (1, 2, 2,5 or 5 times a power of ten) at least as large as <paramref name="least"/>.</summary>
    private static decimal Step(decimal least)
    {
        var scale = 1m;
        while (scale * 10 <= least) scale *= 10;
        foreach (var f in new[] { 1m, 2m, 2.5m, 5m }) if (scale * f >= least) return Math.Max(scale * f, 25m);
        return Math.Max(scale * 10, 25m);
    }
}

/// <summary>"Wofür": a row per category with its share and the change; it opens in place (a details element, so without script) and shows its merchants, the last six months and its subcategories.</summary>
internal sealed class AnalysisWhat(AnalysisLookData look, AnalysisAddress address, AnalysisWords words) : IComponent
{
    private const int MerchantRows = 8;

    public void Write(ref Html h)
    {
        if (look.Categories.Count == 0) { new Card("analysis.what", new Muted("analysis.empty.title")).Write(ref h); return; }
        AnalysisTray.Open(ref h, "analysis.what");
        foreach (var c in look.Categories) Row(ref h, c);
        AnalysisTray.Close(ref h);
    }

    private void Row(ref Html h, LookCategory c)
    {
        h.Open(Tag.Li);
        h.Open(Tag.Details); h.Class("an-open"u8);
        h.Open(Tag.Summary); h.Class("an-line"u8);
        words.Mark(ref h, c.Id);
        h.Open(Tag.Span); h.Class("an-name"u8);
        h.Open(Tag.B); words.CategoryName(ref h, c.Id); h.Close(Tag.B);
        h.Open(Tag.Span); h.Class("an-part-of"u8);
        if (c.Share is { } share) h.T("analysis.share", "share", decimal.Round(share * 100, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture));
        h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("an-end"u8);
        h.Open(Tag.B); h.Text(words.Whole(c.Total)); h.Close(Tag.B);
        if (c.Before is { } before) words.Word(ref h, c.Total, before);
        h.Close(Tag.Span);
        Icon.Write(ref h, Ic.Down);
        h.Close(Tag.Summary);
        Inside(ref h, c);
        h.Close(Tag.Details);
        h.Close(Tag.Li);
    }

    private void Inside(ref Html h, LookCategory c)
    {
        var color = words.Color(c.Id);
        h.Open(Tag.Div); h.Class("an-inside"u8);
        h.Open(Tag.Div);
        foreach (var m in c.Merchants.Take(MerchantRows))
        {
            var name = words.Merchant(m.Id);
            var href = m.Id is { } id ? AnalysisLinks.Bookings(look.Period, address, "out", c.Id is null ? null : c.Subtree, id, c.Id is null) : AnalysisLinks.Bookings(look.Period, address, "out", c.Id is null ? null : c.Subtree, null, c.Id is null);
            h.Open(Tag.A); h.Class("an-hz"u8); h.Set(Attr.Href, href);
            h.Open(Tag.Span);
            if (name is not null) h.Text(name); else h.T("analysis.no_merchant");
            h.Open(Tag.Small); h.T("analysis.times", ("n", m.N.ToString(CultureInfo.InvariantCulture)), ("day", AnalysisWords.Day(h, m.LastDay))); h.Close(Tag.Small);
            h.Close(Tag.Span);
            h.Open(Tag.B); h.Text(words.Exact(m.Total)); h.Close(Tag.B);
            h.Close(Tag.A);
        }
        if (c.Merchants.Count > MerchantRows) { h.Open(Tag.P); h.Class("an-rest"u8); h.T("analysis.other_merchants"); h.Text(": " + words.Exact(c.Merchants.Skip(MerchantRows).Sum(m => m.Total))); h.Close(Tag.P); }
        foreach (var child in c.Children)
        {
            var ids = new List<Guid>();
            void Walk(CategoryNode n) { if (n.Id is { } id) ids.Add(id); foreach (var k in n.Children) Walk(k); }
            Walk(child);
            h.Open(Tag.A); h.Class("an-hz"u8); h.Set(Attr.Href, AnalysisLinks.Bookings(look.Period, address, "out", [.. ids]));
            h.Open(Tag.Span); words.CategoryName(ref h, child.Id); h.Open(Tag.Small); h.T("analysis.subcategory"); h.Close(Tag.Small); h.Close(Tag.Span);
            h.Open(Tag.B); h.Text(words.Exact(PlanText.Num(child.Total.Amount))); h.Close(Tag.B);
            h.Close(Tag.A);
        }
        h.Open(Tag.A); h.Class("an-more"u8); h.Set(Attr.Href, AnalysisLinks.Bookings(look.Period, address, "out", c.Id is null ? null : c.Subtree, null, c.Id is null)); h.T("analysis.all_bookings"); Icon.Write(ref h, Ic.Right); h.Close(Tag.A);
        h.Close(Tag.Div);
        Six(ref h, c, color);
        h.Close(Tag.Div);
    }

    private void Six(ref Html h, LookCategory c, int color)
    {
        var top = c.Months.Count == 0 ? 0 : c.Months.Max();
        var last = new DateOnly(look.Period.Through.Year, look.Period.Through.Month, 1);
        h.Open(Tag.Div);
        h.Open(Tag.Span); h.Class("an-six-title"u8); h.T("analysis.six_months"); h.Close(Tag.Span);
        h.Open(Tag.Ul); h.Class("an-six"u8); h.Class("cat-" + color.ToString(CultureInfo.InvariantCulture));
        for (var i = 0; i < c.Months.Count; i++)
        {
            var month = last.AddMonths(i + 1 - c.Months.Count);
            var high = top <= 0 ? 0 : Math.Max((double)(c.Months[i] / top) * 100, 4);
            h.Open(Tag.Li); if (i == c.Months.Count - 1) h.Class("an-on"u8);
            h.Open(Tag.Em); h.Text(PlanText.Number(h.Texts.Language == "de", c.Months[i], "#,##0")); h.Close(Tag.Em);
            h.Open(Tag.Svg); h.Set(Attr.AriaHidden, "true");
            h.Open(Tag.Rect); h.Set(Attr.X, "0"); h.Set(Attr.Y, AnalysisPicture.Pct(100 - high)); h.Set(Attr.Width, "100%"); h.Set(Attr.Height, AnalysisPicture.Pct(high)); h.Set(Attr.Rx, "5"); h.Close(Tag.Rect);
            h.Close(Tag.Svg);
            h.Open(Tag.Small); h.Text(AnalysisWords.Short(h, month.Month)); h.Close(Tag.Small);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
    }
}

/// <summary>"Größte Ausgaben": the five largest outgoing bookings of the period, each a way to its page, and all of them in Buchungen.</summary>
internal sealed class AnalysisLargest(AnalysisLookData look, AnalysisAddress address, AnalysisWords words) : IComponent
{
    public void Write(ref Html h)
    {
        if (look.Largest.Count == 0) return;
        AnalysisTray.Open(ref h, "analysis.largest");
        foreach (var b in look.Largest)
        {
            h.Open(Tag.Li);
            h.Open(Tag.A); h.Class("an-line"u8); h.Set(Attr.Href, "/bookings/" + b.Id.ToString("D"));
            words.Mark(ref h, b.Category);
            h.Open(Tag.Span); h.Class("an-name"u8);
            h.Open(Tag.B); h.Text(b.Merchant ?? (b.Counterparty.Length > 0 ? b.Counterparty : b.Purpose)); h.Close(Tag.B);
            h.Open(Tag.Span); h.Text(AnalysisWords.Day(h, b.Day) + (b.Purpose.Length > 0 && (b.Merchant is not null || b.Counterparty.Length > 0) ? " · " + b.Purpose : "")); h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("an-end"u8); h.Open(Tag.B); h.Text(words.Exact(b.Amount, b.Currency).Replace('-', '−')); h.Close(Tag.B); h.Close(Tag.Span);
            h.Close(Tag.A);
            h.Close(Tag.Li);
        }
        AnalysisTray.Close(ref h, AnalysisLinks.Bookings(look.Period, address, "out"), "analysis.all_bookings");
    }
}

/// <summary>"Anders als sonst": the categories that differ clearly from the time before, with the merchant that changed most. Nothing to say, nothing shown.</summary>
internal sealed class AnalysisDiffers(AnalysisLookData look, AnalysisWords words) : IComponent
{
    public void Write(ref Html h)
    {
        if (look.Changes.Count == 0) return;
        AnalysisTray.Open(ref h, "analysis.differs");
        foreach (var c in look.Changes)
        {
            h.Open(Tag.Li); h.Class("an-line"u8);
            words.Mark(ref h, c.Id);
            h.Open(Tag.Span); h.Class("an-name"u8);
            h.Open(Tag.B); words.CategoryName(ref h, c.Id); h.Close(Tag.B);
            h.Open(Tag.Span); Reason(ref h, c); h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("an-end"u8); words.Word(ref h, c.Now, c.Before); h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        AnalysisTray.Close(ref h);
    }

    private void Reason(ref Html h, LookChange c)
    {
        var month = look.Previous is { Kind: "month" } p ? AnalysisWords.Short(h, p.From.Month) : null;
        if (words.Merchant(c.Merchant) is { } name)
        {
            var diff = c.MerchantNow - c.MerchantBefore;
            if (c.MerchantNow == 0) { if (month is not null) h.T("analysis.none_like_month", ("name", name), ("month", month)); else h.T("analysis.none_like_before", "name", name); }
            else if (c.MerchantBefore == 0) h.T("analysis.new_merchant", "name", name);
            else h.T(diff > 0 ? "analysis.merchant_more" : "analysis.merchant_less", ("name", name), ("amount", words.Whole(Math.Abs(diff))));
        }
        else h.T("analysis.instead", ("now", words.Whole(c.Now)), ("before", words.Whole(c.Before)));
    }
}

/// <summary>The merchants of the period (the ten with the most, then the rest), closed until asked for.</summary>
internal sealed class AnalysisMerchants(AnalysisLookData look, AnalysisAddress address, AnalysisWords words) : IComponent
{
    public void Write(ref Html h)
    {
        if (look.Merchants.Count == 0) return;
        h.Open(Tag.Details); h.Class("an-fold"u8);
        h.Open(Tag.Summary); h.Class("an-h"u8); h.T("analysis.by_merchant"); Icon.Write(ref h, Ic.Down); h.Close(Tag.Summary);
        h.Open(Tag.Ul); h.Class("an-tray"u8);
        foreach (var m in look.Merchants)
        {
            h.Open(Tag.Li);
            if (m.Id is { } id) { h.Open(Tag.A); h.Set(Attr.Href, AnalysisLinks.Bookings(look.Period, address, "out", null, id)); } else h.Open(Tag.Div);
            h.Class("an-line"u8);
            h.Open(Tag.Span); h.Class("an-name"u8);
            h.Open(Tag.B); if (words.Merchant(m.Id) is { } name) h.Text(name); else h.T(m.Other ? "analysis.other_merchants" : "analysis.no_merchant"); h.Close(Tag.B);
            h.Open(Tag.Span); h.Plural("analysis.bookings", (int)Math.Min(m.N, int.MaxValue)); h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("an-end"u8); h.Open(Tag.B); h.Text(words.Whole(PlanText.Num(m.Total.Amount))); h.Close(Tag.B); h.Close(Tag.Span);
            h.Close(m.Id is null ? Tag.Div : Tag.A);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Details);
    }
}

/// <summary>The dialog "Zeitraum": the kind of period, the two days of an own one and the accounts that count. A page of its own (DIALOG-01); the choice goes into the address of Auswertung.</summary>
[Page("/analysis/choose/period", FinanzenHost.Perm.Read)]
public sealed class AnalysisPeriodPage(ReadAnalysisAccounts read) : Page
{
    private AnalysisAddress _address = new();
    private IReadOnlyList<AnalysisName> _accounts = [];

    public override async ValueTask Load(PageContext c)
    {
        _address = AnalysisAddress.Read(c.Query("q"));
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _accounts = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var all = await c.Run(read, new None());
        if (!all.Ok) return PageResult.Fail(all.Error!);
        var state = AnalysisAddress.Read(form.Get("q"));
        var kind = AnalysisAddress.Kinds.Contains(form.Get("period")) ? form.Get("period")! : "month";
        var (from, to) = (PlanText.ReadDay(form.Get("from")), PlanText.ReadDay(form.Get("to")));
        if (kind == "custom" && (from is null || to is null || to < from))
        {
            var v = new Validator();
            v.Fail(from is null ? "from" : "to", from is null || to is null ? Validator.Required : Validator.OutOfRange);
            return PageResult.From(v.Error!);
        }
        var ticked = CheckList.Read(form, "accounts", [.. all.Value.Select(a => new CheckRow(a.Id.ToString(), null, false, a.Name))]).Select(Guid.Parse).ToArray();
        return PageResult.Redirect((state with { Period = kind, At = kind == state.Period ? state.At : null, From = kind == "custom" ? from : null, To = kind == "custom" ? to : null, Accounts = ticked.Length == 0 ? null : ticked }).Href());
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var on = _address.Accounts?.ToHashSet() ?? [];
        var back = _address.Href();
        page.Title("analysis.period_label").AddDialog(new DialogCard("analysis.period_label", back,
            [new Form("/analysis/choose/period", new HiddenField("q", _address.Segment()),
                new FormSelect("period", "analysis.period_label", Form, [.. AnalysisAddress.Kinds.Select(k => new Choice(k, "analysis.period." + k))], _address.Period),
                new FormControl("from", "analysis.from", Form, ControlKind.Date, start: _address.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""),
                new FormControl("to", "analysis.to", Form, ControlKind.Date, start: _address.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""),
                new Notice("", new T("analysis.own_hint")),
                new CheckList("accounts", "analysis.accounts_filter", Form, [.. _accounts.Select(a => new CheckRow(a.Id.ToString(), null, on.Contains(a.Id), a.Name))]),
                new Notice("", new T("analysis.accounts_hint"))) { Id = id, Layout = "" }],
            [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("plan.apply", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }]));
    }
}

/// <summary>The dialog "Exportieren": what the app can export today. There is no file of just one period yet: the tax year of the period and everything in one file.</summary>
[Page("/analysis/choose/export", FinanzenHost.Perm.Write)]
public sealed class AnalysisExportPage(TimeProvider time) : Page
{
    private AnalysisAddress _address = new();
    private int _year;

    public override ValueTask Load(PageContext c)
    {
        _address = AnalysisAddress.Read(c.Query("q"));
        _year = (_address.To ?? _address.At ?? AnalysisService.Today(time)).Year;
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page)
    {
        var back = _address.Href();
        var year = _year.ToString(CultureInfo.InvariantCulture);
        page.Title("analysis.export").AddDialog(new DialogCard("analysis.export", back,
            [new Muted("analysis.export_hint"), new Card(null, new RowList([
                new ListRow(new Avatar("") { IconName = "download" }, new Piece((ref Html w) => w.T("analysis.export_tax", "year", year)), new T("analysis.export_tax_sub")) { Href = "/tax/" + year + "/export" },
                new ListRow(new Avatar("") { IconName = "download" }, new T("analysis.export_all"), new T("analysis.export_all_sub")) { Href = "/settings/data" },
            ])) { Flush = true }],
            [], [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }]));
    }
}

/// <summary>The address of Buchungen that holds exactly the rows of a figure: the past, counted, in the period and the accounts and collection of the page (ARCHITECTURE 16.1: the list's own sum is the figure).</summary>
internal static class AnalysisLinks
{
    public static string Bookings(PeriodDto period, AnalysisAddress address, string direction, Guid[]? categories = null, Guid? merchant = null, bool uncategorised = false, bool notSavings = false) =>
        BookingsAddress.Href("/overview", new BookingsQuery(null, null, direction, period.From, period.Through, categories, merchant, address.Collection, null, false, false, true, true, uncategorised, address.Accounts, notSavings));
}

/// <summary>The arrow key of a period stepper (the tax year uses it too).</summary>
internal static class AnalysisControls
{
    internal static void Arrow(ref Html h, string? href, string labelKey, string icon)
    {
        if (href is not null) { h.Open(Tag.A); h.Class("btn"u8); h.Class("ghost"u8); h.Class("icon-only"u8); h.Set(Attr.Href, href); }
        else { h.Open(Tag.Button); h.Class("btn"u8); h.Class("ghost"u8); h.Class("icon-only"u8); h.Set(Attr.Type, "button"); h.Flag(Attr.Disabled); }
        h.AttrT(Attr.AriaLabel, labelKey); h.AttrT(Attr.Title, labelKey);
        Icon.Write(ref h, icon);
        h.Close(href is null ? Tag.Button : Tag.A);
    }
}
