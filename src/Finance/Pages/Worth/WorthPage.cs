using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Services;
using Finance.Worth;

namespace Finance.Pages;

/// <summary>What the page "Hat es sich gelohnt?" and the page of a booking say and post about an answer.</summary>
internal static class WorthWords
{
    public const string Href = "/worth";

    public static string Icon(string rating) => rating switch { WorthRules.Yes => Ic.Check, WorthRules.So => Ic.Minus, _ => Ic.X };

    public static string Key(string rating) => "worth." + rating;

    /// <summary>The hint after an answer, with "Rückgängig", which posts what was there before to <paramref name="back"/> (an address that ends in a query).</summary>
    public static PageResult Saved(string to, string back, WorthAnswer given, string? before) =>
        PageResult.Redirect(to, given.Rating is null ? "worth.removed" : "worth.saved", [], new HintAction(back + "&was=" + (before ?? "none"), "common.undo", Post: true));

    /// <summary>What "Rückgängig" brings back; null when the address does not say.</summary>
    public static (bool Said, string? Rating) Was(string? text) => text switch { "none" => (true, null), WorthRules.Yes or WorthRules.So or WorthRules.No => (true, text), _ => (false, null) };
}

/// <summary>
/// "Hat es sich gelohnt?" (PAGES.md): a person says of their own purchases whether they were worth it, one press each. Three looks by <c>?look=</c>: <c>a</c> (one purchase at a time, and the year's sums under it), <c>b</c> (all that wait
/// in one tray), <c>c</c> (the sums and what was not worth it first). The next one is there after each answer, and the message takes it back. Without script.
/// </summary>
// one call (the bookings, the lines and the categories in one trip, the rates) with the shell; the report currency reads on connections of its own
[Page(WorthWords.Href, FinanzenHost.Perm.Read)]
[Budget(Calls = 1, Trips = 8, Kb = 150)]
public sealed class WorthPage(ReadWorth read, RateBooking rate) : Page
{
    private WorthView _view = null!;
    private string _look = "a";
    private (DateOnly Day, Guid Id)? _after;
    private bool _write;

    private static string Look(string? text) => text is "b" or "c" ? text : "a";

    private static (DateOnly, Guid)? After(string? text) =>
        text?.Split('_') is [var day, var id] && DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && Guid.TryParse(id, out var g) ? (d, g) : null;

    private static string Cursor((DateOnly Day, Guid Id) at) => at.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "_" + at.Id.ToString("D");

    private static string Address(string look, (DateOnly Day, Guid Id)? after) => WorthWords.Href + "?look=" + look + (after is { } at ? "&after=" + Cursor(at) : "");

    public override async ValueTask Load(PageContext c)
    {
        _look = Look(c.Query("look"));
        _after = After(c.Query("after"));
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var look = Look(c.Query("look"));
        var here = Address(look, After(c.Query("after")));
        if (Guid.TryParse(c.Query("undo"), out var undone) && WorthWords.Was(c.Query("was")) is { Said: true } was)
        {
            var back = await c.Run(rate, new WorthAnswer(undone, was.Rating));
            return back.Ok ? PageResult.Redirect(here, "worth.undone") : back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(here, "worth.gone") : PageResult.Fail(back.Error);
        }
        if (!Guid.TryParse(form.Get("booking"), out var id) || !WorthRules.Ratings.Contains(form.Get("rating"))) return PageResult.Redirect(here);
        var given = new WorthAnswer(id, form.Get("rating"));
        var done = await c.Run(rate, given);
        if (!done.Ok) return done.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(here, "worth.gone") : PageResult.Fail(done.Error);
        return WorthWords.Saved(here, here + "&undo=" + id.ToString("D"), given, done.Value.Before);
    }

    public override void Define(PageBody page)
    {
        page.Title("worth.title").Back("/analysis").Layout("stack");
        page.Add(new Piece((ref Html h) => h.Use(FigureTile.Css)));
        switch (_look)
        {
            case "b": Tray(page); break;
            case "c": Result(page); break;
            default: One(page); break;
        }
    }

    private static Card Nothing() => new(null, new EmptyState(Ic.Check, "worth.none_title", "worth.none_text"));

    /// <summary>(a) One purchase at a time, large, and under it the year's three sums.</summary>
    private void One(PageBody page)
    {
        var waiting = _view.Waiting;
        if (waiting.Count == 0) page.Add(Nothing());
        else
        {
            // past the last one that was skipped it begins again
            var at = 0;
            if (_after is { } a)
                for (var i = 0; i < waiting.Count; i++)
                    if (waiting[i].Day < a.Day || waiting[i].Day == a.Day && waiting[i].Id.CompareTo(a.Id) < 0) { at = i; break; }
            var item = waiting[at];
            var facts = new Piece((ref Html h) =>
            {
                h.Open(Tag.B); h.Text(PlanText.Money(h, item.Amount, item.Currency)); h.Close(Tag.B);
                h.Text(" · " + Days.Long(h, item.Day) + " · " + (item.Category ?? h.Plain("worth.no_category")));
            });
            var keys = _write ? WorthRules.Ratings.Select(r => (IComponent)new Button(WorthWords.Key(r), ButtonKind.Tonal) { IconName = WorthWords.Icon(r), Name = "rating", Value = r }).ToList() : [];
            // the fourth key, so they stand two by two
            if (waiting.Count > 1) keys.Add(new LinkButton(Address("a", (item.Day, item.Id)), "worth.skip", ButtonKind.Quiet) { IconName = Ic.Right });
            var one = new OneAtATime(item.Payee, facts, keys)
            {
                At = new Say(waiting.Count == 1 ? "worth.left_one" : "worth.left", ("n", waiting.Count.ToString(CultureInfo.InvariantCulture))),
                Under = [new LinkButton("/bookings/" + item.Id.ToString("D"), "worth.open", ButtonKind.Quiet) { IconName = Ic.List }],
            };
            page.Add(new Card(null, new Form(Address("a", _after), new HiddenField("booking", item.Id.ToString("D")), one)));
        }
        page.Add(new ResultPart("worth.this_year", Sums()) { Bare = true, Right = new Text(_view.Year.ToString(CultureInfo.InvariantCulture)) });
    }

    /// <summary>(b) Every purchase that waits, each with the three small keys (the sign; the word on a wide window).</summary>
    private void Tray(PageBody page)
    {
        if (_view.Waiting.Count == 0) { page.Add(Nothing()); return; }
        var here = Address("b", null);
        var write = _write;
        var today = _view.Today;
        static IComponent Open(WorthItem item) => new LinkButton("/bookings/" + item.Id.ToString("D"), "worth.open", ButtonKind.Quiet) { IconName = Ic.Right, IconOnly = true };
        page.Add(new Muted(new Say(_view.Waiting.Count == 1 ? "worth.left_one" : "worth.left", ("n", _view.Waiting.Count.ToString(CultureInfo.InvariantCulture)))));
        page.Add(new RowList(_view.Waiting.Select(item => (IComponent)new ListRow(
            new Avatar(item.Payee) { Square = true },
            new Text(item.Payee),
            new Piece((ref Html h) =>
            {
                h.Open(Tag.B); h.Text(PlanText.Money(h, item.Amount, item.Currency)); h.Close(Tag.B);
                h.Text(" · " + ContractWords.Short(h, item.Day, today));
            }),
            // the three keys are one piece, so they never part on a phone
            write ? [Keys(here, item.Id), Open(item)] : [Open(item)]))) { Variant = ListVariant.Tray });
    }

    private static Piece Keys(string here, Guid id) => new((ref Html h) =>
    {
        var keys = new List<SegmentKey>(3);
        foreach (var r in WorthRules.Ratings) keys.Add(new(r, h.Plain(WorthWords.Key(r)), WorthWords.Icon(r)));
        new Form(here, new HiddenField("booking", id.ToString("D")), new SegmentPost("rating", "worth.title", null, keys)) { Layout = "" }.Write(ref h);
    });

    /// <summary>(c) The result first: the year's sums, what was not worth it by payee and category, and the way to what waits.</summary>
    private void Result(PageBody page)
    {
        page.Add(new ResultPart("worth.this_year", Sums()) { Bare = true, Right = new Text(_view.Year.ToString(CultureInfo.InvariantCulture)) });
        if (_view.Payees.Count > 0) page.Add(new ResultPart("worth.by_payee", Bars(_view.Payees, false)) { Bare = true });
        if (_view.Categories.Count > 0) page.Add(new ResultPart("worth.by_category", Bars(_view.Categories, true)) { Bare = true });
        var n = _view.Waiting.Count;
        if (n == 0) { page.Add(Nothing()); return; }
        page.Add(new RowList(new ListRow(new Lead(Ic.Check), new Say(n == 1 ? "worth.waiting_one" : "worth.waiting", ("n", n.ToString(CultureInfo.InvariantCulture))), new T("worth.waiting_sub"))
        { Href = Address("a", null) }) { Variant = ListVariant.Tray });
    }

    // the same colour for all three: an answer is not praised or blamed
    private IComponent Sums() => new Piece((ref Html h) =>
    {
        var german = h.Texts.Language == "de";
        var tiles = new List<FigureTile>(3);
        foreach (var (rating, sum) in new[] { (WorthRules.Yes, _view.Yes), (WorthRules.So, _view.So), (WorthRules.No, _view.No) })
            tiles.Add(new FigureTile(WorthWords.Icon(rating), 9, h.Plain("worth.sum_" + rating), PlanText.Money(german, sum.Amount, _view.Currency), CountWords(h, sum.Count)));
        new FigureTiles([.. tiles]).Write(ref h);
    });

    private static string CountWords(in Html h, int n) => n == 1 ? h.Plain("worth.count_one") : h.Plain("worth.count").Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>A row for each with its sum and a bar against the largest.</summary>
    private IComponent Bars(IReadOnlyList<WorthTop> rows, bool categories) => new Piece((ref Html h) =>
    {
        var largest = rows.Max(r => r.Amount);
        var parts = new List<IComponent>(rows.Count);
        foreach (var r in rows)
        {
            var name = r.Name ?? h.Plain("worth.no_category");
            var icon = categories ? r.Icon is { } own && IconSprite.Has(own) ? own : Sym.Tag : Ic.X;
            var color = categories ? r.Color : 9;
            var amount = r.Amount;
            parts.Add(new PartRow(PartRow.Tile(icon, color), new Piece((ref Html w) => w.Text(name)), new Text(CountWords(h, r.Count)),
                new Piece((ref Html w) => w.Text(PlanText.Money(w, amount, _view.Currency)))) { Bar = (0, largest == 0 ? 0 : (double)(amount / largest) * 100, color) });
        }
        PartRow.Tray(ref h, parts);
    });
}
