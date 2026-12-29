using System.Globalization;
using Base.Ui;
using Finance.Loans;
using static Finance.Pages.LoanParts;

namespace Finance.Pages;

/// <summary>The looks B ("the way") and C ("what if") of the page of one loan, from the same figures as <see cref="LoanParts"/>.</summary>
internal static class LoanLooks
{
    public const string Css = "p/LoanLooks.css";

    /// <summary>B: the ring of what is paid off with the rest in its middle, the way through the years with its stages, costs and "Mehr zahlen" folded.</summary>
    public static IComponent Way(LoanView v, FormState state) => Stack(v, (ref Html h) =>
    {
        RingCard(ref h, v);
        if (v.HasPlan && v.Overview!.Payments.Count > 0) Steps(ref h, v);
        if (Cost(v) is not null) Fold(ref h, "loan.costs", Cost(v)!, false);
        if (v.HasPlan && v.Overview!.PaymentsLeft > 0) Fold(ref h, "loan.extra", More(v, state), v.ExtraText.Length > 0);
    });

    /// <summary>C: the debt to the end on top with "Mehr zahlen" at it, the years as a table under it.</summary>
    public static IComponent WhatIf(LoanView v, FormState state) => Stack(v, (ref Html h) =>
    {
        Head(v).Write(ref h);
        if (v.HasPlan && v.Overview!.PaymentsLeft > 0)
        {
            // one card: the picture, and beside it on a wide window what can be tried; a legend only when there is a second line
            h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("lk-whatif"u8); if (v.Effect is null) h.Class("lk-one"u8);
            h.Open(Tag.Div); Course(ref h, v); h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("stack"u8); h.Class("s"u8);
            h.Open(Tag.H2); h.T("loan.extra"); h.Close(Tag.H2);
            foreach (var part in MoreParts(v, state)) part.Write(ref h);
            h.Close(Tag.Div);
            h.Close(Tag.Section);
        }
        if (v.HasPlan && v.Overview!.Payments.Count > 0) Table(ref h, v);
        if (Cost(v) is not null) Fold(ref h, "loan.costs", Cost(v)!, false);
    });

    private static Piece Stack(LoanView v, WriteTo parts) => new((ref Html h) =>
    {
        h.Use(ContractWords.Css);
        h.Use(Css);
        h.Open(Tag.Div); h.Class("vc"u8);
        parts(ref h);
        if (v.Loan is { Kind: "overdraft", Payment: null }) new Notice("", new T("loan.overdraft_hint")).Write(ref h);
        new CountsRow(v.Kept(v.Here), v.Loan.InNetWorth, v.Write, "loan.in_net_worth").Write(ref h);
        Details(v).Write(ref h);
        h.Close(Tag.Div);
    });

    private static void Fold(ref Html h, string titleKey, IComponent body, bool open) => new FoldCard(titleKey, body) { Open = open }.Write(ref h);

    private static void RingCard(ref Html h, LoanView v)
    {
        var (l, o, cur) = (v.Loan, v.Overview, v.Loan.Currency);
        var open = v.Open;
        var done = open is 0;
        var paid = Paid(v);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("lk-ring-card"u8);
        h.Open(Tag.Div); h.Class("lk-ring"u8); h.Class("cat-" + PrincipalCat.ToString(CultureInfo.InvariantCulture));
        var share = paid is { } p && v.Borrowed is { } all ? (double)(p / all * 100) : done ? 100 : 0;
        h.Open(Tag.Svg); h.Set(Attr.Viewbox, "0 0 120 120"); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        Arc(ref h, "lk-ring-rest", 100);
        if (share > 0) Arc(ref h, "lk-ring-paid", share);
        h.Close(Tag.Svg);
        h.Open(Tag.Div); h.Class("lk-ring-mid"u8);
        h.Open(Tag.B); h.T("loan.open_now", "amount", open is { } debt ? PlanText.Whole(h, debt, cur) : "–"); h.Close(Tag.B);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("stack"u8);
        h.Open(Tag.Div); h.Class("cluster"u8);
        new Avatar(l.Name) { IconName = Sym.Debt, Cat = 0, Square = true, Size = AvatarSize.Small }.Write(ref h);
        h.Open(Tag.Span); h.Class("muted"u8); h.T("loan.kind." + l.Kind); h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("share-total"u8);
        h.Use("c/ShareBar.css");
        if (done) { h.Open(Tag.Span); if (o?.Payments.LastOrDefault(x => x.Paid && x.Row.Remaining == 0) is { } last) h.T("loan.free_done_in", "month", Month(h, last.Row.Day)); else h.T("loan.free_done"); h.Close(Tag.Span); }
        else if (v.HasPlan && o!.PayoffOn is { } end) { h.Open(Tag.Span); h.T("loan.free_in"); h.Close(Tag.Span); h.Open(Tag.B); h.Text(Month(h, end)); h.Close(Tag.B); }
        h.Close(Tag.Div);
        if (paid is { } sum)
        {
            var since = l.OriginalAmount is null ? v.CountedFrom : null;
            h.Open(Tag.Strong);
            h.Text(Fill(h.Plain(since is null ? "loan.paid_of" : "loan.paid_of_since"), ("paid", PlanText.Whole(h, sum, cur)), ("borrowed", PlanText.Whole(h, v.Borrowed!.Value, cur)), ("day", since is { } s ? PlanText.Day(s) : "")));
            h.Close(Tag.Strong);
        }
        if (!done && l.Payment is not null) new Facts([.. PaymentFacts(h, v)]) { Cells = true }.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    private const double Round = 2 * Math.PI * 52;

    // a share of the circle is its dash
    private static void Arc(ref Html h, string css, double share)
    {
        h.Open(Tag.Circle); h.Class(css); h.Set(Attr.Cx, "60"); h.Set(Attr.Cy, "60"); h.Set(Attr.R, "52"); h.Set(Attr.Of("stroke-dasharray"), (share / 100 * Round).ToString("0.##", CultureInfo.InvariantCulture) + " " + Round.ToString("0.##", CultureInfo.InvariantCulture)); h.Close(Tag.Circle);
    }

    private static decimal? Paid(LoanView v) => v.Loan.Kind != "overdraft" && v.Borrowed is { } borrowed and > 0 && v.Open is { } owed && owed <= borrowed ? borrowed - owed : null;

    /// <summary>How many years after the running one stand on the way before the rest folds.</summary>
    private const int NextYears = 4;

    // the line and its dot at the left of a step
    private static Piece Dot(string state) => new((ref Html h) => { h.Open(Tag.Span); h.Class("lk-dot"u8); h.Class(state); h.Set(Attr.AriaHidden, "true"); h.Close(Tag.Span); });

    /// <summary>The way in one tray: a step a year up to four after today, the quarters of what is borrowed with their month, today, and the years after folded under one row.</summary>
    private static void Steps(ref Html h, LoanView v)
    {
        var (o, cur) = (v.Overview!, v.Loan.Currency);
        var all = o.Payments.Count <= AllFold;
        var last = v.Today.Year + NextYears;
        List<(DateOnly At, int Order, PartRow Row)> steps = [];
        List<PartRow> later = [];
        var (laterLeft, laterOpen) = (0m, false);
        foreach (var y in Years(o))
        {
            var open = v.Year == y.Year;
            IComponent? months = null;
            if (all || open)
            {
                List<PartRow> list = [];
                foreach (var p in y.Months)
                    list.Add(new PartRow(null, new Text(PlanText.Day(p.Row.Day)),
                        new Text(PlanText.Together(Fill(h.Plain("loan.year_line"), ("interest", PlanText.Money(h, p.Row.Interest, cur)), ("principal", PlanText.Money(h, p.Row.Principal, cur))))),
                        new Text(Fill(h.Plain("booking.split_rest"), ("amount", PlanText.Whole(h, p.Row.Remaining, cur))))));
                months = PartRow.Rows(list);
            }
            var state = y.Year < v.Today.Year ? "lk-past" : y.Year > v.Today.Year ? "lk-next" : "lk-now";
            var row = new PartRow(Dot(state), new Text(y.Year.ToString(CultureInfo.InvariantCulture)),
                new Text(PlanText.Together(Fill(h.Plain("loan.year_line"), ("interest", PlanText.Whole(h, y.Interest, cur)), ("principal", PlanText.Whole(h, y.Principal, cur))))),
                new Text(Fill(h.Plain("booking.split_rest"), ("amount", PlanText.Whole(h, y.Left, cur)))))
            { Body = months, Open = open, Href = months is null ? v.Kept(v.Here + "?year=" + y.Year.ToString(CultureInfo.InvariantCulture) + "#" + PlanId) : null };
            if (y.Year <= last) steps.Add((new DateOnly(y.Year, 1, 1), 0, row));
            else { later.Add(row); laterLeft = y.Left; laterOpen |= open; }
        }
        if (later.Count > 0)
            steps.Add((new DateOnly(last + 1, 1, 1), 0, new PartRow(Dot("lk-next"), new Text(Fill(h.Plain(later.Count == 1 ? "loan.years_more_one" : "loan.years_more_n"), ("n", later.Count.ToString(CultureInfo.InvariantCulture)))), null,
                new Text(Fill(h.Plain("booking.split_rest"), ("amount", PlanText.Whole(h, laterLeft, cur))))) { Body = PartRow.Rows(later), Open = laterOpen }));
        if (v.Borrowed is { } borrowed and > 0 && v.Loan.Kind != "overdraft")
        {
            foreach (var quarter in new[] { 25, 50, 75 })
                if (o.Payments.FirstOrDefault(p => (borrowed - p.Row.Remaining) * 100 >= borrowed * quarter) is { } at)
                    steps.Add((at.Row.Day, 1, new PartRow(Dot("lk-mark"), new Text(Fill(h.Plain("loan.lk_quarter"), ("n", quarter.ToString(CultureInfo.InvariantCulture)))), new Text(Month(h, at.Row.Day)))));
            if (Paid(v) is { } paid)
                steps.Add((v.Today, 2, new PartRow(Dot("lk-today"), new T("loan.lk_today"), new Text(Fill(h.Plain("loan.lk_share"), ("n", Math.Floor(paid * 100 / borrowed).ToString("0", CultureInfo.InvariantCulture)))), new Text(Fill(h.Plain("booking.split_rest"), ("amount", PlanText.Whole(h, v.Open!.Value, cur)))))));
        }
        h.Open(Tag.Div); h.Class("lk-way"u8); h.Set(Attr.Id, PlanId);
        PartRow.Tray(ref h, steps.OrderBy(s => s.At).ThenBy(s => s.Order).Select(s => s.Row));
        h.Close(Tag.Div);
    }

    /// <summary>The debt from today to the end, and with more paid as a second line.</summary>
    private static void Course(ref Html h, LoanView v)
    {
        var (o, cur) = (v.Overview!, v.Loan.Currency);
        var ahead = o.Payments.Where(p => !p.Paid).Select(p => p.Row).OrderBy(r => r.Day).ToList();
        var open = v.Open ?? 0;
        List<DateOnly> days = [v.Today, .. ahead.Count <= 36 ? ahead.Select(r => r.Day) : ahead.GroupBy(r => r.Day.Year).Select(g => g.Max(r => r.Day))];
        (decimal Balance, Schedule? Schedule)? more = null;
        var from = v.ExtraOn.Length == 0 ? v.Today : PlanText.ReadDay(v.ExtraOn) ?? v.Today;
        if (v.Effect is not null && FormAmount.Read(v.ExtraText, cur, out _) is { } amount) more = o.ExtraPlan(amount, from, v.Every);
        var points = new List<Base.Ui.ChartPoint>(days.Count);
        var over = false;
        foreach (var d in days)
        {
            var planned = d == v.Today ? open : ahead.LastOrDefault(r => r.Day <= d)?.Remaining ?? open;
            var other = double.NaN;
            if (more is { } m && !over)
            {
                var left = d < from ? planned : m.Schedule is null ? 0 : m.Schedule.Rows.LastOrDefault(r => r.Day <= d)?.Remaining ?? m.Balance;
                (other, over) = ((double)left, left == 0);
            }
            var label = ahead.Count <= 36 ? PlanText.Day(d) : d.Year.ToString(CultureInfo.InvariantCulture);
            points.Add(new(label, more is null ? [(double)planned] : [(double)planned, other], PlanText.Day(d)));
        }
        var german = h.Texts.Language == "de";
        List<ChartSeries> series = [ChartSeries.Keyed("loan.lk_planned") with { Cat = PrincipalCat }];
        if (more is not null) series.Add(ChartSeries.Keyed("loan.lk_more") with { Cat = 2 });
        new Chart("loan-course", series, points) { Kind = ChartKind.Lines, Height = 300, Format = x => PlanText.Number(german, (decimal)x, "#,##0") }.Write(ref h);
    }

    private static void Table(ref Html h, LoanView v)
    {
        var cur = v.Loan.Currency;
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8);
        h.Open(Tag.Table); h.Class("lk-table"u8); h.Set(Attr.Id, PlanId);
        h.Open(Tag.Thead); h.Open(Tag.Tr);
        foreach (var key in new[] { "loan.lk_year", "loan.interest_series", "loan.principal_series", "loan.lk_rest" }) { h.Open(Tag.Th); h.T(key); h.Close(Tag.Th); }
        h.Close(Tag.Tr); h.Close(Tag.Thead);
        h.Open(Tag.Tbody);
        foreach (var y in Years(v.Overview!))
        {
            h.Open(Tag.Tr); if (y.Year == v.Today.Year) h.Class("lk-now"u8);
            h.Open(Tag.Th); h.Text(y.Year.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.Th);
            foreach (var value in new[] { y.Interest, y.Principal, y.Left }) { h.Open(Tag.Td); h.Text(PlanText.Whole(h, value, cur)); h.Close(Tag.Td); }
            h.Close(Tag.Tr);
        }
        h.Close(Tag.Tbody); h.Close(Tag.Table);
        h.Close(Tag.Section);
    }
}
