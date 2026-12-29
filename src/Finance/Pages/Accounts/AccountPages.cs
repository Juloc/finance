using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The form of an account (new or changed), shared by both pages: name, kind, bank, currency (only when new), group, whether it counts toward the net worth, and the reference for finding transfers.</summary>
internal static class AccountForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, AccountDto? existing, IReadOnlyList<AccountGroup> all, string? deleteHref, string leave = "/accounts", string? kind = null, bool keepsIban = false, string? bic = null)
    {
        const string id = "dialog-form";
        var kinds = AccountStore.Kinds.Select(k => new Choice(k, "kind." + k)).ToArray();
        var manual = existing is null || existing.Source == "manual";
        List<IComponent> fields =
        [
            new FormControl("name", "account.name", state, maxLength: AccountRequest.MaxName, start: existing?.Name ?? "").Required().Autofocus(),
            manual ? new FormSelect("kind", "account.kind", state, kinds, existing?.Kind ?? (kind is not null && AccountStore.Kinds.Contains(kind) ? kind : "current")) { Dropdown = true }
                : existing!.Kind is "depot" or "loan" ? new Notice("", new Say("account.kind_fixed", ("kind", existing.Kind)))
                : new FormSelect("ownKind", "account.kind", state, [.. AccountStore.OwnKinds.Where(k => k != "cash" || existing.Source == "file" || existing.Kind == "cash").Select(k => new Choice(k, "kind." + k))], existing.Kind) { Dropdown = true }.Hint("account.own_kind_hint"),
        ];
        if (manual) fields.Add(new FormControl("institution", "account.institution", state, maxLength: AccountRequest.MaxInstitution, start: existing?.Institution ?? ""));
        if (existing is null) fields.Add(AmountField.Currency("currency", "account.currency", state, [], "EUR"));
        if (all.Count > 1) fields.Add(new FormSelect("groupId", "account.group", state, [.. all.Select(g => new Choice(g.Id.ToString(), "", Text: g.Name.Length > 0 ? g.Name : null))], existing?.GroupId?.ToString() ?? all.FirstOrDefault(g => g.IsDefault)?.Id.ToString() ?? "") { Dropdown = true });
        fields.Add(new FormControl("iban", "account.iban", state, maxLength: 40, start: "").Hints("off").Raw("characters") is var iban && existing?.IbanLast4 is { } last ? iban.Hint("account.iban_kept", ("last4", last)) : iban.Hint("account.iban_hint"));
        if (existing is null || AccountNumberPart.Fits(existing.Kind))
        {
            fields.Add(new FormControl("bic", "account.bic", state, maxLength: 20, start: bic ?? "").Hints("off").Raw("characters"));
            fields.Add(new FormWide(new FormSwitch("keepIban", "account.keep_iban", state, keepsIban, "account.keep_iban_hint")));
        }
        return new DialogCard(titleKey, leave, [new Form(action, new FormGrid([.. fields])) { Id = id }],
            deleteHref is null ? [] : [new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton(leave, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l');
    }

    public static AccountRequest Read(FormData f) => new(f.Get("name"), f.Get("kind") is { Length: > 0 } k ? k : "current", f.Get("institution"), f.Get("currency").ToUpperInvariant(),
        Guid.TryParse(f.Get("groupId"), out var g) ? g : null, null, null, f.Get("iban") is { Length: > 0 } iban ? iban : null, f.Get("ownKind") is { Length: > 0 } own ? own : null, f.Get("keepIban") == "1", f.Get("bic"));
}

/// <summary>"Bank oder Konto": the ways to a new account, one row each, as a dialog over Konten: connect a bank (by the rule of Einstellungen › Bankzugang), by FinTS where the installation has it, or an account by hand.</summary>
[Page("/accounts/add", FinanzenHost.Perm.Write)]
public sealed class AccountAddPage(ReadBanks read) : Page
{
    private BanksView? _banks;

    public override async ValueTask Load(PageContext c) => _banks = await c.Run(read, new None()) is { Ok: true } b ? b.Value : null;

    public override void Define(PageBody page)
    {
        List<ListRow> ways = [];
        if (_banks is { } b)
        {
            ways.Add(new ListRow(new Lead("bank"), new T("banks.connect"), new T("accounts.add_bank"), []) { Href = b.Profile.AppId is null ? "/settings/banks/profile" : "/settings/banks/connect" });
            if (b.FintsOn) ways.Add(new ListRow(new Lead(Ic.Key), new T("banks.fints.title"), new T("accounts.add_fints"), []) { Href = "/settings/banks/fints" });
        }
        ways.Add(new ListRow(new Lead(Ic.Edit), new T("account.new"), new T("accounts.add_hand"), []) { Href = "/accounts/new" });
        ways.Add(new ListRow(new Lead(Ic.Folder), new T("accounts.groups"), null, []) { Href = "/accounts/groups/new" });
        page.Title("accounts.add").AddDialog(new DialogCard("accounts.add", "/accounts", [new RowList(ways) { Variant = ListVariant.Tray }], [], [new LinkButton("/accounts", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }]));
    }
}

/// <summary>A manual account (a wallet, a bank that cannot be connected): the form as a dialog page (DIALOG-01).</summary>
[Page("/accounts/new", FinanzenHost.Perm.Write)]
public sealed class AccountNewPage(ReadAccountForm read, CreateAccount create) : Page
{
    private AccountFormView _view = new(null, []);
    private string? _kind;       // "?kind=cash" from the form of a booking by hand
    private string _back = "";   // "?back=…" when another page (the guided setup) sent the person here: the form keeps it, so saving leads back

    public override async ValueTask Load(PageContext c)
    {
        _back = RequestChecks.LocalOrNull(c.Query("back")) is { } back ? "?back=" + Uri.EscapeDataString(back) : "";
        _kind = c.Query("kind");
        var r = await c.Run(read, new AccountLookup(null));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(create, AccountForm.Read(form));
        return made.Ok ? PageResult.Redirect(RequestChecks.LocalOrNull(c.Query("back")) ?? "/accounts", "account.added") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("account.new").AddDialog(AccountForm.Dialog("account.new", "/accounts/new" + _back, Form, null, _view.Groups, null, kind: _kind));
}

[Page("/accounts/{id:guid}/edit", FinanzenHost.Perm.Write)]
public sealed class AccountEditPage(ReadAccountForm read, UpdateAccount update, LookForAccountTransfers look) : Page
{
    private AccountFormView _view = new(null, []);
    private AccountDto? _account;
    private string _back = "", _leave = "/accounts";

    public override async ValueTask Load(PageContext c)
    {
        _leave = RequestChecks.LocalOrNull(c.Query("back")) ?? "/accounts";
        _back = RequestChecks.LocalOrNull(c.Query("back")) is { } back ? "?back=" + Uri.EscapeDataString(back) : "";
        var r = await c.Run(read, new AccountLookup(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _account = _view.Account;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var fields = AccountForm.Read(form);
        var done = await c.Run(update, new AccountChange(id, fields));
        if (done.Ok && fields.Iban is { Length: > 0 }) await c.Run(look, new ById(id));
        return done.Ok ? PageResult.Redirect(RequestChecks.LocalOrNull(c.Query("back")) ?? "/accounts", "account.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("account.edit").AddDialog(AccountForm.Dialog("account.edit", $"/accounts/{_account!.Id}/edit{_back}", Form, _account, _view.Groups, _account.Source == "manual" ? $"/accounts/{_account.Id}/delete" : null, _leave, keepsIban: _view.KeepsIban, bic: _view.Bic));
}

/// <summary>The question before a manual account is deleted (an account with bookings, or in a budget's scope, is refused by the service and the page says so).</summary>
[Page("/accounts/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class AccountDeletePage(ReadAccountForm read, DeleteAccount delete) : Page
{
    private AccountDto? _account;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new AccountLookup(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _account = r.Value.Account;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (done.Ok) return PageResult.Redirect("/accounts", "account.deleted");
        return done.Error!.Code is "account.has_bookings" or "account.in_use" or "account.not_manual" ? PageResult.Redirect("/accounts/" + c.RouteGuid("id") + "/edit", "err." + done.Error.Code) : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("account.delete_title").AddDialog(new Confirm("account.delete_title", "account.delete_text", "name", _account!.Name, "common.delete", $"/accounts/{_account.Id}/delete", $"/accounts/{_account.Id}/edit") { IconName = Ic.Trash });
}

/// <summary>A figure the person enters: what the bank or the wallet says, for a day that is not in the future.</summary>
[Page("/accounts/{id:guid}/balance", FinanzenHost.Perm.Write)]
public sealed class AccountBalancePage(ReadAccountForm read, AddBalance add, TimeProvider time) : Page
{
    private AccountDto? _account;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new AccountLookup(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _account = r.Value.Account;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var currency = form.Get("currency").ToUpperInvariant();
        var amount = FormAmount.Read(form.Get("amount"), currency, out var wrong);
        DateOnly? day = DateOnly.TryParseExact(form.Get("asOf"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
        var done = await c.Run(add, new BalanceEntry(id, new BalanceRequest(amount, currency, day, form.Get("note"))));
        if (done.Ok) return PageResult.Redirect("/accounts", "balance.saved");
        return PageResult.From(wrong ? FormAmount.Wrong(done.Error!, "amount") : done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime).ToString("yyyy-MM-dd");
        page.TitleOf(_account!.Name).AddDialog(new DialogCard("balance.title", "/accounts", [new Form($"/accounts/{_account.Id}/balance", new FormGrid(
            new AmountField("amount", "balance.amount", Form, _account.Currency) { Required = true, Autofocus = true, Signed = true, HintKey = "balance.amount_hint", Currencies = AmountField.Offer([], _account.Currency) },
            new FormControl("asOf", "balance.day", Form, ControlKind.Date, start: today).Required().Range(null, today),
            new FormWide(new FormControl("note", "balance.note", Form, ControlKind.Multiline, 2000)))) { Id = id }], [],
            [new LinkButton("/accounts", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l') { TitleValues = [("name", _account.Name)] });
    }
}

[Page("/accounts/groups/new", FinanzenHost.Perm.Write)]
public sealed class GroupNewPage(ReadAccountForm read, CreateGroup create) : Page
{
    private IReadOnlyList<AccountGroup> _groups = [];

    /// <summary>The groups there are: Konten shows none, so this page is the way to rename or delete one.</summary>
    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new AccountLookup(null));
        if (r.Ok) _groups = r.Value.Groups;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(create, new GroupRequest(form.Get("name")));
        return made.Ok ? PageResult.Redirect("/accounts", "group.saved") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page) => page.Title("group.new").AddDialog(GroupForm.Dialog("group.new", "/accounts/groups/new", Form, "", null, _groups));
}

[Page("/accounts/groups/{id:guid}", FinanzenHost.Perm.Write)]
public sealed class GroupEditPage(ReadAccountForm read, RenameGroup rename) : Page
{
    private AccountGroup? _group;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new AccountLookup(null));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _group = r.Value.Groups.FirstOrDefault(g => g.Id == c.RouteGuid("id"));
        if (_group is null) c.Fail(Error.NotFound());
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(rename, new GroupRename(c.RouteGuid("id") ?? Guid.Empty, form.Get("name")));
        return done.Ok ? PageResult.Redirect("/accounts", "group.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("group.rename").AddDialog(GroupForm.Dialog("group.rename", $"/accounts/groups/{_group!.Id}", Form, _group.Name, _group.IsDefault ? null : $"/accounts/groups/{_group.Id}/delete"));
}

[Page("/accounts/groups/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class GroupDeletePage(ReadAccountForm read, DeleteGroup delete) : Page
{
    private AccountGroup? _group;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new AccountLookup(null));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _group = r.Value.Groups.FirstOrDefault(g => g.Id == c.RouteGuid("id"));
        if (_group is null) c.Fail(Error.NotFound());
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/accounts", "group.deleted") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("group.delete_title").AddDialog(new Confirm("group.delete_title", "group.delete_text", "name", _group!.Name, "common.delete", $"/accounts/groups/{_group.Id}/delete", $"/accounts/groups/{_group.Id}") { IconName = Ic.Trash });
}

internal static class GroupForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, string name, string? deleteHref, IReadOnlyList<AccountGroup>? others = null)
    {
        const string id = "dialog-form";
        List<IComponent> body = [new Form(action, new FormControl("name", "group.name", state, maxLength: GroupRequest.MaxName, start: name).Required().Autofocus()) { Id = id }];
        if (others is { Count: > 0 }) body.Add(new ResultPart("group.there", new RowList(others.Select(g => new ListRow(null, g.Name.Length > 0 ? new Text(g.Name) : new T("group.default"), null, []) { Href = "/accounts/groups/" + g.Id.ToString() })) { Variant = ListVariant.Tray }) { Bare = true });
        return new DialogCard(titleKey, "/accounts", [.. body],
            deleteHref is null ? [] : [new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton("/accounts", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }]);
    }
}
