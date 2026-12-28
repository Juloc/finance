using System.Globalization;
using Base.Ui;
using Finance.Owed;

namespace Finance.Pages;

/// <summary>
/// The page "Raten": what goes off per month (or per day, when all of it is paid in a few weeks), a bar per purchase from now to its last payment; each purchase has its own colour, and both reach until everything is paid. Under it,
/// month by month what goes off.
/// </summary>
internal sealed class OwedCourse(OwedMoney o) : IComponent
{
    // colours that stay apart from each other; more purchases than colours share the last one
    private static readonly int[] Colours = [4, 5, 0, 3, 2, 1, 7];
    private readonly Dictionary<OwedItem, int> _cats = new(ReferenceEqualityComparer.Instance);
    private readonly DateOnly _first = o.Months[0].Month, _last = o.Items.Max(i => i.Last);
    private int Months => Math.Min(OwedMoney.MonthsDrawn, At(_last) + 1);

    private int At(DateOnly day) => (day.Year - _first.Year) * 12 + day.Month - _first.Month;
    private int Cat(OwedItem? i) => i is not null && _cats.TryGetValue(i, out var c) ? c : OwedWords.LaterCat;
    private DateOnly Month(int i) => _first.AddMonths(i);
    // the one that is paid first on top
    private List<OwedItem> Sorted => [.. o.Items.OrderBy(i => i.Last).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)];

    public void Write(ref Html h)
    {
        // the purchases with the most to pay get the colours, in the order they stand in
        var large = o.Items.OrderByDescending(i => i.Rest).Take(Colours.Length).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var i in Sorted.Where(large.Contains)) _cats[i] = Colours[_cats.Count];
        OwedWords.Tiles(h, o, new Amounts(false), links: false).Write(ref h);
        Pays(ref h);
        Part(ref h, "owed.until_paid", o.Items.Any(i => i.Plan is null));
        var all = Math.Max(1, _last.DayNumber - o.Today.DayNumber);
        PartRow.Tray(ref h, [.. Sorted.Select(i => Row(i, Math.Max(1, i.Last.DayNumber - o.Today.DayNumber) * 100.0 / all))], bars: true);
        h.Close(Tag.Section);
        MonthList(ref h);
    }

    private PartRow Row(OwedItem i, double until) =>
        new(Sign(i), new Piece((ref Html h) => h.Text(OwedWords.Name(i))), new Piece((ref Html h) => h.Text(OwedRows.Line(h, o, i))), new Piece((ref Html h) => h.Text(PlanText.Whole(h, i.Rest, i.Currency))))
            { Href = OwedWords.Link(i), Bar = (0, until, Cat(i)) };

    private Lead Sign(OwedItem? i) => PartRow.Tile(i?.Plan is null ? Ic.Clock : OwedWords.Icon, Cat(i));

    /// <summary>What goes off, purchase upon purchase, until everything is paid: month by month, or day by day when it is over in two months.</summary>
    private void Pays(ref Html h)
    {
        var byDay = Months <= 2;
        List<DateOnly> places = byDay ? [.. o.Pays.Select(p => p.Day).Distinct()] : [.. Enumerable.Range(0, Months).Select(Month)];
        if (places.Count < 2) return;
        var (language, currency, others) = (h.Texts.Language, o.Currency, h.Plain("owed.others"));
        // the one that lasts longest lies at the bottom, so what ends goes off the top; those without a colour of their own are one part
        List<OwedItem?> parts = [.. Sorted.Where(_cats.ContainsKey).Reverse()];
        if (o.Items.Count > parts.Count) parts.Insert(0, null);
        var sums = o.Pays.ToLookup(p => (Item: _cats.ContainsKey(p.Item) ? p.Item : null, Day: byDay ? p.Day : new DateOnly(p.Day.Year, p.Day.Month, 1)), p => p.Amount, new ByPlace());
        var points = new Base.Ui.ChartPoint[places.Count];
        for (var i = 0; i < points.Length; i++)
            points[i] = new(byDay ? BudgetPieces.Day(h, places[i]) : Label(h, i), [.. parts.Select(p => (double)sums[(p, places[i])].Sum())], byDay ? ContractWords.Long(h, places[i]) : ContractWords.MonthYear(h, places[i]));
        One(ref h, byDay ? "owed.per_day" : "owed.per_month", new Chart("owed-pays", [.. parts.Select(p => new ChartSeries(p is null ? others : OwedWords.Name(p)) { Cat = Cat(p) })], points)
            { Kind = ChartKind.BarsStacked, Height = 220, Format = v => PlanText.Whole(language, (decimal)v, currency) });
    }

    // two purchases may be alike in every word, so they are told apart as objects
    private sealed class ByPlace : IEqualityComparer<(OwedItem? Item, DateOnly Day)>
    {
        public bool Equals((OwedItem? Item, DateOnly Day) a, (OwedItem? Item, DateOnly Day) b) => ReferenceEquals(a.Item, b.Item) && a.Day == b.Day;
        public int GetHashCode((OwedItem? Item, DateOnly Day) x) => HashCode.Combine(x.Item is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(x.Item), x.Day);
    }

    // over more than a year a month alone does not say when
    private string Label(in Html h, int i) => Months <= 12 ? BudgetPieces.ShortMonth(h, Month(i)) : Month(i).ToString("MM/yy", CultureInfo.InvariantCulture);

    private static void Part(ref Html h, string key, bool guessed = false)
    {
        h.Open(Tag.Section); h.Class("ow-part"u8);
        h.Open(Tag.H2); h.T(key); h.Close(Tag.H2);
        if (guessed) { h.Open(Tag.P); h.T("owed.later_hint"); h.Close(Tag.P); }
    }

    private static void One(ref Html h, string key, Chart chart)
    {
        Part(ref h, key);
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("ow-chart"u8); chart.Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    /// <summary>The next months with what goes off in each and what is open after it; one in which less goes off than before says why. Its payments fold open.</summary>
    private void MonthList(ref Html h)
    {
        Part(ref h, "owed.months");
        OwedMonth? before = null;
        var rows = new List<IComponent>();
        foreach (var m in o.Months)
        {
            if (m.Parts.Count > 0) rows.Add(Month(m, before));
            before = m;
        }
        PartRow.Tray(ref h, rows, two: true);
        h.Close(Tag.Section);
    }

    private PartRow Month(OwedMonth m, OwedMonth? before) => new(null, new Piece((ref Html h) => h.Text(ContractWords.Capital(ContractWords.Month(h, m.Month, o.Today)))), new Piece((ref Html h) =>
    {
        h.Text(h.Plain(m.Left == 0 ? "owed.after_none" : "owed.after").Replace("{amount}", PlanText.Whole(h, m.Left, o.Currency), StringComparison.Ordinal));
        if (before is null || m.Amount >= before.Amount || OwedRows.Ended(h, before) is not { Length: > 0 } ended) return;
        h.Open(Tag.Span); h.Class("ow-less"u8); Icon.WriteSmall(ref h, Ic.Check); h.Open(Tag.Span);
        h.Text(h.Plain("owed.less").Replace("{amount}", PlanText.Money(h, before.Amount - m.Amount, o.Currency), StringComparison.Ordinal).Replace("{name}", ended, StringComparison.Ordinal));
        h.Close(Tag.Span); h.Close(Tag.Span);
    }), new Piece((ref Html h) => h.Text(PlanText.Money(h, m.Amount, o.Currency)))) { Body = new Piece((ref Html h) => Payments(ref h, m)) };

    // the payments of a month, each with the sign and the colour its purchase has above
    private void Payments(ref Html h, OwedMonth m) => PartRow.Tray(ref h, m.Parts.Select(p =>
    {
        var item = o.Items.FirstOrDefault(i => i.RefId == p.RefId && i.Name == p.Name && (i.Plan?.Months ?? 0) == p.Of);
        return new PartRow(Sign(item), new Piece((ref Html w) => w.Text(p.Number == 0 ? p.Name : CardWords.Merchant(p.Name))),
            new Piece((ref Html w) => w.Text(ContractWords.Near(w, p.Day, o.Today) + (p.Number == 0 ? "" : " · " + OwedWords.Rate(w, p.Number, p.Of)))),
            new Piece((ref Html w) => w.Text(PlanText.Money(w, p.Amount, p.Currency)))) { Href = p.Number == 0 ? "/bookings/" + p.RefId : "/accounts/" + p.RefId + CardWords.Part };
    }));
}

internal static class OwedRows
{
    public static string Rest(in Html h, OwedItem i) => PlanText.Whole(h, i.Rest, i.Currency);

    /// <summary>What was paid for the last time in a month: its name, of several how many.</summary>
    public static string Ended(in Html h, OwedMonth m)
    {
        var names = m.Parts.Where(p => p.Number == p.Of).Select(p => p.Number == 0 ? p.Name : CardWords.Merchant(p.Name)).ToList();
        return names.Count <= 1 ? string.Concat(names) : FreeWords.Count(h, "owed.items", names.Count);
    }

    /// <summary>"85,00 € im Monat, bis März 2027", or when a purchase is due.</summary>
    public static string Line(in Html h, OwedMoney o, OwedItem i) => i.Plan is not { } p
        ? h.Plain("owed.due").Replace("{day}", ContractWords.Near(h, i.Next, o.Today), StringComparison.Ordinal)
        : h.Plain("owed.monthly").Replace("{sum}", PlanText.Money(h, p.Rate, i.Currency), StringComparison.Ordinal).Replace("{month}", ContractWords.MonthYear(h, i.Last), StringComparison.Ordinal);
}
