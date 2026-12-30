using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Banks;
using Finance.Banks.EnableBanking;
using Finance.Services;
using Base.Web;
using Finance.Setup;

namespace Finance.Pages;

/// <summary>Choosing a bank (PAGES.md): the country, the kind of account and a search over the provider's list; the choice makes the connection and sends the browser to the bank's page. The person confirms first (AUTH-15, <see cref="ConnectBank"/>).</summary>
[Page("/settings/banks/connect", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BankConnectPage(ReadBankInstitutions institutions, ConnectBank connect) : Page
{
    /// <summary>The countries the provider serves that a person here is likely to want; the list is the 0.x one.</summary>
    public static readonly string[] Countries = ["DE", "AT", "CH", "NL", "BE", "LU", "FR", "ES", "PT", "IT", "IE", "DK", "SE", "FI", "NO", "PL", "CZ", "GB"];
    private const int Shown = 40;

    private string _country = "DE", _psu = "personal", _q = "";
    private InstitutionList _list = new([], null);
    private Error? _failed;

    public override async ValueTask Load(PageContext c)
    {
        _country = c.Query("country") is { } country && Countries.Contains(country) ? country : "DE";
        _psu = c.Query("psu") is "business" ? "business" : "personal";
        _q = (c.Query("q") ?? "").Trim();
        var result = await c.Run(institutions, new InstitutionsQuery(_country));
        if (!result.Ok && result.Error!.Code == "bank.no_profile") { c.Redirect("/settings/banks/profile"); return; }
        if (result.Ok) _list = result.Value; else _failed = result.Error;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(connect, new ConnectRequest(form.Get("institution"), form.Get("country"), form.Get("psuType")));
        if (!made.Ok) return PageResult.Again(made.Error!);
        return PageResult.RedirectOut(new Uri(made.Value), BankUrls.AuthHosts);
    }

    public override void Define(PageBody page)
    {
        page.Title("banks.pick.title").Back(BankLinks.All).Layout("stack");
        if (BankPageParts.Problem(Form.Problem) is { } problem) page.Add(problem);
        page.Add(new Card(null, new Form("/settings/banks/connect",
            new FormGrid(
                new FormControl("q", "banks.pick.search", Form, ControlKind.Search, 100, _q).Hints("off"),
                new FormSelect("country", "banks.pick.country", Form, [.. Countries.Select(x => new Choice(x, "country." + x.ToLowerInvariant()))], _country) { Search = true },
                new FormSegmented("psu", "banks.pick.type", Form, [new Choice("personal", "banks.psu.personal"), new Choice("business", "banks.psu.business")], _psu)) { Line = true },
            // with script the list follows what is typed and chosen by itself
            new El(Tag.Noscript, new El(Tag.Div, new Button("banks.pick.show", ButtonKind.Tonal)).Class("cluster").Class("end"))) { Get = true }));
        List<IComponent> results = [];
        if (_failed is not null) { results.Add(new Notice("danger", new ProblemText(_failed))); page.Add(Results(results)); return; }
        var shown = _list.Items.Where(b => b.PsuTypes.Count == 0 || b.PsuTypes.Contains(_psu, StringComparer.OrdinalIgnoreCase)).Where(b => _q.Length == 0 || b.Name.Contains(_q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (shown.Count == 0)
        {
            results.Add(new EmptyState(Ic.Globe, _q.Length > 0 ? "banks.pick.nothing" : _list.EmptyReason is { } reason ? "err." + reason : "err.bank.empty_list"));
            page.Add(Results(results));
            return;
        }
        results.Add(new BankChoices(shown.Take(Shown).ToList(), _country, _psu));
        if (shown.Count > Shown) results.Add(new Muted(new T("banks.pick.more")));
        results.Add(new Muted(new T("banks.pick.hint")));
        page.Add(Results(results));
    }

    /// <summary>What the search changes, in one box: with script the page asks the server again as the person types and swaps this box (the server stays the one that searches; without script the button does it).</summary>
    private static IComponent Results(List<IComponent> parts) => new El(Tag.Div, [.. parts]).Set(Attr.Id, "bank-results").Class("stack");

    /// <summary>The banks of the list, one raised row each; the row's button is a form that posts the choice.</summary>
    private sealed class BankChoices(IReadOnlyList<InstitutionView> banks, string country, string psu) : IComponent
    {
        public void Write(ref Html h)
        {
            PartRow.Rows(banks.Select(b => new PartRow(PartRow.Tile("bank", 5), new Text(b.Name), null,
                BankSignInPage.Needed(b, psu)
                    ? new LinkButton(BankSignInPage.Address(b.Name, country, psu), "banks.pick.choose", ButtonKind.Tonal) { IconName = Ic.Right }
                    : new Piece((ref Html w) => PostButton.Write(ref w, "/settings/banks/connect", "banks.pick.choose", ButtonKind.Tonal, Ic.Right, false, [("institution", b.Name), ("country", country), ("psuType", psu)]))) { Keys = true }), two: true).Write(ref h);
        }
    }
}

/// <summary>
/// The sign-in a bank wants typed into the app (ARCHITECTURE 6.1): the way to sign in the bank offers (hidden ones are not shown) and, for the chosen way, the fields
/// the provider describes (title, description as the hint, <c>template</c> as the input pattern, a password-like name as a password input). They go to the provider
/// in the one request that starts the connection and are kept nowhere, logged nowhere and never written back into the page. A bank that wants none is connected
/// straight from the list.
/// </summary>
[Page("/settings/banks/connect/sign-in", FinanzenHost.Perm.Write, MaxBody = 8192)]
public sealed class BankSignInPage(ReadBankInstitutions institutions, ConnectBank connect) : Page
{
    private string _country = "DE", _psu = "personal", _name = "";
    private InstitutionView? _bank;
    private Error? _failed;

    /// <summary>Whether a bank needs this page for this kind of person: it offers a choice of ways, or a way with fields.</summary>
    public static bool Needed(InstitutionView bank, string psu)
    {
        var methods = Methods(bank, psu);
        return methods.Count > 1 || methods.Any(m => m.Fields.Count > 0);
    }

    private static IReadOnlyList<EbAuthMethod> Methods(InstitutionView bank, string psu) =>
        new EbBank(bank.Name, bank.Country, bank.PsuTypes, null, [], bank.AuthMethods).MethodsFor(psu);

    public static string Address(string name, string country, string psu) =>
        "/settings/banks/connect/sign-in?institution=" + Uri.EscapeDataString(name) + "&country=" + Uri.EscapeDataString(country) + "&psu=" + Uri.EscapeDataString(psu);

    public override async ValueTask Load(PageContext c) => await ReadAsync(c);

    /// <summary>The bank of the address, found in the provider's list (also for a post: a post does not run <see cref="Load"/>).</summary>
    private async Task ReadAsync(PageContext c)
    {
        _country = c.Query("country") is { } country && BankConnectPage.Countries.Contains(country) ? country : "DE";
        _psu = c.Query("psu") is "business" ? "business" : "personal";
        _name = c.Query("institution") ?? "";
        var result = await c.Run(institutions, new InstitutionsQuery(_country));
        if (!result.Ok && result.Error!.Code == "bank.no_profile") { c.Redirect("/settings/banks/profile"); return; }
        if (!result.Ok) { _failed = result.Error; return; }
        _bank = result.Value.Items.FirstOrDefault(b => string.Equals(b.Name, _name, StringComparison.OrdinalIgnoreCase));
        if (_bank is null) c.Redirect("/settings/banks/connect?country=" + _country);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await ReadAsync(c);
        if (_bank is null) return PageResult.Redirect("/settings/banks/connect?country=" + _country);
        var methods = Methods(_bank, _psu);
        var method = methods.Count == 1 ? methods[0].Name : form.Get("auth_method");
        Dictionary<string, string> typed = [];
        var chosen = methods.ToList().FindIndex(m => m.Name == method);
        if (chosen >= 0)
            for (var f = 0; f < methods[chosen].Fields.Count; f++)
                if (form.Get(FieldName(chosen, f)) is { Length: > 0 } value) typed[methods[chosen].Fields[f].Name] = value;
        var made = await c.Run(connect, new ConnectRequest(_bank.Name, _country, _psu, null, string.IsNullOrEmpty(method) ? null : method, typed));
        if (!made.Ok) return PageResult.Again(made.Error!);
        return PageResult.RedirectOut(new Uri(made.Value), BankUrls.AuthHosts);
    }

    private static string FieldName(int method, int field) => "c." + method + "." + field;

    public override void Define(PageBody page)
    {
        page.Title("banks.sign.title").Back("/settings/banks/connect?country=" + _country + "&psu=" + _psu).Layout("narrow stack");
        if (_failed is not null) { page.Add(new Notice("danger", new ProblemText(_failed))); return; }
        if (_bank is null) return;
        var methods = Methods(_bank, _psu);
        const string id = "dialog-form";
        List<IComponent> fields = [new Muted(new Say("banks.sign.text", ("bank", _bank.Name)))];
        if (BankPageParts.Problem(Form.Problem) is { } problem) fields.Add(problem);
        if (methods.Count > 1)
            fields.Add(new FormSelect("auth_method", "banks.sign.method", Form, [.. methods.Select(m => new Choice(m.Name, "", Text: m.Title))], methods[0].Name) { Dropdown = true });
        for (var m = 0; m < methods.Count; m++)
        {
            List<IComponent> group = [];
            for (var f = 0; f < methods[m].Fields.Count; f++) group.Add(new CredentialField(FieldName(m, f), _bank.Name, methods[m].Fields[f], methods.Count == 1));
            if (group.Count > 0) fields.Add(new El(Tag.Div, [.. group]).Class("sign-method").Class("stack").Set(Attr.Data("method"), methods[m].Name));
        }
        page.AddDialog(new DialogCard("banks.sign.title", "/settings/banks/connect?country=" + _country,
            [new Form(Address(_bank.Name, _country, _psu), [.. fields]) { Id = id }], [],
            [new LinkButton("/settings/banks/connect?country=" + _country + "&psu=" + _psu, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("banks.sign.go", ButtonKind.Primary) { IconName = Ic.Right, FormId = id }], 's'));
    }

    /// <summary>One field the bank describes. Written by hand because its words are the provider's (or the table's), not keys of the catalogue; the value is never written back.</summary>
    /// <remarks>With several ways to sign in every way's fields are written, but only the chosen way's are asked for: a field the browser must have filled is marked
    /// <c>required</c> only when the bank has one way; else it carries <c>data-required</c> and the page's script asks for the shown way's fields and switches the
    /// others off (a hidden field that is required stops the form without a word). Without script the server checks the chosen way's fields.</remarks>
    private sealed class CredentialField(string name, string bank, EbCredentialField field, bool only) : IComponent
    {
        public void Write(ref Html h)
        {
            var look = EbFieldTexts.Of(bank, field);
            var fieldId = "f-" + name.Replace('.', '-');
            h.Open(Tag.Div); h.Class("field"u8);
            h.Open(Tag.Label); h.Set(Attr.For, fieldId); if (look.LabelKey is not null) h.T(look.LabelKey); else h.Text(field.Title); h.Close(Tag.Label);
            h.Open(Tag.Input); h.Class("input"u8); h.Set(Attr.Id, fieldId); h.Set(Attr.NameOf, name); h.Set(Attr.Type, look.InputType); h.Set(Attr.Value, "");
            h.Set(Attr.Maxlength, "200"); h.Set(Attr.Autocomplete, "off"); h.Set(Attr.Autocapitalize, "none"); h.Set(Attr.Spellcheck, "false");
            if (field.Template is { Length: > 0 } template && !template.Any(char.IsControl)) h.Set(Attr.Pattern, template);
            if (look.InputType == "tel") h.Set(Attr.Inputmode, "tel");
            if (field.Required) { if (only) h.Flag(Attr.Required); else h.Set(Attr.Data("required"), "1"); }
            if (look.HintKey is not null || field.Description is not null) h.Set(Attr.AriaDescribedBy, fieldId + "-hint");
            h.Close(Tag.Input);
            if (look.HintKey is not null) { h.Open(Tag.P); h.Class("field-hint"u8); h.Set(Attr.Id, fieldId + "-hint"); h.T(look.HintKey); h.Close(Tag.P); }
            else if (field.Description is not null) { h.Open(Tag.P); h.Class("field-hint"u8); h.Set(Attr.Id, fieldId + "-hint"); h.Text(field.Description); h.Close(Tag.P); }
            h.Close(Tag.Div);
        }
    }
}

/// <summary>Renewing the access of a connection whose consent ends or has ended: the same bank, a new consent; the accounts and their history stay. The person confirms first.</summary>
[Page("/settings/banks/{id:guid}/renew", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BankRenewPage(ReadBankChoice read, ConnectBank connect) : Page
{
    private BankConnection? _connection;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _connection = result.Value.Connection;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var made = await c.Run(connect, new ConnectRequest(null, null, null, id));
        if (!made.Ok) return made.Error!.Code == "not_found" ? PageResult.Fail(made.Error) : PageResult.Again(made.Error);
        return PageResult.RedirectOut(new Uri(made.Value), BankUrls.AuthHosts);
    }

    public override void Define(PageBody page)
    {
        var name = _connection?.Institution ?? "";
        page.Title("banks.renew_title").AddDialog(new RenewCard(name, $"/settings/banks/{_connection!.Id}/renew", BankLinks.Page(_connection.Id)));
    }

    private sealed class RenewCard(string bank, string action, string back) : IComponent
    {
        private static List<IComponent> Body(string bank, string action, string id)
        {
            List<IComponent> body = [];
            body.Add(new El(Tag.Div, new Piece((ref Html w) => { w.Use(AccountCards.Css); new BankPlate(bank).Write(ref w); })).Class("cluster"));
            body.Add(new Muted(new Say("banks.renew_text", ("bank", bank))));
            body.Add(new Form(action) { Id = id, Layout = "" });
            return body;
        }

        public void Write(ref Html h)
        {
            const string id = "dialog-form";
            new DialogCard("banks.renew_title", back,
                [new El(Tag.Div, [.. Body(bank, action, id)]).Class("stack")], [],
                [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("banks.action.renew", ButtonKind.Primary) { FormId = id, IconName = Ic.Right }], 's').Write(ref h);
        }
    }
}

/// <summary>
/// The page the bank sends the browser back to (<see cref="BankUrls.CallbackPath"/>). It changes nothing by being opened: it shows what the bank said as a form, and sending the form (with script at once, without by its button) is what makes the
/// connection, under the session's own token. The state works once for its person and is stored only as its hash (ARCHITECTURE 6.1). When the bank refused, or the way here was not a connect attempt, it says so.
/// </summary>
[Page(BankUrls.CallbackPath, FinanzenHost.Perm.Write, MaxBody = 8192, BounceCrossSite = true)]
public sealed class BankCallbackPage(FinishBankConnection finish) : Page
{
    private string _state = "", _code = "", _error = "", _said = "";
    private Error? _failed;

    public override ValueTask Load(PageContext c)
    {
        (_state, _code, _error, _said) = (c.Query("state") ?? "", c.Query("code") ?? "", c.Query("error") ?? "", c.Query("error_description") ?? "");
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(finish, new BankFinish(new FinishRequest(form.Get("state"), form.Get("code"), form.Get("error"), form.Get("said")), PsuContext.Of(c.Request.HttpContext)));
        if (!done.Ok) { (_failed, _said) = (done.Error, form.Get("said") ?? ""); return PageResult.Render(done.Error!.Status); }
        // what was made is chosen next: a new connection's accounts wait for the person, a renewal has its accounts already
        if (BankConcern.Unchosen(done.Value)) return PageResult.Redirect("/settings/banks/choose/" + done.Value.Id);
        return PageResult.Redirect(BankLinks.Page(done.Value.Id), done.Value.Accounts.Count == 0 ? "bank.callback.no_accounts" : "banks.choose.renewed");
    }

    public override void Define(PageBody page)
    {
        if (_failed is not null || _state.Length == 0 || _code.Length == 0 && _error.Length == 0)
        {
            // the way back from the bank has no page behind it: what went wrong is the page itself, not a window over an empty one
            page.Title("bank.callback.failed_title").Layout("narrow stack");
            var body = new List<IComponent> { new Notice("danger", _failed is not null ? new ProblemText(_failed) : new Say("err.bank.state_invalid")) };
            if (_failed is not null && _said.Length > 0) body.Add(new Muted(new Say("bank.callback.said", ("text", _said.Length > 300 ? _said[..300] : _said))));
            body.Add(new El(Tag.Div, new LinkButton(BankLinks.All, "bank.callback.back", ButtonKind.Quiet) { IconName = Ic.Left },
                new LinkButton("/settings/banks/connect", "bank.callback.again", ButtonKind.Primary) { IconName = Ic.Refresh }).Class("cluster").Class("end"));
            page.Add(new Card(null, [.. body]));
            return;
        }
        page.Title("bank.callback.working").Layout("narrow stack");
        const string id = "callback";
        page.AddDialog(new DialogCard("bank.callback.working", BankLinks.All,
            [new Notice("", new T("bank.callback.working")),
             new Form(BankUrls.CallbackPath, new HiddenField("state", _state), new HiddenField("code", _code), new HiddenField("error", _error), new HiddenField("said", _said)) { Id = id, Layout = "" }], [],
            [new LinkButton(BankLinks.All, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("bank.callback.finish", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 's'));
    }
}

/// <summary>What happens to each account of a bank, once it is connected (PAGES.md): a new account here, one of the person's own that is still empty, or not this one. Applies at once, all or nothing.</summary>
[Page("/settings/banks/choose/{chooseId:guid}", FinanzenHost.Perm.Write, MaxBody = 16 * 1024)]
public sealed class BankChoosePage(ReadBankChoice read, ChooseBankAccounts choose, Base.Web.Settings.SettingsStore settings) : Page
{
    private BankChoiceView _view = null!;
    private string? _key;      // the guided setup's step this goes on through: ?setup=, else "bank" for a person in the middle of the setup (the bank's way back loses the address)

    /// <summary>A person in the middle of the guided setup (begun, not hidden) goes on through the frame: it asks the step again and shows the next one.</summary>
    private async ValueTask<string?> StepAsync(PageContext c) =>
        SetupFrame.From(c) ?? ((await settings.GetAllAsync(c.Caller!.UserId, c.Ct)).TryGetValue(SetupPlan.SettingKey, out var json) && SetupPlan.Parse(json, FinanceSetup.Declared) is { Started: true, Dismissed: false } ? SetupSteps.Bank : null);

    public override async ValueTask Load(PageContext c)
    {
        _key = await StepAsync(c);
        var result = await c.Run(read, new ById(c.RouteGuid("chooseId") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        if (!BankConcern.Unlinked(_view.Connection)) c.Redirect(BankLinks.Page(_view.Connection.Id));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("chooseId") ?? Guid.Empty;
        var shown = await c.Run(read, new ById(id));
        if (!shown.Ok) return PageResult.Fail(shown.Error!);
        List<ChoiceItem> picks = [];
        foreach (var a in shown.Value.Connection.Accounts.Where(a => a.AccountId is null))
        {
            var pick = form.Get("a." + a.Id.ToString("N"));
            var (choice, account) = pick.StartsWith("existing:", StringComparison.Ordinal) ? ("existing", Guid.TryParse(pick["existing:".Length..], out var own) ? own : (Guid?)null) : (pick, null);
            picks.Add(new ChoiceItem(a.Id, choice, account, a.Currency is null && form.Get("c." + a.Id.ToString("N")) is { Length: 3 } cur ? cur : null));
        }
        var done = await c.Run(choose, new BankChoice(id, new ChoiceRequest(picks, form.Get("keepIban") == "1")));
        if (!done.Ok) return PageResult.From(done.Error!);
        var key = await StepAsync(c);
        return PageResult.Redirect(key is null ? BankLinks.Page(id) : SetupFrame.AfterStep(key), "banks.choose.done");
    }

    /// <summary>EUR first, then USD, GBP, CHF and what the person's accounts already use.</summary>
    private IEnumerable<string> Currencies() => new[] { "EUR", "USD", "GBP", "CHF" }.Concat(_view.Currencies ?? []).Distinct();

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var open = _view.Connection.Accounts.Where(a => a.AccountId is null).ToList();
        List<IComponent> rows = [];
        foreach (var a in open)
        {
            List<Choice> options = [];
            options.Add(new Choice("new", "banks.choose.new"));
            var fits = _view.Own.Where(x => (a.Currency is null || x.Currency == a.Currency) && (x.For is null || x.For.Contains(a.Id))).ToList();
            options.AddRange(fits.Select(x => new Choice("existing:" + x.Id, "", Text: x.Name)));
            options.Add(new Choice("skip", "banks.choose.skip"));
            // one row per account: its name with "...last4 · currency" as its label, the select under it; the select's own label ("Damit soll geschehen") is kept for readers but not shown
            var meta = (a.IbanLast4 is { } last ? "…" + last : "") + (a.IbanLast4 is not null && a.Currency is not null ? " · " : "") + (a.Currency ?? "");
            rows.Add(new ListRow(null, new Text(a.DisplayName), new Text(meta)) { Extra = [
                new FormSelect("a." + a.Id.ToString("N"), "banks.choose.with", Form, [.. options], a.Sync && a.Currency is not null ? "new" : "skip") { Dropdown = options.Count > 4 },
                .. a.Currency is null ? new IComponent[] { new FormSelect("c." + a.Id.ToString("N"), "banks.choose.currency", Form, [.. Currencies().Select(x => new Choice(x, "", Text: x))], "EUR").Hint("banks.choose.currency_hint") } : []] });
        }
        List<IComponent> fields = [new RowList(rows) { Variant = ListVariant.Tray }, new FormSwitch("keepIban", "account.keep_iban", Form, false, "account.keep_iban_ask")];
        // the title names the bank ("Konten von {bank}"); the tab title is the bank's name, the text key has a value the tab title cannot carry
        // an account a file made has bookings already: say how many, and that what the bank lists too is not taken twice
        foreach (var x in _view.Own.Where(x => x.Bookings > 0 && x.For is { Count: > 0 }))
            fields.Add(new Muted(new Piece((ref Html h) => { h.Text(x.Name); h.Text(": "); h.Plural("banks.choose.has", x.Bookings); })));
        page.TitleOf(_view.Connection.Institution).AddDialog(new DialogCard("banks.choose.title", BankLinks.Page(_view.Connection.Id),
            [new Muted(new T("banks.choose.text")), new Form($"/settings/banks/choose/{_view.Connection.Id}" + FinTsNext.Query(_key), [.. fields]) { Id = id }], [],
            [new LinkButton(BankLinks.Page(_view.Connection.Id), "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button(_key is null ? "banks.choose.save" : "guide.save_next", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 's') { TitleValues = [("bank", _view.Connection.Institution)] });
    }
}

/// <summary>The question before a connection is disconnected: the bank is not read any more and its session is closed; the accounts and the bookings stay.</summary>
[Page("/settings/banks/{id:guid}/remove", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BankRemovePage(ReadBankChoice read, RemoveBankConnection remove) : Page
{
    private BankConnection? _connection;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _connection = result.Value.Connection;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(remove, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (done.Ok) return PageResult.Redirect(BankLinks.All, "banks.removed");
        return done.Error!.Code == "bank.sync_running" ? PageResult.Redirect(BankLinks.Page(c.RouteGuid("id") ?? Guid.Empty), "err.bank.sync_running") : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("banks.remove_title").AddDialog(new Confirm("banks.remove_title", "banks.remove_text", "bank", _connection!.Institution, "banks.action.remove", $"/settings/banks/{_connection.Id}/remove", BankLinks.Page(_connection.Id)) { IconName = Ic.X });
}
