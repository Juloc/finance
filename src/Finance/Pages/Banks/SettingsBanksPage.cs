using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Finance.Banks;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Einstellungen › Bankzugang (PAGES.md): what every bank needs, not the banks themselves: the way to them on Konten, the person's own Enable Banking application, the switch for reading in the background and, for an administrator, the
/// way to the installation's own settings of the banks (<see cref="BankInstallationPage"/>). The banks have one place, Konten and the page of each (<see cref="BankPlacePage"/>). One trip (<see cref="ReadBanks"/>).
/// </summary>
[Page("/settings/banks", FinanzenHost.Perm.Read)]
public sealed class SettingsBanksPage(ReadBanks read, SaveSettings save, VerifyBankProfile verify) : Page
{
    private BanksView _view = null!;
    private bool _write, _admin;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var banks = await c.Run(read, new None());
        if (!banks.Ok) { c.Fail(banks.Error!); return; }
        _view = banks.Value;
    }

    /// <summary>The switch of the person (<c>auto</c>) and the check of the application at the provider (<c>verify</c>).</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        switch (form.Get("do"))
        {
            case "auto":
                var saved = await c.Run(save, new SaveSettingsInput([SettingChange.Flag(BankSettings.AutoSync, form.Get(BankSettings.AutoSync) == "1")]));
                return saved.Ok ? PageResult.Redirect("/settings/banks", "banks.auto.saved") : PageResult.From(saved.Error!);
            case "verify":
                var checkedNow = await c.Run(verify, new None());
                // a key that does not open is entered again, so the way leads there and says why
                if (checkedNow.Error?.Code == BankService.KeyUnreadable.Code) return PageResult.Redirect("/settings/banks/profile", "err.bank.key_unreadable");
                return checkedNow.Ok ? PageResult.Redirect("/settings/banks", "banks.app.verified") : PageResult.Fail(checkedNow.Error!);
            default:
                return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        }
    }

    public override void Define(PageBody page)
    {
        var app = _view.Profile;
        page.Title("banks.title").Sub("banks.sub").Back("/settings").Layout("stack");
        page.Add(PartRow.Rows(
        [
            new PartRow(PartRow.Tile("bank", 5), new T("banks.yours"), new Piece((ref Html h) => { if (_view.Connections.Count > 0) h.Plural("banks.yours_count", _view.Connections.Count); else h.T("banks.empty.title"); h.Text(" · "); h.T("banks.yours_sub"); })) { Href = BankLinks.All },
            new PartRow(PartRow.Tile(Ic.Key, 2), new T("banks.app.title"), new Piece((ref Html h) => Application(ref h, app))) { Href = _write ? "/settings/banks/profile" : null },
            .. _admin ? [new PartRow(PartRow.Tile("sliders", 0), new T("banks.set.title"), new T("banks.set.sub")) { Href = BankInstallationPage.Address }] : Array.Empty<PartRow>(),
        ], two: !_admin));
        if (app.Active == false) page.Add(new Notice("warn", new T("banks.app.inactive")));
        page.Add(new Card(null, new Form("/settings/banks",
            new HiddenField("do", "auto"),
            new FormSwitch(BankSettings.AutoSync, "banks.auto.label", Form, _view.AutoSync, "banks.auto.hint")) { Id = "auto", Autosave = true }));
        if (!_write) return;
        List<IComponent> actions = [new LinkButton(app.AppId is null ? "/settings/banks/profile" : "/settings/banks/connect", "banks.connect", ButtonKind.Primary) { IconName = Ic.Plus }];
        if (_view.FintsOn) actions.Add(new LinkButton("/settings/banks/fints", "banks.fints_short", ButtonKind.Quiet) { IconName = Ic.Lock });
        if (app.AppId is not null)
        {
            actions.Add(new PostButton("/settings/banks", "banks.app.verify") { Fields = [("do", "verify")], Mini = false, IconName = Ic.Refresh });
            actions.Add(new LinkButton("/settings/banks/profile/delete", "banks.app.remove", ButtonKind.QuietDanger) { IconName = Ic.Trash, InMenu = true });
        }
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }

    /// <summary>The person's own application at Enable Banking in one line: its id and environment and when it was checked; a tap opens it.</summary>
    private static void Application(ref Html h, ProfileView p)
    {
        if (p.AppId is null) { h.T("banks.app.none"); return; }
        h.Text(p.AppId); h.Text(" · "); h.T("banks.env." + p.Environment); h.Text(" · "); new SayAt("banks.app.checked", "ago", p.VerifiedAt ?? default).Write(ref h);
    }
}
