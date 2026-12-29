using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Depot;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// A depot beside the same money in an index fund. Three looks for the owner to choose from, set by <c>?look=a|b|c</c> only: (a) two figures over both lines, (b) two bars with what was paid in as a mark and three tiles,
/// (c) a row a year. The fund is chosen on the page and kept at once.
/// </summary>
[Page("/wealth/depots/{id:guid}/index", FinanzenHost.Perm.Read)]
[Budget(Trips = 30)]    // the depot's reads are stopgap wrappers over stores with their own connections (M7)
public sealed class IndexComparePage(ReadIndexCompare read, SaveIndexChoice save, StartPriceRefresh refresh) : Page
{
    public const string Field = "fund";
    private IndexView _view = null!;
    private string _look = "a";
    private bool _write;

    public static string Address(Guid depot, string look = "a") => DepotPage.Address(depot) + "/index" + (look == "a" ? "" : "?look=" + look);

    private static string Look(PageContext c) => c.Query("look") is "b" or "c" ? c.Query("look")! : "a";

    public override async ValueTask Load(PageContext c)
    {
        (_write, _look) = (c.Allows(FinanzenHost.Perm.Write), Look(c));
        var r = await c.Run(read, new IndexQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    /// <summary>Keeps the choice and has its prices asked for at once (a source that is off says so in the job and on the page).</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var here = Address(c.RouteGuid("id") ?? Guid.Empty, Look(c));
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
        if (_look == "b") page.Layout("stack");
        page.Add(new Piece((ref Html h) => h.Use("p/WealthPage.css")));
        var here = Address(_view.AccountId, _look);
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
        var notes = new IndexNotes(result, _view.Currency);
        var view = _view;
        switch (_look)
        {
            case "b":
                page.Add(new IndexBars(view, result));
                page.Add(new IndexTiles(view, result));
                page.Add(notes);
                foreach (var part in foot) page.Add(part);
                break;
            case "c":
                page.Add(new Piece((ref Html h) => new ResultScreen(IndexHead.OfDifference(h, view, result), [new ResultPart("index.years", new IndexYears(view.Currency, result)) { Bare = true }], [notes, .. foot]).Write(ref h)));
                break;
            default:
                page.Add(new Piece((ref Html h) => new ResultScreen(IndexHead.OfSides(h, view, result), [new ResultPart("index.course", new IndexCourse(view.Currency, result))], [notes, .. foot]).Write(ref h)));
                break;
        }
        page.Add(new Muted("index.disclaimer"));
    }
}

/// <summary>The words and amounts of the comparison.</summary>
internal static class IndexWords
{
    public static string Signed(in Html h, decimal amount, string currency) => (decimal.Round(amount, 0, MidpointRounding.AwayFromZero) > 0 ? "+" : "") + PlanText.Whole(h, amount, currency);

    /// <summary>"1.240 € mehr als der Index": the word says the direction.</summary>
    public static string Difference(in Html h, decimal difference, string currency)
    {
        var whole = decimal.Round(difference, 0, MidpointRounding.AwayFromZero);
        if (whole == 0m) return h.Plain("index.same");
        return h.Plain(whole > 0 ? "index.more" : "index.less").Replace("{amount}", PlanText.Whole(h, Math.Abs(whole), currency), StringComparison.Ordinal);
    }

    public static string? Share(in Html h, decimal? share) =>
        share is { } s ? h.Plain("index.share").Replace("{percent}", PlanText.Number(h.Texts.Language == "de", Math.Abs(s) * 100m, "0.#"), StringComparison.Ordinal) : null;

    /// <summary>The difference in words with what it is of what was paid in.</summary>
    public static string Said(in Html h, IndexResult r, string currency) =>
        Difference(h, r.Difference, currency) + (Share(h, r.Share) is { } share ? " · " + share : "");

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

/// <summary>The head of looks a and c.</summary>
internal static class IndexHead
{
    private static Avatar Sign() => new("Index") { IconName = Sym.Chart, Cat = 6 };

    public static ResultHead OfSides(in Html h, IndexView view, IndexResult r)
    {
        var (currency, name) = (view.Currency, h.Plain(view.Fund!.NameKey));
        return new(Sign(), name, new Piece((ref Html w) => w.Text(IndexWords.Said(w, r, currency))),
            new ResultFigure("index.depot", new Piece((ref Html w) => w.Text(PlanText.Whole(w, r.Depot + r.Dividends, currency))),
                r.Dividends == 0m ? null : new Piece((ref Html w) => w.T("index.with_dividends", "amount", PlanText.Whole(w, r.Dividends, currency)))),
            new ResultFigure("index.index", new Piece((ref Html w) => w.Text(PlanText.Whole(w, r.Index, currency)))));
    }

    public static ResultHead OfDifference(in Html h, IndexView view, IndexResult r)
    {
        var currency = view.Currency;
        return new(Sign(), h.Plain(view.Fund!.NameKey), new Piece((ref Html w) => w.T("index.from", "day", PlanText.Day(r.From))),
            new ResultFigure("index.difference", new Piece((ref Html w) => w.Text(IndexWords.Signed(w, r.Difference, currency))),
                new Piece((ref Html w) => w.Text(IndexWords.Said(w, r, currency)))));
    }
}

/// <summary>Look a: both lines over the time in one chart.</summary>
internal sealed class IndexCourse(string currency, IndexResult result) : IComponent
{
    public void Write(ref Html h)
    {
        var language = h.Texts.Language;
        new Chart("index-course", [ChartSeries.Keyed("index.depot") with { Cat = 6 }, ChartSeries.Keyed("index.index") with { Cat = 1 }],
            [.. result.Course.Select(p => new Base.Ui.ChartPoint("", [(double)p.Depot, (double)p.Index]) { Day = p.Day })])
        { Kind = ChartKind.Lines, Scale = ChartScale.Close, Height = 270, Format = v => PlanText.Whole(language, (decimal)v, currency) }.Write(ref h);
    }
}

/// <summary>Look b: the depot and the index as two bars, what was paid in as a line across.</summary>
internal sealed class IndexBars(IndexView view, IndexResult result) : IComponent
{
    public void Write(ref Html h)
    {
        var (language, currency) = (h.Texts.Language, view.Currency);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8);
        new Chart("index-bars", [ChartSeries.Keyed("index.depot") with { Cat = 6 }, ChartSeries.Keyed("index.index") with { Cat = 1 }],
            [new Base.Ui.ChartPoint(h.Plain("index.today"), [(double)(result.Depot + result.Dividends), (double)result.Index])])
        { Kind = ChartKind.Bars, Height = 300, Targets = [ChartTarget.Keyed("index.paid_in", (double)Math.Max(0m, result.PaidIn))], Format = v => PlanText.Whole(language, (decimal)v, currency) }.Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>Look b: depot, index and the difference as tiles.</summary>
internal sealed class IndexTiles(IndexView view, IndexResult r) : IComponent
{
    public void Write(ref Html h)
    {
        var currency = view.Currency;
        var sign = Math.Sign(decimal.Round(r.Difference, 0, MidpointRounding.AwayFromZero));
        new FigureTiles(
            new FigureTile("coins", 6, h.Plain("index.depot"), PlanText.Whole(h, r.Depot + r.Dividends, currency),
                r.Dividends == 0m ? null : h.Plain("index.with_dividends").Replace("{amount}", PlanText.Whole(h, r.Dividends, currency), StringComparison.Ordinal)),
            new FigureTile(Sym.Chart, 1, h.Plain("index.index"), PlanText.Whole(h, r.Index, currency), h.Plain(view.Fund!.NameKey)),
            new FigureTile(sign < 0 ? Ic.Minus : Ic.Plus, sign < 0 ? 1 : 2, h.Plain("index.difference"), IndexWords.Signed(h, r.Difference, currency),
                string.Join(" · ", new[] { sign == 0 ? null : h.Plain(sign > 0 ? "index.word_more" : "index.word_less"), IndexWords.Share(h, r.Share) }.OfType<string>()))
            { Tone = sign == 0 ? "" : sign > 0 ? "ok" : "danger", Arrow = sign }).Write(ref h);
    }
}

/// <summary>Look c: a row a year, the newest first: what the depot brought beside what the index brought, and the difference as a bar to the left or right of the middle.</summary>
internal sealed class IndexYears(string currency, IndexResult result) : IComponent
{
    public void Write(ref Html h)
    {
        var widest = result.Years.Where(y => y.Depot is not null).Select(y => Math.Abs(y.Depot!.Value - y.Index!.Value)).DefaultIfEmpty(0m).Max();
        PartRow.Tray(ref h, result.Years.OrderByDescending(y => y.Year).Select(y => Row(y, widest)));
    }

    private PartRow Row(CompareYear y, decimal widest)
    {
        var difference = y.Depot - y.Index;
        var money = currency;
        var name = new Text(y.Year.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var sub = new Piece((ref Html w) =>
        {
            if (difference is null) { w.T("index.year_unknown"); return; }
            w.Text(w.Plain("index.depot") + " " + IndexWords.Signed(w, y.Depot!.Value, money) + " · " + w.Plain("index.index") + " " + IndexWords.Signed(w, y.Index!.Value, money));
        });
        IComponent? end = difference is { } d ? new Piece((ref Html w) => w.Text(IndexWords.Signed(w, d, money))) : null;
        var reach = difference is { } x && widest > 0m ? (double)(x / widest) * 50 : 0;
        return new PartRow(PartRow.Tile(Ic.Calendar, 6), name, sub, end)
        {
            EndSub = difference is { } e && decimal.Round(e, 0, MidpointRounding.AwayFromZero) != 0m ? new T(e > 0 ? "index.word_more" : "index.word_less") : null,
            Bar = difference is null || widest == 0m ? null : (Math.Min(50, 50 + reach), Math.Max(50, 50 + reach), reach < 0 ? 1 : 2),
        };
    }
}

/// <summary>What the figures rest on, said where there is something to say: the first day, what lies before it, a sale the index could not pay, the dividends.</summary>
internal sealed class IndexNotes(IndexResult r, string currency) : IComponent
{
    public const int Named = 5;

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("we-index-notes"u8);
        new Muted(new Piece((ref Html w) => w.T("index.from", "day", PlanText.Day(r.From)))).Write(ref h);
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
        if (view.Comparison?.Result is { } r) w.Text(" · " + IndexWords.Difference(w, r.Difference, view.Currency));
    })) { Href = IndexComparePage.Address(view.AccountId) }]);
}
