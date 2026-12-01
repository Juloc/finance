using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Konten (PAGES.md): white cards with a shadow, one per group, each with a chevron that folds it, the name, the count and the sum per currency; "Ausgeblendet" is a group like the others and stands last; accounts that were
/// shared with the person stand apart and are never added to anything of their own. A row is a round mark, the name, who it is with and the balance; its menu holds the rest. One trip for the page (<see cref="ReadAccounts"/>).
/// Which groups are folded is a setting of the person, so it is the same on every device; with script a fold is remembered at once, without it the page shows the groups as they were last saved.
/// </summary>
[Page("/accounts", FinanzenHost.Perm.Read)]
public sealed class AccountsPage(ReadAccounts read, SetAccountActive setActive, SaveSettings save) : Page
{
    private AccountsView _view = new([], [], [], []);
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    /// <summary>Hide or show an account (a row's menu), or remember that a group is folded (the script of the page).</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        switch (form.Get("do"))
        {
            case "hide" or "show" when Guid.TryParse(form.Get("id"), out var id):
                var hide = form.Get("do") == "hide";
                var done = await c.Run(setActive, new AccountActive(id, !hide));
                return done.Ok ? PageResult.Redirect("/accounts", hide ? "account.hidden" : "account.shown") : PageResult.Fail(done.Error!);
            case "fold" when form.Get("group").Length is > 0 and <= 40:
                var now = await c.Run(read, new None());
                if (!now.Ok) return PageResult.Fail(now.Error!);
                var folded = now.Value.Folded.Where(x => x != form.Get("group")).ToList();
                if (form.Get("folded") == "1") folded.Add(form.Get("group"));
                var saved = await c.Run(save, new SaveSettingsInput([new SettingChange("accounts.folded", System.Text.Json.JsonSerializer.Serialize(folded.Take(100)))]));
                return saved.Ok ? PageResult.Redirect("/accounts") : PageResult.Fail(saved.Error!);
            default:
                return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        }
    }

    private static string Key(Guid? group) => group?.ToString("N") ?? "default";

    public override void Define(PageBody page)
    {
        page.Title("nav.accounts").WithoutHead().Layout("stack accounts").Add(new HiddenHeading("nav.accounts"));
        if (_view.Accounts.Count == 0 && _view.Shared.Count == 0)
        {
            page.Add(new EmptyState(Ic.List, "accounts.empty.title", "accounts.empty.text", _write ? "/accounts/new" : null, "accounts.new"));
            if (_write) page.Add(new ActionBar(null, null, new LinkButton("/imports", "accounts.import", ButtonKind.Quiet) { IconName = Sym.Upload }));
            return;
        }
        var folded = _view.Folded.ToHashSet();
        var shown = _view.Accounts.Where(a => a.IsActive).ToLookup(a => a.GroupId);
        var defaultGroup = _view.Groups.FirstOrDefault(g => g.IsDefault)?.Id;
        // the accounts of no group (before the person made any) stand with the default group; a group that holds nothing still shows, so it can be filled or deleted
        foreach (var g in _view.Groups)
        {
            var members = shown[g.Id].Concat(g.Id == defaultGroup ? shown[null] : []).ToList();
            page.Add(new GroupCard(Key(g.Id), g.Name, members, folded.Contains(Key(g.Id)), _write, g.Id, null));
        }
        if (_view.Groups.Count == 0) page.Add(new GroupCard("default", "", shown[null].ToList(), folded.Contains("default"), _write, null, null));
        var hidden = _view.Accounts.Where(a => !a.IsActive).ToList();
        if (hidden.Count > 0) page.Add(new GroupCard("hidden-open", "", hidden, !folded.Contains("hidden-open"), _write, null, "accounts.hidden", true));
        if (_view.Shared.Count > 0) page.Add(new SharedCard(_view.Shared));
        if (_write)
            page.Add(new ActionBar(null, null,
                new LinkButton("/accounts/new", "accounts.new", ButtonKind.Primary) { IconName = Ic.Plus },
                new LinkButton("/accounts/groups/new", "group.new", ButtonKind.Quiet) { IconName = Ic.Plus },
                new LinkButton("/imports", "accounts.import", ButtonKind.Quiet) { IconName = Sym.Upload }));
    }
}
