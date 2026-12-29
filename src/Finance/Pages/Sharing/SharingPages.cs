using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Logic;
using Finance.Services;
using Finance.Shares;

namespace Finance.Pages;

/// <summary>
/// Einstellungen › Teilen (PAGES.md, ARCHITECTURE 17): the invitations that are open for the person with Annehmen and Ablehnen, "Von mir geteilt" (account, person, mode, Entfernen) and "Mit mir geteilt" (account, owner, mode, Verlassen).
/// Annehmen sends the mode the card showed; when the owner changed it meanwhile the answer is one quiet toast and the page reads the invitation again with the new mode. One trip for the page (<see cref="ReadShares"/>).
/// </summary>
[Page("/settings/sharing", FinanzenHost.Perm.Read, MaxBody = 4096)]
public sealed class SharingPage(ReadShares read, AcceptShare accept, LeaveShare leave, RaiseShare raise, LowerShare lower, Finance.Banks.BankPictures pictures) : Page
{
    private SharesView _view = new([], [], []);
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("account"), out var account)) return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        switch (form.Get("do"))
        {
            case "accept":
                var yes = await c.Run(accept, new ShareAnswer(account, form.Get("mode")));
                // the mode changed meanwhile: nothing was accepted, the page shows the new mode and asks again
                return yes.Ok ? PageResult.Redirect("/settings/sharing", "share.accepted")
                    : yes.Error!.Code == SharesLogic.Changed.Code ? PageResult.Redirect("/settings/sharing", "err.share.changed") : PageResult.Fail(yes.Error);
            case "decline":
                var no = await c.Run(leave, new ById(account));
                return no.Ok ? PageResult.Redirect("/settings/sharing", "share.declined") : PageResult.Fail(no.Error!);
            case "raise" or "lower" when Guid.TryParse(form.Get("person"), out var person):
                var set = form.Get("do") == "raise" ? await c.Run(raise, new ShareRef(account, person)) : await c.Run(lower, new ShareRef(account, person));
                return set.Ok ? PageResult.Redirect("/settings/sharing", "share.mode_set") : PageResult.Fail(set.Error!);
            default:
                return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("sharing.title").Sub("sharing.sub").Back("/settings").Layout("stack");
        if (_view.Given.Count == 0 && _view.Received.Count == 0 && _view.Incoming.Count == 0)
        {
            page.Add(new EmptyState(Ic.User, "share.empty_title", "share.empty_text", "/accounts", "share.to_accounts", Ic.List));
            return;
        }
        if (_view.Incoming.Count > 0) page.Add(new ResultPart("share.invitations", PartRow.Rows(_view.Incoming.Select(Invitation))) { Bare = true });
        if (_view.Given.Count > 0) page.Add(new ResultPart("share.given", PartRow.Rows(_view.Given.Select(Given), two: true)) { Bare = true });
        if (_view.Received.Count > 0) page.Add(new ResultPart("share.received", PartRow.Rows(_view.Received.Select(Received), two: true)) { Bare = true, Right = new T("share.not_counted") });
    }

    private PartRow Invitation(InvitationDto i) => new(new Avatar(i.Owner) { IconName = Ic.User, Cat = 4 }, new Text(i.Account),
        new Piece((ref Html h) => { h.T("share.invites_short", ("owner", i.Owner)); h.Text(" · "); h.T("share.mode." + i.Mode); }),
        _write ? new Piece((ref Html h) =>
        {
            new PostButton("/settings/sharing", "share.accept") { Kind = ButtonKind.Tonal, IconName = Ic.Check, Fields = [("do", "accept"), ("account", i.AccountId.ToString()), ("mode", i.Mode)] }.Write(ref h);
            new PostButton("/settings/sharing", "share.decline") { IconName = Ic.X, Fields = [("do", "decline"), ("account", i.AccountId.ToString())] }.Write(ref h);
        }) : null) { Keys = true };

    private PartRow Given(ShareDto s) => new(new Avatar(s.Person) { IconName = Ic.User, Cat = 2 }, new Piece((ref Html h) => AccountMark.Line(ref h, _view.Faces.GetValueOrDefault(s.AccountId), s.Account, pictures)),
        new Piece((ref Html h) => { h.Text(s.Person); h.Text(" · "); h.T("share.mode." + s.Mode); if (s.State == "invited") { h.Text(" · "); h.T("share.invited_state"); } }),
        _write ? new Piece((ref Html h) => ShareRows.Actions(ref h, "/settings/sharing", s, "/settings/sharing")) : null) { Keys = true };

    private PartRow Received(ReceivedDto r) => new(new Avatar(r.Owner) { IconName = Ic.User, Cat = 6 }, new Text(r.Account),
        new Piece((ref Html h) => { h.T("share.shared_by", ("owner", r.Owner)); h.Text(" · "); h.T("share.mode." + r.Mode); }),
        _write ? new Piece((ref Html h) => new LinkButton($"/settings/sharing/{r.AccountId}/leave", "share.leave", ButtonKind.Quiet) { IconName = Ic.X }.Write(ref h)) : null) { Keys = true };
}

/// <summary>What a share row of the owner offers, in the settings and in the dialog of the account: the other mode (the raise asks the person again, the lowering never does) and taking back.</summary>
internal static class ShareRows
{
    public static void Actions(ref Html h, string action, ShareDto s, string back)
    {
        var raise = s.Mode == Narrowing.Viewer;
        new Menu("share.rights", MenuItem.Post(raise ? "share.raise" : "share.lower", action, raise ? Ic.Edit : Ic.Eye, false, ("do", raise ? "raise" : "lower"), ("account", s.AccountId.ToString()), ("person", s.PersonId.ToString())),
            MenuItem.Separator(),
            MenuItem.Link("share.remove", $"/settings/sharing/{s.AccountId}/{s.PersonId}/remove", Ic.Trash, danger: true)).Write(ref h);
    }
}

/// <summary>Takes a share back (or an invitation), after one question: the person no longer sees the account, and what they booked there stays on it.</summary>
[Page("/settings/sharing/{account:guid}/{person:guid}/remove", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class ShareRemovePage(ReadShares read, RevokeShare revoke) : Page
{
    private ShareDto? _share;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _share = result.Value.Given.FirstOrDefault(s => s.AccountId == c.RouteGuid("account") && s.PersonId == c.RouteGuid("person"));
        if (_share is null) c.Fail(Error.NotFound());
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(revoke, new ShareRef(c.RouteGuid("account") ?? Guid.Empty, c.RouteGuid("person") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/settings/sharing", "share.removed") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("share.remove_title").AddDialog(new Confirm("share.remove_title", "share.remove_text", "person", _share!.Person, "share.remove", $"/settings/sharing/{_share.AccountId}/{_share.PersonId}/remove", "/settings/sharing") { IconName = Ic.Trash });
}

/// <summary>Leaving a share that was accepted, after one question: the person sees the account no more, and what they booked there stays on it.</summary>
[Page("/settings/sharing/{account:guid}/leave", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class ShareLeavePage(ReadShares read, LeaveShare leave) : Page
{
    private ReceivedDto? _share;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _share = result.Value.Received.FirstOrDefault(s => s.AccountId == c.RouteGuid("account"));
        if (_share is null) c.Fail(Error.NotFound());
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(leave, new ById(c.RouteGuid("account") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/settings/sharing", "share.left") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("share.leave_title").AddDialog(new Confirm("share.leave_title", "share.leave_text", "account", _share!.Account, "share.leave", $"/settings/sharing/{_share.AccountId}/leave", "/settings/sharing") { IconName = Ic.Trash });
}

/// <summary>
/// "Teilen …" in the menu of an account the person owns (PAGES.md): who has it with their rights (the raise to "Schreiben" and the invitation ask the person again, AUTH-15), and at the foot "Person einladen" by the exact sign-in name.
/// An unknown name is one sentence that does not say whether the name exists (17.3). What "Schreiben" allows is one quiet line under the list.
/// </summary>
[Page("/accounts/{id:guid}/share", FinanzenHost.Perm.Write, MaxBody = 4096, NeverFramed = true)]      // it hands access to another person: never in a frame, not even the hub's (SEC-01)
public sealed class ShareDialogPage(ReadAccountShares read, InviteToShare invite, RaiseShare raise, LowerShare lower) : Page
{
    private IReadOnlyList<ShareDto> _shares = [];
    private Guid _account;

    public override async ValueTask Load(PageContext c)
    {
        _account = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(read, new ById(_account));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _shares = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var account = c.RouteGuid("id") ?? Guid.Empty;
        var here = $"/accounts/{account}/share";
        switch (form.Get("do"))
        {
            case "raise" or "lower" when Guid.TryParse(form.Get("person"), out var person):
                var set = form.Get("do") == "raise" ? await c.Run(raise, new ShareRef(account, person)) : await c.Run(lower, new ShareRef(account, person));
                return set.Ok ? PageResult.Redirect(here, "share.mode_set") : PageResult.Fail(set.Error!);
            case "invite" or "":
                var sent = await c.Run(invite, new ShareInvite(account, form.Get("person"), form.Get("mode")));
                return sent.Ok ? PageResult.Redirect(here, "share.sent") : PageResult.Again(sent.Error!);
            default:
                return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        }
    }

    public override void Define(PageBody page)
    {
        const string id = "share-form";
        var back = "/accounts/" + _account;
        var rows = _shares.Count > 0
            ? new ResultPart("share.with", new RowList(_shares.Select(s => new ListRow(new Avatar(s.Person) { IconName = Ic.User, Cat = 2 }, new Text(s.Person),
                new Piece((ref Html h) => { h.T("share.mode." + s.Mode); if (s.State == "invited") { h.Text(" · "); h.T("share.invited_state"); } }),
                new RowEnd(new Piece((ref Html h) => ShareRows.Actions(ref h, $"/accounts/{_account}/share", s, back)))))) { Variant = ListVariant.Tray }) { Bare = true }
            : (IComponent)new Card("share.with", new Muted("share.none"));
        page.Title("menu.share").AddDialog(new DialogCard("menu.share", back,
            [new El(Tag.Div, rows, new Card("share.invite",
             new Form($"/accounts/{_account}/share", new HiddenField("do", "invite"), new FormGrid(
                new FormControl("person", "share.person", Form, maxLength: 100).Required().Hint("share.person_hint"),
                new FormSegmented("mode", "share.rights", Form, [new Choice(Narrowing.Viewer, "share.mode.viewer"), new Choice(Narrowing.Editor, "share.mode.editor")], Narrowing.Viewer),
                new Muted("share.edit_note"))) { Id = id })).Class("stack")],
            [], [new LinkButton(back, "share.done", ButtonKind.Quiet) { IconName = Ic.Check }, new Button("share.send", ButtonKind.Primary) { IconName = Ic.Plus, FormId = id }], 'l'));
    }
}
