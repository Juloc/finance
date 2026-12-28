using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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
/// "Aufräumen" (PAGES.md): who was paid, with the bookings that have no category, or one the app only guessed. One press on a category orders all chosen bookings of a payee, "Künftig immer so" teaches the rule, and the page goes on to the
/// next payee, so the whole list is done one after the other. Every step can be taken back.
/// On a wide window the list stands beside the open payee (<see cref="TidyPanes"/>), on a phone each payee is a tile with its likely categories as keys (<see cref="TidyCards"/>).
/// </summary>
[Page("/tidy", FinanzenHost.Perm.Read)]
public sealed class TidyPage(ReadTidyPage read, OrderPayee order, TakeTidyOffers take, UndoTidyStep undo, StartTidyAi ask, ReadJob readJob) : Page
{
    private TidyPageView _view = null!;
    private bool _write, _asked, _done;
    private (Guid Id, JobView? View)? _job;

    public static string Href(TidyWhat what, string? payee = null, bool done = false, Guid? undo = null)
    {
        string?[] parts = [what switch { TidyWhat.Guessed => "what=guessed", TidyWhat.Offers => "what=offers", _ => null }, payee is null ? null : "p=" + Uri.EscapeDataString(payee), done ? "done=1" : null, undo is { } step ? "undo=" + step.ToString("D") : null];
        return parts.All(x => x is null) ? "/tidy" : "/tidy?" + string.Join('&', parts.Where(x => x is not null));
    }

    private static TidyWhat What(string? text) => text switch { "guessed" => TidyWhat.Guessed, "offers" => TidyWhat.Offers, _ => TidyWhat.Open };

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var payee = c.Query("p");
        var r = await c.Run(read, new TidyQuery(What(c.Query("what")), PayeeKey.Parse(payee) is null ? null : payee));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _done = c.Query("done") == "1";
        if (_view.What == TidyWhat.Offers && c.QueryGuid("job") is { } job) _job = (job, await c.Run(readJob, new ById(job)) is { Ok: true } found ? found.Value : null);
        // a payee that is done already: the list, not the page of another one
        _asked = payee is not null && _view.Open?.Group.Key == payee;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var what = What(c.Query("what"));
        if (Guid.TryParse(c.Query("undo"), out var step))
        {
            var back = await c.Run(undo, new TidyUndo(step));
            return back.Ok ? PageResult.Redirect(Href(what), "tidyup.undone") : back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Href(what), "tidyup.undone_gone") : PageResult.Fail(back.Error);
        }
        if (form.Get("do") == "ask")
        {
            var started = await c.Run(ask, new None());
            if (started.Ok) return PageResult.Redirect("/tidy?what=offers&job=" + started.Value.ToString("D"));
            // off for the person, or no AI is connected: the page of the AI says which and holds the switch
            return started.Error!.Code == AiCodes.Off ? PageResult.Redirect(AiCard.Address + "?next=" + Uri.EscapeDataString(Href(TidyWhat.Offers)), "tidyup.ai_off") : PageResult.Fail(started.Error);
        }
        if (form.Get("do") == "take")
        {
            // each box holds the payee and the category that stood beside it, so that what the person saw is what happens
            var items = form.GetAll("take").Select(x => x.Split('|', 2)).Where(x => x.Length == 2 && Guid.TryParse(x[0], out _)).Select(x => (x[1], Guid.Parse(x[0]))).ToList();
            if (items.Count == 0) return PageResult.Redirect(Href(TidyWhat.Offers), "tidyup.none_ticked");
            var taken = await c.Run(take, new TidyTake(items));
            return taken.Ok ? PageResult.Redirect(Href(TidyWhat.Offers, done: true)) : taken.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Href(TidyWhat.Offers), "tidyup.gone") : PageResult.Fail(taken.Error);
        }
        var payee = form.Get("payee");
        var here = Href(what, payee.Length > 0 ? payee : null);
        // a key of a category, else the one chosen in the field
        var category = Guid.TryParse(form.Get("category"), out var key) ? key : Guid.TryParse(form.Get("other"), out var other) ? other : (Guid?)null;
        var transfer = form.Get("do") == "transfer";
        if (category is null && !transfer) return PageResult.Redirect(here, "tidyup.no_category");
        Guid[]? ids = form.Get("all") == "1" ? null : [.. form.GetAll("ids").Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty)];
        if (ids is { Length: 0 }) return PageResult.Redirect(here, "bulk.none");
        var done = await c.Run(order, new TidyOrder(payee, ids, category, form.Get("always").Length > 0, what) { Transfer = transfer });
        if (!done.Ok) return done.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Href(what), "tidyup.gone") : PageResult.Fail(done.Error);
        var next = form.Get("next");
        // what was just done stands on the page, not in a message over it: that would cover the name of the next payee
        return PageResult.Redirect(Href(what, PayeeKey.Parse(next) is null ? null : next, done: true));
    }

    public override void Define(PageBody page)
    {
        page.Title("tidyup.title").Layout("stack");
        if (_asked) page.TitleOf(_view.Open!.Group.Name).Back(Href(_view.What)); else if (_view.Open is null) page.HeadUnseen();
        var words = new TidyWords(_view, _done && _write);
        page.Add(new Piece((ref Html h) => { h.Use(TidyWords.Css); h.Use(TidyWords.Js); }));
        page.Add(new El(Tag.Div, new OrderCapsule("tidyup")).Class(_asked ? "tu-top tu-asked" : "tu-top"));
        if (_view.What == TidyWhat.Offers) { page.Add(new TidyOffers(words, _job, _write)); return; }
        foreach (var part in TidyPanes.Parts(words, _write, _asked)) page.Add(part);
    }
}

/// <summary>What the pages say and draw: the head with what waits, the mark and the keys of a category, the last steps.</summary>
internal sealed class TidyWords(TidyPageView view, bool done)
{
    public const string Css = "p/TidyPage.css", Js = "p/TidyPage.js";
    /// <summary>The keys of categories a payee gets at once; everything else is in the field below them.</summary>
    public const int Keys = 8;

    private readonly Dictionary<Guid, ChoiceCategory> _byId = view.Categories.ToDictionary(x => x.Id);

    public TidyPageView View => view;

    public ChoiceCategory? Of(Guid? id) => id is { } g && _byId.TryGetValue(g, out var c) ? c : null;

    public static string Number(long n) => n.ToString("N0", CultureInfo.GetCultureInfo("")).Replace(',', '.');

    public static string Anchor(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..10];

    public Avatar Mark(ChoiceCategory? c)
    {
        var icon = c?.Icon ?? Of(c?.ParentId)?.Icon ?? Sym.Tag;
        return new Avatar(c?.Name ?? "?") { IconName = IconSprite.Has(icon) ? icon : Sym.Tag, Cat = c?.Color ?? Of(c?.ParentId)?.Color ?? 0, Square = true };
    }

    /// <summary>The mark of what is proposed or was done: the category's, or the arrows of a transfer.</summary>
    public Avatar Mark(Guid? category, bool moves) => moves ? new Avatar("") { IconName = Sym.Arrows, Square = true } : Mark(Of(category));

    /// <summary>The name of what is proposed; null for nothing.</summary>
    public string? Named(in Html h, TidyGroup g) => g.Moves ? h.Plain("booking.transfer") : Of(g.Suggested)?.Name;

    /// <summary>The key "Ist eine Umbuchung": no category at all, money between the person's own accounts.</summary>
    public void Move(ref Html h, bool likely)
    {
        h.Open(Tag.Button); h.Class("tu-key"u8); h.Class("move"u8); if (likely) h.Class("likely"u8);
        h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, "do"); h.Set(Attr.Value, "transfer");
        Mark(null, true).Write(ref h);
        h.Open(Tag.Span); h.Open(Tag.B); h.T("tidyup.is_transfer"); h.Close(Tag.B); if (likely) { h.Open(Tag.Small); h.T("tidyup.likely"); h.Close(Tag.Small); } h.Close(Tag.Span);
        h.Close(Tag.Button);
    }

    /// <summary>The categories offered as keys: the likely one first, then what the person uses most.</summary>
    public IReadOnlyList<ChoiceCategory> Offer(TidyGroup g, int most) =>
        [.. new[] { g.Suggested }.Concat(view.Often.Where(x => x.In == g.In).Select(x => (Guid?)x.Id)).Distinct().Select(Of).OfType<ChoiceCategory>().Where(c => !c.Archived).Take(most)];

    /// <summary>Every category for the field with the search, "Wohnen › Strom".</summary>
    public Choice[] All() => [new("", "tidyup.other_none"), .. view.Categories.Where(x => !x.Archived).Select(x => new Choice(x.Id.ToString("D"), "", Text: (Of(x.ParentId) is { } p ? p.Name + " › " : "") + x.Name))];

    public static string Count(in Html h, int n) => h.Plain(n == 1 ? "tidyup.booking_one" : "tidyup.bookings").Replace("{n}", Number(n), StringComparison.Ordinal);

    public static string Sum(in Html h, TidyGroup g) => g.Sum is { } sum ? PlanText.Money(h, sum, g.Currency) : "";

    public void Key(ref Html h, ChoiceCategory c, bool likely)
    {
        h.Open(Tag.Button); h.Class("tu-key"u8); if (likely) h.Class("likely"u8);
        h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, "category"); h.Set(Attr.Value, c.Id.ToString("D"));
        Mark(c).Write(ref h);
        h.Open(Tag.Span); h.Open(Tag.B); h.Text(c.Name); h.Close(Tag.B); if (likely) { h.Open(Tag.Small); h.T("tidyup.likely"); h.Close(Tag.Small); } h.Close(Tag.Span);
        h.Close(Tag.Button);
    }

    /// <summary>What there is to tidy, each a page of its own.</summary>
    public static Capsule Kinds(string current)
    {
        NavLink To(string href, string key) => new(href, key, current == href);
        return new("tidyup.kinds", To(TidyPage.Href(TidyWhat.Open), "tidyup.open"), To(TidyPage.Href(TidyWhat.Offers), "tidyup.offers"), To(TidyPage.Href(TidyWhat.Guessed), "tidyup.guessed"),
            To(TidyNamesPage.Address, "tidyup.names"), To(TidyDoublesPage.Address, "tidyup.doubles"));
    }

    /// <summary>The head of a page: how many, what they are, and the kinds.</summary>
    public static IComponent Top(string here, long count, string textKey, long payees = 0) => new Piece((ref Html h) =>
    {
        h.Open(Tag.Div); h.Class("tu-head"u8);
        h.Open(Tag.Div); h.Class("tu-count"u8);
        h.Open(Tag.B); h.Text(Number(count)); h.Close(Tag.B); h.Open(Tag.Span); h.T(textKey, "n", Number(payees)); h.Close(Tag.Span);
        h.Close(Tag.Div);
        Kinds(here).Write(ref h);
        h.Close(Tag.Div);
    });

    /// <summary>The one bar over a list of proposals: all on or off, the key that asks the AI, and the one that takes every ticked row (<paramref name="all"/>: its form and its words; null without rows).</summary>
    public static IComponent Bar((string Form, string Key)? all, IComponent ask) => new Piece((ref Html h) =>
    {
        h.Open(Tag.Div); h.Class("tu-bar"u8); h.Class("tu-take"u8);
        if (all is not null) All(ref h); else { h.Open(Tag.Span); h.Close(Tag.Span); }
        h.Open(Tag.Div); h.Class("tu-tools"u8);
        ask.Write(ref h);
        if (all is { } a) new Button(a.Key) { IconName = Ic.Check, FormId = a.Form }.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    });

    /// <summary>"Alle an oder ab": by script; without it the boxes are pressed one by one.</summary>
    public static void All(ref Html h)
    {
        h.Open(Tag.Button); h.Class("btn"u8); h.Class("ghost"u8); h.Class("sm"u8); h.Set(Attr.Type, "button"); h.Set(Attr.Id, "tu-all");
        Icon.WriteSmall(ref h, "check-all"); h.Open(Tag.Span); h.T("tidyup.none_chosen"); h.Close(Tag.Span); h.Close(Tag.Button);
    }

    /// <summary>A list of proposals with the names of its two columns.</summary>
    public static void Open(ref Html h, string who, string what)
    {
        h.Open(Tag.Div); h.Class("tu-list"u8);
        h.Open(Tag.Div); h.Class("tu-heads"u8); h.Set(Attr.AriaHidden, "true"); h.Open(Tag.Span); h.T(who); h.Close(Tag.Span); h.Open(Tag.Span); h.T(what); h.Close(Tag.Span); h.Close(Tag.Div);
        h.Open(Tag.Ul);
    }

    public static void Close(ref Html h) { h.Close(Tag.Ul); h.Close(Tag.Div); }

    /// <summary>Whom a row is about, with the box for the key over the list.</summary>
    public static void Who(ref Html h, (string Form, string Value)? box, Avatar mark, string name, string line, string? why)
    {
        h.Open(Tag.Label); h.Class("tu-who"u8);
        if (box is { } b) { h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "take"); h.Set(Attr.FormId, b.Form); h.Set(Attr.Value, b.Value); h.Flag(Attr.Checked); }
        mark.Write(ref h);
        h.Open(Tag.Span); h.Class("tu-what"u8);
        h.Open(Tag.B); h.Text(name); h.Close(Tag.B);
        h.Open(Tag.Small); h.Text(line); if (why is not null) { h.Text(" · "); h.T(why); } h.Close(Tag.Small);
        h.Close(Tag.Span);
        h.Close(Tag.Label);
    }

    private static Form Ask() => new(TidyPage.Href(TidyWhat.Offers), new Button("tidyup.ai", ButtonKind.Tonal) { IconName = Ic.Spark, Name = "do", Value = "ask", Size = ButtonSize.Small }) { Layout = "" };

    /// <summary>What waits: how many and the kinds; <paramref name="ask"/> with the key that asks the AI (the proposals have it in their own bar).</summary>
    public IComponent Head(bool ask) => new Piece((ref Html h) =>
    {
        Top(TidyPage.Href(view.What), view.BookingsInAll, view.What switch { TidyWhat.Guessed => "tidyup.head_guessed", TidyWhat.Offers => "tidyup.head_offers", _ => "tidyup.head_open" }, view.GroupsInAll).Write(ref h);
        if (!ask) return;
        h.Open(Tag.Div); h.Class("tu-tools"u8); Ask().Write(ref h); h.Close(Tag.Div);
    });

    public IComponent OffersBar(string form) => Bar(view.Groups.Count == 0 ? null : (form, "tidyup.take_all"), new Form(TidyPage.Href(TidyWhat.Offers), new Button("tidyup.ai", ButtonKind.Tonal) { IconName = Ic.Spark, Name = "do", Value = "ask" }) { Layout = "" });

    /// <summary>Whom a step was about: the payee, or how many there were when they were taken together.</summary>
    public static string Name(in Html h, TidyStep s) => s.Payees == 1 ? s.Name : h.Plain("tidyup.payees_n").Replace("{n}", Number(s.Payees), StringComparison.Ordinal);

    /// <summary>What a step said: its category, or that these are transfers; null when it was several.</summary>
    private string? Said(in Html h, TidyStep s) => s.Transfer ? h.Plain("booking.transfer") : Of(s.CategoryId)?.Name;

    /// <summary>Under the list: the last steps with their way back, and what else can be tidied.</summary>
    public IComponent Foot(bool write) => new Piece((ref Html h) =>
    {
        h.Open(Tag.Div); h.Class("tu-foot"u8);
        if (write && view.Steps.Count > 0)
            new Card("tidyup.last", new RowList(view.Steps.Select(s => new ListRow(Mark(s.CategoryId, s.Transfer), new Piece((ref Html w) => w.Text(Name(w, s))),
                new Piece((ref Html w) => w.Text((Said(w, s) is { } said ? said + " · " : "") + Count(w, s.Count))),
                new PostButton(TidyPage.Href(view.What, undo: s.Id), "common.undo") { IconName = Ic.Refresh, Mini = true })))).Write(ref h);
        new Card("tidyup.more", new RowList(
        [
            new ListRow(new Lead(Sym.Arrows), new T("offers.title"), null) { Href = "/bookings/transfers" },
            new ListRow(new Lead(Ic.Link), new T("tidy.title"), null) { Href = "/categories/tidy" },
        ])).Write(ref h);
        h.Close(Tag.Div);
    });

    /// <summary>The step that was just done, with its way back; nothing when the page was opened otherwise.</summary>
    public void Last(ref Html h)
    {
        if (!done || view.Steps.Count == 0) return;
        var step = view.Steps[0];
        h.Open(Tag.Div); h.Class("tu-last"u8); h.Set(Attr.Role, "status");
        h.Open(Tag.Span); h.Class("tu-ok"u8); Icon.Write(ref h, Ic.Check); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("tu-said"u8);
        h.Open(Tag.B); h.Text(Name(h, step) + (Said(h, step) is { } said ? ": " + said : "")); h.Close(Tag.B);
        h.Open(Tag.Small); h.Text(Count(h, step.Count)); if (step.Learned) { h.Text(" · "); h.T("tidyup.always"); } h.Close(Tag.Small);
        h.Close(Tag.Span);
        new PostButton(TidyPage.Href(view.What, undo: step.Id), "common.undo") { IconName = Ic.Refresh, Mini = true }.Write(ref h);
        h.Close(Tag.Div);
    }

    public IComponent Nothing() => new Card(null, view.What == TidyWhat.Offers
        ? new EmptyState(Ic.Spark, "tidyup.none.offers_title", "tidyup.none.offers", TidyPage.Href(TidyWhat.Open), "tidyup.open")
        : new EmptyState(Ic.Check, "tidyup.none.title", view.What == TidyWhat.Guessed ? "tidyup.none.guessed" : "tidyup.none.open",
            view.Others > 0 ? TidyPage.Href(view.What == TidyWhat.Guessed ? TidyWhat.Open : TidyWhat.Guessed) : null, view.What == TidyWhat.Guessed ? "tidyup.open" : "tidyup.guessed"));
}

/// <summary>The payees at the left, the open one at the right with its bookings to choose from and the categories as keys. A narrow window shows one of the two.</summary>
internal static class TidyPanes
{
    /// <summary>The parts of the page. The <see cref="SplitView"/> stands directly in the page: only then the frame leaves the payee's name to it.</summary>
    public static IComponent[] Parts(TidyWords words, bool write, bool asked)
    {
        var view = words.View;
        if (view.Open is not { } open) return [words.Head(write), new Piece(words.Last), words.Nothing(), words.Foot(write)];
        var at = view.Groups.TakeWhile(g => g.Key != open.Group.Key).Count();
        var next = view.Groups.Count > 1 ? view.Groups[(at + 1) % view.Groups.Count] : null;
        return
        [
            new SplitView(new SplitPane(new TidyPayees(words, open.Group.Key, write)) { Bar = words.Head(write) },
                new SplitPane(new TidyAsk(words, open, next, write))
                {
                    Title = open.Group.Name,
                    Line = new Piece((ref Html h) => h.Text(string.Join(" · ", new[] { TidyWords.Count(h, open.Group.Count), TidyWords.Sum(h, open.Group) }.Where(x => x.Length > 0)))),
                    TitleEnd = next is null ? null : new LinkButton(TidyPage.Href(view.What, next.Key), "tidyup.skip", ButtonKind.Quiet) { IconName = Ic.Right },
                }) { Alone = asked ? SplitAlone.Entry : SplitAlone.List },
        ];
    }
}

/// <summary>The left side: the payees (on a phone as tiles with keys), how many more there are, and the foot.</summary>
internal sealed class TidyPayees(TidyWords words, string current, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        var view = words.View;
        var rows = new List<SplitRow>(view.Groups.Count);
        foreach (var g in view.Groups)
            rows.Add(new SplitRow(TidyWords.Anchor(g.Key), TidyPage.Href(view.What, g.Key), g.Name, TidyWords.Sum(h, g))
            {
                Lead = words.Mark(g.Suggested, g.Moves), Line = TidyWords.Count(h, g.Count) + (g.Last is { } last ? " · " + AnalysisWords.Day(h, last) : ""),
                Third = words.Named(h, g) is { } likely ? h.Plain("tidyup.likely_is").Replace("{name}", likely, StringComparison.Ordinal) : null, Current = g.Key == current,
            });
        h.Open(Tag.Div); h.Class("tu-wide"u8); new SplitList(TidyPage.Href(view.What), "tidyup.payees", rows).Write(ref h); h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("tu-narrow"u8); new TidyCards(words, write).Write(ref h); h.Close(Tag.Div);
        if (view.GroupsInAll > view.Groups.Count) new Muted(new Say("tidyup.shown", ("n", TidyWords.Number(view.Groups.Count)), ("of", TidyWords.Number(view.GroupsInAll)))).Write(ref h);
        words.Foot(write).Write(ref h);
    }
}

/// <summary>One payee: the categories as keys (one press orders everything that is chosen below), the field with all others, "Künftig immer so" and the bookings, all chosen at first.</summary>
internal sealed class TidyAsk(TidyWords words, TidyOpen open, TidyGroup? next, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        var view = words.View;
        var g = open.Group;
        if (!write) { Bookings(ref h); return; }
        new Form(TidyPage.Href(view.What), new HiddenField("payee", g.Key), new HiddenField("next", next?.Key ?? ""), new Piece(Ask)) { Layout = "tu-ask", Id = "tidy-form" }.Write(ref h);
        // under the keys, so that they stay where they are from one payee to the next
        words.Last(ref h);
        Bookings(ref h);
    }

    private void Ask(ref Html h)
    {
        var view = words.View;
        var g = open.Group;
        h.Open(Tag.Section); h.Class("tu-part"u8);
        h.Open(Tag.H2); h.T(view.What == TidyWhat.Guessed ? "tidyup.ask_guessed" : "tidyup.ask"); h.Close(Tag.H2);
        h.Open(Tag.Div); h.Class("tu-keys"u8);
        if (g.Moves) words.Move(ref h, true);
        foreach (var c in words.Offer(g, TidyWords.Keys)) words.Key(ref h, c, c.Id == g.Suggested);
        if (!g.Moves) words.Move(ref h, false);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("tu-other"u8);
        new FormSelect("other", "tidyup.other", FormState.Empty, words.All()) { Search = true }.Write(ref h);
        new Button("tidyup.take", ButtonKind.Tonal) { IconName = Ic.Check }.Write(ref h);
        h.Close(Tag.Div);
        if (PayeeKey.Parse(g.Key) is { Booking: null }) new FormSwitch("always", "tidyup.always", FormState.Empty, true, "tidyup.always_hint").Write(ref h);
        h.Close(Tag.Section);
    }

    private void Bookings(ref Html h)
    {
        var g = open.Group;
        h.Open(Tag.Section); h.Class("tu-part"u8);
        h.Open(Tag.Div); h.Class("tu-bar"u8);
        h.Open(Tag.H2); h.T("nav.bookings"); h.Close(Tag.H2);
        if (write && open.Bookings.Count > 1) 
        {
            h.Open(Tag.Button); h.Class("btn"u8); h.Class("ghost"u8); h.Class("sm"u8); h.Set(Attr.Type, "button"); h.Set(Attr.Id, "tu-all");
            Icon.WriteSmall(ref h, "check-all"); h.Open(Tag.Span); h.T("tidyup.none_chosen"); h.Close(Tag.Span); h.Close(Tag.Button);
        }
        h.Close(Tag.Div);
        h.Open(Tag.Ul); h.Class("tu-rows"u8);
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
        if (g.Count > open.Bookings.Count) new Muted(new Say("tidyup.rest", ("n", TidyWords.Number(open.Bookings.Count)), ("of", TidyWords.Number(g.Count)))).Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>On a phone: a tile for each payee with its likely categories as keys; one press orders all of its bookings. "Ansehen" opens the payee with everything.</summary>
internal sealed class TidyCards(TidyWords words, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        var view = words.View;
        words.Last(ref h);
        h.Open(Tag.Ul); h.Class("tu-cards"u8);
        foreach (var g in view.Groups)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Div); h.Class("tu-card-head"u8);
            h.Open(Tag.A); h.Set(Attr.Href, TidyPage.Href(view.What, g.Key)); h.Text(g.Name); h.Close(Tag.A);
            h.Open(Tag.B); h.Class("tu-sum"u8); h.Text(TidyWords.Sum(h, g)); h.Close(Tag.B);
            h.Open(Tag.Small); h.Text(TidyWords.Count(h, g.Count) + (g.Last is { } last ? " · " + AnalysisWords.Day(h, last) : "")); h.Close(Tag.Small);
            h.Close(Tag.Div);
            if (write)
            {
                var offer = words.Offer(g, words.Of(g.Suggested) is null ? 4 : 3);
                new Form(TidyPage.Href(view.What), new HiddenField("payee", g.Key), new HiddenField("all", "1"), new HiddenField("always", "on"), new Piece((ref Html w) =>
                {
                    w.Open(Tag.Div); w.Class("tu-keys"u8); w.Class("few"u8);
                    if (g.Moves) words.Move(ref w, true);
                    foreach (var c in offer) words.Key(ref w, c, c.Id == g.Suggested);
                    w.Close(Tag.Div);
                })) { Layout = "tu-ask" }.Write(ref h);
            }
            new LinkButton(TidyPage.Href(view.What, g.Key), "tidyup.look", ButtonKind.Quiet) { IconName = Ic.Right, Size = ButtonSize.Small }.Write(ref h);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}

/// <summary>
/// "Vorschläge": every payee something is proposed for, by the person's own bookings or by the AI, all ticked for the key over the list; each row can be taken alone or opened with all categories. One press takes back what one press did.
/// </summary>
internal sealed class TidyOffers(TidyWords words, (Guid Id, JobView? View)? job, bool write) : IComponent
{
    private const string FormId = "tidy-offers";

    public void Write(ref Html h)
    {
        var view = words.View;
        words.Head(false).Write(ref h);
        if (write) words.OffersBar(FormId).Write(ref h);
        words.Last(ref h);
        if (job is { View: not { State: "done" } } running) JobAddress.Region(running.Id, running.View, TidyPage.Href(TidyWhat.Offers), TidyPage.Href(TidyWhat.Offers)).Write(ref h);
        else if (job is { View.Result: TidyOffered { Count: 0 } }) Notice.Info("tidyup.ai_none").Write(ref h);
        if (view.Groups.Count == 0) { if (job is not { View.State: "running" }) words.Nothing().Write(ref h); words.Foot(write).Write(ref h); return; }

        if (write) new Form(TidyPage.Href(TidyWhat.Offers), new HiddenField("do", "take")) { Layout = "", Id = FormId }.Write(ref h);
        TidyWords.Open(ref h, "tidyup.payees", "tidyup.offered");
        foreach (var g in view.Groups)
        {
            var value = g.Suggested!.Value.ToString("D") + "|" + g.Key;
            h.Open(Tag.Li);
            TidyWords.Who(ref h, write ? (FormId, value) : null, new Avatar(g.Name) { Square = true }, g.Name, string.Join(" · ", new[] { TidyWords.Count(h, g.Count), TidyWords.Sum(h, g) }.Where(x => x.Length > 0)), null);
            h.Open(Tag.Span); h.Class("tu-to"u8);
            words.Mark(g.Suggested, g.Moves).Write(ref h);
            h.Open(Tag.Span); h.Open(Tag.B); h.Text(words.Named(h, g) ?? "?"); h.Close(Tag.B); h.Open(Tag.Small); h.T(g.ByAi ? "tidyup.by_ai" : "tidyup.by_you"); h.Close(Tag.Small); h.Close(Tag.Span);
            h.Close(Tag.Span);
            if (write)
            {
                h.Open(Tag.Div); h.Class("tu-row-keys"u8);
                new Form(TidyPage.Href(TidyWhat.Offers), new HiddenField("do", "take"), new HiddenField("take", value), new Button("tidyup.take", ButtonKind.Tonal) { IconName = Ic.Check, Size = ButtonSize.Small }) { Layout = "" }.Write(ref h);
                new LinkButton(TidyPage.Href(TidyWhat.Open, g.Key), "tidyup.change", ButtonKind.Quiet) { IconName = Ic.Edit, Size = ButtonSize.Small }.Write(ref h);
                h.Close(Tag.Div);
            }
            h.Close(Tag.Li);
        }
        TidyWords.Close(ref h);
        if (view.GroupsInAll > view.Groups.Count) new Muted(new Say("tidyup.shown", ("n", TidyWords.Number(view.Groups.Count)), ("of", TidyWords.Number(view.GroupsInAll)))).Write(ref h);
        words.Foot(write).Write(ref h);
    }
}
