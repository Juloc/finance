using System.Globalization;
using Base.Ui;
using Finance.Services;
using Finance.Tax;

namespace Finance.Pages;

/// <summary>The head of the year: ‹ 2026 › (the years that have rules and have begun) and its three figures. A figure that lacks a rate says so and shows no number.</summary>
internal sealed class TaxHead(TaxView view) : IComponent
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
        AnalysisControls.Arrow(ref h, at > 0 ? TaxText.Here(years[at - 1]) : null, "tax.prev_year", Ic.Left);
        h.Open(Tag.B); h.Number(view.Year); h.Close(Tag.B);
        AnalysisControls.Arrow(ref h, at >= 0 && at < years.Count - 1 ? TaxText.Here(years[at + 1]) : null, "tax.next_year", Ic.Right);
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

/// <summary>"Kapitalerträge" of the year with its total, a raised row that leads to what it is made of.</summary>
internal sealed class CapitalRow(CapitalView view) : IComponent
{
    public void Write(ref Html h) => PartRow.Tray(ref h, [new PartRow(PartRow.Tile(Sym.Coins, 2), new T("tax.capital.title"), null, new Piece((ref Html w) => w.Text(CapitalText.Money(w, view.Report.IncomeTotal))))
        { Href = CapitalText.Year(view.Year) }]);
}

/// <summary>One group as a raised row: the sign of its category, the merchant with how many bookings and the category, the sum, and under it (on a wide window beside it) the two keys that decide all of them. The row leads to the bookings.</summary>
internal sealed class TaxRow(TaxGroup g, int year, string here, bool write) : IComponent
{
    public static string Address(TaxGroup g, int year) => TaxText.Year(year) + "/group/" + g.Key;

    public void Write(ref Html h)
    {
        var (icon, cat) = TaxText.Mark(g.Code);
        var keys = write && g.Status == "suggested";
        h.Open(Tag.Li); h.Class("tax-row"u8); if (keys) h.Class("tax-open"u8);
        h.Open(Tag.A); h.Class("tax-go"u8); h.Set(Attr.Href, Address(g, year) + "?back=" + Uri.EscapeDataString(here)); h.Flag(Attr.Data("dialog"));
        PartRow.Tile(icon, cat).Write(ref h);
        h.Open(Tag.Span); h.Class("tax-name"u8);
        h.Open(Tag.B); if (g.Name.Length > 0) h.Text(g.Name); else h.T("tax.no_name"); h.Close(Tag.B);
        h.Open(Tag.Small);
        h.Plural("tax.cases", (int)Math.Min(g.Figure.Count, int.MaxValue));
        h.Text(" · "); h.T("tax.code." + g.Code);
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
    public void Write(ref Html h)
    {
        new ResultPart(titleKey, new Piece((ref Html w) =>
        {
            if (groups.Count == 0) { new Card(null, new Muted(emptyKey)).Write(ref w); return; }
            w.Open(Tag.Ul); w.Class("tax-rows"u8);
            foreach (var g in groups) new TaxRow(g, year, here, write).Write(ref w);
            w.Close(Tag.Ul);
        })) { Bare = true, Right = groups.Count == 0 ? null : new Piece((ref Html w) => w.Plural("tax.cases", (int)Math.Min(groups.Sum(g => g.Figure.Count), int.MaxValue))) }.Write(ref h);
    }
}

/// <summary>"Nach Kategorie": what is confirmed of each main category, the bar how much of what was found that is; a tap narrows the lists to it, a second one takes that off.</summary>
internal sealed class TaxCodes(TaxOverview o, int year, string? chosen) : IComponent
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
                    { Href = TaxText.Here(year, chosen == code ? null : code), Bar = Share(f) is { } share ? (0, share, cat) : null });
            }
            PartRow.Tray(ref w, rows);
            if (chosen is not null) new LinkButton(TaxText.Here(year), "tax.all_codes", ButtonKind.Quiet) { IconName = Ic.X }.Write(ref w);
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
            new PartRow(PartRow.Tile(l.Code == "receipt_missing" ? "file" : Ic.Info, 9), new Piece((ref Html s) => { s.Open(Tag.Span); s.Class("tax-hint"u8); s.T("tax.check." + l.Code, "n", l.Count.ToString(CultureInfo.InvariantCulture)); s.Close(Tag.Span); }), null))))) { Bare = true }.Write(ref h);
    }
}
