using System.Globalization;
using Base.Ui;
using Finance.Services;
using Finance.Tax;

namespace Finance.Pages;

/// <summary>The head of the year: ‹ 2026 › (the years that have rules and have begun) and its three figures. A figure that lacks a rate says so and shows no number.</summary>
internal sealed class TaxHead(TaxView view, string? look) : IComponent
{
    public const string Css = "p/TaxPage.css";

    public void Write(ref Html h)
    {
        h.Use(Css); h.Use(ContractWords.Css);
        var o = view.Overview!;
        var years = view.Settings.Years.OrderBy(y => y).ToList();
        var at = years.IndexOf(view.Year);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("tax-head"u8);
        h.Open(Tag.Div); h.Class("tax-year"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "tax.year");
        AnalysisControls.Arrow(ref h, at > 0 ? TaxText.Here(years[at - 1], look: look) : null, "tax.prev_year", Ic.Left);
        h.Open(Tag.B); h.Number(view.Year); h.Close(Tag.B);
        AnalysisControls.Arrow(ref h, at >= 0 && at < years.Count - 1 ? TaxText.Here(years[at + 1], look: look) : null, "tax.next_year", Ic.Right);
        h.Close(Tag.Div);
        Figure(ref h, "tax.confirmed", o.Confirmed);
        Figure(ref h, "tax.suggested", o.Suggested);
        h.Open(Tag.P); h.T("tax.disclaimer"); h.Close(Tag.P);
        h.Close(Tag.Section);
    }

    private static void Figure(ref Html h, string key, TaxFigure f)
    {
        h.Open(Tag.Div); h.Class("tax-figure"u8);
        h.Open(Tag.Span); h.T(key); h.Close(Tag.Span);
        h.Open(Tag.B); h.Text(TaxText.Amount(h, f)); h.Close(Tag.B);
        h.Open(Tag.Span); h.Plural("tax.cases", (int)Math.Min(f.Count, int.MaxValue)); h.Close(Tag.Span);
        TaxText.Incomplete(ref h, f);
        h.Close(Tag.Div);
    }
}

/// <summary>One group as a raised row: the sign of its category, the merchant with how many bookings and the category, the sum, and under it (on a wide window beside it) the two keys that decide all of them. The row leads to the bookings.</summary>
internal sealed class TaxRow(TaxGroup g, int year, string here, bool write) : IComponent
{
    /// <summary>Where a tap leads; the window of the group when null.</summary>
    public string? Href { get; init; }

    /// <summary>The row whose bookings stand beside the list.</summary>
    public bool Current { get; init; }

    /// <summary>The keys are left out: the other side has them.</summary>
    public bool Quiet { get; init; }

    /// <summary>The list says the category already.</summary>
    public bool Plain { get; init; }

    public static string Address(TaxGroup g, int year) => TaxText.Year(year) + "/group/" + g.Key;

    public void Write(ref Html h)
    {
        var (icon, cat) = TaxText.Mark(g.Code);
        var keys = write && !Quiet && g.Status == "suggested";
        h.Open(Tag.Li); h.Class("tax-row"u8); if (Current) h.Class("on"u8); if (keys) h.Class("tax-open"u8);
        h.Open(Tag.A); h.Class("tax-go"u8); h.Set(Attr.Href, Href ?? Address(g, year) + "?back=" + Uri.EscapeDataString(here)); if (Href is null) h.Flag(Attr.Data("dialog")); if (Current) h.Set(Attr.AriaCurrent, "true");
        PartRow.Tile(icon, cat).Write(ref h);
        h.Open(Tag.Span); h.Class("tax-name"u8);
        h.Open(Tag.B); if (g.Name.Length > 0) h.Text(g.Name); else h.T("tax.no_name"); h.Close(Tag.B);
        h.Open(Tag.Small);
        h.Plural("tax.cases", (int)Math.Min(g.Figure.Count, int.MaxValue));
        if (!Plain || g.Code.Contains('.', StringComparison.Ordinal)) { h.Text(" · "); h.T("tax.code." + g.Code); }
        if (g.Percent is { } p && p < 100) { h.Text(" · "); h.T("tax.share", "p", p.ToString("0.##", CultureInfo.InvariantCulture)); }
        if (g.NoReceipt is > 0 and var missing) { h.Text(" · "); h.T("tax.no_receipt", "n", missing.ToString(CultureInfo.InvariantCulture)); }
        h.Close(Tag.Small);
        h.Close(Tag.Span);
        h.Open(Tag.B); h.Class("tax-sum"u8); h.Text(TaxText.Amount(h, g.Figure)); h.Close(Tag.B);
        h.Close(Tag.A);
        if (keys)
        {
            h.Open(Tag.Div); h.Class("tax-keys"u8);
            PostButton.Write(ref h, Address(g, year), "tax.dialog.confirm", ButtonKind.Tonal, Ic.Check, false, [("do", "confirm"), ("whole", "1"), ("back", here)]);
            PostButton.Write(ref h, Address(g, year), "tax.dialog.reject", ButtonKind.Quiet, Ic.X, false, [("do", "reject"), ("whole", "1"), ("back", here)]);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Li);
    }
}

/// <summary>The groups of one status under their title, each raised in one tray.</summary>
internal sealed class TaxRows(string titleKey, string emptyKey, IReadOnlyList<TaxGroup> groups, int year, string here, bool write) : IComponent
{
    public Func<TaxGroup, TaxRow>? Row { get; init; }

    public void Write(ref Html h)
    {
        new ResultPart(titleKey, new Piece((ref Html w) =>
        {
            if (groups.Count == 0) { new Card(null, new Muted(emptyKey)).Write(ref w); return; }
            w.Open(Tag.Ul); w.Class("tax-rows"u8);
            foreach (var g in groups) (Row?.Invoke(g) ?? new TaxRow(g, year, here, write)).Write(ref w);
            w.Close(Tag.Ul);
        })) { Bare = true, Right = groups.Count == 0 ? null : new Piece((ref Html w) => w.Plural("tax.cases", (int)Math.Min(groups.Sum(g => g.Figure.Count), int.MaxValue))) }.Write(ref h);
    }
}

/// <summary>"Nach Kategorie": what is confirmed of each main category, the bar how much of what was found that is; a tap narrows the lists to it, a second one takes that off.</summary>
internal sealed class TaxCodes(TaxOverview o, int year, string? chosen, string? look) : IComponent
{
    public void Write(ref Html h) =>
        new ResultPart("tax.by_code", new Piece((ref Html w) =>
        {
            List<IComponent> rows = [];
            foreach (var entry in GermanyTax.Catalogue.Where(e => e.Parent is null))
            {
                if (o.Codes.FirstOrDefault(x => x.Code == entry.Code) is not { } f) continue;
                var (icon, cat) = TaxText.Mark(entry.Code);
                var code = entry.Code;
                rows.Add(new PartRow(PartRow.Tile(icon, cat), new T("tax.code." + code), f.Suggested.Count == 0 ? null : new Piece((ref Html s) => s.T("tax.more_suggested", "amount", TaxText.Amount(s, f.Suggested))), new Piece((ref Html s) => s.Text(TaxText.Amount(s, f.Confirmed))))
                    { Href = TaxText.Here(year, chosen == code ? null : code, look: look), Bar = Share(f) is { } share ? (0, share, cat) : null });
            }
            PartRow.Tray(ref w, rows);
            if (chosen is not null) new LinkButton(TaxText.Here(year, look: look), "tax.all_codes", ButtonKind.Quiet) { IconName = Ic.X }.Write(ref w);
        })) { Bare = true, Right = chosen is null ? new T("tax.confirmed") : new Piece((ref Html w) => w.T("tax.only_code", "name", w.Plain("tax.code." + chosen))) }.Write(ref h);

    /// <summary>How much of what was found is confirmed, in per cent; null when a sum lacks a rate.</summary>
    public static double? Share(TaxCodeFigures f)
    {
        if (!f.Confirmed.Total.Complete || !f.Suggested.Total.Complete) return null;
        var (c, s) = (PlanText.Num(f.Confirmed.Total.Amount), PlanText.Num(f.Suggested.Total.Amount));
        return c + s > 0 && c >= 0 ? (double)(c / (c + s) * 100) : null;
    }
}

/// <summary>What is worth a look before the year is handed on: the lines of its checklist that are true, but for those the page shows anyway.</summary>
internal sealed class TaxHints(TaxOverview o) : IComponent
{
    public void Write(ref Html h)
    {
        var lines = o.Checklist.Where(l => l.Code is not ("open_suggestions" or "year_not_over")).ToList();
        if (lines.Count == 0) return;
        new ResultPart("tax.look", new Piece((ref Html w) => PartRow.Tray(ref w, lines.Select(l =>
            new PartRow(PartRow.Tile(l.Code == "receipt_missing" ? "file" : Ic.Info, 9), new Piece((ref Html s) => { s.Open(Tag.Span); s.Class("tax-hint"u8); s.T("tax.check." + l.Code, "n", l.Count.ToString(CultureInfo.InvariantCulture)); s.Close(Tag.Span); }), null, new Text("")))))) { Bare = true }.Write(ref h);
    }
}

/// <summary>A card for each main category: what is confirmed of it, what is only suggested, and its groups, those to decide first.</summary>
internal sealed class TaxByCode(TaxOverview o, IReadOnlyList<TaxGroup> groups, int year, string here, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("tax-codes"u8);
        foreach (var entry in GermanyTax.Catalogue.Where(e => e.Parent is null))
        {
            if (o.Codes.FirstOrDefault(x => x.Code == entry.Code) is not { } f) continue;
            var (icon, cat) = TaxText.Mark(entry.Code);
            var of = groups.Where(g => g.Status != "rejected" && GermanyTax.RootOf(g.Code) == entry.Code).OrderBy(g => g.Status == "suggested" ? 0 : 1).ToList();
            h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("tax-code"u8);
            h.Open(Tag.Div); h.Class("tax-code-head"u8);
            PartRow.Tile(icon, cat).Write(ref h);
            h.Open(Tag.H2); h.T("tax.code." + entry.Code); h.Close(Tag.H2);
            h.Open(Tag.B); h.Text(TaxText.Amount(h, f.Confirmed)); h.Close(Tag.B);
            h.Close(Tag.Div);
            if (TaxCodes.Share(f) is { } share) new Meter(share, 100) { LabelKey = "tax.code." + entry.Code, Bare = true, Cat = cat }.Write(ref h);
            if (f.Suggested.Count > 0) { h.Open(Tag.P); h.Class("tax-why"u8); h.T("tax.more_suggested", "amount", TaxText.Amount(h, f.Suggested)); h.Close(Tag.P); }
            h.Open(Tag.Ul); h.Class("tax-rows"u8);
            foreach (var g in of) new TaxRow(g, year, here, write) { Plain = true }.Write(ref h);
            h.Close(Tag.Ul);
            h.Close(Tag.Section);
        }
        h.Close(Tag.Div);
    }
}

/// <summary>One after the other: the groups at the left, the bookings of the opened one with its keys at the right. On a narrow window the list stands alone and a tap opens the window of the group.</summary>
internal sealed class TaxSides(IReadOnlyList<TaxGroup> wait, IReadOnlyList<TaxGroup> sure, TaxGroupView? open, int year, string here, FormState state, bool write, IComponent[] more) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("tax-sides"u8);
        h.Open(Tag.Div); h.Class("stack"u8);
        Lists(ref h, wide: true);
        Lists(ref h, wide: false);
        foreach (var m in more) m.Write(ref h);
        h.Close(Tag.Div);
        if (open is { } o)
        {
            h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("tax-side"u8);
            h.Open(Tag.Div); h.Class("tax-code-head"u8);
            var (icon, cat) = TaxText.Mark(o.Group.Code);
            PartRow.Tile(icon, cat).Write(ref h);
            h.Open(Tag.H2); if (o.Group.Name.Length > 0) h.Text(o.Group.Name); else h.T("tax.no_name"); h.Close(Tag.H2);
            h.Open(Tag.B); h.Text(TaxText.Amount(h, o.Group.Figure)); h.Close(Tag.B);
            h.Close(Tag.Div);
            if (write)
            {
                h.Open(Tag.Div); h.Class("tax-keys"u8);
                foreach (var k in TaxGroupForm.Keys(o.Group.Status)) k.Write(ref h);
                h.Close(Tag.Div);
            }
            new TaxGroupForm(o, year, here, state, write).Write(ref h);
            h.Close(Tag.Section);
        }
        h.Close(Tag.Div);
    }

    private void Lists(ref Html h, bool wide)
    {
        h.Open(Tag.Div); h.Class("stack"u8); h.Class(wide ? "tax-wide" : "tax-narrow");
        TaxRow Row(TaxGroup g) => wide ? new(g, year, here, write) { Quiet = true, Current = g.Key == open?.Group.Key, Href = here + (here.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "open=" + g.Key } : new(g, year, here, write);
        new TaxRows("tax.status.suggested", "tax.nothing_to_check", wait, year, here, write) { Row = Row }.Write(ref h);
        if (sure.Count > 0) new TaxRows("tax.status.confirmed", "tax.nothing_confirmed", sure, year, here, write) { Row = Row }.Write(ref h);
        h.Close(Tag.Div);
    }
}
