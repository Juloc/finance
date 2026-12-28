using System.Globalization;
using System.Text;
using Base.Ui;
using Finance.Loans;
using Finance.Rates;
using Finance.Services;
using Finance.Wealth;

namespace Finance.Pages;

/// <summary>The words and marks the pages of Vermögen share.</summary>
internal static class WealthText
{
    /// <summary>The key of an asset's fact in the texts: <c>areaM2</c> is <c>asset.fact.area_m2</c>.</summary>
    public static string FactKey(string key) => "asset.fact." + string.Concat(key.Select((ch, i) => char.IsUpper(ch) ? (i > 0 ? "_" : "") + char.ToLowerInvariant(ch) : ch.ToString()));

    public static string KindIcon(string kind) => kind switch
    {
        "real_estate" => Sym.HouseLoan, "vehicle" => Sym.Car, "precious_metal" => Sym.Coins, "collectible" => Sym.Gift, "receivable" => Sym.Receipt,
        "business_interest" => Sym.Briefcase, "insurance_pension" => Sym.Shield, _ => Sym.Safe,
    };

    public static string GroupIcon(string group) => group switch { "accounts" => "bank", "depots" => Sym.Chart, "assets" => Sym.HouseLoan, _ => Sym.Debt };

    /// <summary>A text as a string, for a part that takes words and no key (a title of a table group).</summary>
    public static string Say(TextSet t, string key) => Encoding.UTF8.GetString(t.Get(key));

    /// <summary>"Kurs vom 3. Dezember" (with the year when it is not this one): what every figure made with an old price says.</summary>
    public static string PriceOf(TextSet t, DateOnly day)
    {
        var month = Say(t, "booking.month." + day.Month.ToString(CultureInfo.InvariantCulture));
        var words = Say(t, "depot.price_of").Replace("{day}", day.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{month}", month, StringComparison.Ordinal);
        return day.Year == DateTime.Now.Year ? words : words + " " + day.Year.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>What a total leaves out, in words: a currency without a rate ("2 Beträge in USD (Kurs fehlt)") or a part that could not be valued ("Kurs für Welt-ETF", "Stand von Baudarlehen").</summary>
    public static string Missing(TextSet t, IReadOnlyDictionary<string, int> missing) => string.Join(", ", missing.Select(m =>
    {
        var colon = m.Key.IndexOf(':');
        if (colon > 0 && t.Has("total." + m.Key[..colon])) return Say(t, "total." + m.Key[..colon]).Replace("{name}", m.Key[(colon + 1)..], StringComparison.Ordinal);
        return Say(t, m.Value == 1 ? "wealth.miss.rate.one" : "wealth.miss.rate.other").Replace("{n}", m.Value.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{currency}", m.Key, StringComparison.Ordinal);
    }));

    /// <summary>An amount of a total with the words that say it is not all of it: "ohne 2 Beträge in USD (Kurs fehlt)".</summary>
    public static void Total(ref Html h, TotalDto total)
    {
        h.Text(PlanText.Whole(h, PlanText.Num(total.Amount), total.Currency));
    }

    /// <summary>The quiet line under a figure that leaves something out, with the link to the rates; nothing when the figure is complete.</summary>
    public static void Incomplete(ref Html h, TotalDto total)
    {
        if (total.Complete) return;
        h.Open(Tag.P); h.Class("rm"u8); h.Class("wealth-note"u8);
        h.T("wealth.without", "what", Missing(h.Texts, total.Missing)); h.Text(" · ");
        h.Open(Tag.A); h.Set(Attr.Href, "/wealth/rates"); h.T("wealth.rates"); h.Close(Tag.A);
        h.Close(Tag.P);
    }
}

/// <summary>One thing of Vermögen in its list: an account, a depot, a thing of value or a loan.</summary>
internal sealed record WealthLine(string Name, IComponent Lead, Piece? Sub, decimal? Amount, Piece End, string Href)
{
    /// <summary>It is in the total; else it only stands here, quieter.</summary>
    public bool Counts { get; init; } = true;

    /// <summary>A loan: how much of it is paid off, in per cent.</summary>
    public double? Paid { get; init; }

    public PartRow Row((double From, double To, int Cat)? bar = null) => new(Lead, new Text(Name), Sub, End) { Href = Href, Quiet = !Counts, Bar = bar };
}

/// <summary>One of the four groups Vermögen is made of, with its sum and its things, the largest first.</summary>
internal sealed record WealthGroup(string Key, decimal Sum, TotalDto? Total, IReadOnlyList<WealthLine> Lines)
{
    public const string Accounts = "accounts", Depots = "depots", Assets = "assets", Debts = "debts";

    public string Title => "wealth.group." + Key;
    public string Icon => Key switch { Accounts => "bank", Depots => Sym.Chart, Assets => Sym.HouseLoan, _ => Sym.Debt };
    public int Cat => Key switch { Accounts => 3, Depots => 7, Assets => 5, _ => 0 };
    public IComponent Sign => PartRow.Tile(Icon, Cat);

    /// <summary>The number of things, and what the sum leaves out.</summary>
    public Piece Count => new((ref Html h) =>
    {
        h.Plural("wealth.n." + Key, Lines.Count);
        if (Total is { Complete: false } total) { h.Text(" · "); h.T("wealth.without", "what", WealthText.Missing(h.Texts, total.Missing)); }
    });

    public static IReadOnlyList<WealthGroup> Of(WealthView view)
    {
        var (today, items) = (view.Today, view.Today.Items.ToLookup(i => i.Group));
        var lines = new Dictionary<string, List<WealthLine>>
        {
            [Accounts] = [.. items[Accounts].Select(i => Place(i, today.Currency, "bank", "/accounts/"))],
            [Depots] = [.. items[Depots].Select(i => Place(i, today.Currency, Sym.Chart, "/wealth/depots/"))],
            [Assets] = [.. view.Assets.Select(a => Thing(a, items[Assets].FirstOrDefault(i => i.Id == a.Id), today.Currency))],
            // a loan on an account of its own counts as that account; what is left are loan accounts without a loan
            [Debts] = [.. view.Loans.Select(l => Loan(l, items[Debts].FirstOrDefault(i => i.Id == (l.AccountId ?? l.Id)), today.Currency)),
                .. items[Debts].Where(i => !view.Loans.Any(l => (l.AccountId ?? l.Id) == i.Id)).Select(i => Place(i, today.Currency, Sym.Debt, "/accounts/"))],
        };
        return [.. NetWorth.Groups.Where(g => lines[g].Count > 0).Select(g =>
        {
            var part = today.Parts.FirstOrDefault(p => p.Group == g);
            return new WealthGroup(g, part is null ? 0 : PlanText.Num(part.Total.Amount), part?.Total, [.. lines[g].OrderByDescending(l => l.Counts).ThenByDescending(l => Math.Abs(l.Amount ?? 0))]);
        })];
    }

    private static Piece Amount(decimal? value, string currency) => new((ref Html h) => { if (value is { } v) h.Text(PlanText.Whole(h, v, currency)); else h.T("depot.no_price"); });

    private static WealthLine Place(WealthItem i, string currency, string icon, string path) => new(i.Name,
        new Avatar(i.Name) { IconName = icon, Cat = i.Bank.Length > 0 ? BankLook.Tone(i.Bank) : AccountRows.Colour(i.Id), Square = true },
        i.Bank.Length > 0 && i.Bank != i.Name ? new Piece((ref Html h) => h.Text(i.Bank)) : null, i.Amount, Amount(i.Amount, currency), path + i.Id.ToString("D"));

    private static WealthLine Thing(AssetRow a, WealthItem? item, string currency) => new(a.Name, new Avatar(a.Name) { IconName = WealthText.KindIcon(a.Kind), Cat = 5, Square = true }, new Piece((ref Html h) =>
    {
        h.T("asset.kind." + a.Kind); h.Text(" · ");
        if (a.Value is not { } v) { h.T("asset.no_value_short"); return; }
        h.Text(PlanText.Day(v.ValuedOn));
        if (v.Stale) { h.Text(" · "); h.T("asset.stale"); }
        if (a.SharePercent != "100") { h.Text(" · "); h.Text(a.SharePercent.Replace('.', h.Texts.Language == "de" ? ',' : '.')); h.Text(" %"); }
        if (item is null) { h.Text(" · "); h.T("wealth.not_counted"); }
    }), item?.Amount, item is not null ? Amount(item.Amount, currency) : Own(a.Value?.Counted, a.Currency), "/wealth/assets/" + a.Id.ToString("D")) { Counts = item is not null };

    private static WealthLine Loan(LoanRow l, WealthItem? item, string currency)
    {
        double? paid = l.Debt is { } debt && l.OriginalAmount is { } original && PlanText.Num(original) > 0 ? (double)Math.Clamp(100 - PlanText.Num(debt.Amount) * 100 / PlanText.Num(original), 0, 100) : null;
        return new(l.Name, new Avatar(l.Name) { IconName = Sym.Debt, Cat = 0, Square = true }, new Piece((ref Html h) =>
        {
            if (l.Payment is { } payment)
            {
                h.Text(PlanText.Money(h, PlanText.Num(payment), l.Currency)); if (l.Cycle is { } cycle) { h.Text(" "); PlanText.Cycle(ref h, cycle, l.Interval); }
                if ((l.PayoffOn ?? l.EndsOn) is { } end) { h.Text(" · "); h.T("wealth.until", "month", end.ToString("MM.yyyy", CultureInfo.InvariantCulture)); }
            }
            else h.T("loan.kind." + l.Kind);
            if (paid is { } p) { h.Text(" · "); h.T("wealth.paid", "n", Math.Floor(p).ToString(CultureInfo.InvariantCulture)); }
            if (item is null) { h.Text(" · "); h.T("wealth.not_counted"); }
        }), item?.Amount, item is not null ? Amount(item.Amount, currency) : Own(l.Debt?.Amount, l.Currency), "/wealth/loans/" + l.Id.ToString("D")) { Counts = item is not null, Paid = paid };
    }

    // what does not count is shown in its own currency
    private static Piece Own(string? amount, string currency) => new((ref Html h) => h.Text(amount is null ? "–" : PlanText.Whole(h, PlanText.Num(amount), currency)));
}

/// <summary>The figures over the range that is shown: the net worth today and how it changed (null when either end is not whole).</summary>
internal sealed class WealthFigures(WealthView view)
{
    public decimal Total => PlanText.Num(view.Today.Total.Amount);

    /// <summary>How the net worth changed over the chart; "since" names its first day when that is later than the range asked for.</summary>
    public (decimal Amount, DateOnly? Since)? Change => NetWorth.Change(view.History.Points, view.History.Joins.Sum(j => j.Amount)) is { } amount
        ? (amount, view.Range == "all" || view.History.Points[0].Day > view.From.AddDays(7) ? view.History.Points[0].Day : null) : null;

    /// <summary>"in 12 Monaten" or "seit 3. März".</summary>
    public string Span(in Html h) => Change is { Since: { } day } ? h.Plain("wealth.since").Replace("{day}", PlanText.Day(day), StringComparison.Ordinal) : h.Plain("wealth.in." + view.Range);

    public static string Arrow(decimal change) => change > 0 ? "↑ " : change < 0 ? "↓ " : "";

    /// <summary>What the total leaves out and the old price it was made with, in words; nothing when there is nothing to say.</summary>
    public void Notes(ref Html h)
    {
        if (view.Today.PriceOf is { } old) { h.Open(Tag.P); h.Class("rm"u8); h.Class("wealth-note"u8); h.Text(WealthText.PriceOf(h.Texts, old)); h.Close(Tag.P); }
        WealthText.Incomplete(ref h, view.Today.Total);
    }
}

/// <summary>The history of the net worth: the range as keys that change only this card, and the line with its gaps. With <paramref name="head"/> the figure stands over it, with <paramref name="change"/> only how it changed.</summary>
internal sealed class WealthCourse(WealthView view, bool head, bool change = false) : IComponent
{
    public const string Part = "wealth-course", Field = "range";
    private static readonly ChartWords Words = new("wealth.chart_summary", ("pc-sw-line", "wealth.measured"), ("pc-sw-faint", "wealth.estimated"));

    public static string Address(string range) => Chips.Pick("/wealth", Field, range == "1y" ? null : range);

    private string? Change(in Html h, WealthFigures figures) => figures.Change is { } c ? WealthFigures.Arrow(c.Amount) + PlanText.Whole(h, Math.Abs(c.Amount), view.Today.Currency) + " " + figures.Span(h) : null;

    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("we-course"u8);
        h.Open(Tag.Div); h.Class("we-top"u8);
        var figures = new WealthFigures(view);
        if (head)
        {
            h.Open(Tag.Div);
            new FigureHead("coins", 6, h.Plain("wealth.net_worth"), PlanText.Whole(h, figures.Total, view.Today.Currency), Change(h, figures)).Write(ref h);
            figures.Notes(ref h);
            h.Close(Tag.Div);
        }
        else
        {
            h.Open(Tag.Div);
            h.Open(Tag.H2); h.Class("we-title"u8); h.T("wealth.history"); h.Close(Tag.H2);
            if (change && Change(h, figures) is { } words) { h.Open(Tag.Span); h.Class("rm"u8); h.Text(words); h.Close(Tag.Span); }
            h.Close(Tag.Div);
        }
        new RangeKeys("/wealth", Field, "wealth.range_label", [.. ReadWealth.Ranges.Select(r => (r, "wealth.range." + r))], view.Range, head || change ? [Part] : [Part, WealthTiles.Part]).Write(ref h);
        h.Close(Tag.Div);
        var points = view.History.Points.Select(p => new ChartPoint(p.Day, p.Total is { } t ? (double)PlanText.Num(t) : null, null, !p.Measured)).ToArray();
        new PlanChart(points, int.MaxValue, points.Length > 0 ? points[0].Day : view.From, null, view.History.Currency, "wealth.history", false, Words) { Cat = 6 }.Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>A few ranges of time as keys side by side; one press changes only the named parts of the page.</summary>
internal sealed class RangeKeys(string address, string field, string labelKey, IReadOnlyList<(string Value, string Key)> choices, string now, string[] parts) : IComponent
{
    public void Write(ref Html h) => new Form(address, new Piece((ref Html w) =>
    {
        w.Open(Tag.Div); w.Class("chips"u8); w.Class("wraps"u8); w.Set(Attr.Role, "group"); w.AttrT(Attr.AriaLabel, labelKey);
        foreach (var (value, key) in choices)
        {
            w.Open(Tag.Button); w.Class("chip"u8); if (value == now) w.Class("on"u8);
            w.Set(Attr.Type, "submit"); w.Set(Attr.NameOf, field); w.Set(Attr.Value, value); w.Set(Attr.AriaPressed, value == now ? "true" : "false"); w.Set(Swap.FocusAttr, value);
            w.T(key); w.Close(Tag.Button);
        }
        w.Close(Tag.Div);
    })) { Layout = "", SwapParts = parts }.Write(ref h);
}

/// <summary>What explains the picture and is seldom asked for, folded: what is missing in the line, where it is only calculated, and the amounts in their own currencies.</summary>
internal sealed class WealthMore(WealthView view) : IComponent
{
    public void Write(ref Html h)
    {
        List<PartRow> rows = [];
        if (Notes() is { Count: > 0 } notes)
            rows.Add(new(PartRow.Tile(Ic.Info, 9), new T("wealth.notes_title"), null, Number(notes.Count))
                { Quiet = true, Body = new Piece((ref Html w) => { w.Open(Tag.Ul); w.Class("we-notes"u8); foreach (var n in notes) { w.Open(Tag.Li); n.Write(ref w); w.Close(Tag.Li); } w.Close(Tag.Ul); }) });
        if (view.Today.Holdings is { Count: > 1 } held)
            rows.Add(new(PartRow.Tile(Ic.Coin, 9), new T("wealth.holdings"), null, Number(held.Count))
                { Quiet = true, Body = new Piece((ref Html w) => new ValuesBox([.. held.Select(x => new ValueLine(new Text(x.Currency), new Piece((ref Html m) => m.Text(PlanText.Money(m, PlanText.Num(x.Amount), x.Currency)))))]).Write(ref w)) });
        if (rows.Count > 0) PartRow.Tray(ref h, rows, two: rows.Count > 1);
    }

    private static Piece Number(int n) => new((ref Html h) => h.Number(n));

    // an account is not known before its first day; a thing or a loan with a beginning was not there before it, and what was taken back before its first entry says so; one line for each
    private List<IComponent> Notes()
    {
        var history = view.History;
        List<IComponent> notes = [];
        if (history.Gaps.Days > 0)
            notes.Add(new Piece((ref Html w) => w.T(history.Gaps.Days == 1 ? "wealth.gaps.one" : "wealth.gaps.other", ("n", history.Gaps.Days.ToString(CultureInfo.InvariantCulture)), ("what", WealthText.Missing(w.Texts, history.Gaps.Missing.ToDictionary(m => m, _ => 1))))));
        notes.AddRange(history.Gaps.NoBalance.Select(name => new Say("wealth.no_balance", ("name", name))));
        var taken = history.Computed.ToDictionary(c => c.Id, c => c.Day);
        notes.AddRange(history.Starts.Where(s => !taken.ContainsKey(s.Id)).Select(s => new Say(s.Kind is "asset" or "loan" ? "wealth.begins_on" : "wealth.starts_on", ("name", s.Name), ("day", PlanText.Day(s.Day)))));
        foreach (var past in history.Computed)
        {
            var began = history.Starts.FirstOrDefault(s => s.Id == past.Id);
            notes.Add(began is null ? new Say("wealth.computed", ("name", past.Name), ("day", PlanText.Day(past.Day)))
                : new Say("wealth.begins_computed", ("name", past.Name), ("from", PlanText.Day(began.Day)), ("day", PlanText.Day(past.Day))));
        }
        return notes;
    }
}

/// <summary>A side or a group with its sum over its rows, as the sides of Frei.</summary>
internal static class WealthSide
{
    public static void Write(ref Html h, string titleKey, decimal sum, string currency, IEnumerable<IComponent> rows, bool bars = false)
    {
        h.Open(Tag.Section); h.Class("we-side"u8);
        h.Open(Tag.H2); h.Open(Tag.Span); h.T(titleKey); h.Close(Tag.Span); h.Open(Tag.B); h.Text(PlanText.Whole(h, sum, currency)); h.Close(Tag.B); h.Close(Tag.H2);
        PartRow.Tray(ref h, rows, bars);
        h.Close(Tag.Section);
    }

    /// <summary>A group as a row that folds open to its things.</summary>
    public static PartRow Fold(WealthGroup g, string currency) => new(g.Sign, new T(g.Title), g.Count, new Piece((ref Html w) => w.Text(PlanText.Whole(w, g.Sum, currency))))
        { Body = new Piece((ref Html w) => PartRow.Tray(ref w, g.Lines.Select(l => l.Row()))) };

    /// <summary>A loan with how much of it is paid off.</summary>
    public static PartRow Debt(WealthLine l) => l.Row(l.Paid is { } paid ? (0, paid, 2) : null);
}

/// <summary>Look A: the figure over its line in one card, then two sides, what is owned (each group folds open) against what is owed (each loan with what is paid off).</summary>
internal sealed class WealthSides(WealthView view, IReadOnlyList<WealthGroup> groups) : IComponent
{
    public void Write(ref Html h)
    {
        var currency = view.Today.Currency;
        new SwapPart(WealthCourse.Part, new WealthCourse(view, true)).Write(ref h);
        var have = groups.Where(g => g.Key != WealthGroup.Debts).ToList();
        h.Open(Tag.Div); h.Class("we-sides"u8);
        if (have.Count > 0) WealthSide.Write(ref h, "wealth.have", have.Sum(g => g.Sum), currency, have.Select(g => WealthSide.Fold(g, currency)));
        if (groups.FirstOrDefault(g => g.Key == WealthGroup.Debts) is { } debts) WealthSide.Write(ref h, debts.Title, debts.Sum, currency, debts.Lines.Select(WealthSide.Debt));
        h.Close(Tag.Div);
    }
}

/// <summary>Look B: four tiles, the line beside what it is made of, then every group open, each thing with its bar on one scale.</summary>
internal sealed class WealthTiles(WealthView view, IReadOnlyList<WealthGroup> groups) : IComponent
{
    public const string Part = "wealth-tiles";

    public void Write(ref Html h)
    {
        var (currency, figures) = (view.Today.Currency, new WealthFigures(view));
        var change = figures.Change;
        string Whole(in Html w, decimal v) => PlanText.Whole(w, v, currency);
        var (have, owe) = (groups.Where(g => g.Key != WealthGroup.Debts).ToList(), groups.FirstOrDefault(g => g.Key == WealthGroup.Debts));
        new SwapPart(Part, new Piece((ref Html w) => new FigureTiles(
            new FigureTile("coins", 6, w.Plain("wealth.net_worth"), Whole(w, figures.Total), w.Plain("wealth.today")),
            new FigureTile(change is { Amount: < 0 } ? Ic.Down : "up", change is { Amount: < 0 } ? 1 : 2, w.Plain("wealth.change_title"), change is { } c ? WealthFigures.Arrow(c.Amount) + Whole(w, Math.Abs(c.Amount)) : "–", figures.Span(w)),
            new FigureTile(Sym.Safe, 5, w.Plain("wealth.have"), Whole(w, have.Sum(g => g.Sum)), Things(w, have.Sum(g => g.Lines.Count))),
            new FigureTile(Sym.Debt, 0, w.Plain("wealth.group.debts"), Whole(w, owe?.Sum ?? 0), Loans(w, owe?.Lines.Count ?? 0))).Write(ref w))).Write(ref h);
        h.Open(Tag.Div); h.Class("we-notebox"u8); figures.Notes(ref h); h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("we-two"u8);
        new SwapPart(WealthCourse.Part, new WealthCourse(view, false)).Write(ref h);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("we-made"u8);
        h.Open(Tag.H2); h.Class("we-title"u8); h.T("wealth.composition"); h.Close(Tag.H2);
        var owned = new List<(string, decimal, int)>();
        foreach (var g in have.Where(g => g.Sum > 0).OrderByDescending(g => g.Sum)) owned.Add((h.Plain(g.Title), g.Sum, g.Cat));
        Shares(ref h, "wealth.have", owned);
        if (owe is not null) Shares(ref h, owe.Title, [.. owe.Lines.Where(l => l.Counts && l.Amount is < 0).Select((l, i) => (l.Name, l.Amount!.Value, i % 8))]);
        h.Close(Tag.Section);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("we-sides"u8);
        foreach (var side in Sides()) { h.Open(Tag.Div); h.Class("we-stack"u8); foreach (var g in side) Group(ref h, g); h.Close(Tag.Div); }
        h.Close(Tag.Div);
    }

    // two columns of nearly one length: a group goes under the shorter one
    private IEnumerable<List<WealthGroup>> Sides()
    {
        List<WealthGroup> left = [], right = [];
        foreach (var g in groups) (Rows(right) < Rows(left) ? right : left).Add(g);
        return right.Count > 0 ? [left, right] : [left];
        static int Rows(List<WealthGroup> side) => side.Sum(g => g.Lines.Count + 1);
    }

    // each bar is the part of the group; what is below zero has none
    private void Group(ref Html h, WealthGroup g)
    {
        var sum = g.Lines.Sum(l => l.Counts && l.Amount is { } a && a < 0 == (g.Key == WealthGroup.Debts) ? Math.Abs(a) : 0);
        WealthSide.Write(ref h, g.Title, g.Sum, view.Today.Currency, g.Lines.Select(l => l.Row(g.Lines.Count > 1 && l.Counts && l.Amount is { } a && a != 0 && a < 0 == (g.Key == WealthGroup.Debts) ? (0, (double)(Math.Abs(a) * 100 / sum), g.Cat) : null)));
    }

    private void Shares(ref Html h, string titleKey, IReadOnlyList<(string Name, decimal Sum, int Cat)> parts)
    {
        if (parts.Count == 0) return;
        h.Open(Tag.Div); h.Class("we-shares"u8);
        h.Open(Tag.H3); h.T(titleKey); h.Close(Tag.H3);
        const int most = 5;
        var shares = new List<Share>();
        foreach (var (name, sum, cat) in parts.Take(parts.Count > most ? most - 1 : most)) shares.Add(new(name, (double)Math.Abs(sum), PlanText.Whole(h, sum, view.Today.Currency), cat));
        if (parts.Count > most) { var rest = parts.Skip(most - 1).Sum(p => p.Sum); shares.Add(new(h.Plain("wealth.rest"), (double)Math.Abs(rest), PlanText.Whole(h, rest, view.Today.Currency), 9)); }
        new Base.Ui.ShareBar(titleKey, [.. shares]).Write(ref h);
        h.Close(Tag.Div);
    }

    private static string Count(in Html h, string key, int n) => h.Plain(key + (n == 1 ? ".one" : ".other")).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    private static string Things(in Html h, int n) => Count(h, "wealth.count", n);
    private static string Loans(in Html h, int n) => Count(h, "wealth.n.debts", n);
}

/// <summary>Look C: two towers that are equally high, what is owned beside what is owed and the net worth on top of it, with the rows that say what each colour is; then the line.</summary>
internal sealed class WealthTowers(WealthView view, IReadOnlyList<WealthGroup> groups) : IComponent
{
    public void Write(ref Html h)
    {
        var currency = view.Today.Currency;
        var total = new WealthFigures(view).Total;
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("we-scale"u8);
        h.Open(Tag.Div); h.Class("we-whole"u8);
        new FigureHead("coins", 6, h.Plain("wealth.net_worth"), PlanText.Whole(h, total, currency), h.Plain("wealth.today")).Write(ref h);
        new WealthFigures(view).Notes(ref h);
        h.Close(Tag.Div);
        // a group below zero (accounts that are overdrawn together) stands on the side of the debts
        List<(int Cat, string Key, decimal Sum)> left = [.. groups.Where(g => g.Sum > 0).OrderByDescending(g => g.Sum).Select(g => (g.Cat, g.Title, g.Sum))];
        List<(int Cat, string Key, decimal Sum)> right = [.. groups.Where(g => g.Sum < 0).OrderBy(g => g.Sum).Select(g => (g.Cat, g.Title, -g.Sum))];
        if (total > 0) right.Add((6, "wealth.net_worth", total)); else if (total < 0) left.Add((9, "wealth.short", -total));
        var high = Math.Max(left.Sum(x => x.Sum), right.Sum(x => x.Sum));
        h.Open(Tag.Div); h.Class("we-towers"u8);
        if (high > 0) { Tower(ref h, left, high); Tower(ref h, right, high); }
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("we-legend"u8);
        PartRow.Tray(ref h, groups.Select(g => WealthSide.Fold(g, currency)));
        h.Close(Tag.Div);
        h.Close(Tag.Section);
        new SwapPart(WealthCourse.Part, new WealthCourse(view, false, true)).Write(ref h);
    }

    // drawn with attributes, never a style (SEC-02): the parts from the bottom up, a small gap between two
    private static void Tower(ref Html h, List<(int Cat, string Key, decimal Sum)> parts, decimal high)
    {
        static string Percent(double v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "%";
        h.Open(Tag.Svg); h.Class("we-tower"u8); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        var bottom = 100.0;
        foreach (var (cat, key, sum) in parts)
        {
            var share = (double)(sum * 100 / high);
            var top = bottom - share;
            h.Open(Tag.Rect); h.Class("cat-" + cat.ToString(CultureInfo.InvariantCulture)); h.Set(Attr.Y, Percent(top)); h.Set(Attr.Width, "100%"); h.Set(Attr.Height, Percent(Math.Max(share - 0.8, 0.6))); h.Set(Attr.Rx, share < 6 ? "3" : "8"); h.Close(Tag.Rect);
            if (share >= 12) { h.Open(Tag.SvgText); h.Class("cat-" + cat.ToString(CultureInfo.InvariantCulture)); h.Set(Attr.X, "50%"); h.Set(Attr.Y, Percent(top + share / 2)); h.Set(Attr.Of("dy"), "5"); h.T(key); h.Close(Tag.SvgText); }
            bottom = top;
        }
        h.Close(Tag.Svg);
    }
}
