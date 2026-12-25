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

        if (card.How == OwnCard.Number && (!card.Apart || view.Parts.Count == 1)) { Tile(ref h, card, view, name); return; }
        if (card.How == OwnCard.Meters)
        {
            StartFrame.Open(ref h, name, "start.w.own", "sp-own");
            Bars(ref h, card, view);
            Notes(ref h, card, view, data, course: false);
            StartFrame.Close(ref h);
            return;
        }
        StartFrame.Open(ref h, name, "start.w.own", "sp-own");
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8);
        switch (card.How)
        {
            case OwnCard.Number: Each(ref h, view); Compare(ref h, card, view); break;
            case OwnCard.Pie: Ring(ref h, card, view); Compare(ref h, card, view); break;
            default: Head(ref h, card, view); Course(ref h, card, view, name); break;
        }
        Notes(ref h, card, view, data, course: card.How is OwnCard.Line or OwnCard.Bars);
        h.Close(Tag.Div);
        StartFrame.Close(ref h);
    }

    private static void Say(ref Html h, string name, string key)
    {
        StartFrame.Open(ref h, name, "start.w.own", "sp-own");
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
        var compared = Compared(h, card, view);
        var box = new NumberBox(one?.Icon is { } sign && IconSprite.Has(sign) ? sign : icon, Money(h, view.Sum), "", href)
        {
            ShowIcon = true, Cat = colour, LabelText = name, Sub = compared?.Words ?? Sub(h, card, view),
            Change = compared is { Same: false } c ? new NumberChange(Money(h, Math.Abs(view.Difference!.Value)), c.Up ? ChangeDirection.Up : ChangeDirection.Down, c.Good ? "ok" : "danger") : null,
        };
        h.Open(Tag.Div); h.Class("sp-tiles"u8);
        new NumberStrip("start.tiles", box) { Many = true, Raised = true }.Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>The largest parts, the rest added up as one, when there are too many for a picture.</summary>
    private static List<OwnPart> Folded(in Html h, IReadOnlyList<OwnPart> parts)
    {
        if (parts.Count <= Most) return [.. parts];
        var largest = parts.OrderByDescending(p => Math.Abs(p.Value ?? 0)).Take(Most - 1).ToHashSet();
        var rest = parts.Where(p => !largest.Contains(p)).ToList();
        static decimal? Add(IEnumerable<decimal?> of) => of.Aggregate((decimal?)0m, (sum, v) => sum + v);
        rest.RemoveAll(p => p.Empty);
        var months = Enumerable.Range(0, OwnDays.Months).Select(i => rest.All(p => p.Months[i] is null) ? null : (decimal?)rest.Sum(p => p.Months[i] ?? 0)).ToList();
        var other = new OwnPart("rest", h.Plain("start.own.other"), null, "layers", 9, Add(rest.Select(p => p.Value)), rest.Any(p => p.Reach is not null) ? Add(rest.Select(p => p.Reach)) : null, months, null, null, null);
        return [.. parts.Where(largest.Contains), other];
    }

    /// <summary>Each part as a figure of its own.</summary>
    private void Each(ref Html h, OwnView view)
    {
        var boxes = new List<NumberBox>();
        foreach (var p in Folded(h, view.Parts))
            boxes.Add(new NumberBox(IconSprite.Has(p.Icon) ? p.Icon : "tag", Money(h, p.Value), "") { ShowIcon = true, Cat = p.Colour, LabelText = Of(h, p) });
        new NumberStrip("start.tiles", [.. boxes]) { Many = true }.Write(ref h);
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
                Kind = ChartKind.Donut, Parts = ChartParts.Ring, Format = v => hide ? "" : PlanText.Number(texts, (decimal)v, "#,##0") + " " + MoneyText.Sign(currency),
            }.Write(ref h);
        }
        Outside(ref h, view.Parts.Where(p => p.Value < 0));
    }

    private Func<double, string> Format(in Html h)
    {
        var (german, hidden) = (h.Texts.Language == "de", amounts.Hidden);
        return v => hidden ? "" : PlanText.Number(german, (decimal)v, "#,##0");
    }

    private void Outside(ref Html h, IEnumerable<OwnPart> parts)
    {
        foreach (var p in parts)
            new Muted(new Say("start.own.outside", ("name", Of(h, p)), ("amount", Money(h, p.Value)))).Write(ref h);
    }

    private int First(OwnCard card, OwnView view)
    {
        var from = OwnDays.Months - card.Months;
        var parts = view.Parts;
        for (var i = from; i < OwnDays.Months; i++)
            if (parts.Any(p => p.Months[i] is not null)) return i;
        return OwnDays.Months;
    }

    /// <summary>The months as a course or as columns: the sum, or each part by itself; income and spending are always their two.</summary>
    private void Course(ref Html h, OwnCard card, OwnView view, string name)
    {
        var first = First(card, view);
        var count = OwnDays.Months - first;
        if (count < (card.How == OwnCard.Line ? 2 : 1)) { new Muted("start.own.no_history").Write(ref h); return; }
        var two = card.What == OwnCard.InOut && view.Parts.Count == 2;
        var apart = two || card.Apart && view.Parts.Count > 1;
        var bars = card.How == OwnCard.Bars;

        List<(ChartSeries Series, IReadOnlyList<decimal?> Values)> lines = [];
        var outside = new List<OwnPart>();
        if (!apart)
        {
            var values = view.Months;
            // a debt alone is drawn by its size
            if (values.Skip(first).All(v => v is null or <= 0) && values.Skip(first).Any(v => v < 0)) values = [.. values.Select(v => -v)];
            var colour = card.Colour ?? (view.Parts.Count == 1 ? view.Parts[0].Colour : card.What == OwnCard.Worth ? 6 : view.Parts[0].Colour);
            lines.Add((new ChartSeries(name) { Cat = colour }, values));
        }
        else
        {
            var parts = two ? view.Parts : Folded(h, view.Parts);
            foreach (var p in parts)
            {
                // stacked columns cannot go below nothing
                if (bars && !two && p.Months.Skip(first).Any(v => v < 0)) { outside.Add(p); continue; }
                lines.Add((new ChartSeries(Of(h, p)) { Cat = p.Colour }, p.Months));
            }
        }
        if (lines.Count > 0) Draw(ref h, card, lines, first, count, bars, apart && !two);
        Outside(ref h, outside);
    }

    private void Draw(ref Html h, OwnCard card, List<(ChartSeries Series, IReadOnlyList<decimal?> Values)> lines, int first, int count, bool bars, bool stacked)
    {
        var months = new DateOnly(board.Today.Year, board.Today.Month, 1).AddMonths(1 - OwnDays.Months);
        var all = lines.SelectMany(l => l.Values.Skip(first)).ToList();
        var negative = all.Any(v => v < 0);
        // a hole among the figures: a plate and a column would make it a nothing
        var holes = !stacked && lines.Any(l => l.Values.Skip(first).SkipWhile(v => v is null).Any(v => v is null));
        var asLines = !bars || negative || holes;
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
        h.Open(Tag.Div); if (lines.Count == 1) h.Class("sp-own-one"u8);
        new Chart(id, [.. lines.Select(l => l.Series)], points)
        {
            Kind = kind, Height = Plot, AreaForm = AreaForm.Plate, Form = PartForm.B, Format = Format(h),
            Scale = kind == ChartKind.Lines && negative ? ChartScale.Close : null,
            Targets = card.Target is { } target ? [ChartTarget.Keyed("start.own.target", Value(target))] : null,
        }.Write(ref h);
        h.Close(Tag.Div);
    }

    private void Notes(ref Html h, OwnCard card, OwnView view, OwnData data, bool course)
    {
        var first = First(card, view);
        if (course && first < OwnDays.Months - 1 && first > OwnDays.Months - card.Months)
        {
            var month = new DateOnly(board.Today.Year, board.Today.Month, 1).AddMonths(first + 1 - OwnDays.Months);
            new Muted(new Say("start.own.since", ("month", StartFrame.Month(h, month) + " " + month.Year.ToString(CultureInfo.InvariantCulture)))).Write(ref h);
        }
        if (data.Incomplete && view.Parts.Any(p => p.Gap))
            new Muted("start.own.incomplete").Write(ref h);
    }
}
