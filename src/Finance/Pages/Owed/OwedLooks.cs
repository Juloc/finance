using System.Globalization;
using Base.Ui;
using Finance.Owed;

namespace Finance.Pages;

/// <summary>
/// The page "Raten" in one of three looks (<see cref="Services.Looks.OwedPage"/>); in each a purchase has its own colour, and the pictures reach until everything is paid. A: what goes off per month over a timetable, a bar per purchase from now
/// to its last instalment. B: a card per purchase with its own falling line. C: the purchases as a list, beside it both pictures with all of them. Under it, month by month what goes off. To give up a look, delete its method.
/// </summary>
internal sealed class OwedCourse(OwedMoney o, char look) : IComponent
{
    // colours that stay apart from each other; the open purchases without instalments keep their own
    private static readonly int[] Colours = [4, 5, 0, 3, 2, 1, 7];
    private readonly Dictionary<OwedItem, int> _cats = new(ReferenceEqualityComparer.Instance);
    private int Months => o.Lines.Count == 0 ? 0 : o.Lines.Max(l => l.Pays.Count);

    private int Cat(OwedItem? i) => i is not null && _cats.TryGetValue(i, out var c) ? c : OwedWords.LaterCat;
    private DateOnly Month(int i) => o.Months[0].Month.AddMonths(i);

    public void Write(ref Html h)
    {
        foreach (var l in o.Lines) if (l.Item is { } i) _cats[i] = Colours[_cats.Count % Colours.Length];
        OwedWords.Tiles(h, o, new Amounts(false), links: false).Write(ref h);
        switch (look) { case 'b': Cards(ref h); break; case 'c': Lines(ref h); break; default: Timetable(ref h); break; }
        MonthList(ref h);
    }

    // ---- A ----
    private void Timetable(ref Html h)
    {
        Pays(ref h);
        Part(ref h, "owed.until_paid", o.Items.Any(i => i.Plan is null));
        PartRow.Tray(ref h, [.. Plans().Select(l => Row(l, (0, l.Lasts * 100.0 / Math.Max(1, Months), Cat(l.Item))))], bars: true);
        h.Close(Tag.Section);
    }

    // ---- B ----
    private void Cards(ref Html h)
    {
        Pays(ref h);
        Part(ref h, "owed.until_paid", o.Items.Any(i => i.Plan is null));
        var (n, rows) = (0, new List<IComponent>());
        foreach (var l in Plans())
        {
            if (l.Item?.Plan is null) { rows.Add(Row(l, null)); continue; }
            var course = Course("owed-c" + (n++).ToString(CultureInfo.InvariantCulture), [l], ChartKind.Area, l.Lasts, 130, h);
            rows.Add(Row(l, null, new El(Tag.Div, course).Class("ow-chart")));
        }
        PartRow.Tray(ref h, rows, two: true);
        h.Close(Tag.Section);
    }

    // ---- C ----
    private void Lines(ref Html h)
    {
        h.Open(Tag.Div); h.Class("ow-page"u8);
        Part(ref h, "owed.until_paid", o.Items.Any(i => i.Plan is null));
        PartRow.Tray(ref h, [.. Plans().Select(l => Row(l, null))]);
        h.Close(Tag.Section);
        h.Open(Tag.Div); h.Class("stack"u8);
        Pays(ref h);
        if (o.Lines.Any(l => l.Item is not null)) One(ref h, "owed.open", Course("owed-course", [.. o.Lines.Where(l => l.Item is not null)], ChartKind.Lines, Months, 220, h));
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    // the plans, then each purchase without instalments by itself
    private IEnumerable<OwedLine> Plans() => [.. o.Lines.Where(l => l.Item is not null), .. o.Items.Where(i => i.Plan is null).Select(i => new OwedLine(i, [.. Enumerable.Range(0, 1 + (i.Next.Year - Month(0).Year) * 12 + i.Next.Month - Month(0).Month).Select(n => 1m)]))];

    private PartRow Row(OwedLine l, (double, double, int)? bar, IComponent? below = null)
    {
        var i = l.Item!;
        return new(PartRow.Tile(i.Plan is null ? Ic.Clock : OwedWords.Icon, Cat(i)), new Piece((ref Html h) => h.Text(OwedWords.Name(i))), new Piece((ref Html h) => h.Text(OwedRows.Line(h, o, i))),
            new Piece((ref Html h) => h.Text(PlanText.Whole(h, i.Rest, i.Currency)))) { Href = OwedWords.Link(i), Bar = bar, Below = below };
    }

    /// <summary>What goes off in each month, purchase upon purchase, until everything is paid.</summary>
    private void Pays(ref Html h)
    {
        if (Months < 2) return;
        var (language, currency, later) = (h.Texts.Language, o.Currency, h.Plain("owed.later"));
        // the one that lasts longest lies at the bottom, so what ends goes off the top
        List<OwedLine> lines = [.. o.Lines.Reverse()];
        var points = new Base.Ui.ChartPoint[Months];
        for (var i = 0; i < points.Length; i++) points[i] = new(Label(h, i), [.. lines.Select(l => (double)l.Pays[i])], ContractWords.MonthYear(h, Month(i)));
        One(ref h, "owed.per_month", new Chart("owed-pays", [.. lines.Select(l => new ChartSeries(l.Item is { } i ? OwedWords.Name(i) : later) { Cat = Cat(l.Item) })], points)
            { Kind = ChartKind.BarsStacked, Height = 220, Format = v => PlanText.Whole(language, (decimal)v, currency) });
    }

    /// <summary>What is open of the purchases after each month, from today down to nothing.</summary>
    private Chart Course(string id, IReadOnlyList<OwedLine> lines, ChartKind kind, int months, int height, in Html h)
    {
        var (language, currency) = (h.Texts.Language, o.Currency);
        var left = lines.Select(l => l.Left).ToList();
        var points = new Base.Ui.ChartPoint[months + 1];
        points[0] = new(h.Plain("fmt.today"), [.. lines.Select(l => (double)l.Pays.Sum())]);
        for (var i = 0; i < months; i++) points[i + 1] = new(Label(h, i), [.. left.Select(l => (double)l[i])], ContractWords.MonthYear(h, Month(i)));
        return new Chart(id, [.. lines.Select(l => new ChartSeries(OwedWords.Name(l.Item!)) { Cat = Cat(l.Item) })], points) { Kind = kind, Height = height, Format = v => PlanText.Whole(language, (decimal)v, currency) };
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
        if (before is null || m.Amount >= before.Amount || OwedRows.Ended(before) is not { Length: > 0 } ended) return;
        h.Open(Tag.Span); h.Class("ow-less"u8); Icon.WriteSmall(ref h, Ic.Check); h.Open(Tag.Span);
        h.Text(h.Plain("owed.less").Replace("{amount}", PlanText.Money(h, before.Amount - m.Amount, o.Currency), StringComparison.Ordinal).Replace("{name}", ended, StringComparison.Ordinal));
        h.Close(Tag.Span); h.Close(Tag.Span);
    }), new Piece((ref Html h) => h.Text(PlanText.Money(h, m.Amount, o.Currency)))) { Body = new Piece((ref Html h) => Payments(ref h, m)) };

    // the payments of a month in four columns that stand under each other in every month
    private void Payments(ref Html h, OwedMonth m)
    {
        h.Open(Tag.Div); h.Class("ow-pays"u8);
        foreach (var p in m.Parts)
        {
            var item = o.Items.FirstOrDefault(i => i.RefId == p.RefId && i.Name == p.Name && (i.Plan?.Months ?? 0) == p.Of);
            h.Open(Tag.A); h.Set(Attr.Href, p.Number == 0 ? "/bookings/" + p.RefId : "/accounts/" + p.RefId + CardWords.Part);
            h.Open(Tag.I); h.Class("cat-" + Cat(item).ToString(CultureInfo.InvariantCulture)); h.Close(Tag.I);
            h.Open(Tag.Span); h.Text(p.Number == 0 ? p.Name : CardWords.Merchant(p.Name)); h.Close(Tag.Span);
            h.Open(Tag.Small); h.Text(p.Number == 0 ? ContractWords.Near(h, p.Day, o.Today) : OwedWords.Rate(h, p.Number, p.Of)); h.Close(Tag.Small);
            h.Open(Tag.B); h.Text(PlanText.Money(h, p.Amount, p.Currency)); h.Close(Tag.B);
            h.Close(Tag.A);
        }
        h.Close(Tag.Div);
    }
}

internal static class OwedRows
{
    public static string Rest(in Html h, OwedItem i) => PlanText.Whole(h, i.Rest, i.Currency);

    /// <summary>What was paid for the last time in a month.</summary>
    public static string Ended(OwedMonth m) => string.Join(", ", m.Parts.Where(p => p.Number == p.Of).Select(p => p.Number == 0 ? p.Name : CardWords.Merchant(p.Name)).Distinct());

    /// <summary>"85,00 € im Monat, bis März 2027", or when a purchase is due.</summary>
    public static string Line(in Html h, OwedMoney o, OwedItem i) => i.Plan is not { } p
        ? h.Plain("owed.due").Replace("{day}", ContractWords.Near(h, i.Next, o.Today), StringComparison.Ordinal)
        : h.Plain("owed.monthly").Replace("{sum}", PlanText.Money(h, p.Rate, i.Currency), StringComparison.Ordinal).Replace("{month}", ContractWords.MonthYear(h, i.Last), StringComparison.Ordinal);
}
