using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Banks;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Konten (PAGES.md), paged by cursor (LIST-01, the owner's decision of 2026-12-01): without script a real "Mehr" link opens the next page of accounts, with script the next page is added in place as you reach the end
/// (<see cref="AccountsMorePart"/>). White cards with a shadow, one per group, each with a chevron that folds it, the name, the count and the sum per currency; "Ausgeblendet" is a group like the others and stands last; accounts that were
/// shared with the person stand apart and are never added to anything of their own. A row is a round mark, the name, who it is with and the balance; its menu holds the rest. One trip for the page (<see cref="ReadAccounts"/>).
/// Which groups are folded is a setting of the person, so it is the same on every device; with script a fold is remembered at once, without it the page shows the groups as they were last saved.
/// </summary>
[Page("/accounts", FinanzenHost.Perm.Read)]
[Budget(Trips = 14)]    // a depot's value is read by the depot service (stopgap wrappers over stores with their own connections, M7); only a person with a depot pays for it
public sealed class AccountsPage(ReadAccounts read, SetAccountActive setActive, SaveSettings save, ReadBanks banks, ReadDepots depots) : Page
{
    private AccountsView _view = new([], [], [], []);
    private bool _write, _later;
    private BanksView? _banks;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _later = c.Query("after") is { Length: > 0 };
        var result = await c.Run(read, new AccountsQuery(c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        // a depot has no cash balance: its row shows the value of its positions (not added to any sum of cash)
        if (_view.Accounts.Any(a => a.Kind == "depot") && await c.Run(depots, new DepotsQuery()) is { Ok: true } d)
        {
            var values = d.Value.ToDictionary(x => x.AccountId);
            _view = _view with { Accounts = [.. _view.Accounts.Select(a => a.Kind == "depot" && values.TryGetValue(a.Id, out var v) && v.Value.Amount is { } amount ? a with { Depot = new(PlanText.Num(amount), v.Value.Currency, v.LastReport, v.Value.Complete) } : a)] };
        }
        // where a bank is connected: the same rule as Einstellungen › Bankverbindungen (its application, FinTS), read only for the bar of the first page
        if (_write && !_later && await c.Run(banks, new None()) is { Ok: true } b) _banks = b.Value;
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
                var now = await c.Run(read, new AccountsQuery(null, 1));
                if (!now.Ok) return PageResult.Fail(now.Error!);
                var folded = now.Value.Folded.Where(x => x != form.Get("group")).ToList();
                if (form.Get("folded") == "1") folded.Add(form.Get("group"));
                var saved = await c.Run(save, new SaveSettingsInput([new SettingChange("accounts.folded", System.Text.Json.JsonSerializer.Serialize(folded.Take(100)))]));
                return saved.Ok ? PageResult.Redirect("/accounts") : PageResult.Fail(saved.Error!);
            default:
                return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.accounts").WithoutHead().Layout("stack accounts").Add(new HiddenHeading("nav.accounts"));
        if (_view.Accounts.Count == 0 && _view.Shared.Count == 0 && !_later)
        {
            page.Add(new EmptyState(Ic.List, "accounts.empty.title", "accounts.empty.text", _write ? "/accounts/new" : null, "accounts.new"));
            if (_write) page.Add(new ActionBar(null, null, new LinkButton("/settings/import", "accounts.import", ButtonKind.Quiet) { IconName = Sym.Upload }));
            return;
        }
        if (_later) page.Add(new LinkButton("/accounts", "accounts.first", ButtonKind.Quiet) { IconName = Ic.Left });
        page.Add(new AccountList(_view, _write));
        if (_write)
            page.Add(new ActionBar(null, null, [.. BankLinks(), 
                new LinkButton("/accounts/new", "accounts.new", ButtonKind.Primary) { IconName = Ic.Plus },
                new LinkButton("/accounts/groups/new", "group.new", ButtonKind.Quiet) { IconName = Ic.Plus },
                new LinkButton("/settings/import", "accounts.import", ButtonKind.Quiet) { IconName = Sym.Upload }]));
    }

    /// <summary>The ways to connect a bank, by the rule of Einstellungen › Bankverbindungen: Enable Banking when the person has its application (else the page to enter it), FinTS when the installation has it on.</summary>
    private IEnumerable<IComponent> BankLinks()
    {
        if (_banks is null) yield break;
        yield return new LinkButton(_banks.Profile.AppId is null ? "/settings/banks/profile" : "/settings/banks/connect", "banks.connect", ButtonKind.Tonal) { IconName = Ic.Globe };
        if (_banks.FintsOn) yield return new LinkButton("/settings/banks/fints", "banks.fints_short", ButtonKind.Quiet) { IconName = Ic.Lock };
    }
}

/// <summary>The next page of Konten for script to add in place (the cards and the way on, <see cref="AccountList.Fragment"/>); asked by a person without script it is the page with the shell around it, so the link of "Mehr" never leads nowhere.</summary>
[Part("/accounts/more", FinanzenHost.Perm.Read)]
public sealed class AccountsMorePart(ReadAccounts read) : Part
{
    private AccountsView _view = new([], [], [], []);
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var result = await c.Run(read, new AccountsQuery(c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override IComponent Define() => new AccountList(_view, _write) { Fragment = true };
}
