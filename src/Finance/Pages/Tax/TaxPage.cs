using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Rates;
using Finance.Services;
using Finance.Tax;

namespace Finance.Pages;

internal static class TaxContext
{
    /// <summary>The number of a route part (a year); 0 when it is none.</summary>
    public static int RouteInt(this PageContext c, string name) => int.TryParse(c.Route(name), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
}

/// <summary>The words and addresses the pages of Steuern share.</summary>
internal static class TaxText
{
    public static string CaseAction(Guid id) => "/tax/case/" + id.ToString("D");

    public static string Year(int year) => "/tax/" + year.ToString(CultureInfo.InvariantCulture);

    /// <summary>The address of the year with the narrowing of the page (a code, a list and its cursor) kept.</summary>
    public static string Here(int year, string? code = null, string? status = null, string? after = null)
    {
        var query = new List<string>();
        if (code is not null) query.Add("code=" + Uri.EscapeDataString(code));
        if (status is not null) query.Add("status=" + Uri.EscapeDataString(status));
        if (after is not null) query.Add("after=" + Uri.EscapeDataString(after));
        return Year(year) + (query.Count == 0 ? "" : "?" + string.Join('&', query));
    }

    /// <summary>The icon and colour of a root of the catalogue; the codes below it take their root's.</summary>
    public static (string Icon, int Cat) Mark(string code) => GermanyTax.RootOf(code) switch
    {
        "werbungskosten" => (Sym.Briefcase, 6), "sonderausgaben" => (Sym.Gift, 7), "spenden" => ("heart", 8), "aussergewoehnliche_belastungen" => ("pill", 3), "sonstige" => (Sym.Tag, 9), _ => ("home", 2),
    };

    /// <summary>An amount of a figure with the words that say it is not all of it; a figure that lacks a rate has no whole-looking number.</summary>
    public static string Amount(in Html h, TaxFigure f) => f.Total.Complete ? PlanText.Money(h, PlanText.Num(f.Total.Amount), f.Total.Currency) : "–";

    public static void Incomplete(ref Html h, TaxFigure f)
    {
        if (f.Total.Complete) return;
        h.Open(Tag.P); h.Class("rm"u8); h.Class("tax-note"u8);
        h.T("wealth.without", "what", WealthText.Missing(h.Texts, f.Total.Missing)); h.Text(" · "); h.Open(Tag.A); h.Set(Attr.Href, "/wealth/rates"); h.T("wealth.rates"); h.Close(Tag.A);
        h.Close(Tag.P);
    }

    /// <summary>A case of a booking: the name it was paid to, else the counterparty, else "no name".</summary>
    public static string Name(in Html h, TaxCandidateDto c) => c.Merchant.Length > 0 ? c.Merchant : c.Counterparty.Length > 0 ? c.Counterparty : h.Plain("tax.no_name");
}

/// <summary>
/// Analyse › Steuern (PAGES.md, the draft of M6c): the year with its figures (confirmed and suggested are never added), the checklist, the cases to check and the confirmed ones as lists, and the tree of the catalogue; the year, a code and
/// a list are in the address. A case is decided on its own page; "Jahr prüfen", the export, the print view, what was learned and adding by hand are pages of their own. While the assistant is off the page says so and leads to its switch.
/// </summary>
// the trips are the stopgap of the wrappers (the store opens its own connections, every one counts); M7 brings it to a handful
[Page("/tax/{year:int?}", FinanzenHost.Perm.Read)]
[Budget(Calls = 1, Trips = 30, Kb = 120, Ms = 150)]
public sealed class TaxPage(ReadTaxView read) : Page
{
    private TaxView _view = null!;
    private string? _code;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _code = string.IsNullOrEmpty(c.Query("code")) ? null : c.Query("code");
        var year = int.TryParse(c.Route("year"), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : (int?)null;
        var r = await c.Run(read, new TaxViewQuery(year, _code, string.IsNullOrEmpty(c.Query("status")) ? null : c.Query("status"), string.IsNullOrEmpty(c.Query("after")) ? null : c.Query("after")));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("tax.title").WithoutHead().Add(new HiddenHeading("tax.title"));
        page.Add(new AnalysisCapsule("tax"));
        if (!_view.Settings.Enabled)
        {
            page.Add(new Card(null, new EmptyState(Ic.Lock, "tax.disabled.title", "tax.disabled.text", "/settings/tax", "tax.disabled.go", Ic.Right)));
            return;
        }
        var (year, overview) = (_view.Year, _view.Overview!);
        page.Add(new YearStepper(_view));
        page.Add(new Piece((ref Html h) => { h.Open(Tag.P); h.Class("rm"u8); h.T("tax.disclaimer"); h.Close(Tag.P); }));
        page.Add(Actions.Links(year, _write));
        var nothing = overview.Confirmed.Count == 0 && overview.Suggested.Count == 0 && (_view.Other?.Items.Count ?? 0) == 0;
        if (nothing)
        {
            page.Add(new Card(null, new EmptyState(Ic.Search, "tax.empty.title", "tax.empty.text", _write ? TaxText.Year(year) + "/check" : null, "tax.run", Ic.Refresh)));
            if (Actions.Bar(year, _write) is { } first) page.Add(first);
            return;
        }
        page.Add(new Figures(overview));
        if (overview.Checklist.Count > 0) page.Add(new Checklist(year, overview));
        if (_view.Other is { } one) page.Add(new Columns(new CaseList(year, _code, _view.Status!, one, _write, true), new Tree(year, overview, _code)));
        else page.Add(new Columns(new Stack(new CaseList(year, _code, "suggested", _view.Open!, _write, false) { Total = _code is null ? (int)overview.Suggested.Count : null }, new CaseList(year, _code, "confirmed", _view.Confirmed!, _write, false) { Total = _code is null ? (int)overview.Confirmed.Count : null }), new Tree(year, overview, _code)));
        if (Actions.Bar(year, _write) is { } bar) page.Add(bar);
    }

    private sealed class Columns(IComponent left, IComponent right) : IComponent
    {
        public void Write(ref Html h) { h.Open(Tag.Div); h.Class("tax-cols"u8); left.Write(ref h); h.Open(Tag.Div); h.Class("tax-side"u8); right.Write(ref h); h.Close(Tag.Div); h.Close(Tag.Div); }
    }

    private sealed class Stack(params IComponent[] parts) : IComponent
    {
        public void Write(ref Html h) { h.Open(Tag.Div); h.Class("stack"u8); foreach (var p in parts) p.Write(ref h); h.Close(Tag.Div); }
    }
}

/// <summary>‹ 2026 ›: the years that have rules and have begun; the arrow of a year that does not exist is off.</summary>
internal sealed class YearStepper(TaxView view) : IComponent
{
    public void Write(ref Html h)
    {
        var years = view.Settings.Years.OrderBy(y => y).ToList();
        var at = years.IndexOf(view.Year);
        h.Open(Tag.Div); h.Class("step"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "tax.year");
        AnalysisControls.Arrow(ref h, at > 0 ? TaxText.Year(years[at - 1]) : null, "tax.prev_year", Ic.Left);
        h.Open(Tag.Span); h.Class("period-name"u8); h.Open(Tag.Span); h.Class("period-text"u8); h.Number(view.Year); h.Close(Tag.Span); h.Close(Tag.Span);
        AnalysisControls.Arrow(ref h, at >= 0 && at < years.Count - 1 ? TaxText.Year(years[at + 1]) : null, "tax.next_year", Ic.Right);
        h.Close(Tag.Div);
    }
}

/// <summary>Bestätigt, Vorgeschlagen, Zu prüfen: three numbers, the first two in euros and never added together. A figure that lacks a rate says so and shows no number.</summary>
internal sealed class Figures(TaxOverview o) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("stack"u8);
        new NumberStrip("tax.numbers", new NumberBox("check", TaxText.Amount(h, o.Confirmed), "tax.confirmed"), new NumberBox("clock", TaxText.Amount(h, o.Suggested), "tax.suggested"), new NumberBox("list", (int)Math.Min(o.Suggested.Count, int.MaxValue), "tax.to_check")).Write(ref h);
        h.Open(Tag.P); h.Class("rm"u8);
        h.T("tax.confirmed_count", "n", o.Confirmed.Count.ToString(CultureInfo.InvariantCulture)); h.Text(" · "); h.T("tax.suggested_count", "n", o.Suggested.Count.ToString(CultureInfo.InvariantCulture));
        if (o.Strong > 0) { h.Text(" · "); h.T("tax.strong_of", "n", o.Strong.ToString(CultureInfo.InvariantCulture)); }
        h.Close(Tag.P);
        TaxText.Incomplete(ref h, o.Confirmed);
        TaxText.Incomplete(ref h, o.Suggested);
        h.Close(Tag.Section);
    }
}

/// <summary>"Steuerjahr prüfen": the lines of the year's checklist that are true, folded; a list to go through, not a check of a tax return.</summary>
internal sealed class Checklist(int year, TaxOverview o) : IComponent
{
    public void Write(ref Html h)
    {
        var rows = o.Checklist.Select(line => new ListRow(null, new Piece((ref Html w) =>
        {
            if (line.Count > 0) w.T("tax.check." + line.Code, "n", line.Count.ToString(CultureInfo.InvariantCulture)); else w.T("tax.check." + line.Code);
        }), null, new Piece((ref Html w) =>
        {
            var href = line.Code switch { "open_suggestions" => TaxText.Here(year, null, "suggested"), "receipt_missing" => TaxText.Here(year, null, "confirmed"), _ => null };
            if (href is not null) new LinkButton(href, "tax.show", ButtonKind.Quiet) { IconName = Ic.Right }.Write(ref w);
        })));
        new FoldCard("tax.checklist.title", new Piece((ref Html w) => { w.Open(Tag.P); w.Class("rm"u8); w.T("tax.checklist.sub"); w.Close(Tag.P); }), new RowList(rows)) { SubText = o.Checklist.Count.ToString(CultureInfo.InvariantCulture) }.Write(ref h);
    }
}

/// <summary>"Nach Kategorie": the catalogue as a tree with a bar of how much of what was suggested and confirmed is confirmed; a tap narrows the lists to the code, a second tap takes it off.</summary>
internal sealed class Tree(int year, TaxOverview o, string? chosen) : IComponent
{
    public void Write(ref Html h)
    {
        var rows = new List<IComponent>();
        foreach (var entry in GermanyTax.Catalogue)
        {
            var f = o.Codes.FirstOrDefault(x => x.Code == entry.Code);
            if (f is null) continue;
            var child = entry.Parent is not null;
            var (icon, cat) = TaxText.Mark(entry.Code);
            var (c, s) = (f.Confirmed.Total.Complete ? PlanText.Num(f.Confirmed.Total.Amount) : (decimal?)null, f.Suggested.Total.Complete ? PlanText.Num(f.Suggested.Total.Amount) : (decimal?)null);
            var bar = c is { } cv && s is { } sv && cv + sv > 0 ? new Meter((double)cv, (double)(cv + sv)) { LabelKey = "tax.code." + entry.Code, Bare = true, Cat = cat } : null;
            var code = entry.Code;
            rows.Add(new ListRow(child ? null : new Avatar("") { IconName = icon, Cat = cat }, new Piece((ref Html w) => { if (child) { w.Open(Tag.Span); w.Class("an-child"u8); } w.T("tax.code." + code); if (child) w.Close(Tag.Span); }), null,
                new Piece((ref Html w) => w.Text(TaxText.Amount(w, f.Confirmed))))
            { Href = TaxText.Here(year, chosen == entry.Code ? null : entry.Code), Extra = bar is null ? null : [bar] });
        }
        h.Open(Tag.Div); h.Class("stack"u8);
        new Card("tax.by_code", new RowList(rows), new Piece((ref Html w) => { w.Open(Tag.P); w.Class("rm"u8); w.T("tax.tree_note"); w.Close(Tag.P); })) { Flush = false }.Write(ref h);
        if (chosen is not null) new LinkButton(TaxText.Year(year), "tax.all_codes", ButtonKind.Quiet) { IconName = Ic.X }.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>A list of cases: the heading with how many, a row each (the name, the code, how sure, what is known of the receipt, the share, the reason in a sentence, the amount) and under a suggestion the two buttons that decide it.</summary>
internal sealed class CaseList(int year, string? code, string status, Page<TaxCandidateDto> page, bool write, bool focus) : IComponent
{
    public int? Total { get; init; }

    public void Write(ref Html h)
    {
        var here = TaxText.Here(year, code);
        h.Open(Tag.Section); h.Class("stack"u8);
        h.Open(Tag.H2); h.Class("card-title"u8); h.T(status == "suggested" ? "tax.open_list" : status == "confirmed" ? "tax.confirmed_list" : "tax.rejected_list", "n", (Total ?? page.Items.Count).ToString(CultureInfo.InvariantCulture)); h.Close(Tag.H2);
        if (page.Items.Count == 0)
        {
            new Muted(new Piece((ref Html mw) => { mw.T(status == "suggested" ? "tax.nothing_to_check" : status == "confirmed" ? "tax.nothing_confirmed" : "tax.nothing_rejected"); })).Write(ref h);
        }
        else
        {
            new Card(null, new RowList(page.Items.Select(c => Row(c, here)))) { Flush = false }.Write(ref h);
            if (page.Next is { } next) new LinkButton(TaxText.Here(year, code, status, next), "tax.more", ButtonKind.Quiet) { IconName = Ic.Down }.Write(ref h);
        }
        if (focus) new LinkButton(TaxText.Here(year, code), "common.back", ButtonKind.Quiet) { IconName = Ic.Left }.Write(ref h);
        else if (status == "confirmed") new LinkButton(TaxText.Here(year, code, "rejected"), "tax.rejected_list_link", ButtonKind.Quiet) { IconName = Ic.Eye }.Write(ref h);
        h.Close(Tag.Section);
    }

    private ListRow Row(TaxCandidateDto c, string here) =>
        new(new Piece((ref Html w) => new Avatar(TaxText.Name(w, c)) { IconName = null, Cat = (c.MerchantId?.GetHashCode() ?? c.Counterparty.GetHashCode()) & 0x7fffffff, Size = AvatarSize.Row }.Write(ref w)),
            new Link("/tax/case/" + c.Id.ToString("D") + "?back=" + Uri.EscapeDataString(here), new Piece((ref Html w) => w.Text(TaxText.Name(w, c)))),
            new Piece((ref Html w) =>
            {
                w.Open(Tag.Span); w.Class("tag"u8); w.T("tax.code." + c.Code); w.Close(Tag.Span);
                if (c.Strength is { } strength) { w.Text(" · "); w.T("tax.strength." + strength); }
                if (c.Receipt is { } receipt) { w.Text(" · "); w.T("tax.receipt." + receipt); }
                if (PlanText.Num(c.Percent) < 100) { w.Text(" · "); w.T("tax.share", "p", PlanText.Num(c.Percent).ToString("0.##", CultureInfo.InvariantCulture)); }
                w.Open(Tag.Span); w.Class("tax-reason"u8); if (w.TryT("tax.reason." + c.Reason)) { } w.Close(Tag.Span);
            }),
            new Piece((ref Html w) =>
            {
                w.Open(Tag.Span); w.Class("row-end"u8);
                w.Text(PlanText.Money(w, Math.Abs(PlanText.Num(c.Amount)), c.Currency));
                if (PlanText.Num(c.Percent) < 100) { w.Open(Tag.Span); w.Class("an-share"u8); w.T("tax.counts", "amount", PlanText.Money(w, Math.Abs(PlanText.Num(c.Eligible)), c.Currency)); w.Close(Tag.Span); }
                w.Close(Tag.Span);
                if (write && c.Status == "suggested")
                {
                    w.Open(Tag.Span); w.Class("tax-actions"u8);
                    PostButton.Write(ref w, TaxText.CaseAction(c.Id), "tax.dialog.confirm", ButtonKind.Tonal, Ic.Check, false, [("do", "confirm"), ("back", here)]);
                    PostButton.Write(ref w, TaxText.CaseAction(c.Id), "tax.dialog.reject", ButtonKind.Quiet, Ic.X, false, [("do", "reject"), ("back", here)]);
                    w.Close(Tag.Span);
                }
            }));
}

/// <summary>
/// The ways of the page. The bar holds the steps of the year ("Jahr prüfen", adding by hand, choosing several cases): on a phone the frame puts it into the pill ("+" and "⋯"), on a wide screen it floats, and three fit there.
/// The ways to read the year (the export, the print view, what was learned) are a row of quiet links under the note, so no bar is ever wider than the screen.
/// </summary>
internal static class Actions
{
    public static ActionBar? Bar(int year, bool write)
    {
        if (!write) return null;
        var y = TaxText.Year(year);
        return new ActionBar(null, null,
            new LinkButton(y + "/bulk", "tax.select", ButtonKind.Quiet) { IconName = Ic.Check }, new LinkButton(y + "/add", "tax.add_manual", ButtonKind.Quiet) { IconName = Ic.Plus },
            new LinkButton(y + "/check", "tax.run", ButtonKind.Primary) { IconName = Ic.Refresh });
    }

    public static IComponent Links(int year, bool write)
    {
        var y = TaxText.Year(year);
        List<IComponent> list = [new LinkButton(y + "/print", "tax.print", ButtonKind.Quiet) { IconName = "file" }, new LinkButton("/tax/mappings", "tax.mappings", ButtonKind.Quiet) { IconName = Ic.List }];
        if (write) list.Insert(0, new LinkButton(y + "/export", "tax.export", ButtonKind.Quiet) { IconName = Ic.Down });
        IComponent[] all = [.. list];
        return new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("tax-actions"u8); foreach (var c in all) c.Write(ref h); h.Close(Tag.Div); });
    }
}
