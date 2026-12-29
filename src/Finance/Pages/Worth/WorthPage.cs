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
/// "Hat es sich gelohnt?" (PAGES.md): on top this year's answers as one card (how much was worth it, and each answer, which leads to its purchases by <c>?answer=</c>), under it the purchases that wait, each with three keys, and the answered ones
/// folded by month. A row that was just answered stays where it is while the address names it (<c>?keep=</c>), so no other row moves and the answer is changed in place. Without script every press loads the page again.
/// </summary>
// one call (the bookings, the lines, the accounts and the categories in one trip, the rates) with the shell; the report currency reads on connections of its own
[Page(WorthWords.Href, FinanzenHost.Perm.Read)]
[Budget(Calls = 1, Trips = 8, Kb = 250)]
public sealed class WorthPage(ReadWorth read, RateBooking rate, Finance.Banks.BankPictures pictures) : Page
{
    private const string Part = "worth";
    private const int MostKept = 60;

    private WorthView _view = null!;
    private Shown _shown = new(null, null, []);
    private bool _write;

    /// <summary>What the address says: the answer whose purchases are asked for, the month that is open, the rows that stay.</summary>
    private sealed record Shown(string? Answer, string? Month, IReadOnlyList<Guid> Keep)
    {
        public static Shown Of(PageContext c)
        {
            var answer = c.Query("answer");
            var month = DateOnly.TryParseExact(c.Query("month"), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m) ? MonthKey(m) : null;
            var keep = (c.Query("keep") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => Guid.TryParse(x, out var id) ? id : Guid.Empty).Where(x => x != Guid.Empty).Distinct().TakeLast(MostKept);
            return new(WorthRules.Ratings.Contains(answer) ? answer : null, month, [.. keep]);
        }

        public Shown With(Guid id) => Keep.Contains(id) ? this : this with { Keep = [.. Keep, id] };

        public string Address
        {
            get
            {
                List<string> query = [];
                if (Answer is not null) query.Add("answer=" + Answer);
                if (Month is not null) query.Add("month=" + Month);
                if (Keep.Count > 0) query.Add("keep=" + string.Join(',', Keep.Select(x => x.ToString("D"))));
                return query.Count == 0 ? WorthWords.Href : WorthWords.Href + "?" + string.Join('&', query);
            }
        }
    }

    private static string MonthKey(DateOnly day) => day.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public override async ValueTask Load(PageContext c)
    {
        _shown = Shown.Of(c);
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var here = Shown.Of(c).Address;
        if (Guid.TryParse(c.Query("undo"), out var undone) && WorthWords.Was(c.Query("was")) is { Said: true } was)
        {
            var back = await c.Run(rate, new WorthAnswer(undone, was.Rating));
            return back.Ok ? PageResult.Redirect(here, "worth.undone") : back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(here, "worth.gone") : PageResult.Fail(back.Error);
        }
        if (!Guid.TryParse(form.Get("booking"), out var id) || form.Get("rating") is not { } pressed || !WorthRules.Ratings.Contains(pressed)) return PageResult.Redirect(here);
        // a press on the chosen key takes the answer away
        var given = new WorthAnswer(id, pressed == form.Get("chosen") ? null : pressed);
        var done = await c.Run(rate, given);
        if (!done.Ok) return done.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(here, "worth.gone") : PageResult.Fail(done.Error);
        return WorthWords.Saved(here, here + (here.Contains('?') ? "&" : "?") + "undo=" + id.ToString("D"), given, done.Value.Before);
    }

    public override void Define(PageBody page)
    {
        page.Title("worth.title").Back(_shown.Answer is null ? "/analysis" : WorthWords.Href).Layout("stack");
        page.Add(new Piece((ref Html h) => h.Use(FigureTile.Css)));
        List<IComponent> parts = [Result()];
        if (_shown.Answer is { } answer) parts.AddRange(OfAnswer(answer));
        else
        {
            parts.Add(Open());
            if (_view.Answered.Any(x => !_shown.Keep.Contains(x.Id))) parts.Add(new Piece(Folded));
        }
        page.Add(new SwapPart(Part, new El(Tag.Div, [.. parts]).Class("stack")));
    }

    // ---- this year, one card

    private IComponent Result() => new Piece((ref Html h) =>
    {
        var (yes, so, no) = (_view.Yes, _view.So, _view.No);
        if (yes.Count + so.Count + no.Count == 0) { new Card(null, new Muted(new T("worth.no_answer"))).Write(ref h); return; }
        var total = yes.Amount + so.Amount + no.Amount;
        var words = h.Plain("worth.of_spent").Replace("{total}", PlanText.Money(h, total, _view.Currency), StringComparison.Ordinal);
        var share = total > 0 ? decimal.Round(yes.Amount / total * 100, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture) + " %" : "–";
        var rows = new List<IComponent>(3);
        // the same colour for all three: an answer is not praised or blamed
        foreach (var (rating, sum) in new[] { (WorthRules.Yes, yes), (WorthRules.So, so), (WorthRules.No, no) })
            rows.Add(new PartRow(PartRow.Tile(WorthWords.Icon(rating), 9), new T("worth.sum_" + rating), new Text(CountWords(h, sum.Count)), new Text(PlanText.Money(h, sum.Amount, _view.Currency)))
            {
                Href = new Shown(rating, null, []).Address, Bar = (0, total > 0 ? (double)(sum.Amount / total * 100) : 0, 9),
            });
        h.Use("c/ShareBar.css");
        new Card("worth.this_year", new Piece((ref Html w) =>
        {
            // the base's large total with what stands beside it
            w.Open(Tag.Div); w.Class("share-total"u8);
            w.Open(Tag.B); w.Text(share); w.Close(Tag.B);
            w.Open(Tag.Span); w.Text(words); w.Close(Tag.Span);
            w.Close(Tag.Div);
        }), PartRow.Rows(rows)).Write(ref h);
    });

    private static string CountWords(in Html h, int n) => n == 1 ? h.Plain("worth.count_one") : h.Plain("worth.count").Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    // ---- the lists

    private IComponent Open()
    {
        var kept = _view.Answered.Where(x => _shown.Keep.Contains(x.Id));
        var rows = _view.Waiting.Concat(kept).OrderByDescending(x => x.Day).ThenByDescending(x => x.Id).ToList();
        if (rows.Count == 0) return new Card(null, new EmptyState(Ic.Check, "worth.none_title", "worth.none_text"));
        List<IComponent> body = [Rows(rows, x => _shown.With(x.Id))];
        var more = _view.Open - _view.Waiting.Count;
        if (more > 0) body.Add(new Muted(new Say("worth.more", ("n", more.ToString(CultureInfo.InvariantCulture)))));
        return new ResultPart("worth.open_title", [.. body]) { Bare = true, Right = new Text(_view.Open.ToString(CultureInfo.InvariantCulture)) };
    }

    /// <summary>This year's purchases with one answer.</summary>
    private IEnumerable<IComponent> OfAnswer(string answer)
    {
        var rows = _view.Answered.Where(x => x.Day.Year == _view.Year && x.Rating == answer || _shown.Keep.Contains(x.Id)).ToList();
        // one whose answer was just taken away stays too
        rows.AddRange(_view.Waiting.Where(x => _shown.Keep.Contains(x.Id)));
        rows = [.. rows.OrderByDescending(x => x.Day).ThenByDescending(x => x.Id)];
        if (rows.Count == 0) yield return new Card(null, new Muted(new T("worth.none_with")));
        else yield return new ResultPart("worth.sum_" + answer, Rows(rows, x => _shown.With(x.Id))) { Bare = true };
        yield return new LinkButton(WorthWords.Href, "worth.all", ButtonKind.Quiet) { IconName = Ic.Left, Back = true };
    }

    /// <summary>The answered ones, a fold for each month.</summary>
    private void Folded(ref Html h)
    {
        var folds = new List<IComponent>();
        foreach (var month in _view.Answered.Where(x => !_shown.Keep.Contains(x.Id)).GroupBy(x => MonthKey(x.Day)).OrderByDescending(g => g.Key, StringComparer.Ordinal))
        {
            var rows = month.OrderByDescending(x => x.Day).ThenByDescending(x => x.Id).ToList();
            var at = _shown with { Month = month.Key };
            folds.Add(new FoldCard("", Rows(rows, _ => at))
            {
                TitleText = ContractWords.Month(h, rows[0].Day, _view.Today),
                SubText = CountWords(h, rows.Count),
                Id = "m" + month.Key,
                Open = _shown.Month == month.Key,
            });
        }
        new ResultPart("worth.answered", [.. folds]) { Bare = true }.Write(ref h);
    }

    /// <summary>The rows; <paramref name="after"/> says what the address is after an answer of a row.</summary>
    private RowList Rows(IEnumerable<WorthItem> items, Func<WorthItem, Shown> after) =>
        new(items.Select(x => (IComponent)new WorthRow(x, _view.Today, _write ? after(x).Address : null, Part) { Pictures = pictures })) { Variant = ListVariant.Tray, Two = true };
}
