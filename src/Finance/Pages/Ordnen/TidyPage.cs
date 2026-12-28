using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Finance.Categories;
using Finance.Jobs;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Aufräumen" (PAGES.md): who was paid, with the bookings that have no category, or one the app gave them by itself. One press on a category orders all chosen bookings of a payee and teaches the rule for later ones; the message says so and
/// takes it back, and every step stands in the history (<see cref="HistoryPage"/>). Three looks (<see cref="Looks.Tidy"/>): A the list beside the open payee, B a tile for each, C one after the other.
/// </summary>
[Page("/tidy", FinanzenHost.Perm.Read, MaxBody = 128 * 1024, Window = PageWindow.Never)]
public sealed class TidyPage(ReadTidyPage read, OrderPayee order, TakeTidyOffers take, UndoTidyStep undo, StartTidyAi ask, ReadJob readJob, ReadLooks looks) : Page
{
    private TidyPageView _view = null!;
    private bool _write, _asked, _admin;
    private char _look = Looks.First;
    private string? _at;
    private (Guid Id, JobView? View)? _job;
    private (string, string)[]? _choosing;

    public static string Href(TidyWhat what, string? payee = null, Guid? undo = null)
    {
        string?[] parts = [what switch { TidyWhat.Guessed => "what=guessed", TidyWhat.Offers => "what=offers", _ => null }, payee is null ? null : "p=" + Uri.EscapeDataString(payee), undo is { } step ? "undo=" + step.ToString("D") : null];
        return parts.All(x => x is null) ? "/tidy" : "/tidy?" + string.Join('&', parts.Where(x => x is not null));
    }

    private static TidyWhat What(string? text) => text switch { "guessed" => TidyWhat.Guessed, "offers" => TidyWhat.Offers, _ => TidyWhat.Open };

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var what = What(c.Query("what"));
        var payee = c.Query("p");
        var r = await c.Run(read, new TidyQuery(what, PayeeKey.Parse(payee) is null ? null : payee));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _at = c.Query("at");
        if (_admin && await c.Run(looks, new None()) is { Ok: true } l) _look = l.Value[what == TidyWhat.Offers ? Looks.TidyList : Looks.Tidy];
        if (what == TidyWhat.Offers && c.QueryGuid("job") is { } job) _job = (job, await c.Run(readJob, new ById(job)) is { Ok: true } found ? found.Value : null);
        // a payee that is done already: the list, not the page of another one
        _asked = payee is not null && _view.Open?.Group.Key == payee;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var what = What(c.Query("what"));
        if (Guid.TryParse(c.Query("undo"), out var step))
        {
            var home = HistoryPage.Back(c, Href(what));
            var back = await c.Run(undo, new TidyUndo(step));
            return back.Ok ? PageResult.Redirect(home, "tidyup.undone") : back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(home, "tidyup.undone_gone") : PageResult.Fail(back.Error);
        }
        switch (form.Get("do"))
        {
            case "ask":
            {
                var started = await c.Run(ask, new None());
                if (started.Ok) return PageResult.Redirect("/tidy?what=offers&job=" + started.Value.ToString("D"));
                // off for the person, or no AI is connected: the page of the AI says which and holds the switch
                return started.Error!.Code == AiCodes.Off ? PageResult.Redirect(AiCard.Address + "?next=" + Uri.EscapeDataString(Href(TidyWhat.Offers)), "tidyup.ai_off") : PageResult.Fail(started.Error);
            }
            case "take": return await Take(c, form);
            case "choose": return await Choose(c, form, what);
        }
        var payee = form.Get("payee");
        var here = Href(what, payee.Length > 0 ? payee : null);
        var transfer = form.Get("do") == "transfer";
        Guid? category = Guid.TryParse(form.Get("category"), out var key) ? key : null;
        if (category is null && !transfer) return PageResult.Redirect(here, "tidyup.no_category");
        Guid[]? ids = form.Get("all") == "1" ? null : [.. form.GetAll("ids").Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty)];
        if (ids is { Length: 0 }) return PageResult.Redirect(here, "bulk.none");
        var done = await c.Run(order, new TidyOrder(payee, ids, category, form.Get("always").Length > 0, what) { Transfer = transfer });
        if (!done.Ok) return done.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Href(what), "tidyup.gone") : PageResult.Fail(done.Error);
        var next = form.Get("next");
        return PageResult.Redirect(Href(what, PayeeKey.Parse(next) is null ? null : next), Said("tidyup.done", done.Value.Count), [("n", done.Value.Count)], new HintAction(Href(what, undo: done.Value.Step), "common.undo", Post: true));
    }

    /// <summary>A text that names a number has its own words for one.</summary>
    internal static string Said(string key, int n) => n == 1 ? key + "_one" : key;

    private async ValueTask<PageResult> Take(PageContext c, FormData form)
    {
        var here = TidyShell.After(Href(TidyWhat.Offers), form.Get("next"));
        // each box holds the payee and the category that stood beside it, so that what the person saw is what happens
        var items = form.GetAll("take").Select(x => x.Split('|', 2)).Where(x => x.Length == 2 && Guid.TryParse(x[0], out _)).Select(x => (x[1], Guid.Parse(x[0]))).ToList();
        if (items.Count == 0) return PageResult.Redirect(here, "tidyup.none_ticked");
        var taken = await c.Run(take, new TidyTake(items));
        if (!taken.Ok) return taken.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(here, "tidyup.gone") : PageResult.Fail(taken.Error);
        return PageResult.Redirect(here, Said("tidyup.done", taken.Value.Bookings), [("n", taken.Value.Bookings)], new HintAction(Href(TidyWhat.Offers, undo: taken.Value.Batch), "common.undo", Post: true));
    }

    /// <summary>"Weitere Kategorien": the window with all of them, which sends what was chosen with it.</summary>
    private async ValueTask<PageResult> Choose(PageContext c, FormData form, TidyWhat what)
    {
        var payee = form.Get("payee");
        if (form.Get("all") != "1" && !form.GetAll("ids").Any()) return PageResult.Redirect(Href(what, payee), "bulk.none");
        var r = await c.Run(read, new TidyQuery(what, PayeeKey.Parse(payee) is null ? null : payee));
        if (!r.Ok) return PageResult.Fail(r.Error!);
        if (r.Value.Open?.Group.Key != payee) return PageResult.Redirect(Href(what), "tidyup.gone");
        _view = r.Value;
        _choosing = [.. new[] { "payee", "next", "all", "always" }.Select(n => (n, form.Get(n))).Where(f => f.Item2.Length > 0), .. form.GetAll("ids").Select(id => ("ids", id))];
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("tidyup.title").Layout("stack");
        var words = new TidyWords(_view);
        if (_choosing is { } fields)
        {
            var back = Href(_view.What, _view.Open!.Group.Key);
            page.AddDialog(new DialogCard("tidyup.other", back, [new CategoryPicker(Href(_view.What), "category", Picker.Items(_view.Categories)) { Fields = fields, AllowNone = false, NewHref = "/categories/new" }], [], []));
            return;
        }
        var offers = _view.What == TidyWhat.Offers;
        var here = Href(_view.What);
        // one payee opened from its tile, or from the list on a phone, has the way back to them
        if (_asked && _look != 'c') page.Back(here);
        page.Add(new El(Tag.Div, TidyShell.Head(here, _view.BookingsInAll, Said(_view.What switch { TidyWhat.Guessed => "tidyup.head_guessed", TidyWhat.Offers => "tidyup.head_offers", _ => "tidyup.head_open" }, (int)Math.Min(int.MaxValue, _view.BookingsInAll)), _view.GroupsInAll,
            _admin ? new LookSwitch(offers ? Looks.TidyList : Looks.Tidy, _look, here) : null)).Class(_asked && _look != 'c' ? "tu-top tu-asked" : "tu-top"));
        if (_write) page.Add(TidyShell.Asking(Href(TidyWhat.Offers)));
        if (offers) { Offers(page, words); return; }

        if (_view.Open is not { } open)
        {
            page.Add(words.Nothing());
            if (_write) page.Add(TidyShell.Bar(null, null, null));
            return;
        }
        var at = _view.Groups.TakeWhile(g => g.Key != open.Group.Key).Count();
        var next = _view.Groups.Count > 1 ? _view.Groups[(at + 1) % _view.Groups.Count] : null;
        // from a tile the page goes back to the tiles
        var goesOn = _look == 'b' ? null : next;
        page.Add((_look, _asked) switch
        {
            ('b', false) => new TidyCards(words, _write),
            ('b' or 'c', _) => new TidyFocus(words, open, goesOn, _write, _look == 'c' ? at + 1 : null),
            _ => new SplitView(new SplitPane(new TidyPayees(words, open.Group.Key)), new SplitPane(new TidyAsk(words, open, goesOn, _write))) { Alone = _asked ? SplitAlone.Entry : SplitAlone.List },
        });
        if (_write) page.Add(TidyShell.Bar(null, "tidyup.ai", _look != 'c' || next is null ? null : Href(_view.What, next.Key)));
    }

    /// <summary>"Vorschläge": every payee something is proposed for, by the person's own bookings or by the AI. Taken one by one, some or all at once.</summary>
    private void Offers(PageBody page, TidyWords words)
    {
        const string form = "tidy-offers", all = "tidy-offers-all";
        var here = Href(TidyWhat.Offers);
        if (_job is { View: not { State: "done" } } running) page.Add(JobAddress.Region(running.Id, running.View, here, here));
        else if (_job is { View.Result: TidyOffered { Count: 0 } }) page.Add(Notice.Info("tidyup.ai_none"));
        if (_view.Groups.Count == 0)
        {
            if (_job is not { View.State: "running" }) page.Add(words.Nothing());
            if (_write) page.Add(TidyShell.Bar(null, "tidyup.ai", null));
            return;
        }
        var items = _view.Groups.Select(g => words.Item(g, here)).ToList();
        page.Add(new TidyList(_look, form, "tidyup.payees", "tidyup.offered", items, _at, _write));
        if (_view.GroupsInAll > _view.Groups.Count) page.Add(new Muted(new Say("tidyup.shown", ("n", TidyShell.Number(_view.Groups.Count)), ("of", TidyShell.Number(_view.GroupsInAll)))));
        if (!_write) return;
        page.Add(new Form(here, new HiddenField("do", "take")) { Layout = "", Id = form });
        page.Add(new Form(here, [new HiddenField("do", "take"), .. items.Select(i => new HiddenField("take", i.Box!))]) { Layout = "", Id = all });
        page.Add(TidyShell.Bar(new Button("tidyup.take_all", ButtonKind.Primary) { IconName = Ic.Check, FormId = all }, "tidyup.ai", TidyList.Skip(_look, here, items, _at),
            (form, [new Button("tidyup.take", ButtonKind.Primary) { IconName = Ic.Check, FormId = form }])));
    }
}

/// <summary>What the page says and draws of a payee: the mark and the keys of a category, what is proposed.</summary>
internal sealed class TidyWords(TidyPageView view)
{
    /// <summary>The categories a payee gets as keys at once; all others are in the window behind "Weitere Kategorien".</summary>
    public const int Keys = 8;

    private readonly Dictionary<Guid, ChoiceCategory> _byId = view.Categories.ToDictionary(x => x.Id);

    public TidyPageView View => view;

    public ChoiceCategory? Of(Guid? id) => id is { } g && _byId.TryGetValue(g, out var c) ? c : null;

    private Avatar Mark(ChoiceCategory? c)
    {
        var icon = c?.Icon ?? Of(c?.ParentId)?.Icon ?? Sym.Tag;
        return new Avatar(c?.Name ?? "?") { IconName = IconSprite.Has(icon) ? icon : Sym.Tag, Cat = c?.Color ?? Of(c?.ParentId)?.Color ?? 0, Square = true };
    }

    /// <summary>The mark of what is proposed: the category's, or the arrows of a transfer.</summary>
    public Avatar Mark(TidyGroup g) => g.Moves ? new Avatar("") { IconName = Sym.Arrows, Square = true } : Mark(Of(g.Suggested));

    /// <summary>The name of what is proposed; null for nothing.</summary>
    public string? Named(in Html h, TidyGroup g) => g.Moves ? h.Plain("booking.transfer") : Of(g.Suggested)?.Name;

    public static string Sum(in Html h, TidyGroup g) => g.Sum is { } sum ? PlanText.Money(h, sum, g.Currency) : "";

    public static string Facts(in Html h, TidyGroup g) => TidyShell.Line(TidyShell.Count(h, g.Count), Sum(h, g));

    /// <summary>A category as a key that orders at once, or the one that says "these are transfers".</summary>
    private void Key(ref Html h, string name, string value, Avatar mark, string? text, bool likely)
    {
        h.Open(Tag.Button); h.Class("tu-key"u8); if (likely) h.Class("likely"u8);
        h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value);
        mark.Write(ref h);
        h.Open(Tag.Span); h.Open(Tag.B); if (text is null) h.T("tidyup.is_transfer"); else h.Text(text); h.Close(Tag.B); if (likely) { h.Open(Tag.Small); h.T("tidyup.likely"); h.Close(Tag.Small); } h.Close(Tag.Span);
        h.Close(Tag.Button);
    }

    /// <summary>The keys of a payee: what is proposed first, then what the person uses most.</summary>
    public void Offer(ref Html h, TidyGroup g, int most, bool transfer)
    {
        if (g.Moves) { Key(ref h, "do", "transfer", Mark(g), null, true); most--; }
        foreach (var c in new[] { g.Suggested }.Concat(view.Often.Where(x => x.In == g.In).Select(x => (Guid?)x.Id)).Distinct().Select(Of).OfType<ChoiceCategory>().Where(c => !c.Archived).Take(most))
            Key(ref h, "category", c.Id.ToString("D"), Mark(c), c.Name, c.Id == g.Suggested);
        if (transfer && !g.Moves) Key(ref h, "do", "transfer", new Avatar("") { IconName = Sym.Arrows, Square = true }, null, false);
    }

    /// <summary>"Weitere Kategorien": opens the window with all of them over the page, with what the form holds.</summary>
    public static void More(ref Html h, string label)
    {
        h.Use("c/DialogHost.js"); h.Use("c/CategoryPicker.js");
        h.Open(Tag.Button); h.Class("btn"u8); h.Class("tonal"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, "do"); h.Set(Attr.Value, "choose"); h.Flag(Attr.Data("dialog"));
        Icon.WriteSmall(ref h, Sym.Tag); h.Open(Tag.Span); h.T(label); h.Close(Tag.Span);
        h.Close(Tag.Button);
    }

    /// <summary>A payee with what is proposed for it, as a row, a tile or alone.</summary>
    public TidyItem Item(TidyGroup g, string here)
    {
        var value = g.Suggested!.Value.ToString("D") + "|" + g.Key;
        var to = new Piece((ref Html h) =>
        {
            h.Open(Tag.Span); h.Class("tu-to"u8);
            Mark(g).Write(ref h);
            h.Open(Tag.Span); h.Open(Tag.B); h.Text(Named(h, g) ?? "?"); h.Close(Tag.B); h.Open(Tag.Small); h.T(g.ByAi ? "tidyup.by_ai" : "tidyup.by_you"); h.Close(Tag.Small); h.Close(Tag.Span);
            h.Close(Tag.Span);
        });
        return new TidyItem(g.Key, new Avatar(g.Name) { Square = true }, g.Name, new Piece((ref Html h) => h.Text(Facts(h, g))), to, to, next =>
        [
            TidyShell.Key(here, "tidyup.take", Ic.Check, ButtonKind.Tonal, next, ("do", "take"), ("take", value)),
            new LinkButton(TidyPage.Href(TidyWhat.Open, g.Key), "tidyup.change", ButtonKind.Quiet) { IconName = Ic.Edit },
        ]) { Box = value, Plain = true };
    }

    public IComponent Nothing() => new Card(null, view.What == TidyWhat.Offers
        ? new EmptyState(Ic.Spark, "tidyup.none.offers_title", "tidyup.none.offers", TidyPage.Href(TidyWhat.Open), "tidyup.open")
        : new EmptyState(Ic.Check, "tidyup.none.title", view.What == TidyWhat.Guessed ? "tidyup.none.guessed" : "tidyup.none.open",
            view.Others > 0 ? TidyPage.Href(view.What == TidyWhat.Guessed ? TidyWhat.Open : TidyWhat.Guessed) : null, view.What == TidyWhat.Guessed ? "tidyup.open" : "tidyup.guessed"));

    /// <summary>How many payees there are when not all are shown.</summary>
    public void Rest(ref Html h)
    {
        if (view.GroupsInAll > view.Groups.Count) new Muted(new Say("tidyup.shown", ("n", TidyShell.Number(view.Groups.Count)), ("of", TidyShell.Number(view.GroupsInAll)))).Write(ref h);
    }
}

/// <summary>The left side of look A: the payees, those with the most bookings first.</summary>
internal sealed class TidyPayees(TidyWords words, string current) : IComponent
{
    public void Write(ref Html h)
    {
        var view = words.View;
        var rows = new List<SplitRow>(view.Groups.Count);
        foreach (var g in view.Groups)
            rows.Add(new SplitRow(TidyShell.Anchor(g.Key), TidyPage.Href(view.What, g.Key), g.Name, TidyWords.Sum(h, g))
            {
                Lead = words.Mark(g), Line = TidyShell.Line(TidyShell.Count(h, g.Count), g.Last is { } last ? AnalysisWords.Day(h, last) : ""),
                Third = words.Named(h, g) is { } likely ? h.Plain("tidyup.likely_is").Replace("{name}", likely, StringComparison.Ordinal) : null, Current = g.Key == current,
            });
        new SplitList(TidyPage.Href(view.What), "tidyup.payees", rows).Write(ref h);
        words.Rest(ref h);
    }
}

/// <summary>One payee: the categories as keys (one press orders everything that is chosen below), the window with all others, the rule for later bookings, and the bookings, all chosen at first.</summary>
internal sealed class TidyAsk(TidyWords words, TidyOpen open, TidyGroup? next, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("tu-ask"u8);
        h.Open(Tag.Section); h.Class("tu-part"u8); Who(ref h); h.Close(Tag.Section);
        if (write) Keys(ref h);
        Bookings(ref h);
        h.Close(Tag.Div);
    }

    public void Who(ref Html h)
    {
        h.Open(Tag.Div); h.Class("tu-who"u8);
        words.Mark(open.Group).Write(ref h);
        h.Open(Tag.Span); h.Class("tu-what"u8); h.Open(Tag.H2); h.Text(open.Group.Name); h.Close(Tag.H2); h.Open(Tag.Small); h.Text(TidyWords.Facts(h, open.Group)); h.Close(Tag.Small); h.Close(Tag.Span);
        h.Close(Tag.Div);
    }

    public void Keys(ref Html h)
    {
        var g = open.Group;
        new Form(TidyPage.Href(words.View.What), new HiddenField("payee", g.Key), new HiddenField("next", next?.Key ?? ""), new Piece((ref Html w) =>
        {
            w.Open(Tag.Section); w.Class("tu-part"u8);
            w.Open(Tag.H2); w.T(words.View.What == TidyWhat.Guessed ? "tidyup.ask_guessed" : "tidyup.ask"); w.Close(Tag.H2);
            w.Open(Tag.Div); w.Class("tu-keys"u8); words.Offer(ref w, g, TidyWords.Keys, true); w.Close(Tag.Div);
            w.Open(Tag.Div); w.Class("tu-other"u8); TidyWords.More(ref w, "tidyup.other"); w.Close(Tag.Div);
            if (PayeeKey.Parse(g.Key) is { Booking: null }) new FormSwitch("always", "tidyup.always", FormState.Empty, true, "tidyup.always_hint").Write(ref w);
            w.Close(Tag.Section);
        })) { Layout = "tu-ask", Id = "tidy-form" }.Write(ref h);
    }

    public void Bookings(ref Html h)
    {
        var g = open.Group;
        h.Open(Tag.Section); h.Class("tu-part"u8);
        h.Open(Tag.H2); h.T("nav.bookings"); h.Close(Tag.H2);
        if (write && open.Bookings.Count > 1) TidyList.AllBox(ref h, true, "tidyup.all_bookings");
        h.Open(Tag.Ul); h.Class("tu-rows"u8); h.Set(Attr.Tabindex, "0"); h.AttrT(Attr.AriaLabel, "nav.bookings");
        foreach (var b in open.Bookings)
        {
            h.Open(Tag.Li); h.Open(Tag.Label);
            if (write) { h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "ids"); h.Set(Attr.FormId, "tidy-form"); h.Set(Attr.Value, b.Id.ToString("D")); h.Flag(Attr.Checked); }
            h.Open(Tag.Span); h.Class("tu-what"u8);
            h.Open(Tag.B); h.Text(b.Purpose.Length > 0 ? b.Purpose : b.Counterparty); h.Close(Tag.B);
            h.Open(Tag.Small); if (b.Day is { } day) { h.Text(ContractWords.Long(h, day)); h.Text(" · "); } h.Text(b.Account); h.Close(Tag.Small);
            h.Close(Tag.Span);
            MoneyText.Write(ref h, b.Amount, b.Currency, plusSign: true);
            h.Close(Tag.Label); h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        if (g.Count > open.Bookings.Count) new Muted(new Say("tidyup.rest", ("n", TidyShell.Number(open.Bookings.Count)), ("of", TidyShell.Number(g.Count)))).Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>Look C, and a payee opened from its tile: who it is and the categories at the left, its bookings at the right; one under the other on a narrow window.</summary>
internal sealed class TidyFocus(TidyWords words, TidyOpen open, TidyGroup? next, bool write, int? place) : IComponent
{
    public void Write(ref Html h)
    {
        var ask = new TidyAsk(words, open, next, write);
        h.Open(Tag.Div); h.Class("tu-focus"u8);
        h.Open(Tag.Div); h.Class("tu-focus-ask"u8);
        h.Open(Tag.Section); h.Class("tu-part"u8);
        if (place is { } n) TidyList.Progress(ref h, n, words.View.GroupsInAll);
        ask.Who(ref h);
        h.Close(Tag.Section);
        if (write) ask.Keys(ref h);
        h.Close(Tag.Div);
        ask.Bookings(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>Look B: a tile for each payee with two categories as keys (one press orders all of its bookings), the window with all others, and its bookings.</summary>
internal sealed class TidyCards(TidyWords words, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        var view = words.View;
        h.Open(Tag.Ul); h.Class("tu-cards"u8);
        foreach (var g in view.Groups)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Div); h.Class("tu-card-head"u8);
            h.Open(Tag.B); h.Text(g.Name); h.Close(Tag.B);
            h.Open(Tag.B); h.Class("tu-sum"u8); h.Text(TidyWords.Sum(h, g)); h.Close(Tag.B);
            h.Open(Tag.Small); h.Text(TidyShell.Line(TidyShell.Count(h, g.Count), g.Last is { } last ? AnalysisWords.Day(h, last) : "")); h.Close(Tag.Small);
            h.Close(Tag.Div);
            var look = new LinkButton(TidyPage.Href(view.What, g.Key), "tidyup.look", ButtonKind.Quiet) { IconName = Ic.List };
            if (write)
                new Form(TidyPage.Href(view.What), new HiddenField("payee", g.Key), new HiddenField("all", "1"), new HiddenField("always", "on"), new Piece((ref Html w) =>
                {
                    w.Open(Tag.Div); w.Class("tu-keys"u8); w.Class("few"u8); words.Offer(ref w, g, 2, false); w.Close(Tag.Div);
                    w.Open(Tag.Div); w.Class("tu-row-keys"u8); TidyWords.More(ref w, "tidyup.other_short"); look.Write(ref w); w.Close(Tag.Div);
                })) { Layout = "tu-ask" }.Write(ref h);
            else look.Write(ref h);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        words.Rest(ref h);
    }
}
