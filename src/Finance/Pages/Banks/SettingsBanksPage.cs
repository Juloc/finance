using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Finance.Banks;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Einstellungen › Bankverbindungen (PAGES.md): the connected banks with what is wrong with each, the person's own Enable Banking application, the switch for reading in the background and, for an administrator, the installation's own
/// settings of the banks. Everything a person must do is a button on the row it belongs to; a warning is one line that says what and one button that does it. One trip for the page (<see cref="ReadBanks"/>), a second for an administrator's settings.
/// </summary>
[Page("/settings/banks", FinanzenHost.Perm.Read)]
public sealed class SettingsBanksPage(ReadBanks read, SaveSettings save, VerifyBankProfile verify, ReadInstallationSettings readInstance, SaveInstallationSettings saveInstance, SettingRules rules, TimeProvider time) : Page
{
    private BanksView _view = null!;
    private IReadOnlyDictionary<string, string> _instance = new Dictionary<string, string>();
    private bool _write, _admin;

    /// <summary>The installation's own settings of the banks: what the person is sent back to, the pace of reading, the product id of FinTS (SettingsGroup draws them, the rules of <see cref="BankSettings"/> decide what is stored).</summary>
    private static readonly SettingField[] InstanceFields =
    [
        SettingField.Text(BankSettings.RedirectUrl, "banks.set.redirect", BankUrls.MaxLength, hintKey: "banks.set.redirect_hint"),
        SettingField.Text(BankSettings.BaseUrl, "banks.set.base_url", BankUrls.MaxLength, hintKey: "banks.set.base_url_hint"),
        SettingField.Number(BankSettings.MinIntervalMinutes, "banks.set.interval", 360, 10080, 360, "banks.set.interval_hint"),
        SettingField.Number(BankSettings.RateLimitRestMinutes, "banks.set.rest", 360, 10080, 360, "banks.set.rest_hint"),
        SettingField.Number(BankSettings.OverlapDays, "banks.set.overlap", 0, 90, 7, "banks.set.overlap_hint"),
        SettingField.Text(BankSettings.FintsProductId, "banks.set.fints_product", 64, hintKey: "banks.set.fints_product_hint"),
        SettingField.Number(BankSettings.FintsHistoryDays, "banks.set.fints_days", 1, 90, 90, "banks.set.fints_days_hint"),
    ];

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var banks = await c.Run(read, new None());
        if (!banks.Ok) { c.Fail(banks.Error!); return; }
        _view = banks.Value;
        if (!_admin) return;
        var settings = await c.Run(readInstance, new None());
        if (!settings.Ok) { c.Fail(settings.Error!); return; }
        _instance = settings.Value;
    }

    /// <summary>The switch of the person (<c>auto</c>), the check of the application at the provider (<c>verify</c>) and the installation's settings (<c>instance</c>).</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // the installation's settings come from a SettingsGroup, which writes no "do" of its own, only its form id (_form = "instance")
        var action = form.Get("do");
        switch (action.Length > 0 ? action : form.Get(FormState.FormField))
        {
            case "auto":
                var saved = await c.Run(save, new SaveSettingsInput([SettingChange.Flag(BankSettings.AutoSync, form.Get(BankSettings.AutoSync) == "1")]));
                return saved.Ok ? PageResult.Redirect("/settings/banks", "banks.auto.saved") : PageResult.From(saved.Error!);
            case "verify":
                var checkedNow = await c.Run(verify, new None());
                return checkedNow.Ok ? PageResult.Redirect("/settings/banks", "banks.app.verified") : PageResult.Fail(checkedNow.Error!);
            case "instance":
                var (input, wrong) = SettingsGroup.Read(form, InstanceFields, rules, SettingScope.Instance);
                if (wrong is not null) return PageResult.Again(wrong);
                var done = await c.Run(saveInstance, input!);
                return done.Ok ? PageResult.Redirect("/settings/banks", "banks.set.saved") : PageResult.From(done.Error!);
            default:
                return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("banks.title").Sub("banks.sub").Back("/settings").Layout("narrow stack");
        var now = time.GetUtcNow();
        page.Add(new Card("banks.list", _view.Connections.Count > 0
            ? new BankRows(_view.Connections, _view.Runs, _write, now)
            : new EmptyState(Ic.Globe, "banks.empty.title", _view.Profile.AppId is null ? "banks.empty.no_app" : "banks.empty.text"))
        { Flush = _view.Connections.Count > 0 });
        page.Add(Application());
        page.Add(new Card("banks.auto.title", new Form("/settings/banks",
            new HiddenField("do", "auto"),
            new FormSwitch(BankSettings.AutoSync, "banks.auto.label", Form, _view.AutoSync, "banks.auto.hint"),
            new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions")) { Id = "auto" }));
        if (_admin)
            page.Add(new SettingsGroup("banks.set.title", InstanceFields, _instance, Form, "/settings/banks") { Id = "instance", SaveKey = "common.save" });
        if (_write)
        {
            List<IComponent> actions = [];
            if (_view.FintsOn) actions.Add(new LinkButton("/settings/banks/fints", "banks.fints_short", ButtonKind.Quiet) { IconName = Ic.Lock });
            actions.Add(new LinkButton(_view.Profile.AppId is null ? "/settings/banks/profile" : "/settings/banks/connect", "banks.connect", ButtonKind.Primary) { IconName = Ic.Plus });
            page.Add(new ActionBar(null, null, [.. actions]));
        }
    }

    /// <summary>The person's own application at Enable Banking: its id and environment, when it was checked, and what to do with it.</summary>
    private Card Application()
    {
        var p = _view.Profile;
        var has = p.AppId is not null;
        List<IComponent> body = [new El(Tag.P, has ? new Text(p.AppId!) : new T("banks.app.none")).Class(has ? "bank-app-id" : "muted")];
        if (has)
        {
            body.Add(new El(Tag.P, new T("banks.env." + p.Environment), new Text(" · "), new SayAt("banks.app.checked", "ago", p.VerifiedAt ?? default)).Class("muted"));
            if (p.Active == false) body.Add(new Notice("warn", new T("banks.app.inactive")));
        }
        else body.Add(new El(Tag.P, new T("banks.app.intro")).Class("muted"));
        if (_write)
        {
            List<IComponent> actions = [new LinkButton("/settings/banks/profile", has ? "banks.app.change" : "banks.app.enter", ButtonKind.Tonal) { IconName = Ic.Key }];
            if (has)
            {
                actions.Add(new PostButton("/settings/banks", "banks.app.verify") { Fields = [("do", "verify")], Mini = false, IconName = Ic.Refresh });
                actions.Add(new LinkButton("/settings/banks/profile/delete", "banks.app.remove", ButtonKind.QuietDanger) { IconName = Ic.Trash });
            }
            body.Add(new El(Tag.Div, [.. actions]).Class("form-actions"));
        }
        return new Card("banks.app.title", [.. body]);
    }
}

/// <summary>The last runs of a connection (up to 50): when, how it began, how it ended and what it brought.</summary>
[Page("/settings/banks/{id:guid}/runs", FinanzenHost.Perm.Read)]
public sealed class BankRunsPage(ReadBankRuns read) : Page
{
    private IReadOnlyList<SyncRun> _runs = [];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new BankRunsQuery(c.RouteGuid("id") ?? Guid.Empty, 50));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _runs = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("banks.runs").Back("/settings/banks").Layout("narrow stack");
        page.Add(_runs.Count == 0 ? new EmptyState(Ic.Clock, "banks.runs_none") : new Card(null, new RunList(_runs)));
    }

    private sealed class RunList(IReadOnlyList<SyncRun> runs) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul); h.Class("bank-run-list"u8);
            foreach (var run in runs) BankRows.RunLine(ref h, run);
            h.Close(Tag.Ul);
        }
    }
}
