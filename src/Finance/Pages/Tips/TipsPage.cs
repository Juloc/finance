using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;
using Finance.Tips;

namespace Finance.Pages;

/// <summary>
/// Spartipps (PAGES.md): where the person's own bookings show money going out needlessly, the largest first, with the evidence and a way to it, and "Passt so" to hide one. Three looks, chosen by the address alone
/// (<c>?look=a|b|c</c>): rows that fold open, one at a time, or tiles by kind. It says facts and gives no advice.
/// </summary>
// the currency (the settings, the accounts and their figures, each on its own connection), one batch for the tips and the loan payments
[Page("/tips", FinanzenHost.Perm.Read)]
[Budget(Calls = 1, Trips = 8)]
public sealed class TipsPage(ReadTips read, EditTips edit, TimeProvider time) : Page
{
    private TipsView _view = null!;
    private string _look = "a";
    private string? _group;
    private int _at = 1;
    private bool _write;

    private static string Look(PageContext c) => c.Query("look") is "b" or "c" ? c.Query("look")! : "a";

    private static string? Group(PageContext c) => TipGroups.All.Contains(c.Query("group")) ? c.Query("group") : null;

    private string Here => "/tips?look=" + _look + (_look == "c" && _group is not null ? "&group=" + _group : "") + (_look == "b" && _at > 1 ? "&at=" + _at.ToString(CultureInfo.InvariantCulture) : "");

    private void Read(PageContext c)
    {
        _look = Look(c);
        _group = Group(c);
        _at = Math.Max(1, c.QueryInt("at") ?? 1);
    }

    public override async ValueTask Load(PageContext c)
    {
        Read(c);
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new TipsAsk());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        Read(c);
        // the undo of the toast posts to an address that says what to do
        var (what, key) = (form.Get("do") is { Length: > 0 } d ? d : c.Query("do"), form.Get("key") is { Length: > 0 } k ? k : c.Query("key"));
        var done = await c.Run(edit, new TipsEdit(what, key));
        if (!done.Ok) return PageResult.From(done.Error!);
        return what == "hide"
            ? PageResult.Redirect(Here, "tips.hidden_done", action: new HintAction(Here + "&do=show&key=" + Uri.EscapeDataString(key!), "common.undo", Post: true))
            : PageResult.Redirect(Here, "tips.shown_done");
    }

    public override void Define(PageBody page)
    {
        page.Title("tips.title").Back("/analysis").Layout("stack");
        var view = _view;
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var words = new TipWords(view.Currency, today);
        if (view.Tips.Count == 0)
        {
            page.Add(new Card(null, new EmptyState(Ic.Search, "tips.empty.title", "tips.empty.text"),
                new Muted(new Piece((ref Html h) => h.T("tips.looked_at", ("contracts", view.Contracts.ToString(CultureInfo.InvariantCulture)), ("bookings", view.Bookings.ToString(CultureInfo.InvariantCulture)))))));
        }
        else if (_look == "b") One(page, words);
        else if (_look == "c") Tiles(page, words);
        else
        {
            page.Add(new Card(null, new Piece((ref Html h) => new FigureHead(Ic.Search, 4, h.Plain("tips.head"), view.Tips.Count.ToString(CultureInfo.InvariantCulture), h.Plain("tips.head_sub")).Write(ref h))));
            page.Add(PartRow.Rows(view.Tips.Select(t => Row(t, words))));
        }
        if (view.LeftOut.Count > 0) page.Add(new Muted(new Piece((ref Html h) => h.T("tips.left_out", "currencies", string.Join(", ", view.LeftOut)))));
        if (view.Hidden.Count > 0)
            page.Add(new FoldCard("tips.hidden_title", PartRow.Rows(view.Hidden.Select(t => new PartRow(TipWords.Sign(t), words.Title(t), words.Line(t), _write ? Show(t) : words.Amount(t)) { Keys = _write })))
            { SubText = view.Hidden.Count.ToString(CultureInfo.InvariantCulture) });
    }

    private PostButton Show(Tip t) => new(Here, "tips.show") { IconName = Ic.Repeat, Fields = [("do", "show"), ("key", t.Key)] };

    private PostButton Fine(Tip t) => new(Here, "tips.fine") { IconName = Ic.Check, Fields = [("do", "hide"), ("key", t.Key)] };

    /// <summary>One tip as a row that folds open: the evidence, the ways and "Passt so".</summary>
    private PartRow Row(Tip t, TipWords words) => new(TipWords.Sign(t), words.Title(t), words.Line(t), words.Amount(t))
    {
        EndSub = new T(TipWords.AmountKey(t.Kind)),
        Body = new El(Tag.Div, Evidence(t, words), Keys(t, words, [])).Class("stack"),
    };

    private IComponent Evidence(Tip t, TipWords words)
    {
        var rows = new ResultRows(t.Lines.Select((l, i) => new ResultRow(null, words.LineName(t, l, i), words.LineSub(t, l), words.Money(l.Amount), TipWords.LineHref(t, l))));
        return t.Kind == TipKind.Small ? new El(Tag.Div, rows, new Muted(new Piece((ref Html h) => h.T("tips.half", "amount", words.Amount(h, t.Half))))).Class("stack") : rows;
    }

    private El Keys(Tip t, TipWords words, IComponent[] more)
    {
        var keys = new List<IComponent>(TipWords.Ways(t, words.Today));
        if (_write) keys.Add(Fine(t));
        keys.AddRange(more);
        return new El(Tag.Div, [.. keys]).Class("cluster");
    }

    /// <summary>Look b: one tip as a large card, the evidence as bars on one scale, and how many are left.</summary>
    private void One(PageBody page, TipWords words)
    {
        var count = _view.Tips.Count;
        var at = Math.Min(_at, count);
        var tip = _view.Tips[at - 1];
        var max = tip.Lines.Select(l => l.Amount).DefaultIfEmpty(0).Max();
        var bars = tip.Lines.Select((l, i) => new PartRow(null, words.LineName(tip, l, i), words.LineSub(tip, l), words.Money(l.Amount))
        {
            Href = TipWords.LineHref(tip, l), Bar = (0, max > 0 ? (double)(l.Amount / max) * 100 : 0, TipWords.Cat(tip.Kind)),
        });
        var parts = new List<IComponent>
        {
            new Piece((ref Html h) => new FigureHead(TipWords.Icon(tip.Kind), TipWords.Cat(tip.Kind), words.Title(h, tip), words.Amount(h, tip.PerYear), h.Plain(TipWords.AmountKey(tip.Kind))).Write(ref h)),
            PartRow.Rows(bars),
        };
        if (tip.Kind == TipKind.Small) parts.Add(new Muted(new Piece((ref Html h) => h.T("tips.half", "amount", words.Amount(h, tip.Half)))));
        parts.Add(Keys(tip, words, at < count ? [new LinkButton("/tips?look=b&at=" + (at + 1).ToString(CultureInfo.InvariantCulture), "tips.next", ButtonKind.Primary) { IconName = Ic.Right }] : at > 1 ? [new LinkButton("/tips?look=b", "tips.again", ButtonKind.Quiet) { IconName = Ic.Repeat }] : []));
        parts.Add(new Muted(new Piece((ref Html h) => { if (at < count) h.Plural("tips.left", count - at); else h.T("tips.last"); })));
        page.Add(new Card(null, new El(Tag.Div, [.. parts]).Class("stack")));
    }

    /// <summary>Look c: a tile for each kind with its sum; a tile opens its rows under them. The sums of the kinds are not added up.</summary>
    private void Tiles(PageBody page, TipWords words)
    {
        var groups = TipGroups.All.Select(g => (Key: g, Items: _view.Tips.Where(t => TipGroups.Of(t.Kind) == g).ToList())).Where(g => g.Items.Count > 0).ToList();
        page.Add(new Piece((ref Html h) =>
        {
            var tiles = new List<FigureTile>();
            foreach (var (key, items) in groups)
            {
                // a contract that costs more is a difference, contracts of one kind are what they cost: never one sum of both
                var dearer = items.Where(t => t.Kind == TipKind.Dearer).ToList();
                var similar = items.Where(t => t.Kind == TipKind.Similar).Sum(t => t.PerYear);
                var value = words.Amount(h, key == TipGroups.Contracts && dearer.Count > 0 ? dearer.Sum(t => t.PerYear) : items.Sum(t => t.PerYear));
                var sub = key switch
                {
                    TipGroups.Contracts when dearer.Count > 0 && similar > 0 => h.Plain("tips.tile.both").Replace("{amount}", words.Amount(h, similar), StringComparison.Ordinal),
                    TipGroups.Contracts when dearer.Count > 0 => h.Plain("tips.amount.dearer"),
                    TipGroups.Contracts => h.Plain("tips.amount.similar"),
                    TipGroups.Fees => h.Plain("tips.amount.fees"),
                    _ => h.Plain("tips.amount.small"),
                };
                tiles.Add(new FigureTile(TipGroups.Icon(key), TipGroups.Cat(key), h.Plain("tips.group." + key), value, sub, "/tips?look=c&group=" + key));
            }
            new FigureTiles([.. tiles]).Write(ref h);
        }));
        if (groups.FirstOrDefault(g => g.Key == _group).Items is { } open)
            page.Add(new ResultPart("tips.group." + _group, PartRow.Rows(open.Select(t => Row(t, words)))) { Bare = true });
    }
}

/// <summary>The three groups of look c.</summary>
internal static class TipGroups
{
    public const string Contracts = "contracts", Fees = "fees", Small = "small";
    public static readonly string[] All = [Contracts, Fees, Small];

    public static string Of(TipKind kind) => kind switch { TipKind.Fees => Fees, TipKind.Small => Small, _ => Contracts };

    public static string Icon(string group) => TipWords.Icon(group switch { Fees => TipKind.Fees, Small => TipKind.Small, _ => TipKind.Dearer });

    public static int Cat(string group) => TipWords.Cat(group switch { Fees => TipKind.Fees, Small => TipKind.Small, _ => TipKind.Dearer });
}

/// <summary>The words, signs and ways of a tip.</summary>
internal sealed class TipWords(string currency, DateOnly today)
{
    public DateOnly Today => today;

    public static string Icon(TipKind kind) => kind switch { TipKind.Dearer => "up", TipKind.Similar => "refresh", TipKind.Fees => "receipt", _ => "coins" };

    public static int Cat(TipKind kind) => kind switch { TipKind.Dearer => 5, TipKind.Similar => 9, TipKind.Fees => 0, _ => 2 };

    public static Lead Sign(Tip t) => PartRow.Tile(Icon(t.Kind), Cat(t.Kind));

    public static string AmountKey(TipKind kind) => "tips.amount." + kind.ToString().ToLowerInvariant();

    public string Amount(in Html h, decimal amount) => ContractWords.Money(h, amount, currency);

    public IComponent Money(decimal amount) => new Piece((ref Html h) => h.Text(Amount(h, amount)));

    public IComponent Amount(Tip t) => Money(t.PerYear);

    public string Title(in Html h, Tip t) => t.Kind switch
    {
        TipKind.Dearer => h.Plain("tips.title.dearer").Replace("{name}", t.Name, StringComparison.Ordinal),
        TipKind.Similar => h.Plain("tips.title.similar").Replace("{n}", t.Lines.Count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{category}", t.Name, StringComparison.Ordinal),
        TipKind.Fees => h.Plain("tips.title.fees"),
        _ => h.Plain("tips.title.small").Replace("{name}", t.Name, StringComparison.Ordinal),
    };

    public IComponent Title(Tip t) => new Piece((ref Html h) => h.Text(Title(h, t)));

    /// <summary>The one line of evidence.</summary>
    public IComponent Line(Tip t) => new Piece((ref Html h) =>
    {
        switch (t.Kind)
        {
            case TipKind.Dearer:
                h.T("tips.line.dearer", ("now", Amount(h, t.Lines[^1].Amount)), ("rhythm", ContractWords.Rhythm(h, t.Cycle, t.Interval)), ("month", ContractWords.MonthYear(h, t.Lines[0].Day!.Value)), ("before", Amount(h, t.Lines[0].Amount)));
                break;
            case TipKind.Similar: h.Text(string.Join(", ", t.Lines.Select(l => l.Name))); break;
            case TipKind.Fees: h.T("tips.line.fees", "names", string.Join(", ", t.Lines.Select(l => l.Name))); break;
            default: h.T("tips.line.small", ("n", t.PerMonth.ToString(CultureInfo.InvariantCulture)), ("median", Amount(h, t.Median))); break;
        }
    });

    public IComponent LineName(Tip t, TipLine l, int index) => new Piece((ref Html h) =>
    {
        if (t.Kind == TipKind.Dearer) h.T(index == 0 ? "tips.before" : "tips.now");
        else if (t.Kind == TipKind.Small) h.Text(BudgetPieces.Month(h, l.Day!.Value) + " " + l.Day.Value.Year.ToString(CultureInfo.InvariantCulture));
        else if (l.Name.Length > 0) h.Text(l.Name);
        else h.T("tips.no_payee");
    });

    public IComponent? LineSub(Tip t, TipLine l) => t.Kind switch
    {
        TipKind.Dearer => new Text(PlanText.Day(l.Day!.Value)),
        TipKind.Similar => new T("tips.amount.one_contract"),
        _ => new Piece((ref Html h) => h.Plural("tips.payments", l.Count)),
    };

    public static string? LineHref(Tip t, TipLine l) => l.Contract is { } c ? "/contracts/" + c.ToString("D") : l.Booking is { } b ? "/bookings/" + b.ToString("D") + "/overview" : null;

    /// <summary>The ways from a tip to what it is made of. The pages show the same sums as the tip.</summary>
    public static IEnumerable<IComponent> Ways(Tip t, DateOnly today)
    {
        static LinkButton Way(string href, string key, string icon) => new(href, key, ButtonKind.Quiet) { IconName = icon };
        static string Overview(DateOnly from, DateOnly to, Guid[]? categories, Guid? merchant) =>
            BookingsAddress.Href("/overview", new BookingsQuery(null, null, "out", from, to, categories, merchant, null, null, false, false, true, true, false, null, false));
        switch (t.Kind)
        {
            case TipKind.Dearer:
                yield return Way("/contracts/" + t.Contracts[0].ToString("D"), "tips.open_contract", Ic.Right);
                yield return Way("/overview?contractId=" + t.Contracts[0].ToString("D"), "tips.open_bookings", Ic.List);
                break;
            case TipKind.Similar:
                yield return Way(ContractsAddress.Href(new ContractsQuery("running", null, null, t.Categories[0].ToString("D"), null, Finance.Contracts.ContractGroups.Year)), "tips.open_contracts", Ic.List);
                break;
            case TipKind.Fees:
                yield return Way(Overview(TipRules.FeesFrom(today), today, t.Categories, null), "tips.open_bookings", Ic.List);
                break;
            default:
                var (from, to) = TipRules.SmallWindow(today);
                yield return Way(t.Merchant is { } m ? Overview(from, to, null, m) : "/bookings/" + t.LastBooking!.Value.ToString("D") + "/overview", "tips.open_bookings", Ic.List);
                break;
        }
    }
}
