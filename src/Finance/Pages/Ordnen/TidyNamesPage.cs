using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Finance.Categories;
using Finance.Jobs;
using Finance.Merchants;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Aufräumen › Händler (PAGES.md): bank texts that probably mean one shop. One press puts a group together, the ticked ones or all; "Getrennt lassen" ends a proposal. The message takes back what was done, and it stands in the history
/// (<see cref="HistoryPage"/>). "Ändern" opens a group with its name and texts.
/// </summary>
[Page(Address, FinanzenHost.Perm.Read, MaxBody = 64 * 1024)]
public sealed class TidyNamesPage(ReadTidyNames read, TakeTidyNames take, UndoTidyNames undo, KeepTidyNamesApart apart, StartMerchantAi ask, ReadJob readJob) : Page
{
    public const string Address = "/tidy/merchants";

    private TidyNamesView _view = null!;
    private bool _write;
    private (Guid Id, JobView? View)? _job;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        if (c.QueryGuid("job") is { } job) _job = (job, await c.Run(readJob, new ById(job)) is { Ok: true } found ? found.Value : null);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var home = HistoryPage.Back(c, Address);
        if (Guid.TryParse(c.Query("undo"), out var step))
        {
            var back = await c.Run(undo, new TidyUndo(step));
            return back.Ok ? PageResult.Redirect(home, "tidyup.undone")
                : back.Error!.Code == "merchant.used_since" ? PageResult.Redirect(home, "err.merchant.used_since")
                : back.Error.Kind == ErrorKind.NotFound ? PageResult.Redirect(home, "tidyup.undone_gone") : PageResult.Fail(back.Error);
        }
        if (c.Query("again") is { Length: > 0 } key)
        {
            var again = await c.Run(apart, new TidyNamesApart(key, true));
            return again.Ok ? PageResult.Redirect(home, "tidyup.undone") : again.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(home, "tidyup.undone_gone") : PageResult.Fail(again.Error);
        }
        switch (form.Get("do"))
        {
            case "ask":
            {
                var started = await c.Run(ask, new None());
                if (started.Ok) return PageResult.Redirect(Address + "?job=" + started.Value.ToString("D"));
                return started.Error!.Code == AiCodes.Off ? PageResult.Redirect(AiCard.Address + "?next=" + Uri.EscapeDataString(Address), "tidyup.ai_off") : PageResult.Fail(started.Error);
            }
            case "apart": return await Apart(c, apart, form.Get("key"), Address);
            default:
            {
                // each box holds the group and how it looked, so that what the person saw is what happens
                var items = form.GetAll("take").Select(x => x.Split('|')).Where(x => x.Length == 2).Select(x => new TidyNameItem(x[0], x[1])).ToList();
                if (items.Count == 0) return PageResult.Redirect(Address, "tidyup.none_ticked");
                var taken = await c.Run(take, new TidyNamesTake(items));
                return taken.Ok ? Done(Address, taken.Value) : Refused(taken.Error!);
            }
        }
    }

    internal static PageResult Done(string here, TidyNamesDone done) =>
        PageResult.Redirect(here, TidyPage.Said("tidyup.names_done", done.Merchants), [("n", done.Merchants)], new HintAction(Address + "?undo=" + done.Step.ToString("D"), "common.undo", Post: true));

    internal static PageResult Refused(Error error) => error.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.names_gone") : PageResult.From(error);

    internal static async ValueTask<PageResult> Apart(PageContext c, KeepTidyNamesApart apart, string key, string here)
    {
        var kept = await c.Run(apart, new TidyNamesApart(key));
        return kept.Ok ? PageResult.Redirect(here, "tidyup.names_apart", action: new HintAction(Address + "?again=" + key, "common.undo", Post: true))
            : kept.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.names_gone") : PageResult.Fail(kept.Error);
    }

    public override void Define(PageBody page)
    {
        const string form = "tidy-names", all = "tidy-names-all";
        page.Title("tidyup.title").Layout("stack");
        page.Add(TidyShell.Head(Address));
        if (_job is { View: not { State: "done" } } running) page.Add(JobAddress.Region(running.Id, running.View, Address, Address));
        else if (_job is { View.Result: TidyOffered { Count: 0 } }) page.Add(Notice.Info("tidyup.names_ai_none"));
        if (_view.Groups.Count == 0)
        {
            if (_job is not { View.State: "running" }) page.Add(new Card(null, new EmptyState(Ic.Check, "tidyup.none.names_title", "tidyup.none.names")));
            if (_write) page.Add(new Deferred("/merchants/common", 80, 80)).Add(TidyShell.Bar(null, "tidyup.names_ai")).Add(TidyShell.Asking(Address));
            return;
        }
        var items = _view.Groups.Select(Item).ToList();
        page.Add(new TidyList(form, TidyShell.Waiting(_view.InAll, TidyPage.Said("tidyup.head_names", _view.InAll)), items, _write));
        if (_view.InAll > _view.Groups.Count) page.Add(new Muted(new Say("tidyup.names_shown", ("n", TidyShell.Number(_view.Groups.Count)), ("of", TidyShell.Number(_view.InAll)))));
        if (!_write) return;
        page.Add(new Deferred("/merchants/common", 80, 80));
        page.Add(new Form(Address, new HiddenField("do", "take")) { Layout = "", Id = form });
        page.Add(new Form(Address, [new HiddenField("do", "take"), .. items.Select(i => new HiddenField("take", i.Box!))]) { Layout = "", Id = all });
        page.Add(TidyShell.Asking(Address));
        page.Add(TidyShell.Bar(new Button("tidyup.names_take_all", ButtonKind.Primary) { IconName = Ic.Check, FormId = all }, "tidyup.names_ai",
            (form, [new Button("tidyup.names_take", ButtonKind.Primary) { IconName = Ic.Check, FormId = form }])));
    }

    private static TidyItem Item(MerchantGroup g) => new(new Avatar(g.Name) { Square = true }, g.Name, new Piece((ref Html h) =>
        {
            h.Text(TidyShell.Count(h, (int)g.Bookings)); h.Text(" · "); h.T(g.Merchant is not null ? "tidyup.why_known" : g.ByAi ? "tidyup.by_ai" : "tidyup.why_words");
        }),
        new Piece((ref Html h) => Tiles(ref h, g)),
        [
            TidyShell.Key(Address, "tidyup.names_take", Ic.Check, ButtonKind.Tonal, ("do", "take"), ("take", g.Key + "|" + g.Stamp)),
            new LinkButton(TidyNamePage.Href(g.Key), "tidyup.change", ButtonKind.Quiet) { IconName = Ic.Edit, Dialog = true },
            TidyShell.Key(Address, "tidyup.names_no", Ic.X, ButtonKind.Quiet, ("do", "apart"), ("key", g.Key)),
        ]) { Box = g.Key + "|" + g.Stamp };

    /// <summary>How many texts of a group stand there at once when it has more than <see cref="All"/>, and with how many the rest is folded also on a wide window.</summary>
    private const int First = 2, All = 3, Many = 7;

    /// <summary>The bank's texts of a group, each a small tile with how often it stands on a booking. Of many the first two; the rest folds open.</summary>
    private static void Tiles(ref Html h, MerchantGroup g)
    {
        var folds = g.Names.Count > All;
        h.Open(Tag.Div); h.Class("tu-tiles"u8);
        for (var i = 0; i < g.Names.Count; i++)
        {
            if (folds && i == First)
            {
                h.Open(Tag.Details); h.Class("tu-more"u8); if (g.Names.Count < Many) h.Class("wide"u8);
                h.Open(Tag.Summary); h.T("tidyup.more_n", "n", TidyShell.Number(g.Names.Count - First)); Icon.WriteSmall(ref h, Ic.Down); h.Close(Tag.Summary);
                h.Open(Tag.Div); h.Class("tu-tiles"u8);
            }
            h.Open(Tag.Span); h.Open(Tag.Span); h.Text(g.Names[i].Example); h.Close(Tag.Span); h.Open(Tag.Small); h.Text(TidyShell.Number(g.Names[i].Count) + "×"); h.Close(Tag.Small); h.Close(Tag.Span);
        }
        if (folds) { h.Close(Tag.Div); h.Close(Tag.Details); }
        h.Close(Tag.Div);
    }
}

/// <summary>One group before it is put together: its name, and which of the bank's texts belong to it. "Getrennt lassen" ends the proposal.</summary>
[Page("/tidy/merchants/{key}", FinanzenHost.Perm.Write, MaxBody = 64 * 1024)]
public sealed class TidyNamePage(ReadTidyNames read, TakeTidyNames take, KeepTidyNamesApart apart) : Page
{
    private MerchantGroup _group = null!;

    public static string Href(string key) => TidyNamesPage.Address + "/" + key;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        if (r.Value.Groups.FirstOrDefault(g => g.Key == c.Route("key")) is not { } group) { c.Fail(Error.NotFound()); return; }
        _group = group;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var key = c.Route("key") ?? "";
        if (form.Get("do") == "apart") return await TidyNamesPage.Apart(c, apart, key, TidyNamesPage.Address);
        var taken = await c.Run(take, new TidyNamesTake([new TidyNameItem(key, form.Get("stamp"), form.Get("name") is { Length: > 0 } name ? name : null, form.GetAll("names"))]));
        return taken.Ok ? TidyNamesPage.Done(TidyNamesPage.Address, taken.Value) : taken.Error!.Code == "merchant.holds" ? PageResult.Again(taken.Error) : TidyNamesPage.Refused(taken.Error);
    }

    public override void Define(PageBody page)
    {
        var g = _group;
        var here = Href(g.Key);
        const string id = "dialog-form", no = "names-no";
        IComponent[] name = g.Merchant is not null
            ? [new HiddenField("name", ""), new Piece((ref Html h) => { h.Open(Tag.P); h.T("tidyup.names_joins", "name", g.Name); h.Close(Tag.P); }), new Muted("tidyup.names_hint")]
            : [new FormControl("name", "merchant.name", Form, maxLength: 100, start: g.Name).Required(), new Muted("tidyup.names_hint")];
        var rows = g.Names.Select(n => new CheckRow(n.Norm, null, true, n.Example, End: n.Count.ToString(CultureInfo.InvariantCulture) + "×")).ToArray();
        page.Title("tidyup.names").AddDialog(new DialogCard("tidyup.names", TidyNamesPage.Address,
            [
                new Form(here, new HiddenField("stamp", g.Stamp), new DialogCols([.. name], [new CheckList("names", "tidyup.names_texts", Form, rows)])) { Id = id },
                new Form(here, new HiddenField("do", "apart")) { Id = no },
            ],
            [],
            [new Button("tidyup.names_no", ButtonKind.Quiet) { IconName = Ic.X, FormId = no }, new Button("tidyup.names_take", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}
