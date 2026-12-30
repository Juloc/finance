using System.Globalization;
using Base.Core;
using Base.Ui;
using Finance.Rates;
using Finance.Services;
using Finance.Tax;

namespace Finance.Pages;

/// <summary>
/// Steuern › Kapitalerträge of a year: the figures as recorded and what each is made of. A row folds open to its parts, and a part leads to its trade or booking. No tax calculation.
/// </summary>
[Page("/tax/{year:int}/capital", FinanzenHost.Perm.Read)]
[Budget(Calls = 1, Trips = 4, Kb = 200, Ms = 150)]
public sealed class CapitalPage(ReadCapitalIncome read, Finance.Banks.BankPictures pictures) : Page
{
    private CapitalView _view = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var year = c.RouteInt("year");
        var r = await c.Run(read, new CapitalQuery(year));
        // the assistant is off: the page of the year says so and leads to its switch
        if (r.Error?.Code == TaxInput.Disabled) { c.Redirect(TaxText.Year(year)); return; }
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("tax.capital.title").Layout("stack").Back(TaxText.Year(_view.Year));
        var head = new CapitalHead(_view);
        var report = _view.Report;
        if (report.Empty)
        {
            page.Add(new Piece((ref Html h) => new ResultScreen(head).Write(ref h)));
            page.Add(new Card(null, new EmptyState(Ic.Search, "tax.capital.empty.title", "tax.capital.empty.text")));
        }
        else
        {
            List<IComponent> left = [], right = [];
            if (report.Dividends.Count > 0) left.Add(CapitalParts.Dividends(_view, _write, pictures));
            if (report.Interest.Count > 0) left.Add(CapitalParts.Interest(_view, _write, pictures));
            if (report.Sales.Count > 0) right.Add(CapitalParts.Sales(_view, _write, pictures));
            if (report.Taxes.Count > 0) right.Add(CapitalParts.Taxes(_view, _write));
            page.Add(new ResultScreen(head, [.. left], [.. right]));
        }
        page.Add(new Piece((ref Html h) => { h.Open(Tag.P); h.Class("tax-note"u8); h.Use(TaxHead.Css); h.T("tax.capital.note"); h.Close(Tag.P); }));
    }
}

/// <summary>The words, amounts and addresses of the page of the capital income.</summary>
internal static class CapitalText
{
    public static string Year(int year) => TaxText.Year(year) + "/capital";

    /// <summary>"–" for what lacks a rate or is not known; never a part of a figure.</summary>
    public static string Money(in Html h, Total total) => total.Complete ? PlanText.Money(h, total.Rounded, total.Currency) : "–";

    public static string Money(in Html h, Conversion? amount) => amount?.Value is { } v ? PlanText.Money(h, v.Rounded, v.Currency) : "–";

    public static Total Sum(IEnumerable<Conversion> amounts)
    {
        var sum = new Sum("EUR");
        foreach (var a in amounts) sum.Add(a);
        return sum.Total();
    }

    public static string Pieces(decimal quantity) => quantity.ToString("0.########", CultureInfo.CurrentCulture);

    /// <summary>A trade leads to its form, for a person who may only read to its depot.</summary>
    public static string Trade(Guid account, Guid trade, bool write) => "/wealth/depots/" + account.ToString("D") + (write ? "/trades/" + trade.ToString("D") : "");
}

/// <summary>The head: the year with its arrows and the three figures, each with a way to what it is made of.</summary>
internal sealed class CapitalHead(CapitalView view) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(TaxHead.Css);
        var years = view.Years.OrderBy(y => y).ToList();
        var at = years.IndexOf(view.Year);
        var year = view.Year;
        var report = view.Report;
        var stepper = new Piece((ref Html w) =>
        {
            w.Open(Tag.Span); w.Class("tax-year"u8); w.Set(Attr.Role, "group"); w.AttrT(Attr.AriaLabel, "tax.year");
            AnalysisControls.Arrow(ref w, at > 0 ? CapitalText.Year(years[at - 1]) : null, "tax.prev_year", Ic.Left);
            w.Open(Tag.B); w.Number(year); w.Close(Tag.B);
            AnalysisControls.Arrow(ref w, at >= 0 && at < years.Count - 1 ? CapitalText.Year(years[at + 1]) : null, "tax.next_year", Ic.Right);
            w.Close(Tag.Span);
        });
        new ResultHead(new Avatar(h.Plain("tax.capital.title")) { IconName = Sym.Coins, Cat = 2, Size = AvatarSize.PageHead }, h.Plain("tax.capital.title"), stepper,
            Figure("tax.capital.income", report.IncomeTotal, new Piece((ref Html w) =>
            {
                // the parts under the head carry the same sums: here only what there is, in words
                var parts = new List<string>(2);
                if (report.Dividends.Count > 0) parts.Add(w.Plain("tax.capital.dividends") + " " + CapitalText.Money(w, report.DividendTotal));
                if (report.Interest.Count > 0) parts.Add(w.Plain("tax.capital.interest") + " " + CapitalText.Money(w, report.InterestTotal));
                w.Text(string.Join(" · ", parts).Replace(" €", "\u00a0€", StringComparison.Ordinal));
            })),
            Figure("tax.capital.gains", report.GainTotal, new Piece((ref Html w) =>
            {
                w.Plural("tax.capital.sales_count", report.Sales.Count);
                if (report.UnknownSales > 0) { w.Text(" · "); w.Plural("tax.capital.unknown_sales", report.UnknownSales); }
            })),
            Figure("tax.capital.taxes", report.TaxTotal, new Piece((ref Html w) => w.Plural("tax.capital.entries", report.Taxes.Count)))
        ).Write(ref h);
    }

    private static ResultFigure Figure(string key, Total total, IComponent under) => new(key, new Piece((ref Html h) => h.Text(CapitalText.Money(h, total))), total.Complete ? under : new Piece((ref Html h) =>
    {
        under.Write(ref h);
        h.Text(" · "); h.T("wealth.without", "what", WealthText.Missing(h.Texts, total.Missing)); h.Text(" · ");
        h.Open(Tag.A); h.Set(Attr.Href, "/wealth/rates"); h.T("wealth.rates"); h.Close(Tag.A);
    }));
}

/// <summary>The four parts, each rows that fold open or lead on. A long list shows the first <see cref="Shown"/> and says how many more there are.</summary>
internal static class CapitalParts
{
    private const int Shown = 20;

    private static string Name(IReadOnlyDictionary<Guid, string> names, Guid? id) => id is { } i && names.TryGetValue(i, out var n) ? n : "";

    // an account beside a row's figure: its sign and name
    private static Piece Account(CapitalView v, Finance.Banks.BankPictures pictures, Guid? id) => new((ref Html h) =>
        AccountMark.Line(ref h, id is { } i ? v.Faces.GetValueOrDefault(i) : null, Name(v.Accounts, id), pictures));

    /// <summary>The first rows, and a line that says how many are not shown.</summary>
    private static List<IComponent> First<T>(IReadOnlyList<T> items, Func<T, IComponent> row)
    {
        List<IComponent> rows = [.. items.Take(Shown).Select(row)];
        if (items.Count > Shown)
        {
            var more = items.Count - Shown;
            rows.Add(new PartRow(null, new Piece((ref Html h) => h.T("tax.capital.more", "n", more.ToString(CultureInfo.InvariantCulture))), null));
        }
        return rows;
    }

    private static IComponent Part(string anchor, string titleKey, Total total, IReadOnlyList<IComponent> rows) => new Piece((ref Html h) =>
    {
        h.Open(Tag.Div); h.Set(Attr.Id, anchor);
        new ResultPart(titleKey, PartRow.Rows(rows)) { Bare = true, Right = new Piece((ref Html w) => w.Text(CapitalText.Money(w, total))) }.Write(ref h);
        h.Close(Tag.Div);
    });

    private static IComponent Text(string text) => new Piece((ref Html h) => h.Text(text));
    private static IComponent Money(Conversion? amount) => new Piece((ref Html h) => h.Text(CapitalText.Money(h, amount)));
    private static IComponent Money(Total total) => new Piece((ref Html h) => h.Text(CapitalText.Money(h, total)));
    private static IComponent Words(string key) => new Piece((ref Html h) => h.T(key));

    public static IComponent Dividends(CapitalView v, bool write, Finance.Banks.BankPictures pictures)
    {
        var groups = v.Report.Dividends.GroupBy(d => d.SecurityId).Select(g => (Id: g.Key, Name: Name(v.Securities, g.Key), Items: g.ToList())).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return Part("dividends", "tax.capital.dividends_by", v.Report.DividendTotal, First(groups, g =>
            new PartRow(PartRow.Tile(Sym.Coins, 2), Account(v, pictures, g.Items[0].AccountId), new Piece((ref Html h) => h.Plural("tax.capital.payments", g.Items.Count)), Money(CapitalText.Sum(g.Items.Select(d => d.Amount))))
            {
                Body = new RowList([.. First(g.Items, d => new PartRow(null, Text(PlanText.Day(d.Day)), Account(v, pictures, d.AccountId), Money(d.Amount)) { Href = CapitalText.Trade(d.AccountId, d.TradeId, write) })]),
            }));
    }

    public static IComponent Interest(CapitalView v, bool write, Finance.Banks.BankPictures pictures)
    {
        var groups = v.Report.Interest.GroupBy(i => i.AccountId).Select(g => (Name: Name(v.Accounts, g.Key), Items: g.ToList())).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return Part("interest", "tax.capital.interest_by", v.Report.InterestTotal, First(groups, g =>
            new PartRow(PartRow.Tile(Sym.Safe, 4), Account(v, pictures, g.Items[0].AccountId), new Piece((ref Html h) => h.Plural("tax.capital.payments", g.Items.Count)), Money(CapitalText.Sum(g.Items.Select(i => i.Amount))))
            {
                Body = new RowList([.. First(g.Items, i => new PartRow(null, Text(PlanText.Day(i.Day)), Words(i.BookingId is null ? "tax.capital.in_depot" : "tax.capital.booking"), Money(i.Amount))
                {
                    Href = i.BookingId is { } booking ? "/bookings/" + booking.ToString("D") : CapitalText.Trade(i.AccountId, i.TradeId!.Value, write),
                })]),
            }));
    }

    public static IComponent Sales(CapitalView v, bool write, Finance.Banks.BankPictures pictures) =>
        Part("sales", "tax.capital.sales", v.Report.GainTotal, First(v.Report.Sales, s =>
        {
            List<IComponent> parts =
            [
                new PartRow(null, Words("tax.capital.proceeds"), Account(v, pictures, s.AccountId), Money(s.Proceeds)) { Href = CapitalText.Trade(s.AccountId, s.TradeId, write) },
                .. First(s.Purchases, p => new PartRow(null,
                    new Piece((ref Html h) => { if (p.TradeId is null) h.T("tax.capital.no_purchase"); else h.T("tax.capital.bought", "day", PlanText.Day(p.Day)); }),
                    new Piece((ref Html h) => h.T("tax.capital.pieces", "n", CapitalText.Pieces(p.Quantity))),
                    p.Cost is null ? Words("tax.capital.unknown") : Money(p.Cost))
                {
                    Href = p.TradeId is { } id ? CapitalText.Trade(p.AccountId, id, write) : null,
                }),
            ];
            return new PartRow(PartRow.Tile(Ic.Refresh, 6), Text(Name(v.Securities, s.SecurityId)),
                new Piece((ref Html h) => { h.Text(PlanText.Day(s.Day) + " · "); h.T("tax.capital.pieces", "n", CapitalText.Pieces(s.Quantity)); }), Money(s.Gain))
            {
                Body = new RowList([.. parts]),
                EndSub = s.Unknown ? Words("tax.capital.unknown") : null,
            };
        }));

    public static IComponent Taxes(CapitalView v, bool write) =>
        Part("taxes", "tax.capital.taxes", v.Report.TaxTotal, First(v.Report.Taxes, t =>
            new PartRow(PartRow.Tile("file", 9),
                new Piece((ref Html h) => { if (t.SecurityId is null) h.T("tax.capital.type." + t.Type); else h.Text(Name(v.Securities, t.SecurityId)); }),
                new Piece((ref Html h) => { h.Text(PlanText.Day(t.Day) + " · "); h.T("tax.capital.type." + t.Type); }), Money(t.Amount))
            {
                Href = CapitalText.Trade(t.AccountId, t.TradeId, write),
            }));
}
