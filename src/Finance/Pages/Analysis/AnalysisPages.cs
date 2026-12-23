using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Analysis;
using Finance.Bookings;
using Finance.Categories;
using Finance.Rates;
using Finance.Services;
using BaseChartPoint = Base.Ui.ChartPoint;

namespace Finance.Pages;

/// <summary>Analyse is one place with three pages: Auswertung, Sammlungen and Steuern. The capsule on top of each says which one this is (the draft, M6 of docs/MOVE-1.0.md). Steuern is always in it; the page itself says when the assistant is off.</summary>
public sealed class AnalysisCapsule(string current) : IComponent
{
    public void Write(ref Html h) =>
        new Capsule("analysis.title", new NavLink("/analysis", "analysis.tab", current == "analysis"), new NavLink("/collections", "collections.title", current == "collections"), new NavLink("/tax", "tax.title", current == "tax")).Write(ref h);
}

/// <summary>
/// Analyse › Auswertung (PAGES.md, the draft of M6c): the figures of a period with their change, the months (or days) as bars, the spending by category as a tree and by merchant. The period, the accounts and the collection are in the
/// address. A heavy page by the owner's choice (decision 7): it computes everything for the request and shows it at once, never cached; it declares the budget below.
/// </summary>
// the trips are the stopgap of the wrappers: the cells, the categories, the rate book, the accounts and the names are read on connections of their own (every one counts); M7 brings it to a handful
[Page("/analysis/{q?}", FinanzenHost.Perm.Read)]
[Budget(Calls = 1, Trips = 20, Kb = 150, Ms = 150)]
public sealed class AnalysisPage(ReadAnalysisView read, TimeProvider time) : Page
{
    private AnalysisAddress _address = new();
    private AnalysisView _view = null!;
    private DateOnly _today;

    public override async ValueTask Load(PageContext c)
    {
        _address = AnalysisAddress.Read(c.Route("q"));
        _today = AnalysisService.Today(time);
        var r = await c.Run(read, _address.Ask());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    /// <summary>The two day fields of a range chosen by hand: the same page with the days in its address (works without script).</summary>
    public override ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var state = AnalysisAddress.Read(form.Get("state"));
        var (from, to) = (PlanText.ReadDay(form.Get("from")), PlanText.ReadDay(form.Get("to")));
        return ValueTask.FromResult(PageResult.Redirect((state with { Period = "custom", At = null, From = from, To = to }).Href()));
    }

    public override void Define(PageBody page)
    {
        page.Title("analysis.title").WithoutHead().Add(new HiddenHeading("analysis.title"));
        page.Add(new AnalysisCapsule("analysis"));
        page.Add(new AnalysisControls(_address, _view, _today, Form));
        if (_view.Answer is not { } answer)
        {
            page.Add(new Notice("warn", new T("err.analysis.no_pay_day")));
            return;
        }
        if (answer.ByMonth.All(b => b.N == 0) && answer.PendingNotCounted == 0)
        {
            page.Add(new Card(null, new EmptyState(Ic.Search, "analysis.empty.title", "analysis.empty.text")));
            return;
        }
        // three columns on a wide screen, one under the other on a phone: the figures and the months, what it went on by category, and where
        page.Add(new AnalysisFigures(answer, _address));      // four figures with their change need the whole width
        page.Add(new PanelRow(
            (3, new Column(new AnalysisMonths(answer, _address))),
            (4, new Column(new AnalysisCategories(answer, _view, _address))),
            (3, new Column(new AnalysisMerchants(answer, _view, _address)))));
    }

    /// <summary>Parts one under the other with the page's spaces.</summary>
    private sealed class Column(params IComponent[] items) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("stack"u8);
            foreach (var i in items) i.Write(ref h);
            h.Close(Tag.Div);
        }
    }
}

/// <summary>The list of accounts the figures are narrowed to: ticked ones count; none ticked is all accounts again. A page of its own (DIALOG-01), the choice goes into the address of Auswertung.</summary>
[Page("/analysis/choose/accounts", FinanzenHost.Perm.Read)]
public sealed class AnalysisAccountsPage(ReadAnalysisAccounts read) : Page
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
        var ticked = CheckList.Read(form, "accounts", [.. all.Value.Select(a => new CheckRow(a.Id.ToString(), null, false, a.Name))]).Select(Guid.Parse).ToArray();
        return PageResult.Redirect((state with { Accounts = ticked.Length == 0 ? null : ticked }).Href());
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var on = _address.Accounts?.ToHashSet() ?? [];
        var back = _address.Href();
        page.Title("analysis.accounts_filter").AddDialog(new DialogCard("analysis.accounts_filter", back,
            [new Notice("", new T("analysis.accounts_hint")), new Form("/analysis/choose/accounts", new HiddenField("q", _address.Segment()), new CheckList("accounts", "analysis.accounts_filter", Form, [.. _accounts.Select(a => new CheckRow(a.Id.ToString(), null, on.Contains(a.Id), a.Name))])) { Id = id, Layout = "" }],
            [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("plan.apply", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }]));
    }
}

/// <summary>The address of Buchungen that holds exactly the rows of a figure: the past, counted, in the period and the accounts and collection of the page (ARCHITECTURE 16.1: the list's own sum is the figure).</summary>
internal static class AnalysisLinks
{
    public static string Bookings(AnalysisAnswer a, AnalysisAddress address, string direction, Guid[]? categories = null, Guid? merchant = null, bool uncategorised = false, DateOnly? from = null, DateOnly? to = null, bool notSavings = false) =>
        BookingsAddress.Href("/overview", new BookingsQuery(null, null, direction, from ?? a.Period.From, to ?? a.Period.Through, categories, merchant, address.Collection, null, false, false, true, true, uncategorised, address.Accounts, notSavings));

    public static string Money(in Html h, string text, string currency) => PlanText.Money(h, PlanText.Num(text), currency);

    public static string Whole(in Html h, string text, string currency) => PlanText.Whole(h, PlanText.Num(text), currency);
}

/// <summary>The period as chips, the accounts as one more (and the collection, when one is on, with its way off), the period's name between arrows, and two day fields for a range of one's own.</summary>
internal sealed class AnalysisControls(AnalysisAddress a, AnalysisView view, DateOnly today, FormState form) : IComponent
{
    private static readonly string[] MonthKeys = ["period.m1", "period.m2", "period.m3", "period.m4", "period.m5", "period.m6", "period.m7", "period.m8", "period.m9", "period.m10", "period.m11", "period.m12"];

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("stack"u8);
        var chips = new List<Chip>();
        foreach (var kind in AnalysisAddress.Kinds) chips.Add(new Chip((a with { Period = kind, At = null, From = kind == "custom" ? a.From : null, To = kind == "custom" ? a.To : null }).Href(), "analysis.period." + kind, a.Period == kind));
        var picked = a.Accounts?.Length ?? 0;
        chips.Add(new Chip("/analysis/choose/accounts?q=" + Uri.EscapeDataString(a.Segment()), picked == 0 ? "analysis.all_accounts" : null, picked > 0, picked > 0 ? h.Plain(picked == 1 ? "analysis.accounts.one" : "analysis.accounts.other").Replace("{n}", picked.ToString(CultureInfo.InvariantCulture)) : null, Ic.Sliders));
        if (a.Collection is not null) chips.Add(new Chip((a with { Collection = null }).Href(), null, true, view.CollectionName ?? "?", Ic.X));
        new Chips("analysis.period_label", [.. chips]).Write(ref h);
        if (view.Answer is { } answer && a.Period != "custom") Stepper(ref h, answer.Period);
        if (a.Period == "custom")
            new Form("/analysis", new HiddenField("state", a.Segment()),
                new El(Tag.Div, new FormControl("from", "analysis.from", form, ControlKind.Date, start: (a.From ?? view.Answer?.Period.From)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""),
                    new FormControl("to", "analysis.to", form, ControlKind.Date, start: (a.To ?? view.Answer?.Period.To)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""),
                    new Button("analysis.show", ButtonKind.Primary) { IconName = Ic.Check }).Class("an-dates")) { Layout = "" }.Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>‹ December 2026 (until today) ›: the arrows lead to the period before and after; the one after is off while the period is not over. A rolling period of twelve months has no arrows.</summary>
    private void Stepper(ref Html h, PeriodDto p)
    {
        var stepping = a.Period is "month" or "quarter" or "year" or "pay_cycle";
        h.Open(Tag.Div); h.Class("an-controls"u8);
        h.Open(Tag.Div); h.Class("step"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "analysis.period_label");
        if (stepping) Arrow(ref h, (a with { At = p.From.AddDays(-1) }).Href(), "analysis.previous", Ic.Left);
        h.Open(Tag.Span); h.Class("period-name"u8); h.Open(Tag.Span); h.Class("period-text"u8); Label(ref h, p); h.Close(Tag.Span); h.Close(Tag.Span);
        if (stepping) Arrow(ref h, p.To < today ? (a with { At = p.To.AddDays(1) }).Href() : null, "analysis.next", Ic.Right);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    internal static void Arrow(ref Html h, string? href, string labelKey, string icon)
    {
        if (href is not null) { h.Open(Tag.A); h.Class("btn"u8); h.Class("ghost"u8); h.Class("icon-only"u8); h.Set(Attr.Href, href); }
        else { h.Open(Tag.Button); h.Class("btn"u8); h.Class("ghost"u8); h.Class("icon-only"u8); h.Set(Attr.Type, "button"); h.Flag(Attr.Disabled); }
        h.AttrT(Attr.AriaLabel, labelKey); h.AttrT(Attr.Title, labelKey);
        Icon.Write(ref h, icon);
        h.Close(href is null ? Tag.Button : Tag.A);
    }

    /// <summary>The name of the period in words: the month and year, the quarter, the year, else the days it spans; "bis heute" while it is not over.</summary>
    private void Label(ref Html h, PeriodDto p)
    {
        switch (a.Period)
        {
            case "month": h.T(MonthKeys[p.From.Month - 1]); h.Text(" "); h.Number(p.From.Year); break;
            case "quarter": h.T("period.quarter_short", ("q", (p.From.Month - 1) / 3 + 1), ("year", p.From.Year)); break;
            case "year": h.Number(p.From.Year); break;
            default: h.Text(PlanText.Period(p.From, p.To)); break;
        }
        if (p.Partial) { h.Text(" "); h.Open(Tag.Span); h.Class("rm"u8); h.T("analysis.until_today"); h.Close(Tag.Span); }
    }
}

/// <summary>Einnahmen, Ausgaben, Zurückgelegt, Sparquote, each with its change against the time before (an arrow and the difference). What a figure leaves out is said under the strip, and then the change and the rate are absent.</summary>
internal sealed class AnalysisFigures(AnalysisAnswer answer, AnalysisAddress address) : IComponent
{
    public void Write(ref Html h)
    {
        var f = answer.Figures;
        var c = answer.Change;
        var language = h.Texts.Language;
        var points = h.Plain("analysis.points");
        string Money(TotalDto t) => PlanText.Whole(language, PlanText.Num(t.Amount), t.Currency);
        IFormatProvider info = language == "de" ? new NumberFormatInfo { NumberDecimalSeparator = "," } : CultureInfo.InvariantCulture;
        // inPoints: the change of a rate, in percentage points ("+0.2 Pkt."); the flag once had the word's name and printed "True"
        NumberChange? Diff(string? diff, bool upIsGood, bool inPoints = false)
        {
            if (diff is null) return null;
            var n = PlanText.Num(diff);
            var text = inPoints ? (n * 100m).ToString("+0.0;-0.0;0", info) + " " + points : (n > 0 ? "+" : "") + PlanText.Whole(language, n, answer.Currency);
            return new NumberChange(text, n > 0 ? ChangeDirection.Up : n < 0 ? ChangeDirection.Down : ChangeDirection.Flat, n == 0 ? "" : (n > 0) == upIsGood ? "ok" : "warn");
        }
        var rate = f.SavingsRate is { } r && PlanText.Num(r) >= -1m ? (PlanText.Num(r) * 100m).ToString("0.#", info) + " %" : "–";      // below −100 % it says nothing (DECISIONS)
        new Card(null, new Piece((ref Html cw) =>
        {
        new NumberStrip("analysis.numbers",
            new NumberBox("down", Money(f.Income), "analysis.income", AnalysisLinks.Bookings(answer, address, "in")) { Change = Diff(c?.Income, true) },
            new NumberBox("up", Money(f.Spending), "analysis.spending", AnalysisLinks.Bookings(answer, address, "out", notSavings: true)) { Change = Diff(c?.Spending, false) },
            new NumberBox("piggy", f.Saved.Complete ? Money(f.Saved) : "–", "analysis.set_aside") { Change = f.Saved.Complete ? Diff(c?.Saved, true) : null },
            new NumberBox("chart", rate, "analysis.rate") { Change = Diff(c?.SavingsRate, true, true) }).Write(ref cw);
        // loan payments split into interest and principal (15.12): what paid the debt down is saved, shown here on its own under the saving (the strip holds four boxes)
        if (f.Debt is { } debt)
        {
            cw.Open(Tag.P); cw.Class("an-debt"u8); cw.T("analysis.debt_paid"); cw.Text(": "); cw.Open(Tag.B); Base.Ui.Money.Write(ref cw, Money(debt)); cw.Close(Tag.B); cw.Close(Tag.P);
        }
        if (answer.Incomplete.Missing.Count > 0)
        {
            new Muted(new Piece((ref Html mw) => { mw.T("analysis.incomplete", "what", WealthText.Missing(mw.Texts, answer.Incomplete.Missing.ToDictionary(m => m, _ => 1))); })).Write(ref cw);
        }
        else if (answer.PreviousPeriod is { } before)
        {
            new Muted(new Piece((ref Html mw) => { mw.T("analysis.same_days", ("from", PlanText.Day(before.From)), ("to", PlanText.Day(before.Through))); })).Write(ref cw);
        }
        if (answer.PendingNotCounted > 0) { new Muted(new Piece((ref Html mw) => { mw.Plural("analysis.pending", (int)Math.Min(answer.PendingNotCounted, int.MaxValue)); })).Write(ref cw); }
        })).Write(ref h);
    }
}

/// <summary>"Einnahmen und Ausgaben": the months (a day each in a short period) as two bars, and the ways to the rows behind the figures: the whole period, and for months each month's two figures.</summary>
internal sealed class AnalysisMonths(AnalysisAnswer answer, AnalysisAddress address) : IComponent
{
    private static readonly string[] MonthKeys = ["period.m1", "period.m2", "period.m3", "period.m4", "period.m5", "period.m6", "period.m7", "period.m8", "period.m9", "period.m10", "period.m11", "period.m12"];

    public void Write(ref Html h)
    {
        var daily = answer.BucketUnit == "day";
        var monthNames = new string[MonthKeys.Length];
        for (var i = 0; i < monthNames.Length; i++) monthNames[i] = h.Plain(MonthKeys[i]);
        string Label(string bucket)
        {
            if (daily && DateOnly.TryParseExact(bucket, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return day.Day.ToString(CultureInfo.InvariantCulture) + ".";
            if (bucket.Length >= 7 && int.TryParse(bucket.AsSpan(5, 2), out var month) && month is >= 1 and <= 12) { var name = monthNames[month - 1]; return name.Length > 3 ? name[..3] : name; }
            return bucket;
        }
        var points = answer.ByMonth.Select(b => new BaseChartPoint(Label(b.Bucket), [(double)PlanText.Num(b.Income.Amount), (double)PlanText.Num(b.Spending.Amount)], b.Bucket)).ToArray();
        var currency = answer.Currency;
        var language = h.Texts.Language;
        h.Open(Tag.Div); h.Class("stack"u8);
        new Card("analysis.by_month", new Piece((ref Html cw) =>
        {
        new Chart("analysis-months", [ChartSeries.Keyed("analysis.income", -1, "ok"), ChartSeries.Keyed("analysis.spending", -1, "neutral")], points) { Kind = ChartKind.Bars, Format = v => PlanText.Whole(language, (decimal)v, currency) }.Write(ref cw);
        cw.Open(Tag.Div); cw.Class("an-links"u8);
        new LinkButton(AnalysisLinks.Bookings(answer, address, "in"), "analysis.income_rows", ButtonKind.Quiet) { IconName = Ic.Right }.Write(ref cw);
        new LinkButton(AnalysisLinks.Bookings(answer, address, "out"), "analysis.spending_rows", ButtonKind.Quiet) { IconName = Ic.Right }.Write(ref cw);
        cw.Close(Tag.Div);
        if (answer.Period.Partial) { new Muted("analysis.cut_to_today").Write(ref cw); }
        })).Write(ref h);
        if (!daily && answer.ByMonth.Count > 1)
            new Card("analysis.by_bucket", new RowList(answer.ByMonth.Select(b => Row(b, address)))) { Flush = false }.Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>A month's row: its name, and its two figures as links to the rows (cut to the period's own days where the month reaches beyond it).</summary>
    private ListRow Row(BucketDto b, AnalysisAddress address)
    {
        var first = DateOnly.TryParseExact(b.Bucket + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : answer.Period.From;
        var (from, to) = (first < answer.Period.From ? answer.Period.From : first, first.AddMonths(1).AddDays(-1) > answer.Period.Through ? answer.Period.Through : first.AddMonths(1).AddDays(-1));
        return new ListRow(null, new Piece((ref Html w) => { w.T(MonthKeys[first.Month - 1]); w.Text(" "); w.Number(first.Year); }), null,
            new Piece((ref Html w) =>
            {
                w.Open(Tag.Span); w.Class("row-end"u8);
                new LinkButton(AnalysisLinks.Bookings(answer, address, "in", null, null, false, from, to), "analysis.income", ButtonKind.Quiet) { IconName = Ic.Right }.Write(ref w);
                w.Text(AnalysisLinks.Whole(w, b.Income.Amount, answer.Currency));
                w.Text(" · ");
                w.Text(AnalysisLinks.Whole(w, b.Spending.Amount, answer.Currency));
                w.Close(Tag.Span);
            }));
    }
}

/// <summary>"Ausgaben nach Kategorie": the tree, the roots with their mark, name, share as a bar and amount, the children under them, "Ohne Kategorie" last. A row opens Buchungen with exactly its rows (the category with its children). A category with more refunds than spending shows 0.</summary>
internal sealed class AnalysisCategories(AnalysisAnswer answer, AnalysisView view, AnalysisAddress address) : IComponent
{
    public void Write(ref Html h)
    {
        var byId = view.Categories.ToDictionary(c => c.Id);
        var rows = new List<IComponent>();
        foreach (var root in answer.Categories) Add(rows, root, byId, 0);
        new Card("analysis.by_category", new RowList(rows)) { Flush = false }.Write(ref h);
    }

    private void Add(List<IComponent> rows, CategoryNode node, Dictionary<Guid, Category> byId, int depth)
    {
        var cat = node.Id is { } id && byId.TryGetValue(id, out var found) ? found : null;
        var parent = cat?.ParentId is { } p && byId.TryGetValue(p, out var up) ? up : null;
        var icon = cat?.Icon ?? parent?.Icon ?? (node.Id is null ? Sym.Tag : null);
        var color = cat?.Color ?? parent?.Color ?? 0;
        var ids = node.Id is { } own ? Subtree(node) : null;
        var href = AnalysisLinks.Bookings(answer, address, "out", ids, null, node.Id is null);
        var share = node.Share is { } s ? (double)PlanText.Num(s) : 0;
        var name = cat?.Name;
        rows.Add(new ListRow(depth == 0 ? new Avatar(name ?? "") { IconName = icon is not null && IconSprite.Has(icon) ? icon : null, Cat = color } : null,
            new Piece((ref Html w) => { if (depth > 0) { w.Open(Tag.Span); w.Class("an-child"u8); } if (name is not null) w.Text(name); else w.T("analysis.no_category"); if (depth > 0) w.Close(Tag.Span); }),
            new Piece((ref Html w) => w.Plural("analysis.bookings", (int)Math.Min(node.N, int.MaxValue))),
            new Piece((ref Html w) =>
            {
                w.Text(AnalysisLinks.Whole(w, node.Total.Amount, answer.Currency));
                if (node.Share is not null) { w.Open(Tag.Span); w.Class("an-share"u8); w.Text((share * 100).ToString("0", CultureInfo.InvariantCulture) + " %"); w.Close(Tag.Span); }
            }))
        {
            Href = href,
            Extra = depth == 0 && node.Share is not null ? [new Meter(share, 1.0) { LabelText = name ?? "", Bare = true, Cat = color }] : null,
        });
        foreach (var child in node.Children) Add(rows, child, byId, depth + 1);
    }

    /// <summary>The category and every category under it: Buchungen asks for all of them, so its list is the row's figure.</summary>
    private static Guid[] Subtree(CategoryNode node)
    {
        var ids = new List<Guid>();
        void Walk(CategoryNode n) { if (n.Id is { } id) ids.Add(id); foreach (var c in n.Children) Walk(c); }
        Walk(node);
        return [.. ids];
    }
}

/// <summary>"Händler": the ten with the most spending, then "Weitere" and "Ohne Händler"; a row with a merchant opens Buchungen with that merchant, in the period.</summary>
internal sealed class AnalysisMerchants(AnalysisAnswer answer, AnalysisView view, AnalysisAddress address) : IComponent
{
    public void Write(ref Html h)
    {
        if (answer.Merchants.Count == 0) return;
        var names = view.Merchants.ToDictionary(m => m.Id, m => m.Name);
        new Card("analysis.by_merchant", new RowList(answer.Merchants.Select(m =>
        {
            var name = m.Id is { } id && names.TryGetValue(id, out var n) ? n : null;
            return new ListRow(new Avatar(name ?? "") { IconName = name is null ? Sym.Tag : null, Cat = m.Id is { } g ? (g.GetHashCode() & 0x7fffffff) % 10 : 0 },
                new Piece((ref Html w) => { if (name is not null) w.Text(name); else w.T(m.Other ? "analysis.other_merchants" : "analysis.no_merchant"); }),
                new Piece((ref Html w) => w.Plural("analysis.bookings", (int)Math.Min(m.N, int.MaxValue))),
                new Piece((ref Html w) => w.Text(AnalysisLinks.Whole(w, m.Total.Amount, answer.Currency))))
            { Href = m.Id is { } mid ? AnalysisLinks.Bookings(answer, address, "out", null, mid) : null };
        }))) { Flush = false }.Write(ref h);
    }
}
