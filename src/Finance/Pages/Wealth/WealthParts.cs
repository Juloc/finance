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

/// <summary>The headline: the net worth today as one big figure, and its change over the range of the chart as an arrow and an amount (absent when either end is incomplete). What a figure leaves out is said under it, in words.</summary>
internal sealed class WealthHeadline(WealthView view) : IComponent
{
    public void Write(ref Html h)
    {
        var today = view.Today;
        var strip = new List<TrioItem> { new(new Piece((ref Html w) => WealthText.Total(ref w, today.Total)), new T("wealth.net_worth")) };
        if (Change() is { } change)
            strip.Add(new(new Piece((ref Html w) =>
            {
                w.Open(Tag.Span); w.Class("wealth-arrow"u8); w.Text(change.Amount > 0 ? "↑ " : change.Amount < 0 ? "↓ " : ""); w.Text(PlanText.Whole(w, Math.Abs(change.Amount), today.Currency)); w.Close(Tag.Span);
            }), new Piece((ref Html w) =>
            {
                if (change.Since is { } day) w.T("wealth.since", "day", PlanText.Day(day)); else w.T("wealth.in." + view.Range);
            })));
        new HeroCard(new T("wealth.today"), new NumberTrio([.. strip])) { Foot = new Piece((ref Html w) =>
        {
            if (today.PriceOf is { } old) { w.Open(Tag.P); w.Class("rm"u8); w.Class("wealth-note"u8); w.Text(WealthText.PriceOf(w.Texts, old)); w.Close(Tag.P); }
            WealthText.Incomplete(ref w, today.Total);
        }) }.Write(ref h);
    }

    /// <summary>The change from the first to the last point of the chart, when both are whole figures; "since" names the day when the first point is later than the range asked for.</summary>
    private (decimal Amount, DateOnly? Since)? Change()
    {
        var points = view.History.Points;
        if (points.Count < 2 || points[0].Total is not { } first || points[^1].Total is not { } last) return null;
        var late = view.Range == "all" || points[0].Day > view.From.AddDays(7);
        return (PlanText.Num(last) - PlanText.Num(first), late ? points[0].Day : null);
    }
}

/// <summary>The history of the net worth: the range as chips (in the address), the line with its gaps, and under it in words what is calculated, what is missing and which account joins late.</summary>
internal sealed class WealthHistory(WealthView view) : IComponent
{
    private static readonly ChartWords Words = new("wealth.chart_summary", ("pc-sw-line", "wealth.measured"), ("pc-sw-faint", "wealth.estimated"));

    public void Write(ref Html h)
    {
        var history = view.History;
        h.Open(Tag.Section); h.Class("card"u8); h.Class("stack"u8); h.Class("wealth-history"u8);
        new Chips("wealth.range_label", [.. ReadWealth.Ranges.Select(r => new Chip(Chips.Pick("/wealth", "range", r == "1y" ? null : r), "wealth.range." + r, r == view.Range))]).Write(ref h);
        var points = history.Points.Select(p => new ChartPoint(p.Day, p.Total is { } t ? (double)PlanText.Num(t) : null, null, !p.Measured)).ToArray();
        new PlanChart(points, int.MaxValue, points.Length > 0 ? points[0].Day : view.From, null, history.Currency, "wealth.history", false, Words).Write(ref h);
        if (history.Gaps.Days > 0)
        {
            new Muted(new Piece((ref Html mw) => { mw.T(history.Gaps.Days == 1 ? "wealth.gaps.one" : "wealth.gaps.other", ("n", history.Gaps.Days.ToString(CultureInfo.InvariantCulture)), ("what", WealthText.Missing(mw.Texts, history.Gaps.Missing.ToDictionary(m => m, _ => 1)))); })).Write(ref h);
        }
        if (history.Gaps.NoBalance.Count > 0) { new Muted(new Piece((ref Html mw) => { mw.T("wealth.no_balance", "name", string.Join(", ", history.Gaps.NoBalance)); })).Write(ref h); }
        // an account is not known before its first day; a thing or a loan with a beginning was not there before it, and what was taken back before its first entry says so; one line for each
        var taken = history.Computed.ToDictionary(c => c.Id, c => c.Day);
        foreach (var start in history.Starts.Where(s => !taken.ContainsKey(s.Id)).Take(3)) { new Muted(new Say(start.Kind is "asset" or "loan" ? "wealth.begins_on" : "wealth.starts_on", ("name", start.Name), ("day", PlanText.Day(start.Day)))).Write(ref h); }
        foreach (var past in history.Computed.Take(4))
        {
            var began = history.Starts.FirstOrDefault(s => s.Id == past.Id);
            new Muted(began is null ? new Say("wealth.computed", ("name", past.Name), ("day", PlanText.Day(past.Day)))
                : new Say("wealth.begins_computed", ("name", past.Name), ("from", PlanText.Day(began.Day)), ("day", PlanText.Day(past.Day)))).Write(ref h);
        }
        h.Close(Tag.Section);
    }
}

/// <summary>"Zusammensetzung": a row for each part with its mark, the amount and its share as a bar. Schulden is a line with a minus, never a hidden subtraction; a negative balance counts where it stands.</summary>
internal sealed class WealthComposition(WealthToday today) : IComponent
{
    public void Write(ref Html h)
    {
        var amounts = today.Parts.ToDictionary(p => p.Group, p => PlanText.Num(p.Total.Amount));
        var gross = amounts.Where(a => a.Key != "debts").Sum(a => Math.Max(0, a.Value));
        new Card("wealth.composition", new RowList(today.Parts.Select(p => new ListRow(new Lead(WealthText.GroupIcon(p.Group)), new T("wealth.group." + p.Group),
            new Piece((ref Html w) => { w.Plural("wealth.count", p.Count); if (!p.Total.Complete) { w.Text(" · "); w.T("wealth.without", "what", WealthText.Missing(w.Texts, p.Total.Missing)); } }),
            new Piece((ref Html w) => w.Text(PlanText.Whole(w, amounts[p.Group], today.Currency))))
        {
            Extra = [new Meter((double)Math.Abs(amounts[p.Group]), (double)Math.Max(gross, Math.Abs(amounts[p.Group]))) { LabelKey = "wealth.group." + p.Group, Bare = true, Tone = p.Group == "debts" ? "warn" : "" }],
        })), new Muted("wealth.composition_note")) { Flush = false }.Write(ref h);
    }
}

/// <summary>The amounts per currency a total is made of, folded: the facts under the derived number.</summary>
internal sealed class WealthHoldings(WealthToday today) : IComponent
{
    public void Write(ref Html h)
    {
        if (today.Holdings.Count < 2) return;
        new FoldCard("wealth.holdings", new ValuesBox([.. today.Holdings.Select(x => new ValueLine(new Text(x.Currency), new Piece((ref Html w) => w.Text(PlanText.Money(w, PlanText.Num(x.Amount), x.Currency)))))]))
        { SubText = today.Holdings.Count.ToString(CultureInfo.InvariantCulture) }.Write(ref h);
    }
}

/// <summary>"Sachwerte": a table by kind. Every row is the asset's mark and name (a link), its share, the day it was valued on and the value that counts (the value times the share); a value older than 12 months says so.</summary>
internal sealed class AssetsTable(IReadOnlyList<AssetRow> assets) : IComponent
{
    private static readonly Column<AssetRow>[] Columns =
    [
        new("wealth.col.name", static (ref Html h, AssetRow a) => { new Avatar(a.Name) { IconName = WealthText.KindIcon(a.Kind), Size = AvatarSize.Small }.Write(ref h); h.Text(a.Name); }) { Link = static (ref Html h, AssetRow a) => h.SetUrl(Attr.Href, "/wealth/assets/", a.Id) },
        new("wealth.col.share", static (ref Html h, AssetRow a) => { if (a.SharePercent != "100") { h.Text(a.SharePercent); h.Text(" %"); } }) { From = ColumnFrom.M, End = true, PhoneHide = true },
        new("wealth.col.valued", static (ref Html h, AssetRow a) =>
        {
            if (a.Value is not { } v) { h.T("asset.no_value_short"); return; }
            h.T("asset.valued_at", "day", PlanText.Day(v.ValuedOn));
            if (v.Stale) { h.Text(" · "); h.T("asset.stale"); }
        }),
        new("wealth.col.value", static (ref Html h, AssetRow a) => { if (a.Value is { } v) h.Text(PlanText.Whole(h, PlanText.Num(v.Counted), a.Currency)); }) { End = true },
    ];

    public void Write(ref Html h)
    {
        var texts = h.Texts;
        var groups = assets.GroupBy(a => a.Kind).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new TableGroup<AssetRow>(WealthText.Say(texts, "asset.kind." + g.Key), [.. g]) { Count = g.Count() }).ToList();
        new Table<AssetRow>(new TableGroups<AssetRow>(groups), Columns, "wealth.assets_empty") { LabelKey = "wealth.assets" }.Write(ref h);
    }
}

/// <summary>A loan as a card that folds open: the head has the mark, the name, the remaining debt (and where it comes from) and the numbers of the plan are inside, with what can be done with it.</summary>
internal sealed class LoanCard(LoanRow loan, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        var id = loan.Id.ToString("D");
        List<IComponent> body = [];
        List<TrioItem> numbers = [];
        if (loan.Payment is { } payment) numbers.Add(new(new Piece((ref Html w) => w.Text(PlanText.Money(w, PlanText.Num(payment), loan.Currency))), new Piece((ref Html w) => { w.T("loan.payment"); if (loan.Cycle is { } cycle) { w.Text(", "); PlanText.Cycle(ref w, cycle, loan.Interval); } })));
        if (loan.Rate is { } rate) numbers.Add(new(new Piece((ref Html w) => { w.Num((double)PlanText.Num(rate), 2); w.Text(" %"); }), new T("loan.interest")));
        if (loan.Debt is { } debt) numbers.Add(new(new Piece((ref Html w) => w.Text(PlanText.Whole(w, PlanText.Num(debt.Amount), loan.Currency))), new T("loan.remaining")));
        if ((loan.PayoffOn ?? loan.EndsOn) is { } end) numbers.Add(new(new Text(end.ToString("MM.yyyy", CultureInfo.InvariantCulture)), new T("loan.end")));
        if (numbers.Count > 0) body.Add(new NumberTrio([.. numbers.Take(4)]));
        if (loan.InterestLeft is { } left && PlanText.Num(left) > 0) body.Add(new Piece((ref Html w) => { new Muted(new Piece((ref Html mw) => { mw.T("loan.interest_left", "amount", PlanText.Money(mw, PlanText.Num(left), loan.Currency)); })).Write(ref w); }));
        List<IComponent> rows = [new LinkRow("loan.schedule", null, loan.Payment is null ? null : $"/wealth/loans/{id}/schedule", "loan.no_plan_short")];
        if (write)
        {
            rows.Add(new LinkRow("loan.new_figure", null, $"/wealth/loans/{id}/figure"));
            if (loan.Payment is not null && loan.ContractId is null) rows.Add(new LinkRow("loan.make_contract", null, $"/wealth/loans/{id}/contract"));
            rows.Add(new LinkRow("loan.edit", null, $"/wealth/loans/{id}"));
        }
        if (loan.ContractId is { } contract) rows.Add(new LinkRow("loan.open_contract", null, "/contracts/" + contract.ToString("D")));
        if (write && loan.BeganOn is null && loan.AccountId is null && loan.IsActive && loan.Debt is not null) rows.Insert(0, new LinkRow("loan.began_ask", null, $"/wealth/loans/{id}"));
        body.AddRange(rows);
        new FoldCard("wealth.loans", [.. body])
        {
            TitleText = loan.Name,
            Lead = new Lead(Sym.Debt),
            SubKey = null,
            SubText = null,
            Actions = [new Piece((ref Html w) => { w.Open(Tag.Span); w.Class("wealth-debt"u8); if (loan.Debt is { } d) w.Text("−" + PlanText.Whole(w, PlanText.Num(d.Amount), loan.Currency)); else w.T("loan.no_debt"); w.Close(Tag.Span); })],
        }.Write(ref h);
    }
}
