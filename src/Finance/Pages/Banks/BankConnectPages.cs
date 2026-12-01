using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Banks;
using Finance.Banks.EnableBanking;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The page that hands the person on to the bank's own page (the access is allowed there, not here). A post cannot answer with an address of another server (the content policy's <c>form-action</c> refuses it), so the answer is this page: a link
/// to the bank, and with script it is followed at once. Stopgap "base 1.x: PageResult.GoOn" for the base's own page that moves on (<see cref="GoOn"/>), which only the sign-out of the hub may use today.
/// </summary>
internal sealed class BankGoOn(string bank, string url) : IComponent
{
    public void Write(ref Html h)
    {
        new DialogCard("banks.going_title", "/settings/banks",
            [new Notice("", new Say("banks.going", ("bank", bank))), new El(Tag.Div, new LinkButton(url, "banks.go", ButtonKind.Primary) { IconName = Ic.Right }).Class("bank-go")],
            [], [new LinkButton("/settings/banks", "common.cancel", ButtonKind.Quiet)], 's').Write(ref h);
    }
}

/// <summary>Choosing a bank (PAGES.md): the country, the kind of account and a search over the provider's list; the choice makes the connection and sends the browser to the bank's page. The person confirms first (AUTH-15, <see cref="ConnectBank"/>).</summary>
[Page("/settings/banks/connect", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BankConnectPage(ReadBankInstitutions institutions, ConnectBank connect, TimeProvider time) : Page
{
    /// <summary>The countries the provider serves that a person here is likely to want; the list is the 0.x one.</summary>
    public static readonly string[] Countries = ["DE", "AT", "CH", "NL", "BE", "LU", "FR", "ES", "PT", "IT", "IE", "DK", "SE", "FI", "NO", "PL", "CZ", "GB"];
    private const int Shown = 40;

    private string _country = "DE", _psu = "personal", _q = "";
    private InstitutionList _list = new([], null);
    private Error? _failed;
    private IComponent? _confirm;
    private string? _goTo, _goBank;

    public override async ValueTask Load(PageContext c)
    {
        _country = c.Query("country") is { } country && Countries.Contains(country) ? country : "DE";
        _psu = c.Query("psu") is "business" ? "business" : "personal";
        _q = (c.Query("q") ?? "").Trim();
        _confirm = BankPageParts.ConfirmFirst(c, time, "bank.connect");
        var result = await c.Run(institutions, new InstitutionsQuery(_country));
        if (!result.Ok && result.Error!.Code == "bank.no_profile") { c.Redirect("/settings/banks/profile"); return; }
        if (result.Ok) _list = result.Value; else _failed = result.Error;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(connect, new ConnectRequest(form.Get("institution"), form.Get("country"), form.Get("psuType")));
        if (!made.Ok) return PageResult.Again(made.Error!);
        (_goTo, _goBank) = (made.Value, form.Get("institution"));
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        if (_goTo is not null) { page.Title("banks.going_title").AddDialog(new BankGoOn(_goBank!, _goTo)); return; }
        page.Title("banks.pick.title").Back("/settings/banks").Layout("narrow stack");
        if (_confirm is not null) page.Add(_confirm);
        if (BankPageParts.Problem(Form.Problem) is { } problem) page.Add(problem);
        page.Add(new Card(null, new Form("/settings/banks/connect",
            new FormSelect("country", "banks.pick.country", Form, [.. Countries.Select(x => new Choice(x, "banks.country." + x.ToLowerInvariant()))], _country) { Search = true },
            new FormSegmented("psu", "banks.pick.type", Form, [new Choice("personal", "banks.psu.personal"), new Choice("business", "banks.psu.business")], _psu),
            new FormControl("q", "banks.pick.search", Form, ControlKind.Search, 100, _q).LabelHidden().Hints("off"),
            new El(Tag.Div, new Button("banks.pick.show", ButtonKind.Tonal)).Class("form-actions")) { Get = true }));
        if (_failed is not null) { page.Add(new Notice("danger", new ProblemText(_failed))); return; }
        var shown = _list.Items.Where(b => b.PsuTypes.Count == 0 || b.PsuTypes.Contains(_psu, StringComparer.OrdinalIgnoreCase)).Where(b => _q.Length == 0 || b.Name.Contains(_q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (shown.Count == 0)
        {
            page.Add(new EmptyState(Ic.Globe, _q.Length > 0 ? "banks.pick.nothing" : _list.EmptyReason is { } reason ? "err." + reason : "err.bank.empty_list"));
            return;
        }
        page.Add(new Card(null, new BankChoices(shown.Take(Shown).ToList(), _country, _psu, shown.Count > Shown)) { Flush = true });
        page.Add(new El(Tag.P, new T("banks.pick.hint")).Class("muted"));
    }

    /// <summary>The banks of the list, one row each; the row's button is a form that posts the choice.</summary>
    private sealed class BankChoices(IReadOnlyList<InstitutionView> banks, string country, string psu, bool more) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul); h.Class("acc-rows"u8);
            foreach (var b in banks)
            {
                h.Open(Tag.Li); h.Class("acc-row"u8);
                h.Open(Tag.Div); h.Class("acc-main"u8);
                new Avatar(b.Name) { IconName = "bank", Cat = 4 }.Write(ref h);
                h.Open(Tag.Span); h.Class("acc-text"u8); h.Open(Tag.Span); h.Class("acc-name"u8); h.Text(b.Name); h.Close(Tag.Span); h.Close(Tag.Span);
                h.Close(Tag.Div);
                PostButton.Write(ref h, "/settings/banks/connect", "banks.pick.choose", ButtonKind.Tonal, Ic.Right, false, [("institution", b.Name), ("country", country), ("psuType", psu)]);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
            if (more) { h.Open(Tag.P); h.Class("muted"u8); h.Class("bank-more"u8); h.T("banks.pick.more"); h.Close(Tag.P); }
        }
    }
}

/// <summary>Renewing the access of a connection whose consent ends or has ended: the same bank, a new consent; the accounts and their history stay. The person confirms first.</summary>
[Page("/settings/banks/{id:guid}/renew", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BankRenewPage(ReadBankChoice read, ConnectBank connect, TimeProvider time) : Page
{
    private BankConnection? _connection;
    private IComponent? _confirm;
    private string? _goTo;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _connection = result.Value.Connection;
        _confirm = BankPageParts.ConfirmFirst(c, time, "bank.connect");
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var made = await c.Run(connect, new ConnectRequest(null, null, null, id));
        if (!made.Ok) return made.Error!.Code == "not_found" ? PageResult.Fail(made.Error) : PageResult.Again(made.Error);
        // the name of the bank is the one on the page of the connection: a post does not load, so it is asked again here
        var again = await c.Run(read, new ById(id));
        (_goTo, _connection) = (made.Value, again.Ok ? again.Value.Connection : null);
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var name = _connection?.Institution ?? "";
        if (_goTo is not null) { page.Title("banks.going_title").AddDialog(new BankGoOn(name, _goTo)); return; }
        page.Title("banks.renew_title").AddDialog(new RenewCard(_confirm, name, $"/settings/banks/{_connection!.Id}/renew"));
    }

    private sealed class RenewCard(IComponent? confirm, string bank, string action) : IComponent
    {
        private static List<IComponent> Body(IComponent? confirm, string bank, string action, string id)
        {
            List<IComponent> body = [];
            if (confirm is not null) body.Add(confirm);
            body.Add(new El(Tag.P, new Say("banks.renew_text", ("bank", bank))).Class("muted"));
            body.Add(new Form(action) { Id = id, Layout = "" });
            return body;
        }

        public void Write(ref Html h)
        {
            const string id = "dialog-form";
            new DialogCard("banks.renew_title", "/settings/banks",
                [.. Body(confirm, bank, action, id)], [],
                [new LinkButton("/settings/banks", "common.cancel", ButtonKind.Quiet), new Button("banks.action.renew", ButtonKind.Primary) { FormId = id, IconName = Ic.Right }], 's').Write(ref h);
        }
    }
}

/// <summary>
/// The page the bank sends the browser back to (<see cref="BankUrls.CallbackPath"/>). It changes nothing by being opened: it shows what the bank said as a form, and sending the form (with script at once, without by its button) is what makes the
/// connection, under the session's own token. The state works once for its person and is stored only as its hash (ARCHITECTURE 6.1). When the bank refused, or the way here was not a connect attempt, it says so.
/// </summary>
[Page(BankUrls.CallbackPath, FinanzenHost.Perm.Write, MaxBody = 8192)]
public sealed class BankCallbackPage(FinishBankConnection finish) : Page
{
    private string _state = "", _code = "", _error = "";
    private Error? _failed;

    public override ValueTask Load(PageContext c)
    {
        (_state, _code, _error) = (c.Query("state") ?? "", c.Query("code") ?? "", c.Query("error") ?? "");
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(finish, new BankFinish(new FinishRequest(form.Get("state"), form.Get("code"), form.Get("error")), PsuContext.Of(c.Request.HttpContext)));
        if (!done.Ok) { _failed = done.Error; return PageResult.Render(done.Error!.Status); }
        // what was made is chosen next: a new connection's accounts wait for the person, a renewal has its accounts already
        if (BankConcern.Unchosen(done.Value)) return PageResult.Redirect("/settings/banks/choose/" + done.Value.Id);
        return PageResult.Redirect("/settings/banks", done.Value.Accounts.Count == 0 ? "bank.callback.no_accounts" : "banks.choose.renewed");
    }

    public override void Define(PageBody page)
    {
        page.Title("bank.callback.working").Layout("narrow stack");
        if (_failed is not null)
        {
            page.AddDialog(new DialogCard("bank.callback.failed_title", "/settings/banks", [new Notice("danger", new ProblemText(_failed))], [], [new LinkButton("/settings/banks", "bank.callback.back", ButtonKind.Primary)], 's'));
            return;
        }
        if (_state.Length == 0 || _code.Length == 0 && _error.Length == 0)
        {
            page.AddDialog(new DialogCard("bank.callback.failed_title", "/settings/banks", [new Notice("danger", new Say("err.bank.state_invalid"))], [], [new LinkButton("/settings/banks", "bank.callback.back", ButtonKind.Primary)], 's'));
            return;
        }
        const string id = "callback";
        page.AddDialog(new DialogCard("bank.callback.working", "/settings/banks",
            [new Notice("", new T("bank.callback.working")),
             new Form(BankUrls.CallbackPath, new HiddenField("state", _state), new HiddenField("code", _code), new HiddenField("error", _error)) { Id = id, Layout = "" }], [],
            [new LinkButton("/settings/banks", "common.cancel", ButtonKind.Quiet), new Button("bank.callback.finish", ButtonKind.Primary) { FormId = id }], 's'));
    }
}

/// <summary>What happens to each account of a bank, once it is connected (PAGES.md): a new account here, one of the person's own that is still empty, or not this one. Applies at once, all or nothing.</summary>
[Page("/settings/banks/choose/{chooseId:guid}", FinanzenHost.Perm.Write, MaxBody = 16 * 1024)]
public sealed class BankChoosePage(ReadBankChoice read, ChooseBankAccounts choose) : Page
{
    private BankChoiceView _view = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("chooseId") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        if (!BankConcern.Unchosen(_view.Connection)) c.Redirect("/settings/banks");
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
            picks.Add(new ChoiceItem(a.Id, choice, account));
        }
        var done = await c.Run(choose, new BankChoice(id, new ChoiceRequest(picks)));
        return done.Ok ? PageResult.Redirect("/settings/banks", "banks.choose.done") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var open = _view.Connection.Accounts.Where(a => a.AccountId is null).ToList();
        List<IComponent> fields = [];
        foreach (var a in open)
        {
            List<Choice> options = [];
            if (a.Currency is not null) options.Add(new Choice("new", "banks.choose.new"));
            options.AddRange(_view.Own.Where(x => a.Currency is null || x.Currency == a.Currency).Select(x => new Choice("existing:" + x.Id, "", Text: x.Name)));
            options.Add(new Choice("skip", "banks.choose.skip"));
            fields.Add(new El(Tag.H3, new Text(a.DisplayName + (a.IbanLast4 is { } last ? " …" + last : "") + (a.Currency is { } currency ? " · " + currency : ""))).Class("bank-account-name"));
            fields.Add(new FormSelect("a." + a.Id.ToString("N"), "banks.choose.with", Form, [.. options], a.Sync && a.Currency is not null ? "new" : "skip") { Dropdown = options.Count > 4 });
        }
        page.Title("banks.choose.title").AddDialog(new DialogCard("banks.choose.title", "/settings/banks",
            [new El(Tag.P, new T("banks.choose.text")).Class("muted"), new Form($"/settings/banks/choose/{_view.Connection.Id}", [.. fields]) { Id = id }], [],
            [new LinkButton("/settings/banks", "common.cancel", ButtonKind.Quiet), new Button("banks.choose.save", ButtonKind.Primary) { FormId = id }], 's'));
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
        if (done.Ok) return PageResult.Redirect("/settings/banks", "banks.removed");
        return done.Error!.Code == "bank.sync_running" ? PageResult.Redirect("/settings/banks", "err.bank.sync_running") : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("banks.remove_title").AddDialog(new Confirm("banks.remove_title", "banks.remove_text", "bank", _connection!.Institution, "banks.action.remove", $"/settings/banks/{_connection.Id}/remove", "/settings/banks"));
}
