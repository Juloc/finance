using System.Globalization;
using Base.Ui;
using Finance.Overview;
using BaseChartPoint = Base.Ui.ChartPoint;

namespace Finance.Pages;

/// <summary>
/// The overview every amount leads to (the owner's wish of 2026-12-15): the total, the number and the average per month; the sum of each month as bars (the last twelve months, or all); this month against the average and against the same
/// month a year before, in plain sentences; the flow (a ranked list with bars: for one provider the accounts that paid it and the categories, for a set the counterparties that hold most of it); and all the bookings of the set, newest first, paged
/// with a link. It draws what <see cref="OverviewView"/> holds, with the base's <c>Chart</c>, <c>Meter</c> and day list; nothing here is read or sums money beyond <see cref="OverviewMath"/>. Used by the page of a booking (the set of its provider or contract)
/// and by <c>/overview</c> (the set of an address of Buchungen). "How do others pay" is left out on purpose: Finanzen holds no data of other people (DECISIONS).
/// </summary>
/// <param name="path">The address of the page that shows it (the links of the range and of the next page are of this page).</param>
/// <param name="keep">What the address of the page keeps in its query (the filters of a set).</param>
/// <param name="providerFlow">True for one provider's or contract's set: the flow shows accounts and categories; else the counterparties.</param>
public sealed class AmountOverview(OverviewView view, string path, IReadOnlyList<(string Name, string Value)> keep, bool all, DateOnly today, bool providerFlow) : IComponent
{
    public Finance.Banks.BankPictures? Pictures { get; init; }

    private static readonly string[] MonthKeys = ["period.m1", "period.m2", "period.m3", "period.m4", "period.m5", "period.m6", "period.m7", "period.m8", "period.m9", "period.m10", "period.m11", "period.m12"];

    /// <summary>Shown in a narrow column (beside a booking): the rows keep their two lines.</summary>
    public bool Narrow { get; init; }

    /// <summary>The last day the address asks for; null: no end. A period that is over ends the months and is what the average is over, not today.</summary>
    public DateOnly? Until { get; init; }

    private DateOnly End => Until < today ? Until.Value : today;

    private string Href(bool wholeRange, string? after = null)
    {
        var pairs = keep.Select(p => p.Name + "=" + Uri.EscapeDataString(p.Value)).ToList();
        if (wholeRange) pairs.Add("all=1");
        if (after is not null) pairs.Add("after=" + Uri.EscapeDataString(after));
        return pairs.Count == 0 ? path : path + "?" + string.Join('&', pairs);
    }

    /// <summary>The currency the figures are in: the one most rows are in (the sums are never added across currencies).</summary>
    private string Currency() => view.Months.GroupBy(m => m.Currency).OrderByDescending(g => g.Sum(m => m.Count)).ThenBy(g => g.Key).Select(g => g.Key).FirstOrDefault() ?? view.Rows.FirstOrDefault()?.Currency ?? "EUR";

    public void Write(ref Html h)
    {
        var currency = Currency();
        var math = new OverviewMath(view.Months, currency);
        h.Open(Tag.Div); h.Class("stack"u8); h.Class("overview"u8);
        if (!math.Any && view.Rows.Count == 0)
        {
            new EmptyState(Ic.List, "overview.empty.title", "overview.empty.text").Write(ref h);
            h.Close(Tag.Div);
            return;
        }
        var other = view.Months.Where(m => m.Currency != currency).Sum(m => m.Count);
        Figures(ref h, math, currency);
        if (other > 0) { new Muted(new Piece((ref Html mw) => { mw.Plural("overview.other_currencies", (int)Math.Min(other, int.MaxValue)); })).Write(ref h); }
        Months(ref h, math, currency);
        // this month beside the others: only where this month is part of what is shown
        if (End.Year == today.Year && End.Month == today.Month) Comparison(ref h, math, currency);
        Flow(ref h, currency);
        Rows(ref h);
        h.Close(Tag.Div);
    }

    private void Figures(ref Html h, OverviewMath math, string currency) =>
        new NumberStrip("overview.numbers",
            new NumberBox("chart", PlanText.Money(h, math.Total, currency), "overview.total"),
            new NumberBox("list", (int)Math.Min(math.Count, int.MaxValue), "overview.count"),
            new NumberBox("clock", PlanText.Money(h, math.AveragePerMonth(End), currency), "overview.average")).Write(ref h);

    private void Months(ref Html h, OverviewMath math, string currency)
    {
        var names = new string[MonthKeys.Length];
        for (var i = 0; i < names.Length; i++) names[i] = h.Plain(MonthKeys[i]);
        var bars = math.Bars(End, all);
        // a bar is how much money moved in the month: the amount without its sign (spending is a negative sum)
        var points = bars.Select(b =>
        {
            var name = names[b.Month.Month - 1];
            var label = (name.Length > 3 ? name[..3] : name) + (all ? " " + (b.Month.Year % 100).ToString("00", CultureInfo.InvariantCulture) : "");
            return new BaseChartPoint(label, [(double)Math.Abs(b.Sum)], b.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        }).ToArray();
        var language = h.Texts.Language;
        new Card("overview.chart", new Piece((ref Html cw) =>
        {
        new Chips("overview.range", new Chip(Href(false), "overview.range_12", !all), new Chip(Href(true), "overview.range_all", all)).Write(ref cw);
        new Chart("overview-months", [ChartSeries.Keyed("overview.sum", -1, "neutral")], points) { Kind = ChartKind.Bars, Format = v => PlanText.Whole(language, (decimal)v, currency) }.Write(ref cw);
        })).Write(ref h);
    }

    private static string Change(decimal percent) => (percent >= 0 ? "+" : "−") + Math.Abs(percent).ToString("0", CultureInfo.InvariantCulture) + " %";

    private void Comparison(ref Html h, OverviewMath math, string currency)
    {
        var now = math.In(today);
        var (average, lastYear) = math.Comparison(today);
        var thisMonth = PlanText.Money(h, now, currency);
        new Card("overview.compare", new Piece((ref Html cw) =>
        {
        cw.Open(Tag.P); cw.Class("ov-compare"u8);
        if (average.Percent is { } a) cw.T("overview.vs_average", ("amount", thisMonth), ("change", Change(a)), ("average", PlanText.Money(cw, average.Reference, currency)));
        else cw.T("overview.vs_average_none", "amount", thisMonth);
        cw.Close(Tag.P);
        cw.Open(Tag.P); cw.Class("ov-compare"u8);
        if (lastYear.Percent is { } y) cw.T("overview.vs_last_year", ("change", Change(y)), ("before", PlanText.Money(cw, lastYear.Reference, currency)));
        else cw.T("overview.vs_last_year_none");
        cw.Close(Tag.P);
        })).Write(ref h);
    }

    private void Flow(ref Html h, string currency)
    {
        if (providerFlow)
        {
            FlowCard(ref h, "overview.flow_accounts", view.Accounts, currency, null, view.Faces, Pictures);
            FlowCard(ref h, "overview.flow_categories", view.Categories, currency, "analysis.no_category");
        }
        else FlowCard(ref h, "overview.flow_counterparties", view.Counterparties, currency, "booking.no_name");
    }

    /// <summary>A ranked list with bars: the name, how many bookings, the amount; the bar is the share of the largest.</summary>
    private static void FlowCard(ref Html h, string titleKey, IReadOnlyList<FlowItem> items, string currency, string? emptyName,
        IReadOnlyDictionary<Guid, Finance.Accounts.AccountFace>? faces = null, Finance.Banks.BankPictures? pictures = null)
    {
        if (items.Count == 0 || items.Count == 1 && emptyName is null && items[0].Name.Length == 0) return;
        var top = items.Max(i => Math.Abs(i.Sum));
        new ResultPart(titleKey, new RowList(items.Select(i =>
        {
            var share = top == 0 ? 0d : (double)(Math.Abs(i.Sum) / top);
            return new ListRow(null,
                new Piece((ref Html w) => { if (i.Account is { } a && faces?.GetValueOrDefault(a) is { } face) new AccountMark(face, pictures) { Named = true }.Write(ref w); else if (i.Name.Length > 0) w.Text(Finance.Bookings.CounterpartyName.Shown(null, i.Name)); else if (emptyName is not null) w.T(emptyName); }),
                new Piece((ref Html w) => w.Plural("analysis.bookings", (int)Math.Min(i.Count, int.MaxValue))),
                new Piece((ref Html w) => MoneyText.Write(ref w, i.Sum, currency)))
            { Extra = [new Meter(share, 1.0) { LabelText = i.Name, Bare = true }] };
        })) { Variant = ListVariant.Tray }) { Bare = true }.Write(ref h);
    }

    private void Rows(ref Html h)
    {
        h.Open(Tag.Section); h.Class("stack"u8);
        new BlockTitle(new T("overview.bookings")).Write(ref h);
        var rows = view.Rows.Select(b => new BRow(b, null, b.Currency, true)
        {
            Mark = view.Faces.Count > 1 && view.Faces.TryGetValue(b.AccountId, out var face) ? new AccountMark(face, Pictures) { Named = true } : null,
        }).ToList();
        var older = view.Older is { } o ? new DayMore(Href(all, o)) : (DayMore?)null;
        BookingRows.List(rows, today, "ov", older, null, false, null, new EmptyState(Ic.List, "overview.empty.title", "overview.empty.text"), dense: !Narrow).Write(ref h);
        h.Close(Tag.Section);
    }
}
