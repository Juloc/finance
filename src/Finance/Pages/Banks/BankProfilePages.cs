using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Banks;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The person's own application at Enable Banking (PAGES.md): its id, its private key and its environment, with the three steps to make one at the provider and the address to register there. The key is sealed by the server and never comes back;
/// the person confirms it is them (AUTH-15, declared by <see cref="SaveBankProfile"/>) and the post is run again after the proof, so one press is enough (the base's resume, the key waits in the server's memory only). Without script the key is pasted; with script a file of it may be chosen.
/// </summary>
[Page("/settings/banks/profile", FinanzenHost.Perm.Write, MaxBody = 16 * 1024)]
public sealed class BankProfilePage(ReadBanks read, SaveBankProfile save) : Page
{
    private ProfileView _profile = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _profile = result.Value.Profile;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(save, new ProfileRequest(form.Get("appId"), form.Get("privateKey"), form.Get("environment")));
        return done.Ok ? PageResult.Redirect("/settings/banks", "banks.app.saved") : PageResult.From(done.Error!);
    }

    private static readonly Attr DataRefused = Attr.Data("refused"), DataMax = Attr.Data("max"), Accept = Attr.Of("accept");

    /// <summary>The most a key file may be (a 4096-bit key as PEM is about 3.3 KiB); the script refuses a larger one, and the field's own limit still holds on the server.</summary>
    private const int MaxKeyFile = 32 * 1024;

    /// <summary>
    /// The file choice beside the text box (BankProfileKey.js): the browser reads the chosen file into the text box, so the key travels in the one field, as pasted text does, and the file is never sent or stored. The base's <c>Form</c> cannot send
    /// <c>multipart/form-data</c>,. The control has no name (it is never posted) and is left out without script (BankProfilePage.css), where pasting remains.
    /// </summary>
    private static void KeyFilePicker(ref Html h)
    {
        h.Use("p/BankProfileKey.js"); h.Use("p/BankProfilePage.css");
        h.Open(Tag.Div); h.Class("key-file"u8); h.Set(Attr.Id, "key-file"); h.Set(DataMax, MaxKeyFile.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.AttrT(DataRefused, "banks.app.key_file_refused");
        h.Open(Tag.Label); h.Set(Attr.For, "key-file-input"); h.T("banks.app.key_file"); h.Close(Tag.Label);
        h.Open(Tag.Input); h.Set(Attr.Id, "key-file-input"); h.Set(Attr.Type, "file"); h.Set(Accept, ".pem,.key,.txt,application/x-pem-file");
        h.Open(Tag.P); h.Class("field-error"u8); h.Set(Attr.Role, "alert"); h.Flag(Attr.Hidden); h.Close(Tag.P);
        h.Close(Tag.Div);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        IComponent address = _profile.RedirectUrl.Length > 0 ? new CopyText(_profile.RedirectUrl) : new Notice("warn", new T("banks.app.redirect_missing"));
        List<IComponent> body =
        [
            new Card("banks.app.steps_title", new Muted(new T("banks.app.intro")), new El(Tag.Ol, new El(Tag.Li, new T("banks.app.step1")), new El(Tag.Li, new T("banks.app.step2"), address), new El(Tag.Li, new T("banks.app.step3"))).Class("steps-text")),
        ];
        body.Add(new Form("/settings/banks/profile", new FormGrid(
            new FormControl("appId", "banks.app.id", Form, maxLength: 100, start: _profile.AppId ?? "").Required().Autofocus().Raw(),
            new FormSelect("environment", "banks.app.env", Form, [new Choice("sandbox", "banks.env.sandbox"), new Choice("production", "banks.env.production")], _profile.Environment ?? "sandbox") { Dropdown = true },
            new FormWide(new FormControl("privateKey", "banks.app.key", Form, ControlKind.Multiline, 0).NoEcho().Hint("banks.app.key_hint").Raw()),
            new FormWide(new Piece(KeyFilePicker)))) { Id = id });
        page.Title("banks.app.title").AddDialog(new DialogCard("banks.app.title", "/settings/banks", [new El(Tag.Div, [.. body]).Class("stack")], [],
            [new LinkButton("/settings/banks", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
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
        page.Title("banks.app.remove_title").AddDialog(new Confirm("banks.app.remove_title", "banks.app.remove_text", null, null, "banks.app.remove", "/settings/banks/profile/delete", "/settings/banks") { IconName = Ic.Trash });
}
