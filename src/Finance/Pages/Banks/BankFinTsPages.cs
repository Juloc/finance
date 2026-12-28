using Base.Core;
using Base.Ui;
using Finance.Banks;
using Finance.Banks.FinTs;
using Finance.Services;

namespace Finance.Pages;

/// <summary>Where a FinTS answer leads: the TAN when the bank wants one, the choice of the accounts when the connection waits for it, else the list.</summary>
internal static class FinTsNext
{
    /// <summary>The query that keeps the guided setup's step in the address ("" when the pages were not opened from it).</summary>
    public static string Query(string? key) => key is null ? "" : "?setup=" + Uri.EscapeDataString(key);

    public static PageResult Of(FinTsAnswer answer, string hint, string? key = null) =>
        answer.Challenge is not null ? PageResult.Redirect($"/settings/banks/{answer.Id}/tan" + Query(key))
        : answer.Connection is { } c && BankConcern.Unchosen(c) ? PageResult.Redirect($"/settings/banks/choose/{answer.Id}" + Query(key))
        : PageResult.Redirect(key is null ? BankLinks.Page(answer.Id) : Base.Web.SetupFrame.AfterStep(key), hint);
}

/// <summary>What a FinTS form says about its tries before it is sent (the counter is read, not used), and the button that stays shut when none is left.</summary>
internal static class AttemptNotes
{
    public static IComponent[] Of(AttemptNote? note, TimeProvider time)
    {
        List<IComponent> parts = [];
        if (note is null) return [];
        if (note.PinRefused) parts.Add(new Notice("", new T("banks.fints.refused")));
        if (note.Again is { } again)
            // the time of day in the person's zone (the server runs in UTC: 11:35 here was 12:35 for the owner, 15 Dec)
            parts.Add(new Notice("", new Piece((ref Html w) =>
            {
                Span<char> b = stackalloc char[8];
                w.T("banks.fints.limit_none", ("time", new string(b[..Format.Clock(b, again, w.Context.Zone)])));
            })));
        else if (note.Left > 0)
            parts.Add(new Muted(new T(note.Left == 1 ? "banks.fints.limit_one" : "banks.fints.limit_two")));
        return [.. parts];
    }

    /// <summary>The submit button; shut (and still a button, so the page reads the same) while no try is left.</summary>
    public static IComponent Submit(string labelKey, string formId, AttemptNote? note)
    {
        if (note?.Again is null) return new Button(labelKey, ButtonKind.Primary) { IconName = Ic.Check, FormId = formId };
        return new El(Tag.Button, new T(labelKey)).Class("btn").Class("go").Set(Attr.Type, "submit").Set(Attr.FormId, formId).Flag(Attr.Disabled);
    }
}

/// <summary>Connecting the FinTS bank with a login and a PIN (PAGES.md). Both go into the sealed secret and into the bank's client and nowhere else; the person confirms first (AUTH-15). The bank is asked while the page waits, and says so.</summary>
[Page("/settings/banks/fints", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BankFinTsPage(ConnectFinTs connect, ReadFinTsLimit limit, TimeProvider time) : Page
{
    private AttemptNote? _note;
    private string? _key;      // the guided setup's step this page was opened from (?setup=)

    public override async ValueTask Load(PageContext c)
    {
        _key = Base.Web.SetupFrame.From(c);
        var read = await c.Run(limit, new FinTsLimitQuery("connect", Guid.Empty));
        if (read.Ok) _note = read.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _key = Base.Web.SetupFrame.From(c);
        var answer = await c.Run(connect, new FinTsConnectRequest(form.Get("login"), form.Get("pin"), form.Get("tanMedium") is { Length: > 0 } medium ? medium : null));
        if (answer.Ok) return FinTsNext.Of(answer.Value, "banks.choose.renewed", _key);
        // the limit hit by a race: back to the form, which now says when it is possible again (not the bare error page)
        return answer.Error!.Kind == ErrorKind.TooMany ? PageResult.Again(answer.Error) : PageResult.From(answer.Error);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        List<IComponent> body = [];
        body.Add(new Muted(new T("banks.fints.text")));
        body.AddRange(AttemptNotes.Of(_note, time));
        body.Add(new Form("/settings/banks/fints" + FinTsNext.Query(_key),
            new FormControl("login", "banks.fints.login", Form, maxLength: 100).Required().Autofocus().Raw().Hints("off"),
            new FormControl("pin", "banks.fints.pin", Form, ControlKind.Password, 100).Required().NoEcho().Hints("off"),
            new FormControl("tanMedium", "banks.fints.medium", Form, maxLength: 100).Hint("banks.fints.medium_hint").Raw().Hints("off"),
            // the bank is asked and may take a while: the sentence holds its room from the start and shows when the form is sent
            new El(Tag.Div, new Notice("", new T("banks.fints.asking"))).Class("bank-asking")) { Id = id });
        page.Title("banks.fints.title").AddDialog(new DialogCard("banks.fints.title", BankLinks.All, [new El(Tag.Div, [.. body]).Class("stack")], [],
            [new LinkButton(BankLinks.All, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, AttemptNotes.Submit(_key is null ? "banks.fints.connect" : "guide.save_next", id, _note)], 's'));
    }
}

/// <summary>A new PIN for a FinTS bank (after a wrong one, or one changed at the bank): the connection is read at once afterwards.</summary>
[Page("/settings/banks/{id:guid}/pin", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BankPinPage(ChangeFinTsPin change, ReadFinTsLimit limit, TimeProvider time) : Page
{
    private AttemptNote? _note;
    private Guid _id;

    public override async ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        var read = await c.Run(limit, new FinTsLimitQuery("pin", _id));
        if (read.Ok) _note = read.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(change, new BankPin(c.RouteGuid("id") ?? Guid.Empty, new PinRequest(form.Get("pin"))));
        if (done.Ok) return PageResult.Redirect(BankLinks.Page(c.RouteGuid("id") ?? Guid.Empty), "banks.fints.pin_saved");
        return done.Error!.Kind == ErrorKind.TooMany ? PageResult.Again(done.Error) : PageResult.From(done.Error);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        List<IComponent> body = [];
        body.Add(new Muted(new T("banks.fints.pin_text")));
        body.AddRange(AttemptNotes.Of(_note, time));
        body.Add(new Form("", new FormControl("pin", "banks.fints.pin", Form, ControlKind.Password, 100).Required().Autofocus().NoEcho().Hints("off")) { Id = id });
        page.Title("banks.fints.pin_title").AddDialog(new DialogCard("banks.fints.pin_title", BankLinks.Page(_id), [new El(Tag.Div, [.. body]).Class("stack")], [],
            [new LinkButton(BankLinks.Page(_id), "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, AttemptNotes.Submit("common.save", id, _note)], 's'));
    }
}

/// <summary>A fresh login for a FinTS bank, like the first connect: the person confirms in the bank's app, then the connection is read again. The accounts and their links stay.</summary>
[Page("/settings/banks/{id:guid}/relogin", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BankReloginPage(ReloginFinTs relogin, ReadFinTsLimit limit, TimeProvider time) : Page
{
    private AttemptNote? _note;
    private Guid _id;

    public override async ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        var read = await c.Run(limit, new FinTsLimitQuery("pin", _id));
        if (read.Ok) _note = read.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(relogin, new BankPin(id, new PinRequest(form.Get("pin"))));
        if (done.Ok) return done.Value.Challenge is not null ? PageResult.Redirect($"/settings/banks/{id}/tan") : PageResult.Redirect(BankLinks.Page(id), "banks.fints.relogin_done");
        return done.Error!.Kind == ErrorKind.TooMany ? PageResult.Again(done.Error) : PageResult.From(done.Error);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        List<IComponent> body = [];
        body.Add(new Muted(new T("banks.fints.relogin_text")));
        body.AddRange(AttemptNotes.Of(_note, time));
        body.Add(new Form("", new FormControl("pin", "banks.fints.pin", Form, ControlKind.Password, 100).Required().Autofocus().NoEcho().Hints("off")) { Id = id });
        page.Title("banks.action.relogin").AddDialog(new DialogCard("banks.action.relogin", BankLinks.Page(_id), [new El(Tag.Div, [.. body]).Class("stack")], [],
            [new LinkButton(BankLinks.Page(_id), "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, AttemptNotes.Submit("banks.action.relogin", id, _note)], 's'));
    }
}

/// <summary>
/// The bank wants a TAN (PAGES.md): the text the bank sent and a field for the code, or, for an approval in the bank's app, a wait the server keeps by asking the bank itself (<see cref="ApprovalWaits"/>), live on the page. The challenge is parked
/// on the server, so this works from another device too. Without script the page is the same, with "Jetzt prüfen" for the approval and a plain refresh of the page.
/// </summary>
[Page("/settings/banks/{id:guid}/tan", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BankTanPage(ReadFinTsTan read, SubmitFinTsTan submit, PollFinTs poll, CancelFinTs cancel, ReadFinTsLimit limit, TimeProvider time) : Page
{
    private AttemptNote? _note;
    private TanState _state = null!;
    private Guid _id;
    private string? _key;      // the guided setup's step (?setup=), kept through the TAN

    public override async ValueTask Load(PageContext c)
    {
        _key = Base.Web.SetupFrame.From(c);
        _id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(read, new ById(_id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _state = result.Value;
        var left = await c.Run(limit, new FinTsLimitQuery("tan", _id));
        if (left.Ok) _note = left.Value;
    }

    /// <summary>The TAN, one ask whether the approval was given, or giving the challenge up. A TAN that was refused stays on the page (the person may try again); anything that moved on leads to the next page.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // Post runs on a fresh page object without Load (PageHost.FinishPostAsync): the id comes from the route, not from a field Load set (BANKS-1)
        var _id = c.RouteGuid("id") ?? Guid.Empty;
        var key = Base.Web.SetupFrame.From(c);
        switch (form.Get("do"))
        {
            case "poll":
                var polled = await c.Run(poll, new ById(_id));
                return polled.Ok ? FinTsNext.Of(polled.Value, "banks.tan.done", key) : PageResult.Redirect($"/settings/banks/{_id}/tan" + FinTsNext.Query(key), "err." + polled.Error!.Code);
            case "cancel":
                var dropped = await c.Run(cancel, new ById(_id));
                return dropped.Ok ? PageResult.Redirect(BankLinks.Page(_id)) : PageResult.Fail(dropped.Error!);
            default:
                var sent = await c.Run(submit, new BankTan(_id, new TanRequest(form.Get("tan"))));
                if (sent.Ok) return FinTsNext.Of(sent.Value, "banks.tan.done", key);
                return sent.Error!.Fields is { Count: > 0 } || sent.Error.Code == FinTsFailure.TanRefused || sent.Error.Kind == ErrorKind.TooMany ? PageResult.Again(sent.Error) : PageResult.Fail(sent.Error);
        }
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var challenge = _state.Challenge;
        List<IComponent> body = [];
        if (challenge is null)
        {
            body.Add(new Notice("", new T("banks.tan.none")));
        }
        else
        {
            if (!challenge.Decoupled) body.AddRange(AttemptNotes.Of(_note, time));
            body.Add(new LiveRegion(ApprovalWaits.Region, $"/settings/banks/{_id}/tan/state", $"/api/live/bank/tan/{_id}", new TanText(challenge)));
            body.Add(challenge.Decoupled
                ? new Form($"/settings/banks/{_id}/tan" + FinTsNext.Query(_key), new HiddenField("do", "poll")) { Id = id, Layout = "" }
                : new Form($"/settings/banks/{_id}/tan" + FinTsNext.Query(_key), new FormControl("tan", "banks.tan.field", Form, maxLength: 40).Required().Autofocus().NoEcho().InputClass("code").Hints("one-time-code", "numeric")) { Id = id });
        }
        List<IComponent> end = [new LinkButton(BankLinks.Page(_id), "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }];
        if (challenge is not null) end.Add(challenge.Decoupled ? new Button("banks.tan.check", ButtonKind.Primary) { IconName = Ic.Check, FormId = id } : AttemptNotes.Submit("banks.tan.send", id, _note));
        List<IComponent> start = challenge is null ? [] : [new PostButton($"/settings/banks/{_id}/tan", "banks.tan.drop") { IconName = Ic.X, Fields = [("do", "cancel")], Mini = false, Kind = ButtonKind.QuietDanger }];
        page.Title("banks.tan.title").AddDialog(new DialogCard("banks.tan.title", BankLinks.Page(_id), [.. body], [.. start], [.. end], 's'));
    }
}

/// <summary>The words of a TAN challenge, as the bank sent them with the medium it announced, and for an approval in the app the line that the page goes on by itself.</summary>
internal sealed class TanText(ChallengeView challenge) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.P); h.Class("tan-text"u8); h.Text(challenge.Text); h.Close(Tag.P);
        if (challenge.Medium is { } medium) { new Muted(new Piece((ref Html mw) => { mw.T("banks.tan.medium", "medium", medium); })).Write(ref h); }
        if (challenge.Decoupled) new Notice("", new T("banks.tan.app")).Write(ref h);
    }
}

/// <summary>What the live region of the TAN page asks again when the server has asked the bank: the challenge as it is now, or that the bank has accepted.</summary>
[Part("/settings/banks/{id:guid}/tan/state", FinanzenHost.Perm.Read)]
public sealed class BankTanPart(ReadFinTsTan read) : Part
{
    private TanState _state = null!;
    private Guid _id;
    private string? _key;      // the guided setup's step (?setup=), kept through the TAN

    public override async ValueTask Load(PageContext c)
    {
        _key = Base.Web.SetupFrame.From(c);
        _id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(read, new ById(_id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _state = result.Value;
    }

    public override IComponent Define() => _state.Challenge is { } challenge
        ? new TanText(challenge)
        : new El(Tag.Div, new Notice("ok", new T("banks.tan.done")), new LinkButton(_state.Connection is { } c && BankConcern.Unchosen(c) ? $"/settings/banks/choose/{_id}" : BankLinks.Page(_id), "banks.tan.next", ButtonKind.Primary) { IconName = Ic.Right });
}
