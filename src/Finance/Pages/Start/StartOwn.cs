using System.Globalization;
using Base.Ui;
using Finance.Start;

namespace Finance.Pages;

/// <summary>
/// A card a person put together (<see cref="OwnCard"/>), drawn from what its source answers: a figure like the tiles, a course (the base's plate, or lines), columns, a ring or bars, together or each part by itself, with its comparison, target line, colour and name.
/// With the amounts hidden no amount is in the page: charts draw shares and their axes have no numbers. A missing history is said; a part with no figure is named, never counted as nothing.
/// </summary>
internal sealed class StartOwn(BoardItem item, StartBoard board, Amounts amounts, string id) : IComponent
{
    /// <summary>More parts than this in a picture are shown as the largest and "the others".</summary>
    private const int Most = 8, Plot = 210;

    /// <summary>The keys of a chart of Analyse › Eigene: with them every picture, a single figure too, has the name over it and the keys beside the name.</summary>
    public IComponent? Keys { get; init; }

    /// <summary>How high a course or columns are drawn; null: as on a card of Start.</summary>
    public int? Height { get; init; }
    /// <summary>The height in steps of the lower device, when one markup serves two.</summary>
    public int? Room { get; init; }

    private void Open(ref Html h, string name) => StartFrame.Open(ref h, name, "start.w.own", "sp-own", Keys);

    private static (string Icon, string Href) Source(string what) => what switch
    {
        OwnCard.Accounts => ("bank", "/accounts"), OwnCard.Worth => ("coins", "/wealth"), OwnCard.InOut => ("arrows", "/analysis"), OwnCard.Spending => ("cart", "/analysis"),
        OwnCard.Income => ("arrow-down", "/analysis"), OwnCard.Budgets => ("gauge", "/budgets"), OwnCard.Contracts => ("clock", "/contracts"), OwnCard.Goals => ("target", "/goals"), _ => ("chart", "/wealth"),
    };

    private static string Of(in Html h, OwnPart p) => p.Name ?? h.Plain(p.NameKey!);

    /// <summary>The card's own name, else that of its one part, else that of what it shows.</summary>
    public static string NameOf(in Html h, BoardItem item, StartBoard? board)
    {
        if (item.Title is { } title) return title;
        if (OwnCard.Parse(item.Settings) is not { } card) return h.Plain("start.w.own");
        var one = card.Ids.Count == 1 && board?.Own.GetValueOrDefault(card.What)?.Parts.FirstOrDefault(p => p.Id == card.Ids[0]) is { } part ? Of(h, part) : null;
        return one ?? h.Plain("start.own.what." + card.What);
    }

    public void Write(ref Html h)
    {
        var name = NameOf(h, item, board);
        if (OwnCard.Parse(item.Settings) is not { } card) return;
        if (!board.Own.TryGetValue(card.What, out var data)) { Say(ref h, name, "start.own.failed"); return; }
        var view = OwnView.Of(card, data);
        if (view.Parts.Count == 0) { Say(ref h, name, card.Ids.Count > 0 ? "start.own.gone" : "start.own.none"); return; }

        if (card.How == OwnCard.Number && (!card.Apart || view.Parts.Count == 1))
        {
            if (Keys is null) { Tile(ref h, card, view, name); return; }
            // the name stands over the card: the tile says what the figure is of
            Open(ref h, name);
            Tile(ref h, card, view, h.Plain("start.own.what." + card.What));
            StartFrame.Close(ref h);
            return;
        }
        if (card.How == OwnCard.Meters)
        {
            Open(ref h, name);
            Bars(ref h, card, view);
            Notes(ref h, card, view, course: false);
            StartFrame.Close(ref h);
            return;
        }
        Open(ref h, name);
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8);
        switch (card.How)
        {
            case OwnCard.Number: Each(ref h, view); Compare(ref h, card, view); break;
            case OwnCard.Pie: Ring(ref h, card, view); Compare(ref h, card, view); break;
            default: Head(ref h, card, view); Course(ref h, card, view, name); break;
        }
        Notes(ref h, card, view, course: card.How is OwnCard.Line or OwnCard.Bars);
        h.Close(Tag.Div);
        StartFrame.Close(ref h);
    }

    private void Say(ref Html h, string name, string key)
    {
        Open(ref h, name);
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8);
        new Muted(key).Write(ref h);
        h.Close(Tag.Div);
        StartFrame.Close(ref h);
    }

    private string Money(in Html h, decimal? amount) => amount is { } a ? amounts.Whole(h, a, board.Currency) : "–";

    // ---- the words under a figure

    /// <summary>"mehr als im November" or "weniger als bis 25. November"; null when nothing is compared or an end is not known.</summary>
    private (string Words, bool Up, bool Same, bool Good)? Compared(in Html h, OwnCard card, OwnView view)
    {
        if (card.Compare == "none" || view.Difference is not { } difference) return null;
        var flows = card.What is OwnCard.InOut or OwnCard.Spending or OwnCard.Income or OwnCard.Budgets or OwnCard.Contracts;
        var month = card.Compare == "month" ? new DateOnly(board.Today.Year, board.Today.Month, 1).AddMonths(-1) : new DateOnly(board.Today.Year, 1, 1);
        var day = month.AddDays(Math.Min(board.Today.Day, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
        var rounded = Math.Round(difference, 0, MidpointRounding.AwayFromZero);
        var key = "start.own." + (rounded > 0 ? "more" : rounded < 0 ? "less" : "same") + (card.What == OwnCard.Contracts ? "_paid" : flows ? "_by" : "");
        var words = h.Plain(key).Replace("{month}", StartFrame.Month(h, month), StringComparison.Ordinal).Replace("{day}", BudgetPieces.Day(h, day), StringComparison.Ordinal);
        return (words, rounded > 0, rounded == 0, rounded > 0 == OwnCard.MoreIsGood(card.What));
    }

    /// <summary>What the figure is, when nothing is compared.</summary>
    private string Sub(in Html h, OwnCard card, OwnView view)
    {
        if (view.All)
            return h.Plain("start.own.sub." + card.What).Replace("{month}", StartFrame.Month(h, board.Today), StringComparison.Ordinal).Replace("{amount}", Money(h, view.Reach), StringComparison.Ordinal);
        if (view.Parts.Count == 1) return h.Plain("start.own.what." + card.What);
        if (view.Parts.Count > 3) return h.Plain("start.own.chosen").Replace("{n}", view.Parts.Count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var names = new List<string>();
        foreach (var p in view.Parts) names.Add(Of(h, p));
        return string.Join(", ", names);
    }

    private void Compare(ref Html h, OwnCard card, OwnView view)
    {
        if (Compared(h, card, view) is not { } c) return;
        h.Open(Tag.P); h.Class("sp-flow-head"u8);
        Difference(ref h, view, c);
        h.Close(Tag.P);
    }

    private void Difference(ref Html h, OwnView view, (string Words, bool Up, bool Same, bool Good) c)
    {
        h.Open(Tag.Span); h.Class("sp-change"u8);
        if (!c.Same) { h.Class(c.Good ? "sp-plus"u8 : "sp-minus"u8); Icon.Write(ref h, c.Up ? "arrow-up" : "arrow-down"); }
        h.Text((c.Same ? "" : Money(h, Math.Abs(view.Difference!.Value)) + " ") + c.Words);
        h.Close(Tag.Span);
    }

    private void Head(ref Html h, OwnCard card, OwnView view)
    {
        h.Open(Tag.P); h.Class("sp-flow-head"u8);
        h.Open(Tag.B); h.Text(Money(h, view.Sum)); h.Close(Tag.B);
        if (Compared(h, card, view) is { } c) Difference(ref h, view, c);
        else { h.Open(Tag.Span); h.Text(Sub(h, card, view)); h.Close(Tag.Span); }
        h.Close(Tag.P);
    }

    // ---- the pictures

    /// <summary>One figure, as the tiles of the page.</summary>
    private void Tile(ref Html h, OwnCard card, OwnView view, string name)
    {
        var (icon, href) = Source(card.What);
        var one = view.Parts.Count == 1 && !view.All ? view.Parts[0] : null;
        var colour = card.Colour ?? one?.Colour ?? (card.What == OwnCard.Worth ? 6 : view.Parts[0].Colour);
        // one line under the figure, as the tiles of the page: what is compared as a whole sentence, tinted; a figure that is not there says why
        var compared = Compared(h, card, view);
        var missing = view.Sum is null ? Missing(h, card, view, course: false) : [];
        var line = missing.Count > 0 ? missing[0] : compared is { } c ? (c.Same ? "" : Money(h, Math.Abs(view.Difference!.Value)) + " ") + c.Words : Sub(h, card, view);
        if (view.Parts.Min(p => p.PriceOf) is { } old) line += " · " + WealthText.PriceOf(h.Texts, old);
        var tint = missing.Count == 0 && compared is { Same: false } t ? t : default;
        new FigureTile(one?.Icon is { } sign && IconSprite.Has(sign) ? sign : icon, colour, name, Money(h, view.Sum), line, href)
            { Tone = tint.Words is null ? "" : tint.Good ? "ok" : "danger", Arrow = tint.Words is null ? 0 : tint.Up ? 1 : -1 }.Write(ref h);
    }

    /// <summary>The parts of one picture: no two in one colour (a later one takes the next that is free).</summary>
    private static List<OwnPart> Coloured(List<OwnPart> parts)
    {
        var used = new HashSet<int>();
        for (var i = 0; i < parts.Count; i++)
        {
            var colour = parts[i].Colour;
            for (var k = 1; k < 10 && used.Contains(colour); k++) colour = (parts[i].Colour + k) % 10;
            used.Add(colour);
            if (colour != parts[i].Colour) parts[i] = parts[i] with { Colour = colour };
        }
        return parts;
    }

    /// <summary>The largest parts, the rest added up as one, when there are too many for a picture.</summary>
    private static List<OwnPart> Folded(in Html h, IReadOnlyList<OwnPart> parts)
    {
        if (parts.Count <= Most) return Coloured([.. parts]);
        var largest = parts.OrderByDescending(p => Math.Abs(p.Value ?? 0)).Take(Most - 1).ToHashSet();
        var rest = parts.Where(p => !largest.Contains(p)).ToList();
        static decimal? Add(IEnumerable<decimal?> of) => of.Aggregate((decimal?)0m, (sum, v) => sum + v);
        rest.RemoveAll(p => p.Empty);
        var months = Enumerable.Range(0, OwnDays.Months).Select(i => rest.All(p => p.Months[i] is null) ? null : (decimal?)rest.Sum(p => p.Months[i] ?? 0)).ToList();
        var other = new OwnPart("rest", h.Plain("start.own.other"), null, "layers", 9, Add(rest.Select(p => p.Value)), rest.Any(p => p.Reach is not null) ? Add(rest.Select(p => p.Reach)) : null, months, null, null, null);
        return Coloured([.. parts.Where(largest.Contains), other]);
    }

    /// <summary>Each part as a figure of its own (the draft's "einzeln"): its mark at the left, the name small over the figure.</summary>
    private void Each(ref Html h, OwnView view)
    {
        var figures = new List<(string, int, string, string)>();
        foreach (var p in Folded(h, view.Parts)) figures.Add((IconSprite.Has(p.Icon) ? p.Icon : "tag", p.Colour, Of(h, p), Money(h, p.Value)));
        new FigureList(figures).Write(ref h);
    }

    /// <summary>The parts as bars: against what each is to reach, else against the largest.</summary>
    private void Bars(ref Html h, OwnCard card, OwnView view)
    {
        var parts = Folded(h, view.Parts);
        var largest = parts.Max(p => Math.Abs(p.Value ?? 0));
        var rows = new List<IComponent>();
        foreach (var p in parts)
        {
            var against = p.Reach ?? largest;
            var share = against <= 0 || p.Value is not { } value ? 0 : (double)Math.Clamp(Math.Round(Math.Abs(value) / against * 100, 0, MidpointRounding.AwayFromZero), 0, 100);
            var colour = card.Colour ?? p.Colour;
            rows.Add(new ListRow(new Avatar(Of(h, p)) { IconName = IconSprite.Has(p.Icon) ? p.Icon : "tag", Cat = colour, Square = true }, new Piece((ref Html w) =>
                new Meter(share, 100)
                {
                    Cat = colour, LabelText = Of(w, p),
                    Text = p.Reach is { } reach ? w.Plain("start.goal_of").Replace("{saved}", Money(w, p.Value), StringComparison.Ordinal).Replace("{target}", Money(w, reach), StringComparison.Ordinal) : Money(w, p.Value),
                }.Write(ref w)), null) { Href = Source(card.What).Href });
        }
        StartFrame.Tray(ref h, rows);
        Compare(ref h, card, view);
    }

    /// <summary>The ring of the parts that are more than nothing; the others are named under it.</summary>
    private void Ring(ref Html h, OwnCard card, OwnView view)
    {
        var parts = Folded(h, [.. view.Parts.Where(p => p.Value > 0)]);
        if (parts.Count == 0) new Muted("start.own.nothing_to_split").Write(ref h);
        else
        {
            var top = amounts.Hidden ? Math.Max(1, parts.Sum(p => p.Value!.Value)) : 0;
            var values = new double[parts.Count];
            var series = new ChartSeries[parts.Count];
            for (var i = 0; i < parts.Count; i++)
            {
                values[i] = amounts.Hidden ? (double)Math.Round(parts[i].Value!.Value / top * 100, 2) : (double)parts[i].Value!.Value;
                series[i] = new ChartSeries(Of(h, parts[i])) { Cat = parts.Count == 1 && card.Colour is { } own ? own : parts[i].Colour };
            }
            // the sum in the middle of the ring is an amount, not a number on an axis
            var (texts, currency, hide) = (h.Texts.Language == "de", board.Currency, amounts.Hidden);
            new Chart(id, series, [new Base.Ui.ChartPoint(h.Plain("start.own.now"), values)])
            {
                Kind = ChartKind.Donut, Parts = ChartParts.Ring, Format = v => hide ? "" : PlanText.Number(texts, (decimal)v, "#,##0") + "\u00a0" + MoneyText.Sign(currency),
            }.Write(ref h);
        }
        Outside(ref h, view.Parts.Where(p => p.Value < 0), "start.own.outside_ring");
    }

    private Func<double, string> Format(in Html h)
    {
        var (german, hidden) = (h.Texts.Language == "de", amounts.Hidden);
        return v => hidden ? "" : PlanText.Number(german, (decimal)v, "#,##0");
    }

    private void Outside(ref Html h, IEnumerable<OwnPart> parts, string key = "start.own.outside")
    {
        foreach (var p in parts)
            new Muted(new Say(key, ("name", Of(h, p)), ("amount", Money(h, p.Value)))).Write(ref h);
    }

    private int First(OwnCard card, OwnView view)
    {
        var from = OwnDays.Months - card.Months;
        var parts = view.Parts;
        for (var i = from; i < OwnDays.Months; i++)
            if (parts.Any(p => p.Months[i] is not null)) return i;
        return OwnDays.Months;
    }

    /// <summary>All months of the span as a course or as columns: the sum, or each part by itself; income and spending are always their two, as columns one a month (<see cref="MonthsChart"/>).</summary>
    private void Course(ref Html h, OwnCard card, OwnView view, string name)
    {
        if (First(card, view) == OwnDays.Months) { new Muted("start.own.no_history").Write(ref h); return; }
        var from = OwnDays.Months - card.Months;
        var two = card.What == OwnCard.InOut && view.Parts.Count == 2;
        var apart = two || card.Apart && view.Parts.Count > 1;
        var bars = card.How == OwnCard.Bars;
        if (two && bars)
        {
            var month = new DateOnly(board.Today.Year, board.Today.Month, 1).AddMonths(1 - OwnDays.Months);
            var income = view.Parts.First(p => p.Id == "income");
            var spending = view.Parts.First(p => p.Id == "spending");
            StartFrame.Plot(ref h, 190, Room ?? item.Height, card.Target is not null, (ref Html w, int high) => new MonthsChart(id, [.. Enumerable.Range(from, card.Months).Select(i => new MonthFlow(month.AddMonths(i), income.Months[i] ?? 0, spending.Months[i] ?? 0))], board.Currency, amounts) { Target = card.Target, Height = Height ?? high }.Write(ref w));
            Aim(ref h, card);
            return;
        }

        List<(ChartSeries Series, IReadOnlyList<decimal?> Values)> lines = [];
        var outside = new List<OwnPart>();
        if (!apart)
        {
            var values = view.Months;
            // a debt alone is drawn by its size
            if (values.Skip(from).All(v => v is null or <= 0) && values.Skip(from).Any(v => v < 0)) values = [.. values.Select(v => -v)];
            var colour = card.Colour ?? (view.Parts.Count == 1 ? view.Parts[0].Colour : card.What == OwnCard.Worth ? 6 : view.Parts[0].Colour);
            lines.Add((new ChartSeries(name) { Cat = colour }, values));
        }
        else
        {
            var parts = two ? [.. view.Parts] : Folded(h, view.Parts);
            foreach (var p in parts)
            {
                // stacked columns cannot go below nothing
                if (bars && p.Months.Skip(from).Any(v => v < 0)) { outside.Add(p); continue; }
                lines.Add((new ChartSeries(Of(h, p)) { Cat = p.Colour }, p.Months));
            }
        }
        if (lines.Count > 0) Draw(ref h, card, lines, from, bars, apart && !two);
        Outside(ref h, outside);
    }

    private void Draw(ref Html h, OwnCard card, List<(ChartSeries Series, IReadOnlyList<decimal?> Values)> lines, int first, bool bars, bool stacked)
    {
        var months = new DateOnly(board.Today.Year, board.Today.Month, 1).AddMonths(1 - OwnDays.Months);
        var count = OwnDays.Months - first;
        var all = lines.SelectMany(l => l.Values.Skip(first)).ToList();
        var negative = all.Any(v => v < 0);
        // a month nothing is known of is an empty groove among columns and a gap in a course; a plate cannot have a gap
        var holes = all.Any(v => v is null);
        var asLines = !bars || negative;
        var top = 0m;
        if (amounts.Hidden)
        {
            var most = new List<decimal> { 1, card.Target ?? 0 };
            if (stacked && bars) for (var i = first; i < OwnDays.Months; i++) most.Add(lines.Sum(l => l.Values[i] ?? 0));
            else most.AddRange(all.Select(v => Math.Abs(v ?? 0)));
            top = most.Max();
        }
        double Value(decimal? v) => v is not { } x ? (asLines ? double.NaN : 0) : amounts.Hidden ? (double)Math.Round(x / top * 100, 1) : (double)x;
        var points = new Base.Ui.ChartPoint[count];
        for (var i = 0; i < count; i++)
            points[i] = new(BudgetPieces.ShortMonth(h, months.AddMonths(first + i)), [.. lines.Select(l => Value(l.Values[first + i]))]);
        var kind = !asLines ? (stacked ? ChartKind.BarsStacked : ChartKind.Bars) : !bars && lines.Count == 1 && !negative && !holes ? ChartKind.Area : ChartKind.Lines;
        var format = Format(h);
        h.Open(Tag.Div); h.Class("sp-own-plot"u8); if (lines.Count == 1) h.Class("sp-own-one"u8);
        StartFrame.Plot(ref h, Plot, Room ?? item.Height, card.Target is not null, (ref Html w, int high) => new Chart(id, [.. lines.Select(l => l.Series)], points)
        {
            Kind = kind, Height = Height ?? high, AreaForm = AreaForm.Plate, Form = PartForm.B, Format = format,
            Scale = kind == ChartKind.Lines && negative ? ChartScale.Close : null,
            Targets = card.Target is { } target ? [ChartTarget.Keyed("start.own.target", Value(target))] : null,
        }.Write(ref w));
        h.Close(Tag.Div);
        Aim(ref h, card);
    }

    // the target in words, for a card too narrow to name it on its line
    private void Aim(ref Html h, OwnCard card)
    {
        if (card.Target is not { } aim) return;
        h.Open(Tag.P); h.Class("sp-target"u8); h.Text(h.Plain("start.own.target") + " " + Money(h, aim)); h.Close(Tag.P);
    }

    private void Notes(ref Html h, OwnCard card, OwnView view, bool course)
    {
        var first = First(card, view);
        if (view.Parts.Min(p => p.PriceOf) is { } old) StartFrame.Note(ref h, WealthText.PriceOf(h.Texts, old));
        if (course && card.What == OwnCard.Worth && board.WorthComputed) StartFrame.Note(ref h, h.Plain("start.worth_computed"));
        if (course && first < OwnDays.Months && first > OwnDays.Months - card.Months)
        {
            var month = new DateOnly(board.Today.Year, board.Today.Month, 1).AddMonths(first + 1 - OwnDays.Months);
            new Muted(new Say("start.own.since", ("month", StartFrame.Month(h, month) + " " + month.Year.ToString(CultureInfo.InvariantCulture)))).Write(ref h);
        }
        foreach (var line in Missing(h, card, view, course)) { h.Open(Tag.P); h.Class("muted"u8); h.Text(line); h.Close(Tag.P); }
    }

    /// <summary>What a figure lacks, in a sentence each: at most two, then how many more.</summary>
    private List<string> Missing(in Html h, OwnCard card, OwnView view, bool course)
    {
        var lines = new List<string>();
        var depotMonths = new HashSet<int>();
        foreach (var p in view.Parts)
        {
            var depot = card.What == OwnCard.Depot || card.What == OwnCard.Worth && (p.Id == "depots" || p.Group == "depots");
            if (p.Empty) lines.Add(h.Plain("start.own.miss.balance").Replace("{name}", Of(h, p), StringComparison.Ordinal));
            else if (p.Value is null) lines.Add(h.Plain(depot ? "start.own.miss.price" : "start.own.miss.rate").Replace("{name}", Of(h, p), StringComparison.Ordinal));
            else if (course)
            {
                var known = false;
                var holes = new List<int>();
                for (var i = 0; i < OwnDays.Months; i++)
                {
                    if (p.Months[i] is not null) known = true;
                    else if (known && i >= OwnDays.Months - card.Months) holes.Add(i);
                }
                if (holes.Count == 0) continue;
                if (depot) depotMonths.UnionWith(holes);
                else lines.Add(Counted(h, "start.own.miss.months", holes.Count).Replace("{name}", Of(h, p), StringComparison.Ordinal));
            }
        }
        if (depotMonths.Count > 0) lines.Add(Counted(h, "start.own.miss.depot", depotMonths.Count));
        if (lines.Count > 2) lines = [.. lines.Take(2), Counted(h, "start.own.miss.more", lines.Count - 2)];
        return lines;
    }

    private static string Counted(in Html h, string key, int n) => h.Plain(key + (n == 1 ? ".one" : ".other")).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
