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
/// Aufräumen › Gleicher Händler (PAGES.md): bank texts that probably mean one shop, all ticked; one press puts them together, one takes them apart again. "Ändern" opens a group with its name and texts. Two versions, the switch is for
/// an administrator only: <see cref="NameRows"/> is one list, <see cref="NameCards"/> has a card for each group with every key on it.
/// </summary>
[Page(Address, FinanzenHost.Perm.Read, MaxBody = 64 * 1024)]
public sealed class TidyNamesPage(ReadTidyNames read, TakeTidyNames take, UndoTidyNames undo, KeepTidyNamesApart apart, StartMerchantAi ask, ReadJob readJob, ChooseTidyVersion choose) : Page
{
    public const string Address = "/tidy/merchants";

    private TidyNamesView _view = null!;
    private bool _write, _admin, _done;
    private (Guid Id, JobView? View)? _job;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _done = c.Query("done") == "1";
        if (c.QueryGuid("job") is { } job) _job = (job, await c.Run(readJob, new ById(job)) is { Ok: true } found ? found.Value : null);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get(TidyPage.VersionField) is { Length: > 0 } version)
        {
            var chosen = await c.Run(choose, new TidyVersionChoice(version == "2" ? 2 : 1));
            return chosen.Ok ? PageResult.Redirect(Address) : PageResult.Fail(chosen.Error!);
        }
        if (Guid.TryParse(c.Query("undo"), out var step))
        {
            var back = await c.Run(undo, new TidyUndo(step));
            return back.Ok ? PageResult.Redirect(Address, "tidyup.undone")
                : back.Error!.Code == "merchant.used_since" ? PageResult.Redirect(Address, "err.merchant.used_since")
                : back.Error.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.undone_gone") : PageResult.Fail(back.Error);
        }
        if (c.Query("again") is { Length: > 0 } key)
        {
            var again = await c.Run(apart, new TidyNamesApart(key, true));
            return again.Ok ? PageResult.Redirect(Address, "tidyup.undone") : again.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.undone_gone") : PageResult.Fail(again.Error);
        }
        switch (form.Get("do"))
        {
            case "ask":
            {
                var started = await c.Run(ask, new None());
                if (started.Ok) return PageResult.Redirect(Address + "?job=" + started.Value.ToString("D"));
                return started.Error!.Code == AiCodes.Off ? PageResult.Redirect(AiCard.Address + "?next=" + Uri.EscapeDataString(Address), "tidyup.ai_off") : PageResult.Fail(started.Error);
            }
            case "apart": return await Apart(c, apart, form.Get("key"));
            default:
            {
                // each box holds the group and how it looked, so that what the person saw is what happens
                var items = form.GetAll("take").Select(x => x.Split('|')).Where(x => x.Length == 2).Select(x => new TidyNameItem(x[0], x[1])).ToList();
                if (items.Count == 0) return PageResult.Redirect(Address, "tidyup.none_ticked");
                var taken = await c.Run(take, new TidyNamesTake(items));
                return taken.Ok ? PageResult.Redirect(Address + "?done=1") : Refused(taken.Error!);
            }
        }
    }

    internal static PageResult Refused(Error error) => error.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.names_gone") : PageResult.From(error);

    internal static async ValueTask<PageResult> Apart(PageContext c, KeepTidyNamesApart apart, string key)
    {
        var kept = await c.Run(apart, new TidyNamesApart(key));
        return kept.Ok ? PageResult.Redirect(Address, "tidyup.names_apart", action: new HintAction(Address + "?again=" + key, "contracts.back", Post: true))
            : kept.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.names_gone") : PageResult.Fail(kept.Error);
    }

    public override void Define(PageBody page)
    {
        page.Title("tidyup.title").Layout("stack").HeadUnseen();
        page.Add(new Piece((ref Html h) => { h.Use(TidyWords.Css); h.Use(TidyWords.Js); }));
        page.Add(new El(Tag.Div, new OrderCapsule("tidyup")).Class("tu-top"));
        page.Add(TidyWords.Top(Address, _view.InAll, _view.InAll == 1 ? "tidyup.head_name" : "tidyup.head_names", _view.Version, _admin,
            _write ? new Form(Address, new Button("tidyup.names_ai", ButtonKind.Tonal) { IconName = Ic.Spark, Name = "do", Value = "ask", Size = ButtonSize.Small }) { Layout = "" } : null));
        if (_done && _write && _view.Steps.Count > 0) page.Add(new Piece((ref Html h) => Last(ref h, _view.Steps[0])));
        if (_job is { View: not { State: "done" } } running) page.Add(JobAddress.Region(running.Id, running.View, Address, Address));
        else if (_job is { View.Result: TidyOffered { Count: 0 } }) page.Add(Notice.Info("tidyup.names_ai_none"));
        if (_view.Groups.Count == 0)
        {
            if (_job is not { View.State: "running" }) page.Add(new Card(null, new EmptyState(Ic.Check, "tidyup.none.names_title", "tidyup.none.names")));
        }
        else
        {
            page.Add(_view.Version == 2 ? new NameCards(_view.Groups, _write) : new NameRows(_view.Groups, _write));
            if (_view.InAll > _view.Groups.Count) page.Add(new Muted(new Say("tidyup.names_shown", ("n", TidyWords.Number(_view.Groups.Count)), ("of", TidyWords.Number(_view.InAll)))));
        }
        if (_write && _view.Steps.Count > 0)
            page.Add(new Card("tidyup.names_last", new RowList(_view.Steps.Select(s => new ListRow(new Lead(Ic.Check), new Piece((ref Html w) => w.Text(Name(w, s))), new Piece((ref Html w) => w.Text(Texts(w, s.Texts))),
                new PostButton(Address + "?undo=" + s.Id.ToString("D"), "common.undo") { IconName = Ic.Refresh, Mini = true })))));
    }

    private static string Name(in Html h, TidyNameStep s) => s.Merchants == 1 ? s.Name : h.Plain("tidyup.merchants_n").Replace("{n}", TidyWords.Number(s.Merchants), StringComparison.Ordinal);

    internal static string Texts(in Html h, int n) => h.Plain(n == 1 ? "tidyup.text_one" : "tidyup.texts_n").Replace("{n}", TidyWords.Number(n), StringComparison.Ordinal);

    internal static string Line(in Html h, MerchantGroup g) => Texts(h, g.Names.Count) + " · " + TidyWords.Count(h, (int)g.Bookings);

    /// <summary>Why these are proposed: the same words, the AI, or a merchant there is already.</summary>
    internal static string Why(MerchantGroup g) => g.Merchant is not null ? "tidyup.why_known" : g.ByAi ? "tidyup.by_ai" : "tidyup.why_words";

    private static void Last(ref Html h, TidyNameStep step)
    {
        h.Open(Tag.Div); h.Class("tu-last"u8); h.Set(Attr.Role, "status");
        h.Open(Tag.Span); h.Class("tu-ok"u8); Icon.Write(ref h, Ic.Check); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("tu-said"u8);
        h.Open(Tag.B); h.Text(Name(h, step)); h.Close(Tag.B); h.Open(Tag.Small); h.T("tidyup.names_done"); h.Close(Tag.Small);
        h.Close(Tag.Span);
        new PostButton(Address + "?undo=" + step.Id.ToString("D"), "common.undo") { IconName = Ic.Refresh, Mini = true }.Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>The bank's texts of a group, each a small tile with how often it stands on a booking.</summary>
    internal static void Tiles(ref Html h, MerchantGroup g, int most)
    {
        h.Open(Tag.Span); h.Class("tu-tiles"u8);
        foreach (var n in g.Names.Take(most))
        {
            h.Open(Tag.Span); h.Open(Tag.Span); h.Text(n.Example); h.Close(Tag.Span); h.Open(Tag.Small); h.Text(n.Count.ToString(CultureInfo.InvariantCulture) + "×"); h.Close(Tag.Small); h.Close(Tag.Span);
        }
        if (g.Names.Count > most) { h.Open(Tag.Span); h.Text("+" + (g.Names.Count - most).ToString(CultureInfo.InvariantCulture)); h.Close(Tag.Span); }
        h.Close(Tag.Span);
    }
}

/// <summary>Version 1: one list, everything ticked, one key for all that is.</summary>
internal sealed class NameRows(IReadOnlyList<MerchantGroup> groups, bool write) : IComponent
{
    private const string FormId = "tidy-names";

    public void Write(ref Html h)
    {
        if (write)
            new Form(TidyNamesPage.Address, new HiddenField("do", "take"), new Piece((ref Html w) =>
            {
                w.Open(Tag.Button); w.Class("btn"u8); w.Class("ghost"u8); w.Class("sm"u8); w.Set(Attr.Type, "button"); w.Set(Attr.Id, "tu-all");
                Icon.WriteSmall(ref w, "check-all"); w.Open(Tag.Span); w.T("tidyup.none_chosen"); w.Close(Tag.Span); w.Close(Tag.Button);
                new Button("tidyup.names_take") { IconName = Ic.Check }.Write(ref w);
            })) { Layout = "tu-bar tu-take", Id = FormId }.Write(ref h);
        h.Open(Tag.Section); h.Class("tu-part"u8);
        h.Open(Tag.Ul); h.Class("tu-rows"u8); h.Class("tu-offers"u8); h.Class("tu-names"u8);
        foreach (var g in groups)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Label);
            if (write) { h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "take"); h.Set(Attr.FormId, FormId); h.Set(Attr.Value, g.Key + "|" + g.Stamp); h.Flag(Attr.Checked); }
            h.Open(Tag.Span); h.Class("tu-what"u8);
            h.Open(Tag.B); h.Text(g.Name); h.Close(Tag.B);
            h.Open(Tag.Small); h.Text(TidyNamesPage.Line(h, g)); h.Close(Tag.Small);
            h.Open(Tag.Small); h.T(TidyNamesPage.Why(g)); h.Close(Tag.Small);
            h.Close(Tag.Span);
            TidyNamesPage.Tiles(ref h, g, 6);
            h.Close(Tag.Label);
            if (write) new LinkButton(TidyNamePage.Href(g.Key), "tidyup.change", ButtonKind.Quiet) { IconName = Ic.Edit, Size = ButtonSize.Small, Dialog = true }.Write(ref h);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Section);
    }
}

/// <summary>Version 2: a card for each group with its texts and its keys.</summary>
internal sealed class NameCards(IReadOnlyList<MerchantGroup> groups, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("tu-cards"u8);
        foreach (var g in groups)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Div); h.Class("tu-card-head"u8);
            h.Open(Tag.B); h.Text(g.Name); h.Close(Tag.B); h.Open(Tag.Span); h.Close(Tag.Span);
            h.Open(Tag.Small); h.Text(TidyNamesPage.Line(h, g)); h.Text(" · "); h.T(TidyNamesPage.Why(g)); h.Close(Tag.Small);
            h.Close(Tag.Div);
            TidyNamesPage.Tiles(ref h, g, 8);
            if (write)
            {
                h.Open(Tag.Div); h.Class("tu-card-keys"u8);
                new Form(TidyNamesPage.Address, new HiddenField("take", g.Key + "|" + g.Stamp), new Button("tidyup.names_take", ButtonKind.Tonal) { IconName = Ic.Check, Size = ButtonSize.Small }) { Layout = "" }.Write(ref h);
                new LinkButton(TidyNamePage.Href(g.Key), "tidyup.change", ButtonKind.Quiet) { IconName = Ic.Edit, Size = ButtonSize.Small, Dialog = true }.Write(ref h);
                new Form(TidyNamesPage.Address, new HiddenField("do", "apart"), new HiddenField("key", g.Key), new Button("tidyup.names_no", ButtonKind.Quiet) { IconName = Ic.X, Size = ButtonSize.Small }) { Layout = "" }.Write(ref h);
                h.Close(Tag.Div);
            }
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}

/// <summary>One group before it is put together: its name, and which of the bank's texts belong to it. "Nicht derselbe" ends the proposal.</summary>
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
        if (form.Get("do") == "apart") return await TidyNamesPage.Apart(c, apart, key);
        var taken = await c.Run(take, new TidyNamesTake([new TidyNameItem(key, form.Get("stamp"), form.Get("name") is { Length: > 0 } name ? name : null, form.GetAll("names"))]));
        // from the dialog the page below stays as it is, so the way back is in the message
        return taken.Ok ? PageResult.Redirect(TidyNamesPage.Address, "tidyup.names_done", action: new HintAction(TidyNamesPage.Address + "?undo=" + taken.Value.Step.ToString("D"), "contracts.back", Post: true)) : taken.Error!.Code == "merchant.holds" ? PageResult.Again(taken.Error) : TidyNamesPage.Refused(taken.Error);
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
