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

/// <summary>"Weitermachen": /einrichtung leads to the step the person left open (the first open one, else the first they put off, else the last), so the setup is resumable from the start page and from Einstellungen › Einrichtung.</summary>
[Page("/einrichtung", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class SetupStartPage(ReadSetup read) : Page
{
    public override async ValueTask Load(PageContext c)
    {
        var view = await c.Run(read, new None());
        if (!view.Ok) { c.Fail(view.Error!); return; }
        c.Redirect("/einrichtung/" + SetupPlan.Resume(view.Value.Marks, view.Value.Facts));
    }

    public override void Define(PageBody page) => page.Title("guide.title");
}

/// <summary>
/// The guided setup (docs/PAGES.md, Einrichtung): one page per step, <c>/einrichtung/{step}</c>, the same card in every step: the progress, the folded list of all steps, the step, and the foot bar (Zurück, Später, Weiter). A step is done by its live check (what exists), never by a press;
/// Weiter works when the check is ok, Später marks the step put off. Every step works without script (forms post); the script only asks the Enable Banking checks again every ten seconds. The parts it joins are the existing pages (Enable Banking's key, the connect flow, FinTS, the import).
/// </summary>
[Page("/einrichtung/{step}", FinanzenHost.Perm.Write, MaxBody = 64 * 1024)]
public sealed class SetupPage(ReadSetup read, SaveSetup save, SaveBankProfile saveProfile, VerifyBankProfile verify, ReadBanks readBanks, ReadAccounts readAccounts, SaveInstallationSettings saveInstance) : Page
{
    private const string FormId = "setup";
    private const int MaxKeyFile = 32 * 1024;

    private string _step = SetupSteps.Hi;
    private SetupView _v = null!;
    private BanksView? _banks;
    private IReadOnlyList<AccountDto> _accounts = [];
    private bool _admin;
    private string? _problem;   // what the check of Enable Banking said last: mismatch, redirect, missing, provider (a word, never a text of the provider)

    private SetupMarks Marks => _v.Marks;
    private SetupFacts Facts => _v.Facts;

    public override async ValueTask Load(PageContext c)
    {
        _step = c.Route("step") ?? "";
        if (!SetupSteps.Known(_step)) { c.Fail(Error.NotFound()); return; }
        _admin = c.Allows(BasePermissions.Settings);
        var view = await c.Run(read, new None());
        if (!view.Ok) { c.Fail(view.Error!); return; }
        _v = view.Value;
        // a step the way does not show leads on to the next one that is shown (the list never links to it)
        if (!SetupPlan.Visible(Marks.Way).Contains(_step)) { c.Redirect("/einrichtung"); return; }
        _problem ??= c.Query("e") is "mismatch" or "redirect" or "missing" or "provider" ? c.Query("e") : null;
        if (_step is SetupSteps.Bank or SetupSteps.Fints)
        {
            var banks = await c.Run(readBanks, new None());
            if (banks.Ok) _banks = banks.Value;
        }
        if (_step == SetupSteps.Accounts)
        {
            var accounts = await c.Run(readAccounts, new AccountsQuery(Limit: 50));
            if (accounts.Ok) _accounts = accounts.Value.Accounts;
        }
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _step = c.Route("step") ?? "";
        if (!SetupSteps.Known(_step)) return PageResult.Fail(Error.NotFound());
        _admin = c.Allows(BasePermissions.Settings);
        var view = await c.Run(read, new None());
        if (!view.Ok) return PageResult.Fail(view.Error!);
        _v = view.Value;
        var here = "/einrichtung/" + _step;

        switch (form.Get("do"))
        {
            case "next":
            {
                // the check is asked again here, so a press that came before the check was ok (a stale page) does nothing
                if (SetupPlan.HasCheck(_step) && SetupPlan.State(_step, Marks, Facts) != StepState.Done) return PageResult.Redirect(here, "guide.not_ready");
                if (_step == SetupSteps.End) return PageResult.Redirect("/");
                var marks = Marks;
                if (_step == SetupSteps.Way)
                {
                    var way = form.Get("way");
                    var done = await c.Run(save, new SetupChange("way", Way: way));
                    if (!done.Ok) return PageResult.From(done.Error!);
                    marks = marks with { Way = way, Started = true };
                }
                else if (_step is SetupSteps.Hi or SetupSteps.Accounts)
                {
                    var done = await c.Run(save, new SetupChange("confirm", _step));
                    if (!done.Ok) return PageResult.From(done.Error!);
                    marks = With(marks, _step, "confirmed");
                }
                return PageResult.Redirect("/einrichtung/" + SetupPlan.Next(_step, marks, Facts));
            }
            case "skip":
            {
                if (_step is SetupSteps.Hi or SetupSteps.Way or SetupSteps.End) return PageResult.Redirect(here);
                var done = await c.Run(save, new SetupChange("skip", _step));
                if (!done.Ok) return PageResult.From(done.Error!);
                return PageResult.Redirect("/einrichtung/" + SetupPlan.Next(_step, With(Marks, _step, "skipped"), Facts));
            }
            case "dismiss" or "reopen":
            {
                var done = await c.Run(save, new SetupChange(form.Get("do")));
                return done.Ok ? PageResult.Redirect(form.Get("do") == "dismiss" ? "/" : here, form.Get("do") == "dismiss" ? "guide.dismissed" : null) : PageResult.From(done.Error!);
            }
            case "upload" when _step == SetupSteps.Eb:
                return await Upload(c);
            case "recheck" when _step == SetupSteps.Eb:
            {
                var checkedAgain = await c.Run(verify, new None());
                if (checkedAgain.Ok || checkedAgain.Error!.Code == "not_found") return PageResult.Redirect(here);
                return PageResult.Redirect(here + "?e=" + ProblemWord(checkedAgain.Error));
            }
            case "pid" when _step == SetupSteps.Fints && _admin:
            {
                var saved = await c.Run(saveInstance, new SaveSettingsInput([SettingChange.Text(BankSettings.FintsProductId, form.Get("productId").Trim())]));
                return saved.Ok ? PageResult.Redirect(here, "guide.fints.pid_saved") : PageResult.From(saved.Error!);
            }
            default:
                return PageResult.Redirect(here);
        }
    }

    private static SetupMarks With(SetupMarks marks, string step, string mark) =>
        marks with { Marks = new Dictionary<string, string>(marks.Marks) { [step] = mark }, Started = true };

    /// <summary>The word the page keeps of what the provider's check said, so the address carries a word and never a message.</summary>
    private static string ProblemWord(Error error) => error.Code switch
    {
        "bank.profile_mismatch" => "mismatch",
        "bank.redirect_unregistered" => "redirect",
        "bank.redirect_missing" => "missing",
        _ => "provider",
    };

    /// <summary>The key file: its name is the application's id ("UUID.pem"), its content the private key. The file is read here, sealed by the one service that saves the application, and never stored or shown.</summary>
    private async ValueTask<PageResult> Upload(PageContext c)
    {
        if (c.Request.Form.Files.GetFile("file") is not { Length: > 0 } file) return PageResult.Again(Error.Invalid("guide.no_file", "Choose the key file."));
        var appId = SetupPlan.AppIdOfFile(file.FileName);
        if (appId is null || file.Length > MaxKeyFile) return PageResult.Again(Error.Invalid("guide.not_pem", "This is not a key file."));
        string pem;
        await using (var stream = file.OpenReadStream()) using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8)) pem = await reader.ReadToEndAsync(c.Ct);
        var saved = await c.Run(saveProfile, new ProfileRequest(appId, pem, "production"));
        if (saved.Ok) return PageResult.Redirect("/einrichtung/eb", "guide.eb.saved");
        if (saved.Error!.Fields is { } fields && fields.ContainsKey("privateKey")) return PageResult.Again(Error.Invalid("guide.not_key", "This file holds no private key."));
        _problem = ProblemWord(saved.Error);
        return PageResult.Again(saved.Error);
    }

    // ---- the page

    public override void Define(PageBody page)
    {
        var order = SetupPlan.Visible(Marks.Way);
        page.Title("guide.s." + _step).Back("/").Layout("narrow stack");
        page.Add(Progress(order));
        foreach (var part in Body()) page.Add(part);
        page.Add(Foot(order));
    }

    private IComponent Progress(IReadOnlyList<string> order)
    {
        var counted = SetupPlan.Counted(Marks.Way);
        var at = Math.Min(order.ToList().IndexOf(_step) + 1, counted.Count);
        var done = SetupPlan.DoneCount(Marks, Facts);
        var rows = order.Select(s =>
        {
            var state = SetupPlan.State(s, Marks, Facts);
            var lead = new Lead(state == StepState.Done ? Ic.Check : state == StepState.Skipped ? Ic.Clock : Ic.Right, state == StepState.Done ? "c" : null);
            var sub = new Piece((ref Html h) =>
            {
                h.T("guide.state." + (s == _step ? "now" : state.ToString().ToLowerInvariant()));
                if (SetupPlan.Optional(s)) { h.Text(" · "); h.T("guide.optional"); }
            });
            return (IComponent)new ListRow(lead, new T("guide.s." + s), sub) { Href = "/einrichtung/" + s };
        });
        return new Card(null,
            new El(Tag.P, new Say("guide.step_of", ("n", at.ToString(CultureInfo.InvariantCulture)), ("m", counted.Count.ToString(CultureInfo.InvariantCulture)))).Class("rn"),
            new Meter(done, counted.Count) { TextKey = "guide.done_of", LabelKey = "guide.progress" },
            new FoldCard("guide.all", new RowList(rows)) { SubKey = "guide.s." + _step });
    }

    private IComponent Foot(IReadOnlyList<string> order)
    {
        var ready = !SetupPlan.HasCheck(_step) || SetupPlan.State(_step, Marks, Facts) == StepState.Done;
        var first = order[0] == _step;
        List<IComponent> actions = [first ? new Piece(static (ref Html _) => { }) : new LinkButton("/einrichtung/" + SetupPlan.Previous(_step, Marks.Way), "common.back", ButtonKind.Quiet) { IconName = Ic.Left }];
        if (_step is not (SetupSteps.Hi or SetupSteps.Way or SetupSteps.End))
            actions.Add(new Button("guide.later", ButtonKind.Quiet) { FormId = FormId, Name = "do", Value = "skip", IconName = Ic.Clock });
        var key = _step == SetupSteps.End ? "guide.close" : "common.next";
        var icon = _step == SetupSteps.End ? Ic.Check : Ic.Right;
        actions.Add(ready ? new Button(key, ButtonKind.Primary) { FormId = FormId, Name = "do", Value = "next", IconName = icon } : new Piece((ref Html h) =>
        {
            // a button that cannot be pressed yet: the base's Button has no disabled state (reported); the same classes, the browser's own disabled
            h.Open(Tag.Button); h.Class("btn"u8); h.Class("go"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.FormId, FormId); h.Flag(Attr.Disabled);
            Icon.Write(ref h, icon); h.T(key);
            h.Close(Tag.Button);
        }));
        return new FootBar(null, [.. actions]);
    }

    /// <summary>The form every step button belongs to (the buttons of the foot bar name it): its fields are the step's own (the choice of the way), the press says what to do.</summary>
    private Form Main(params IComponent[] fields) => new("/einrichtung/" + _step, fields) { Id = FormId, Layout = "stack" };

    private IEnumerable<IComponent> Body()
    {
        switch (_step)
        {
            case SetupSteps.Hi: return Hi();
            case SetupSteps.Way: return [Way()];
            case SetupSteps.Legal: return [Legal(), Main()];
            case SetupSteps.Eb: return Eb();
            case SetupSteps.Fints: return Fints();
            case SetupSteps.Bank: return Bank();
            case SetupSteps.Accounts: return Accounts();
            case SetupSteps.Import: return [Import(), Main()];
            default: return End();
        }
    }

    private static ApplyStep Check(bool ok, string key, string? waitNote = null, string? okNote = null) =>
        new(key, ok ? ApplyState.Done : ApplyState.Waiting, ok ? okNote : waitNote);

    private static ApplyStep Failed(string key, string note) => new(key, ApplyState.Failed, note);

    private static IComponent Quiet(string key) => new Muted(key);

    private static IComponent Link(string href, string key, string icon, bool newTab = false, ButtonKind kind = ButtonKind.Tonal) =>
        new LinkButton(href, key, kind) { IconName = icon, NewTab = newTab, Mini = false };

    // ---- Bevor es losgeht

    private IEnumerable<IComponent> Hi()
    {
        var i = _v.Install;
        yield return new Card("guide.hi.need", Quiet("guide.hi.time"),
            new RowList([
                new ListRow(new Lead(Ic.Lock), new T("guide.hi.need_login"), new T("guide.hi.need_login_sub")),
                new ListRow(new Lead(Ic.Send), new T("guide.hi.need_mail"), new T("guide.hi.need_mail_sub")),
            ]));
        var https = i.RedirectUrl.Length == 0 ? Failed("guide.install.https", "guide.install.https_none") : !i.Https ? Failed("guide.install.https", "guide.install.https_plain") : Check(true, "guide.install.https", okNote: "guide.install.https_ok");
        yield return new Card("guide.hi.install",
            new ApplySteps("guide.hi.install", [https, Check(i.RatesOn, "guide.install.rates", "guide.install.rates_off"), Check(i.FintsProduct, "guide.install.fints", "guide.install.fints_missing")]),
            new QuietLine(Ic.Info, new T("guide.hi.install_note")),
            Main());
    }

    // ---- Wie Finanzen deine Bank abruft

    private IComponent Way() => new Card(null, Quiet("guide.way.lead"), Main(
        new ChoiceTiles("way", "guide.way.label", Form,
            [new Tile("eb", "guide.way.eb", "guide.way.eb_line"), new Tile("fints", "guide.way.fints", "guide.way.fints_line"), new Tile("both", "guide.way.both", "guide.way.both_line")], Marks.Way ?? "eb"),
        new QuietLine(Ic.Info, new T("guide.way.later"))));

    // ---- Datenschutz und Bedingungen

    private IComponent Legal() => new Card(null, Quiet("guide.legal.lead"),
        _v.Legal is { } urls
            ? new ValuesBox(new ValueLine(new T("guide.f.privacy"), new CopyText(urls.Privacy)), new ValueLine(new T("guide.f.terms"), new CopyText(urls.Terms)))
            : new Notice("warn", new T("guide.legal.missing")),
        Link("/settings/legal", "guide.legal.open", Ic.Edit),
        new ApplySteps("guide.s.legal", [Check(Facts.LegalDone, "guide.legal.check", "guide.legal.check_wait")]));

    // ---- Enable Banking einrichten

    private static ValueLine Field(string key, IComponent value) => new(new T(key), value);

    private IEnumerable<IComponent> Eb()
    {
        var i = _v.Install;
        var saved = Facts.EbSaved;
        yield return new Card(null, Quiet("guide.eb.lead"));

        IComponent redirect = i.RedirectUrl.Length > 0 ? new CopyText(i.RedirectUrl) : new Notice("warn", new T("guide.install.https_none"));
        IComponent privacy = _v.Legal is { } l ? new CopyText(l.Privacy) : Link("/settings/legal", "guide.legal.open", Ic.Edit, kind: ButtonKind.Quiet);
        IComponent terms = _v.Legal is { } t ? new CopyText(t.Terms) : new Muted("guide.eb.terms_same");
        var fields = new ValuesBox(
            Field("guide.f.env", new Text("Production")), Field("guide.f.key", new T("guide.eb.key_generate")), Field("guide.f.name", new CopyText("Finanzen")),
            Field("guide.f.redirect", redirect), Field("guide.f.desc", new CopyText("Meine privaten Finanzen")), Field("guide.f.mail", new T("guide.eb.mail_own")),
            Field("guide.f.privacy", privacy), Field("guide.f.terms", terms));

        IComponent drop = saved
            ? new Piece((ref Html h) => new ValuesBox(Field("guide.f.appid", new Text(_v.AppId ?? "")), Field("guide.f.env", new Text("Production"))).Write(ref h))
            : new Piece((ref Html h) =>
            {
                if (Form.Problem is { } problem) new Notice("danger", new ProblemText(problem)).Write(ref h);
                new FileDrop("/einrichtung/eb", "file") { Id = "setup-key", Accept = ".pem", TitleKey = "guide.eb.drop_title", HintKey = "guide.eb.drop_hint", SubmitKey = "guide.eb.upload", SendOnChoose = true, Hidden = [("do", "upload")] }.Write(ref h);
            });

        yield return new Card("guide.eb.steps",
            new TextSteps(
                new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("stack"u8); new El(Tag.Strong, new T("guide.eb.s1")).Write(ref h); Quiet("guide.eb.s1_text").Write(ref h); Link("https://enablebanking.com/cp/applications", "guide.eb.open", Ic.External, newTab: true).Write(ref h); h.Close(Tag.Div); }),
                new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("stack"u8); new El(Tag.Strong, new T("guide.eb.s2")).Write(ref h); Quiet("guide.eb.s2_text").Write(ref h); fields.Write(ref h); Quiet("guide.eb.s2_after").Write(ref h); h.Close(Tag.Div); }),
                new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("stack"u8); new El(Tag.Strong, new T("guide.eb.s3")).Write(ref h); drop.Write(ref h); new QuietLine(Ic.Shield, new T("guide.eb.sealed")).Write(ref h); h.Close(Tag.Div); })));

        // the live checks: what the provider said at the last save or check, each failure with the plain way out
        var active = Facts.EbActive;
        var p = _problem;
        var checks = new ApplySteps("guide.eb.checks",
        [
            Check(saved, "guide.chk.key", "guide.chk.key_wait", "guide.chk.key_ok"),
            p == "mismatch" ? Failed("guide.chk.known", "guide.fix.mismatch") : Check(saved, "guide.chk.known", "guide.chk.known_wait"),
            p == "redirect" ? Failed("guide.chk.redirect", saved ? "guide.fix.redirect" : "guide.fix.redirect_new") : p == "missing" ? Failed("guide.chk.redirect", "guide.fix.missing") : Check(saved, "guide.chk.redirect", "guide.chk.redirect_wait"),
            active ? Check(true, "guide.chk.active") : saved ? Check(false, "guide.chk.active", "guide.fix.inactive") : Check(false, "guide.chk.active", "guide.chk.active_wait"),
        ]);
        yield return new Card("guide.eb.checks_title", new Piece((ref Html h) =>
        {
            h.Use("p/SetupPage.js");
            h.Open(Tag.Div); h.Class("stack"u8); h.Set(Attr.Data("setup-live"), active ? "ok" : "wait");
            checks.Write(ref h);
            if (p == "provider") new Notice("warn", new T("guide.fix.provider")).Write(ref h);
            if (saved) new PostButton("/einrichtung/eb", "guide.eb.recheck") { Fields = [("do", "recheck")], Mini = false, IconName = Ic.Refresh, Kind = ButtonKind.Tonal }.Write(ref h);
            if (saved && !active) new QuietLine(Ic.Clock, new T("guide.eb.auto")).Write(ref h);
            h.Close(Tag.Div);
        }), Main());
    }

    // ---- FinTS einrichten

    private IEnumerable<IComponent> Fints()
    {
        var product = _v.Install.FintsProduct;
        yield return new Card(null, Quiet("guide.fints.lead"));
        IComponent pid;
        if (product) pid = new ApplySteps("guide.fints.s2", [Check(true, "guide.fints.pid_ok", okNote: "guide.fints.pid_ok_note")]);
        else if (_admin)
            pid = new Form("/einrichtung/fints", new HiddenField("do", "pid"), new FormControl("productId", "guide.fints.pid_label", Form, maxLength: 64).Required().Raw(), new Button("guide.fints.pid_save", ButtonKind.Tonal) { IconName = Ic.Check }) { Id = "setup-pid" };
        else pid = new Notice("warn", new T("guide.fints.ask_admin"));
        var connect = product ? Link("/settings/banks/fints", "guide.fints.connect", Ic.Lock) : new Muted("guide.fints.connect_wait");
        yield return new Card("guide.fints.steps",
            new TextSteps(
                new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("stack"u8); new El(Tag.Strong, new T("guide.fints.s1")).Write(ref h); Quiet("guide.fints.s1_text").Write(ref h); Link("https://www.hbci-zka.de/register/prod_register.htm", "guide.fints.open", Ic.External, newTab: true).Write(ref h); h.Close(Tag.Div); }),
                new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("stack"u8); new El(Tag.Strong, new T("guide.fints.s2")).Write(ref h); pid.Write(ref h); h.Close(Tag.Div); }),
                new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("stack"u8); new El(Tag.Strong, new T("guide.fints.s3")).Write(ref h); connect.Write(ref h); h.Close(Tag.Div); })));
        yield return new Card("guide.fints.checks", new ApplySteps("guide.fints.checks", [Check(product, "guide.fints.chk_pid", "guide.fints.chk_pid_wait"), Check(Facts.FintsConnection, "guide.fints.chk_conn", "guide.fints.chk_conn_wait")]), Main());
    }

    // ---- Bank verbinden

    private IEnumerable<IComponent> Bank()
    {
        var useEb = Marks.Way is not "fints";
        var useFints = Marks.Way is "fints" or "both";
        List<IComponent> body = [Quiet("guide.bank.lead")];
        if (useEb && !(Facts.EbSaved && Facts.EbActive)) body.Add(new Notice("warn", new T("guide.bank.need_eb"), new Text(" "), Link("/einrichtung/eb", "guide.bank.go_eb", Ic.Right, kind: ButtonKind.Quiet)));
        else if (useEb) body.Add(Link("/settings/banks/connect", "guide.bank.connect", Ic.External));
        if (useFints && Facts.FintsConnection is false && _v.Install.FintsProduct) body.Add(Link("/settings/banks/fints", "guide.fints.connect", Ic.Lock));
        var connections = _banks?.Connections ?? [];
        body.Add(new ApplySteps("guide.bank.checks",
            [Check(connections.Count > 0, "guide.bank.chk_conn", "guide.bank.chk_conn_wait"), Check(Facts.BankConnected, "guide.bank.chk_acc", "guide.bank.chk_acc_wait")]));
        body.Add(new QuietLine(Ic.Info, new T("guide.bank.note")));
        yield return new Card(null, [.. body]);
        yield return Main();
    }

    // ---- Konten prüfen

    private IEnumerable<IComponent> Accounts()
    {
        const string back = "?back=%2Feinrichtung%2Faccounts";
        List<IComponent> body = [Quiet("guide.accounts.lead")];
        if (_accounts.Count == 0) body.Add(new Notice("", new T("guide.accounts.none")));
        else
            body.Add(new RowList(_accounts.Select(a => (IComponent)new ListRow(new Lead(Ic.Edit), new Text(a.Name),
                new Piece((ref Html h) => { h.Text(a.Institution); if (a.IbanLast4 is { Length: > 0 } last) h.Text(" · …" + last); }),
                new Piece(static (ref Html h) => Icon.Write(ref h, Ic.Right, "chev"))) { Href = "/accounts/" + a.Id.ToString("D") + "/edit" + back })));
        body.Add(Link("/accounts/new" + back, "guide.accounts.add", Ic.Plus));
        yield return new Card(null, [.. body]);
        yield return Main();
    }

    // ---- Ältere Buchungen

    private IComponent Import() => new Card(null, Quiet("guide.import.lead"),
        Link("/settings/import?back=%2Feinrichtung%2Fimport", "guide.import.open", Ic.Right),
        new ApplySteps("guide.import.checks", [Check(Facts.ImportApplied, "guide.import.chk", "guide.import.chk_wait")]),
        new QuietLine(Ic.Info, new T("guide.import.note")));

    // ---- Fertig

    private IEnumerable<IComponent> End()
    {
        var steps = SetupPlan.Counted(Marks.Way).Where(s => s is not (SetupSteps.Hi or SetupSteps.Way)).Select(s =>
        {
            var done = SetupPlan.State(s, Marks, Facts) == StepState.Done;
            return new ApplyStep("guide.s." + s, done ? ApplyState.Done : ApplyState.Waiting, done ? null : "guide.end.later");
        }).ToArray();
        List<IComponent> body = [new ApplySteps("guide.end.summary", steps), new QuietLine(Ic.Info, new T("guide.end.note"))];
        if (!SetupPlan.Finished(Marks, Facts)) body.Add(new PostButton("/einrichtung/end", "guide.end.dismiss") { Fields = [("do", "dismiss")], Mini = false, IconName = Ic.X });
        yield return new Card(null, [.. body]);
        yield return Main();
    }
}

/// <summary>Einstellungen › Einrichtung: where the guided setup stands and the way back into it, also after it was dismissed (the reminder on Start comes back with "Erinnerung wieder zeigen").</summary>
[Page("/settings/setup", FinanzenHost.Perm.Write, MaxBody = 4096)]
// ReadSetup is one statement batch plus the reads of the installation settings (the address, rates, the product id) and the legal links: 5 trips
[Budget(Calls = 3, Trips = 8, Kb = 100)]
public sealed class SetupSettingsPage(ReadSetup read, SaveSetup save) : Page
{
    private SetupView _v = null!;

    public override async ValueTask Load(PageContext c)
    {
        var view = await c.Run(read, new None());
        if (!view.Ok) { c.Fail(view.Error!); return; }
        _v = view.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(save, new SetupChange("reopen"));
        return done.Ok ? PageResult.Redirect("/settings/setup", "guide.reopened") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var counted = SetupPlan.Counted(_v.Marks.Way);
        var finished = SetupPlan.Finished(_v.Marks, _v.Facts);
        List<IComponent> body =
        [
            new Muted(finished ? "guide.settings.finished" : "guide.settings.lead"),
            new Meter(SetupPlan.DoneCount(_v.Marks, _v.Facts), counted.Count) { TextKey = "guide.done_of", LabelKey = "guide.progress" },
            new LinkButton("/einrichtung", finished ? "guide.settings.again" : "guide.resume", ButtonKind.Primary) { IconName = Ic.Right },
        ];
        if (_v.Marks.Dismissed && !finished) body.Add(new PostButton("/settings/setup", "guide.settings.reopen") { Mini = false, IconName = Ic.Bell });
        page.Title("settings.setup").Back("/settings").Layout("narrow stack");
        page.Add(new Card(null, [.. body]));
    }
}
