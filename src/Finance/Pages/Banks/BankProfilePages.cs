using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Banks;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The person's own application at Enable Banking (PAGES.md): its id, its private key and its environment, with the three steps to make one at the provider and the address to register there. The key is sealed by the server and never comes back;
/// the person confirms it is them first (AUTH-15, declared by <see cref="SaveBankProfile"/>), so what was typed but the key waits for them across the confirm page. Without script the key is pasted; with script a file of it may be chosen.
/// </summary>
[Page("/settings/banks/profile", FinanzenHost.Perm.Write, MaxBody = 16 * 1024, KeepOnStepUp = ["appId", "environment"])]
public sealed class BankProfilePage(ReadBanks read, SaveBankProfile save, TimeProvider time) : Page
{
    private ProfileView _profile = null!;
    private IComponent? _confirm;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _profile = result.Value.Profile;
        _confirm = BankPageParts.ConfirmFirst(c, time, "bank.key");
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(save, new ProfileRequest(form.Get("appId"), form.Get("privateKey"), form.Get("environment")));
        return done.Ok ? PageResult.Redirect("/settings/banks", "banks.app.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        List<IComponent> body = [];
        if (_confirm is not null) body.Add(_confirm);
        body.Add(new El(Tag.H3, new T("banks.app.steps_title")).Class("section-title"));
        body.Add(new El(Tag.Ol, new El(Tag.Li, new T("banks.app.step1")), new El(Tag.Li, new T("banks.app.step2")), new El(Tag.Li, new T("banks.app.step3"))).Class("steps-text"));
        body.Add(_profile.RedirectUrl.Length > 0 ? new CopyText(_profile.RedirectUrl) : new Notice("warn", new T("banks.app.redirect_missing")));
        body.Add(new Form("/settings/banks/profile",
            new FormControl("appId", "banks.app.id", Form, maxLength: 100, start: _profile.AppId ?? "").Required().Autofocus().Raw(),
            new FormControl("privateKey", "banks.app.key", Form, ControlKind.Multiline, 0).NoEcho().Hint("banks.app.key_hint").Raw(),
            new FormSelect("environment", "banks.app.env", Form, [new Choice("sandbox", "banks.env.sandbox"), new Choice("production", "banks.env.production")], _profile.Environment ?? "sandbox")) { Id = id });
        page.Title("banks.app.title").AddDialog(new DialogCard("banks.app.title", "/settings/banks", [.. body], [],
            [new LinkButton("/settings/banks", "common.cancel", ButtonKind.Quiet), new Button("common.save", ButtonKind.Primary) { FormId = id }], 'l'));
    }
}

/// <summary>The question before the application and its key are removed; refused while a bank is still connected through it.</summary>
[Page("/settings/banks/profile/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BankProfileDeletePage(DeleteBankProfile delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new None());
        if (done.Ok) return PageResult.Redirect("/settings/banks", "banks.app.removed");
        return done.Error!.Code == "bank.has_connections" ? PageResult.Redirect("/settings/banks", "err.bank.has_connections") : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("banks.app.remove_title").AddDialog(new Confirm("banks.app.remove_title", "banks.app.remove_text", null, null, "banks.app.remove", "/settings/banks/profile/delete", "/settings/banks"));
}
