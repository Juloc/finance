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

/// <summary>Analyse is one place with five pages: Auswertung, Geldfluss, Sammlungen, Steuern and Eigene. The capsule on top of each says which one this is (the draft, M6 of docs/MOVE-1.0.md). Steuern is always in it; the page itself says when the assistant is off.</summary>
public sealed class AnalysisCapsule(string current) : IComponent
{
    public void Write(ref Html h) =>
        new Capsule("analysis.title", new NavLink("/analysis", "analysis.tab", current == "analysis"), new NavLink(AnalysisAddress.FlowPage, "flow.title", current == "flow"), new NavLink("/collections", "collections.title", current == "collections"), new NavLink("/tax", "tax.title", current == "tax"), new NavLink(OwnChartsScreen.Address, "analysis.own.tab", current == "own")).Write(ref h);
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
        keys.Add(new LinkButton(_address.Choose(), "analysis.period_label", ButtonKind.Quiet) { IconName = Ic.Calendar, Dialog = true });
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
        page.Add(new RowList(new ListRow(new Lead(Ic.Check), new T("worth.title"), new T("worth.analysis_sub")) { Href = WorthWords.Href }) { Variant = ListVariant.Tray });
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
        new RowList(new ListRow(new Lead(Ic.Search), new T("tips.title"), new T("tips.row_sub")) { Href = "/tips" }) { Variant = ListVariant.Tray }.Write(ref h);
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

    public string Exact(decimal amount, string? currency = null) => MoneyText.Minus(PlanText.Money(german, amount, currency ?? look.Currency));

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

/// <summary>‹ December 2026 ›: the arrows lead to the period before and after; the one after is off while the period is not over. A rolling or own period has none.</summary>
internal sealed class AnalysisPeriodHead(PeriodDto p, AnalysisView view, AnalysisAddress a, DateOnly today) : IComponent
{
    public const string Css = "p/AnalysisHead.css";

    public void Write(ref Html h)
    {
        h.Use(Css);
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
            if (a.Accounts is { Length: var n and > 0 }) chips.Add(new Chip(a.Choose(), null, true, h.Plain(n == 1 ? "analysis.accounts.one" : "analysis.accounts.other").Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), Ic.Sliders));
            if (a.Collection is not null) chips.Add(new Chip((a with { Collection = null }).Href(), null, true, view.CollectionName ?? "?", Ic.X));
            new Chips("analysis.period_label", [.. chips]).Write(ref h);
        }
    }
}

/// <summary>The first card: the period with its arrows, what is left over, the sentence against the time before, three figures and the twelve months.</summary>
internal sealed class AnalysisMonthCard(AnalysisLookData look, AnalysisView view, AnalysisAddress a, DateOnly today, AnalysisWords words) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8); h.Class("an-held"u8);
        new AnalysisPeriodHead(look.Period, view, a, today).Write(ref h);
        Big(ref h);
        Sentence(ref h);
        Figures(ref h);
        new AnalysisMonths(look, a, today).Write(ref h);
        Notes(ref h);
        h.Close(Tag.Section);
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

    internal static void Figure(ref Html h, string labelKey, string amount, string? href)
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
/// The twelve months (the chart of the start page). The base's chart has no link per column, so the ways to the months stand beside it as links, seen when the keyboard is on them; with script a press on a column follows its link
/// (<c>AnalysisPage.js</c>). A month that has not begun has none.
/// </summary>
internal sealed class AnalysisMonths(AnalysisLookData look, AnalysisAddress a, DateOnly today) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("an-flow"u8);
        new MonthsChart("an-months", [.. look.Months.Select(m => new MonthFlow(m.Month, m.Income, m.Spending))], look.Currency) { Bare = true, Clipped = true }.Write(ref h);
        h.Open(Tag.Nav); h.Class("an-jump"u8); h.AttrT(Attr.AriaLabel, "analysis.period.month");
        foreach (var m in look.Months)
        {
            if (m.Month > today) continue;
            h.Open(Tag.A); h.Set(Attr.Href, (a with { Period = "month", At = m.Month, From = null, To = null }).Href()); h.Set(Attr.Data("month"), look.Months.ToList().IndexOf(m).ToString(CultureInfo.InvariantCulture));
            h.Text(AnalysisWords.Month(h, m.Month.Month) + " " + m.Month.Year.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.A);
        }
        h.Close(Tag.Nav);
        h.Close(Tag.Div);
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

    /// <summary>The last six months of the category as the base's columns in its colour.</summary>
    private void Six(ref Html h, LookCategory c, int color)
    {
        var last = new DateOnly(look.Period.Through.Year, look.Period.Through.Month, 1);
        var points = new Base.Ui.ChartPoint[c.Months.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var month = last.AddMonths(i + 1 - points.Length);
            points[i] = new(AnalysisWords.Short(h, month.Month), [(double)Math.Max(0, c.Months[i])], AnalysisWords.Month(h, month.Month) + " " + month.Year.ToString(CultureInfo.InvariantCulture));
        }
        var german = h.Texts.Language == "de";
        h.Open(Tag.Div);
        h.Open(Tag.Span); h.Class("an-six-title"u8); h.T("analysis.six_months"); h.Close(Tag.Span);
        new Chart("an-six-" + (c.Id?.ToString("N") ?? "none"), [ChartSeries.Keyed("analysis.spending") with { Cat = color }], points)
        {
            Bare = true, Clipped = true, Legend = ChartLegend.None, Kind = ChartKind.Bars, Form = PartForm.B, Height = 100, Format = v => PlanText.Number(german, (decimal)v, "#,##0"),
        }.Write(ref h);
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
            h.Open(Tag.A); h.Class("an-line"u8); h.Class("an-top"u8); h.Set(Attr.Href, "/bookings/" + b.Id.ToString("D"));
            words.Mark(ref h, b.Category);
            h.Open(Tag.Span); h.Class("an-name"u8);
            h.Open(Tag.B); h.Text(b.Merchant ?? (b.Counterparty.Length > 0 ? b.Counterparty : b.Purpose)); h.Close(Tag.B);
            h.Open(Tag.Span); h.Text(AnalysisWords.Day(h, b.Day) + (b.Purpose.Length > 0 && (b.Merchant is not null || b.Counterparty.Length > 0) ? " · " + b.Purpose : "")); h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("an-end"u8); h.Open(Tag.B); h.Text(words.Exact(b.Amount, b.Currency)); h.Close(Tag.B); h.Close(Tag.Span);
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
        if (c.Reason is { } why && words.Merchant(why.Merchant) is { } name)
        {
            var diff = why.Now - why.Before;
            if (why.Kind == LookReason.Gone) { if (month is not null) h.T("analysis.none_like_month", ("name", name), ("month", month)); else h.T("analysis.none_like_before", "name", name); }
            else if (why.Kind == LookReason.New) h.T("analysis.new_merchant", "name", name);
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
public sealed class AnalysisPeriodPage(ReadAnalysisAccounts read, Finance.Banks.BankPictures pictures) : Page
{
    private AnalysisAddress _address = new();
    private IReadOnlyList<ChoiceName> _accounts = [];

    public override async ValueTask Load(PageContext c)
    {
        _address = AnalysisAddress.For(c.Query("q"), c.Query("page"), c.Query("in"));
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _accounts = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var all = await c.Run(read, new None());
        if (!all.Ok) return PageResult.Fail(all.Error!);
        var state = AnalysisAddress.For(form.Get("q"), form.Get("page"), form.Get("in"));
        var kind = AnalysisAddress.Kinds.Contains(form.Get("period")) ? form.Get("period")! : "month";
        var (from, to) = (PlanText.ReadDay(form.Get("from")), PlanText.ReadDay(form.Get("to")));
        if (kind == "custom" && (from is null || to is null || to < from))
        {
            var v = new Validator();
            v.Fail(from is null ? "from" : "to", from is null || to is null ? Validator.Required : Validator.OutOfRange);
            return PageResult.From(v.Error!);
        }
        // all of them is the same as no choice: an account that comes later counts then too
        var chosen = form.GetAll("accounts").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ticked = all.Value.Select(a => a.Id).Where(a => chosen.Contains(a.ToString("D"))).ToArray();
        if (ticked.Length == all.Value.Length) ticked = [];
        return PageResult.Redirect((state with { Period = kind, At = kind == state.Period ? state.At : null, From = kind == "custom" ? from : null, To = kind == "custom" ? to : null, Accounts = ticked.Length == 0 ? null : ticked }).Href());
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var on = _address.Accounts?.ToHashSet() ?? [];
        var back = _address.Href();
        var from = new ShownWhen(Form, "period", ["custom"],
            new FormControl("from", "analysis.from", Form, ControlKind.Date, start: _address.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""));
        var to = new ShownWhen(Form, "period", ["custom"],
            new FormControl("to", "analysis.to", Form, ControlKind.Date, start: _address.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""));
        page.Title("analysis.period_label").AddDialog(new DialogCard("analysis.period_label", back,
            [new Form("/analysis/choose/period", new HiddenField("q", _address.Segment()), new HiddenField("page", _address.Page == AnalysisAddress.FlowPage ? "flow" : ""), new HiddenField("in", _address.In ?? ""),
                new FormGrid(new FormSelect("period", "analysis.period_label", Form, [.. AnalysisAddress.Kinds.Select(k => new Choice(k, "analysis.period." + k, Sign(k)))], _address.Period) { Dropdown = true }, from, to) { Line = true },
                new Piece((ref Html h) => new CheckTree("accounts", "analysis.accounts_filter", Picks.Accounts(in h, _accounts, on, pictures: pictures)) { State = Form, Selected = [.. on.Select(a => a.ToString("D"))] }.Write(ref h)),
                new Muted("analysis.accounts_hint")) { Id = id, Layout = "stack" }],
            [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("plan.apply", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }

    private static string Sign(string kind) => kind switch { "quarter" => "chart", "year" => Ic.Repeat, "last12" => Ic.Clock, "pay_cycle" => Ic.Coin, "custom" => Ic.Edit, _ => Ic.Calendar };
}

/// <summary>The dialog "Exportieren": the bookings of the period as a file, the tax year of the period and everything in one file.</summary>
[Page("/analysis/choose/export", FinanzenHost.Perm.Write)]
public sealed class AnalysisExportPage(ExportAnalysis export, TimeProvider time) : Page
{
    private AnalysisAddress _address = new();
    private int _year;
    private Guid? _made;

    public override ValueTask Load(PageContext c)
    {
        _address = AnalysisAddress.Read(c.Query("q"));
        _year = (_address.To ?? _address.At ?? AnalysisService.Today(time)).Year;
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _address = AnalysisAddress.Read(form.Get("q"));
        var done = await c.Run(export, _address.Ask());
        if (!done.Ok) return PageResult.From(done.Error!);
        _made = done.Value.Id;
        return PageResult.Render();       // the window stays and offers the file: after a redirect it would close
    }

    public override void Define(PageBody page)
    {
        const string id = "analysis-export";
        var back = _address.Href();
        if (_made is { } file)
        {
            page.Title("analysis.export").AddDialog(new DialogCard("analysis.export", back, [new El(Tag.P, new T("analysis.export_done"))],
                [], [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }, new LinkButton("/settings/data/export/" + file.ToString("D") + "/file", "analysis.export_get", ButtonKind.Primary) { IconName = "download" }]));
            return;
        }
        var year = _year.ToString(CultureInfo.InvariantCulture);
        page.Title("analysis.export").AddDialog(new DialogCard("analysis.export", back,
            [new Form("/analysis/choose/export", new HiddenField("q", _address.Segment()), new Muted("analysis.export_hint")) { Id = id, Layout = "" }, new RowList([
                new ListRow(new Avatar("") { IconName = "download" }, new Piece((ref Html w) => w.T("analysis.export_tax", "year", year)), new T("analysis.export_tax_sub")) { Href = "/tax/" + year + "/export" },
                new ListRow(new Avatar("") { IconName = "download" }, new T("analysis.export_all"), new T("analysis.export_all_sub")) { Href = "/settings/data" },
            ]) { Variant = ListVariant.Tray }],
            [], [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }, new Button("analysis.export_period", ButtonKind.Primary) { IconName = "download", FormId = id }]));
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
