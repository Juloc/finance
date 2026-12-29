using Base.Web;
using System.Globalization;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Finance.Banks;
using Finance.Accounts;
using Finance.Services;
using Finance.Setup;

namespace Finance.Pages;

/// <summary>The old addresses of the setup (the start page, the end page, the settings page) lead to the base's frame, <c>/setup/steps</c>.</summary>
[Page("/einrichtung", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class SetupStartPage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect(SetupFrame.Address);
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) => page.Title("guide.title");
}

/// <summary>The end of the old setup: the base's end card says what is left.</summary>
[Page("/einrichtung/end", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class SetupEndPage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect(SetupFrame.Address);
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) => page.Title("guide.title");
}

/// <summary>
/// The pages the steps of the guided setup link to (docs/PAGES.md, Einrichtung): <c>/einrichtung/{step}</c> for Bevor es losgeht, Wie, Datenschutz, Enable Banking, FinTS and Bank verbinden. The frame (step bar, Weiter, Später, resume, the end) is the base's at <c>/setup/steps</c>:
/// a page opened from it (<c>?setup=key</c>) carries the base's banner with "Erledigt, weiter", and a form that succeeded leaves with <see cref="SetupFrame.AfterStep"/>. A step is done by its live check (what exists), never by a press. Every form works without script; the script only asks the Enable Banking checks again every ten seconds.
/// </summary>
[Page("/einrichtung/{step}", FinanzenHost.Perm.Write, MaxBody = 64 * 1024)]
public sealed class SetupPage(ReadSetup read, SaveSetupWay saveWay, SaveBankProfile saveProfile, VerifyBankProfile verify, ReadBanks readBanks, SaveInstallationSettings saveInstance) : Page
{
    private const int MaxKeyFile = 32 * 1024;

    private static readonly string[] Known = [SetupSteps.Hi, SetupSteps.Way, SetupSteps.Eb, SetupSteps.Fints, SetupSteps.Bank];

    private string _step = SetupSteps.Hi;
    private string? _key;      // the step of the frame this page was opened from (?setup=), kept in the address of every form
    private SetupView _v = null!;
    private BanksView? _banks;
    private bool _admin;
    private string? _problem;   // what the check of Enable Banking said last: mismatch, redirect, missing, key, provider (a word, never a text of the provider)

    private string SetupQuery => _key is null ? "" : "?setup=" + Uri.EscapeDataString(_key);

    private SetupFacts Facts => _v.Facts;

    /// <summary>The address of this page with the setup key kept, and optionally one more query part.</summary>
    private string Here(string? extra = null)
    {
        var query = new List<string>();
        if (_key is not null) query.Add("setup=" + Uri.EscapeDataString(_key));
        if (extra is not null) query.Add(extra);
        return "/einrichtung/" + _step + (query.Count > 0 ? "?" + string.Join('&', query) : "");
    }

    public override async ValueTask Load(PageContext c)
    {
        _step = c.Route("step") ?? "";
        if (!Known.Contains(_step)) { c.Fail(Error.NotFound()); return; }
        _key = SetupFrame.From(c);
        _admin = c.Allows(BasePermissions.Settings);
        var view = await c.Run(read, true);
        if (!view.Ok) { c.Fail(view.Error!); return; }
        _v = view.Value;
        _problem ??= c.Query("e") is "mismatch" or "redirect" or "missing" or "provider" or "key" ? c.Query("e") : null;
        if (_step is SetupSteps.Bank or SetupSteps.Fints)
        {
            var banks = await c.Run(readBanks, new None());
            if (banks.Ok) _banks = banks.Value;
        }
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _step = c.Route("step") ?? "";
        if (!Known.Contains(_step)) return PageResult.Fail(Error.NotFound());
        _key = SetupFrame.From(c);
        _admin = c.Allows(BasePermissions.Settings);
        var view = await c.Run(read, true);
        if (!view.Ok) return PageResult.Fail(view.Error!);
        _v = view.Value;

        switch (form.Get("do"))
        {
            case "way" when _step == SetupSteps.Way:
            {
                var done = await c.Run(saveWay, form.Get("way"));
                if (!done.Ok) return PageResult.From(done.Error!);
                return PageResult.Redirect(_key is null ? Here() : SetupFrame.AfterStep(_key));
            }
            case "upload" when _step == SetupSteps.Eb:
                return await Upload(c);
            case "recheck" when _step == SetupSteps.Eb:
            {
                var checkedAgain = await c.Run(verify, new None());
                if (checkedAgain.Ok || checkedAgain.Error!.Code == "not_found") return PageResult.Redirect(Here());
                return PageResult.Redirect(Here("e=" + ProblemWord(checkedAgain.Error)));
            }
            case "pid" when _step == SetupSteps.Fints && _admin:
            {
                var saved = await c.Run(saveInstance, new SaveSettingsInput([SettingChange.Text(BankSettings.FintsProductId, form.Get("productId").Trim())]));
                return saved.Ok ? PageResult.Redirect(Here(), "guide.fints.pid_saved") : PageResult.From(saved.Error!);
            }
            default:
                return PageResult.Redirect(Here());
        }
    }

    /// <summary>The word the page keeps of what the provider's check said, so the address carries a word and never a message.</summary>
    private static string ProblemWord(Error error) => error.Code switch
    {
        "bank.profile_mismatch" => "mismatch",
        "bank.redirect_unregistered" => "redirect",
        "bank.redirect_missing" => "missing",
        "bank.key_unreadable" => "key",
        _ => "provider",
    };

    /// <summary>The key file: its name is the application's id ("UUID.pem"), its content the private key. The file is read here, sealed by the one service that saves the application, and never stored or shown.</summary>
    private async ValueTask<PageResult> Upload(PageContext c)
    {
        if (c.Request.Form.Files.GetFile("file") is not { Length: > 0 } file) return PageResult.Again(Error.Invalid("guide.no_file", "Choose the key file."));
        var appId = FinanceSetup.AppIdOfFile(file.FileName);
        if (appId is null || file.Length > MaxKeyFile) return PageResult.Again(Error.Invalid("guide.not_pem", "This is not a key file."));
        string pem;
        await using (var stream = file.OpenReadStream()) using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8)) pem = await reader.ReadToEndAsync(c.Ct);
        var saved = await c.Run(saveProfile, new ProfileRequest(appId, pem, "production"));
        if (saved.Ok) return PageResult.Redirect(_key is null ? Here() : SetupFrame.AfterStep(_key), "guide.eb.saved");
        if (saved.Error!.Fields is { } fields && fields.ContainsKey("privateKey")) return PageResult.Again(Error.Invalid("guide.not_key", "This file holds no private key."));
        _problem = ProblemWord(saved.Error);
        return PageResult.Again(saved.Error);
    }

    // ---- the page

    public override void Define(PageBody page)
    {
        page.Title("guide.s." + _step).Back("/").Layout(_step is SetupSteps.Way or SetupSteps.Bank ? "narrow stack" : "stack");
        page.Add(_step switch
        {
            SetupSteps.Hi => Hi(),
            SetupSteps.Way => Way(),
            SetupSteps.Eb => Eb(),
            SetupSteps.Fints => Fints(),
            _ => Bank(),
        });
    }

    /// <summary>The cards of a step: what to do at the left, what comes of it at the right; on a phone one below the other.</summary>
    private static CardColumns Sides(IComponent[] todo, IComponent[] result) => new(new CardColumn(todo), new CardColumn(result));

    // the notes that are longer than one line: the row shows the short version, the whole explanation folds under "Mehr dazu" (base decision 800)
    private static readonly HashSet<string> LongNotes =
        ["guide.fix.inactive", "guide.fix.mismatch", "guide.fix.missing", "guide.fix.redirect", "guide.fix.redirect_new", "guide.install.https_none", "guide.install.https_plain", "guide.install.fints_missing", "guide.install.rates_off"];

    private static ApplyStep Step(string key, ApplyState state, string? note) =>
        note is not null && LongNotes.Contains(note) ? new(key, state, note + "_short", note) : new(key, state, note);

    private static ApplyStep Check(bool ok, string key, string? waitNote = null, string? okNote = null) =>
        Step(key, ok ? ApplyState.Done : ApplyState.Waiting, ok ? okNote : waitNote);

    private static ApplyStep Failed(string key, string note) => Step(key, ApplyState.Failed, note);

    private static IComponent Quiet(string key) => new Muted(key);

    private static IComponent Link(string href, string key, string icon, bool newTab = false, ButtonKind kind = ButtonKind.Tonal) =>
        new El(Tag.Div, new LinkButton(href, key, kind) { IconName = icon, NewTab = newTab, Mini = false }).Class("cluster");

    // ---- Bevor es losgeht

    private CardColumns Hi()
    {
        var i = _v.Install;
        var need = SetupBox.Of("guide.hi.need", Quiet("guide.hi.time"),
            new RowList([
                new ListRow(new Lead(Ic.Lock), new T("guide.hi.need_login"), new T("guide.hi.need_login_sub")),
                new ListRow(new Lead(Ic.Send), new T("guide.hi.need_mail"), new T("guide.hi.need_mail_sub")),
            ]));
        var https = i.RedirectUrl.Length == 0 ? Failed("guide.install.https", "guide.install.https_none") : !i.Https ? Failed("guide.install.https", "guide.install.https_plain") : Check(true, "guide.install.https", okNote: "guide.install.https_ok");
        var install = SetupBox.Of("guide.hi.install",
            new ApplySteps("guide.hi.install", [https, Check(i.RatesOn, "guide.install.rates", "guide.install.rates_off"), Check(i.FintsProduct, "guide.install.fints", "guide.install.fints_missing")]),
            new QuietLine(Ic.Info, new T("guide.hi.install_note")));
        return Sides([need], [install]);
    }

    // ---- Wie Finanzen deine Bank abruft

    private Card Way() => SetupBox.Of(null, Quiet("guide.way.lead"), new Form(Here(), new HiddenField("do", "way"),
        new ChoiceTiles("way", "guide.way.label", Form,
            [new Tile("eb", "guide.way.eb", "guide.way.eb_line"), new Tile("fints", "guide.way.fints", "guide.way.fints_line"), new Tile("both", "guide.way.both", "guide.way.both_line")], _v.Way ?? "eb") { Stacked = true },
        new QuietLine(Ic.Info, new T("guide.way.later")),
        new Button(_key is null ? "common.save" : "guide.save_next", ButtonKind.Primary) { IconName = Ic.Check }) { Layout = "stack" });

    // ---- Enable Banking einrichten

    private static ValueLine Field(string key, IComponent value) => new(new T(key), value);

    private CardColumns Eb()
    {
        var i = _v.Install;
        var saved = Facts.EbSaved;
        IComponent redirect = i.RedirectUrl.Length > 0 ? new CopyText(i.RedirectUrl) : new Notice("warn", new T("guide.install.https_none_short"));
        IComponent privacy = _v.Legal is { } l ? new CopyText(l.Privacy) : Link("/settings/legal", "guide.legal.open", Ic.Edit, kind: ButtonKind.Quiet);
        IComponent terms = _v.Legal is { } t ? new CopyText(t.Terms) : new Muted("guide.eb.terms_same");
        var fields = new ValuesBox(
            Field("guide.f.env", new Text("Production")), Field("guide.f.key", new T("guide.eb.key_generate")), Field("guide.f.name", new CopyText("Finanzen")),
            Field("guide.f.redirect", redirect), Field("guide.f.desc", new CopyText("Meine privaten Finanzen")), Field("guide.f.mail", new T("guide.eb.mail_own")),
            Field("guide.f.privacy", privacy), Field("guide.f.terms", terms));

        IComponent drop = saved && _problem != "key"
            ? new Piece((ref Html h) => new ValuesBox(Field("guide.f.appid", new Text(_v.AppId ?? "")), Field("guide.f.env", new Text("Production"))).Write(ref h))
            : new Piece((ref Html h) =>
            {
                if (Form.Problem is { } problem) new Notice("danger", new ProblemText(problem)).Write(ref h);
                new FileDrop(Here(), "file") { Id = "setup-key", Accept = ".pem", TitleKey = "guide.eb.drop_title", HintKey = "guide.eb.drop_hint", SubmitKey = _key is null ? "guide.eb.upload" : "guide.save_next", SendOnChoose = true, Hidden = [("do", "upload")] }.Write(ref h);
            });

        var signIn = SetupBox.Of("guide.eb.s1", Quiet("guide.eb.lead"), Quiet("guide.eb.s1_text"), Link("https://enablebanking.com/cp/applications", "guide.eb.open", Ic.External, newTab: true));
        var make = SetupBox.Of("guide.eb.s2", Quiet("guide.eb.s2_text"), fields, Quiet("guide.eb.s2_after"));
        var file = SetupBox.Of("guide.eb.s3", drop, new QuietLine(Ic.Shield, new T("guide.eb.sealed")));

        // the live checks: what the provider said at the last save or check, each failure with the plain way out
        var active = Facts.EbActive;
        var p = _problem;
        var checks = new ApplySteps("guide.eb.checks",
        [
            p == "key" ? Failed("guide.chk.key", "err.bank.key_unreadable") : Check(saved, "guide.chk.key", "guide.chk.key_wait", "guide.chk.key_ok"),
            p == "mismatch" ? Failed("guide.chk.known", "guide.fix.mismatch") : Check(saved, "guide.chk.known", "guide.chk.known_wait"),
            p == "redirect" ? Failed("guide.chk.redirect", saved ? "guide.fix.redirect" : "guide.fix.redirect_new") : p == "missing" ? Failed("guide.chk.redirect", "guide.fix.missing") : Check(saved, "guide.chk.redirect", "guide.chk.redirect_wait"),
            active ? Check(true, "guide.chk.active") : saved ? Check(false, "guide.chk.active", "guide.fix.inactive") : Check(false, "guide.chk.active", "guide.chk.active_wait"),
        ]);
        var check = SetupBox.Of("guide.eb.checks_title", new Piece((ref Html h) =>
        {
            h.Use("p/SetupPage.js");
            h.Open(Tag.Div); h.Class("stack"u8); h.Set(Attr.Data("setup-live"), active ? "ok" : "wait");
            checks.Write(ref h);
            if (p == "provider") new Notice("warn", new T("guide.fix.provider")).Write(ref h);
            if (saved) new PostButton(Here(), "guide.eb.recheck") { Fields = [("do", "recheck")], Mini = false, IconName = Ic.Refresh, Kind = ButtonKind.Tonal }.Write(ref h);
            if (saved && !active) new QuietLine(Ic.Clock, new T("guide.eb.auto")).Write(ref h);
            h.Close(Tag.Div);
        }));
        return Sides([signIn, make], [file, check]);
    }

    // ---- FinTS einrichten

    private CardColumns Fints()
    {
        var product = _v.Install.FintsProduct;
        IComponent pid;
        if (product) pid = new ApplySteps("guide.fints.s2", [Check(true, "guide.fints.pid_ok", okNote: "guide.fints.pid_ok_note")]);
        else if (_admin)
            pid = new Form(Here(), new HiddenField("do", "pid"), new FormControl("productId", "guide.fints.pid_label", Form, maxLength: 64).Required().Raw(), new El(Tag.Div, new Button("guide.fints.pid_save", ButtonKind.Tonal) { IconName = Ic.Check }).Class("cluster").Class("end")) { Id = "setup-pid" };
        else pid = new Notice("warn", new T("guide.fints.ask_admin"));
        var connect = product ? Link("/settings/banks/fints" + SetupQuery, "guide.fints.connect", Ic.Lock) : new Muted("guide.fints.connect_wait");
        var ask = SetupBox.Of("guide.fints.s1", Quiet("guide.fints.lead"), Quiet("guide.fints.s1_text"), Link("https://www.hbci-zka.de/register/prod_register.htm", "guide.fints.open", Ic.External, newTab: true));
        var enter = SetupBox.Of("guide.fints.s2", pid);
        var join = SetupBox.Of("guide.fints.s3", connect);
        var check = SetupBox.Of("guide.fints.checks", new ApplySteps("guide.fints.checks", [Check(product, "guide.fints.chk_pid", "guide.fints.chk_pid_wait"), Check(Facts.FintsConnection, "guide.fints.chk_conn", "guide.fints.chk_conn_wait")]));
        return Sides([ask, enter], [join, check]);
    }

    // ---- Bank verbinden

    private Card Bank()
    {
        var useEb = _v.Way is not "fints";
        var useFints = _v.Way is "fints" or "both";
        List<IComponent> body = [Quiet("guide.bank.lead")];
        if (useEb && !(Facts.EbSaved && Facts.EbActive)) body.Add(new Notice("warn", new T("guide.bank.need_eb"), Link("/einrichtung/eb" + (_key is null ? "" : "?setup=eb"), "guide.bank.go_eb", Ic.Right)));
        else if (useEb) body.Add(Link("/settings/banks/connect" + SetupQuery, "guide.bank.connect", Ic.External));
        if (useFints && Facts.FintsConnection is false && _v.Install.FintsProduct) body.Add(Link("/settings/banks/fints" + SetupQuery, "guide.fints.connect", Ic.Lock));
        var connections = _banks?.Connections ?? [];
        body.Add(new ApplySteps("guide.bank.checks",
            [Check(connections.Count > 0, "guide.bank.chk_conn", "guide.bank.chk_conn_wait"), Check(Facts.BankConnected, "guide.bank.chk_acc", "guide.bank.chk_acc_wait")]));
        body.Add(new QuietLine(Ic.Info, new T("guide.bank.note")));
        return SetupBox.Of(null, [.. body]);
    }
}

/// <summary>A card of the setup whose parts stand in one stack with the kit's gap (a <c>.card.stack</c> has none: LESSONS, text glued under a control).</summary>
internal static class SetupBox
{
    public static Card Of(string? titleKey, params IComponent[] parts) => new(titleKey, new El(Tag.Div, parts).Class("stack"));
}
