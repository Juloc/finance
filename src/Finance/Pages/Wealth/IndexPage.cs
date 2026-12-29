using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Depot;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// A depot beside the same money in an index fund: two figures over both lines. The fund is chosen on the page and kept at once.
/// </summary>
[Page("/wealth/depots/{id:guid}/index", FinanzenHost.Perm.Read)]
[Budget(Trips = 30)]    // the depot's reads are stopgap wrappers over stores with their own connections (M7)
public sealed class IndexComparePage(ReadIndexCompare read, SaveIndexChoice save, StartPriceRefresh refresh) : Page
{
    public const string Field = "fund";
    private IndexView _view = null!;
    private bool _write;

    public static string Address(Guid depot) => DepotPage.Address(depot) + "/index";

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new IndexQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    /// <summary>Keeps the choice and has its prices asked for at once (a source that is off says so in the job and on the page).</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var here = Address(c.RouteGuid("id") ?? Guid.Empty);
        if (!c.Allows(FinanzenHost.Perm.Write)) return PageResult.Fail(Error.Forbidden());
        var chosen = form.Get(Field);
        var done = await c.Run(save, new IndexChoiceInput(chosen));
        if (!done.Ok) return PageResult.Fail(done.Error!);
        if (chosen != IndexFunds.None) await c.Run(refresh, new None());
        return PageResult.Redirect(here);
    }

    public override void Define(PageBody page)
    {
        page.Title("index.title").Back(DepotPage.Address(_view.AccountId));
        var here = Address(_view.AccountId);
        if (_view.Fund is not { } fund)
        {
            page.Add(new Card(null, new EmptyState(Sym.Chart, "index.question.title", "index.question.text")));
            page.Add(new IndexOffers(here, _write));
            page.Add(new Muted("index.disclaimer"));
            return;
        }
        List<IComponent> foot = [];
        if (_write) foot.Add(new ResultPart("index.choice", new Piece((ref Html h) =>
            new RangeKeys(here, Field, "index.choice", [.. IndexFunds.All.Select(f => (f.Key, f.NameKey)), (IndexFunds.None, "index.fund.none")], fund.Key, []).Write(ref h))));
        if (_view.Comparison?.Result is not { } result)
        {
            page.Add(new Card(null, new Muted(new Piece((ref Html h) => IndexWords.Reason(ref h, _view)))));
            foreach (var part in foot) page.Add(part);
            page.Add(new Muted("index.disclaimer"));
            return;
        }
        var (view, notes) = (_view, new IndexNotes(result, _view.Currency));
        IComponent[] beside = notes.Any ? [notes, .. foot] : [.. foot];
        page.Add(new Piece((ref Html h) => new ResultScreen(IndexHead.Of(h, view, result),
            [new ResultPart("index.course", new IndexCourse(view.Currency, result), new IndexCompared(view.Fund!, result)) { Bare = true }], beside).Write(ref h)));
        page.Add(new Muted("index.disclaimer"));
    }
}

/// <summary>The words and amounts of the comparison.</summary>
internal static class IndexWords
{
    /// <summary>"1.240 € mehr als der Index": the word says the direction.</summary>
    public static string Difference(in Html h, IndexResult r, string currency)
    {
        // of the two figures as they are shown, so they add up to it
        var whole = decimal.Round(r.DepotSide, 0, MidpointRounding.AwayFromZero) - decimal.Round(r.Index, 0, MidpointRounding.AwayFromZero);
        if (whole == 0m) return h.Plain("index.same");
        return h.Plain(whole > 0 ? "index.more" : "index.less").Replace("{amount}", PlanText.Whole(h, Math.Abs(whole), currency), StringComparison.Ordinal);
    }

    public static string? Share(in Html h, decimal? share) =>
        share is { } s ? h.Plain("index.share").Replace("{percent}", PlanText.Number(h.Texts.Language == "de", Math.Abs(s) * 100m, "0.#"), StringComparison.Ordinal) : null;

    /// <summary>The difference in words with what it is of what was paid in.</summary>
    public static string Said(in Html h, IndexResult r, string currency) =>
        Difference(h, r, currency) + (Share(h, r.Share) is { } share ? " · " + share : "");

    /// <summary>Why there are no figures, in words.</summary>
    public static void Reason(ref Html h, IndexView view)
    {
        if (view.SourceOff) { h.T("index.source_off"); return; }
        if (view.PriceError is { } error) { if (!h.TryT("err." + error)) h.T("index.reason.compare.no_price"); return; }
        if (view.Fetching) { h.T("index.fetching"); return; }
        var c = view.Comparison!;
        if (c.Missing is { Count: > 0 } gaps) h.T("index.reason." + c.Reason, "what", DepotReturn.Pieces(h, gaps));
        else if (c.Currency is { } currency) h.T("index.reason." + c.Reason, "what", currency);
        else h.T("index.reason." + c.Reason);
    }
}

/// <summary>The head: the fund, the difference in words, and the two figures.</summary>
internal static class IndexHead
{
    private static Avatar Sign() => new("Index") { IconName = Sym.Chart, Cat = 6 };

    public static ResultHead Of(in Html h, IndexView view, IndexResult r)
    {
        var (currency, name) = (view.Currency, h.Plain(view.Fund!.NameKey));
        return new(Sign(), name, new Piece((ref Html w) => w.Text(IndexWords.Said(w, r, currency))),
            new ResultFigure("index.depot", new Piece((ref Html w) => w.Text(PlanText.Whole(w, r.DepotSide, currency))),
                r.Dividends == 0m ? null : new Piece((ref Html w) => w.T("index.with_dividends", "amount", PlanText.Whole(w, r.Dividends, currency)))),
            new ResultFigure("index.index", new Piece((ref Html w) => w.Text(PlanText.Whole(w, r.Index, currency)))));
    }

}

/// <summary>Both lines over the time in one chart. Over more than a year the axis names the month and the year, the tip the whole day.</summary>
internal sealed class IndexCourse(string currency, IndexResult result) : IComponent
{
    public void Write(ref Html h)
    {
        var language = h.Texts.Language;
        var points = new Base.Ui.ChartPoint[result.Course.Count];
        var years = result.Course.Count > 1 && result.Course[^1].Day.DayNumber - result.Course[0].Day.DayNumber > 365;
        for (var i = 0; i < points.Length; i++)
        {
            var p = result.Course[i];
            double[] values = [(double)p.Depot, (double)p.Index];
            points[i] = years ? new(ContractWords.MonthYear(h, p.Day), values, PlanText.Day(p.Day)) : new("", values) { Day = p.Day };
        }
        new Chart("index-course", [ChartSeries.Keyed("index.depot") with { Cat = 6 }, ChartSeries.Keyed("index.index") with { Cat = 1 }], points)
        { Kind = ChartKind.Lines, Scale = ChartScale.Close, Height = 270, Format = v => PlanText.Whole(language, (decimal)v, currency) }.Write(ref h);
    }
}

/// <summary>The one line under the chart: what is compared, and from when.</summary>
internal sealed class IndexCompared(IndexFund fund, IndexResult r) : IComponent
{
    public void Write(ref Html h)
    {
        var late = r.Course.Count > 0 && r.Course[0].Day != r.From;
        var (name, day, first) = (h.Plain(fund.NameKey), PlanText.Day(r.From), late ? PlanText.Day(r.Course[0].Day) : "");
        new Muted(new Piece((ref Html w) => w.T(late ? "index.from_late" : "index.from", ("fund", name), ("day", day), ("first", first)))).Write(ref h);
    }
}

/// <summary>What the figures rest on, said where there is something to say: what lies before the first day, a sale the index could not pay, the dividends.</summary>
internal sealed class IndexNotes(IndexResult r, string currency) : IComponent
{
    public const int Named = 5;

    public bool Any => r.Earlier.Count > 0 || r.Floored is not null || r.Dividends != 0m;

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("stack"u8); h.Class("s"u8);
        if (r.Earlier.Count > 0)
            new Muted(new Piece((ref Html w) =>
            {
                var named = new List<string>();
                foreach (var f in r.Earlier.Take(Named)) named.Add(w.Plain(f.Amount < 0 ? "index.flow_in" : "index.flow_out") + " " + PlanText.Day(f.Date) + " (" + PlanText.Money(w, Math.Abs(f.Amount), currency) + ")");
                if (r.Earlier.Count > Named) named.Add(w.Plain("index.more_flows").Replace("{n}", (r.Earlier.Count - Named).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
                w.T("index.earlier", "what", string.Join(", ", named));
            })).Write(ref h);
        if (r.Floored is { } day) new Muted(new Piece((ref Html w) => w.T("index.floored", ("day", PlanText.Day(day)), ("amount", PlanText.Money(w, r.Short, currency))))).Write(ref h);
        if (r.Dividends != 0m) new Muted("index.dividends").Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>Before there is a choice: the funds as rows, each with its key.</summary>
internal sealed class IndexOffers(string action, bool write) : IComponent
{
    public void Write(ref Html h) => PartRow.Tray(ref h, IndexFunds.All.Select(f => new PartRow(PartRow.Tile(Sym.Chart, 6), new T(f.NameKey), new Text(f.Product + " · " + f.Isin),
        write ? new PostButton(action, "index.choose") { Fields = [(IndexComparePage.Field, f.Key)], IconName = Ic.Check } : null) { Keys = true }));
}

/// <summary>The row on a depot's page that leads to the comparison, with the difference once an index is chosen.</summary>
internal sealed class IndexRow(IndexView view) : IComponent
{
    public void Write(ref Html h) => PartRow.Tray(ref h, [new PartRow(PartRow.Tile(Sym.Chart, 6), new T("index.row"), view.Fund is not { } fund ? null : new Piece((ref Html w) =>
    {
        w.T(fund.NameKey);
        if (view.Comparison?.Result is { } r) w.Text(" · " + IndexWords.Difference(w, r, view.Currency));
    })) { Href = IndexComparePage.Address(view.AccountId) }]);
}
