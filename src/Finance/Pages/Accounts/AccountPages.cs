using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Balances;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The form of an account (new or changed), shared by both pages: name, kind, bank, currency (only when new), group, whether it counts toward the net worth, and the reference for finding transfers.</summary>
internal static class AccountForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, AccountDto? existing, IReadOnlyList<AccountGroup> all, string? deleteHref)
    {
        const string id = "dialog-form";
        var kinds = AccountStore.Kinds.Select(k => new Choice(k, "kind." + k)).ToArray();
        var manual = existing is null || existing.Source == "manual";
        List<IComponent> fields =
        [
            new FormControl("name", "account.name", state, maxLength: AccountRequest.MaxName, start: existing?.Name ?? "").Required().Autofocus(),
            manual ? new FormSelect("kind", "account.kind", state, kinds, existing?.Kind ?? "current") : new Notice("", new Say("account.kind_fixed", ("kind", existing!.Kind))),
        ];
        if (manual) fields.Add(new FormControl("institution", "account.institution", state, maxLength: AccountRequest.MaxInstitution, start: existing?.Institution ?? ""));
        if (existing is null) fields.Add(new FormControl("currency", "account.currency", state, maxLength: 3, start: "EUR").Required().Hint("account.currency_hint").Raw("characters"));
        if (all.Count > 1) fields.Add(new FormSelect("groupId", "account.group", state, [.. all.Select(g => new Choice(g.Id.ToString(), "", Text: g.Name.Length > 0 ? g.Name : null))], existing?.GroupId?.ToString() ?? all.FirstOrDefault(g => g.IsDefault)?.Id.ToString() ?? ""));
        fields.Add(new FormCheck("inNetWorth", "account.in_net_worth", state, existing?.InNetWorth ?? true));
        fields.Add(new FormControl("iban", "account.iban", state, maxLength: 40, start: "").Hint("account.iban_hint").Hints("off").Raw("characters"));
        if (existing?.IbanLast4 is { } last) fields.Add(new Notice("", new Say("account.iban_kept", ("last4", last))));
        return new DialogCard(titleKey, "/accounts", [new Form(action, [.. fields]) { Id = id }],
            deleteHref is null ? [] : [new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton("/accounts", "common.cancel", ButtonKind.Quiet), new Button("common.save", ButtonKind.Primary) { FormId = id }]);
    }

    public static AccountRequest Read(FormData f) => new(f.Get("name"), f.Get("kind") is { Length: > 0 } k ? k : "current", f.Get("institution"), f.Get("currency").ToUpperInvariant(),
        Guid.TryParse(f.Get("groupId"), out var g) ? g : null, f.Get("inNetWorth") is "on" or "true" or "1", null, f.Get("iban") is { Length: > 0 } iban ? iban : null);
}

/// <summary>A manual account (a wallet, a bank that cannot be connected): the form as a dialog page (DIALOG-01).</summary>
[Page("/accounts/new", FinanzenHost.Perm.Write)]
public sealed class AccountNewPage(ReadAccounts read, CreateAccount create) : Page
{
    private AccountsView _view = new([], [], [], []);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(create, AccountForm.Read(form));
        return made.Ok ? PageResult.Redirect("/accounts", "account.added") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("account.new").AddDialog(AccountForm.Dialog("account.new", "/accounts/new", Form, null, _view.Groups, null));
}

[Page("/accounts/{id:guid}/edit", FinanzenHost.Perm.Write)]
public sealed class AccountEditPage(ReadAccounts read, UpdateAccount update) : Page
{
    private AccountsView _view = new([], [], [], []);
    private AccountDto? _account;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _account = _view.Accounts.FirstOrDefault(a => a.Id == c.RouteGuid("id"));
        if (_account is null) c.Fail(Error.NotFound());
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var fields = AccountForm.Read(form);
        var done = await c.Run(update, new AccountChange(id, fields));
        return done.Ok ? PageResult.Redirect("/accounts", "account.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("account.edit").AddDialog(AccountForm.Dialog("account.edit", $"/accounts/{_account!.Id}/edit", Form, _account, _view.Groups, _account.Source == "manual" ? $"/accounts/{_account.Id}/delete" : null));
}

/// <summary>The question before a manual account is deleted (an account with bookings, or in a budget's scope, is refused by the service and the page says so).</summary>
[Page("/accounts/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class AccountDeletePage(ReadAccounts read, DeleteAccount delete) : Page
{
    private AccountDto? _account;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _account = r.Value.Accounts.FirstOrDefault(a => a.Id == c.RouteGuid("id"));
        if (_account is null) c.Fail(Error.NotFound());
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (done.Ok) return PageResult.Redirect("/accounts", "account.deleted");
        return done.Error!.Code is "account.has_bookings" or "account.in_use" or "account.not_manual" ? PageResult.Redirect("/accounts/" + c.RouteGuid("id") + "/edit", "err." + done.Error.Code) : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("account.delete_title").AddDialog(new Confirm("account.delete_title", "account.delete_text", "name", _account!.Name, "common.delete", $"/accounts/{_account.Id}/delete", $"/accounts/{_account.Id}/edit"));
}

/// <summary>A figure the person enters: what the bank or the wallet says, for a day that is not in the future.</summary>
[Page("/accounts/{id:guid}/balance", FinanzenHost.Perm.Write)]
public sealed class AccountBalancePage(ReadAccounts read, AddBalance add, TimeProvider time) : Page
{
    private AccountDto? _account;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _account = r.Value.Accounts.FirstOrDefault(a => a.Id == c.RouteGuid("id"));
        if (_account is null) c.Fail(Error.NotFound());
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
        page.Title("balance.title").AddDialog(new DialogCard("balance.title", "/accounts", [new Form($"/accounts/{_account!.Id}/balance",
            new FormControl("amount", "balance.amount", Form, ControlKind.Text, 30).Required().Autofocus().Hint("balance.amount_hint").Hints("off", "decimal"),
            new FormControl("currency", "balance.currency", Form, maxLength: 3, start: _account.Currency).Required().Raw("characters"),
            new FormControl("asOf", "balance.day", Form, ControlKind.Date, start: today).Required().Range(null, today),
            new FormControl("note", "balance.note", Form, ControlKind.Multiline, 2000)) { Id = id }], [],
            [new LinkButton("/accounts", "common.cancel", ButtonKind.Quiet), new Button("common.save", ButtonKind.Primary) { FormId = id }]));
    }
}

/// <summary>The per-account refresh: a bank account asks its bank for what is new. The bank connections move in M3; until then the entry exists and says so, so the page of an account has its place for it.</summary>
[Page("/accounts/{id:guid}/refresh", FinanzenHost.Perm.Write, PostOnly = true, MaxBody = 4096)]
public sealed class AccountRefreshPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override ValueTask<PageResult> Post(PageContext c, FormData form) => ValueTask.FromResult(PageResult.Redirect("/accounts/" + c.RouteGuid("id"), "account.refresh_soon"));

    public override void Define(PageBody page) { }
}

[Page("/accounts/groups/new", FinanzenHost.Perm.Write)]
public sealed class GroupNewPage(CreateGroup create) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(create, new GroupRequest(form.Get("name")));
        return made.Ok ? PageResult.Redirect("/accounts", "group.saved") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page) => page.Title("group.new").AddDialog(GroupForm.Dialog("group.new", "/accounts/groups/new", Form, "", null));
}

[Page("/accounts/groups/{id:guid}", FinanzenHost.Perm.Write)]
public sealed class GroupEditPage(ReadAccounts read, RenameGroup rename) : Page
{
    private AccountGroup? _group;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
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
public sealed class GroupDeletePage(ReadAccounts read, DeleteGroup delete) : Page
{
    private AccountGroup? _group;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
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
        page.Title("group.delete_title").AddDialog(new Confirm("group.delete_title", "group.delete_text", "name", _group!.Name, "common.delete", $"/accounts/groups/{_group.Id}/delete", $"/accounts/groups/{_group.Id}"));
}

internal static class GroupForm
{
    public static DialogCard Dialog(string titleKey, string action, FormState state, string name, string? deleteHref)
    {
        const string id = "dialog-form";
        return new DialogCard(titleKey, "/accounts", [new Form(action, new FormControl("name", "group.name", state, maxLength: GroupRequest.MaxName, start: name).Required().Autofocus()) { Id = id }],
            deleteHref is null ? [] : [new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton("/accounts", "common.cancel", ButtonKind.Quiet), new Button("common.save", ButtonKind.Primary) { FormId = id }]);
    }
}
