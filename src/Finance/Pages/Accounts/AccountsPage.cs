using Base.Web.Settings;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Konten (PAGES.md): on top what the accounts that count hold together, large, and under it what is available and what is noted; then one card per account in its colour, in the order of the groups; then "Verbindungen", one row per bank
/// with its state and one key (beside the cards on a very wide screen). The hidden accounts and those shared with the person stand apart at the end and count in nothing. The check mark of a card says whether it counts and is saved at
/// once; with script the card and the sum are swapped in place, without it the page loads again. Only a person with more than fifty accounts gets a second page (LIST-01).
/// </summary>
[Page("/accounts", FinanzenHost.Perm.Read)]
[Budget(Trips = 14)]    // a depot's value is read by the depot service (stopgap wrappers over stores with their own connections, M7); only a person with a depot pays for it
public sealed class AccountsPage(ReadAccounts read, SetAccountActive setActive, SetAccountInSum setInSum, ReadBanks banks, ReadDepots depots, TimeProvider clock, BankPictures pictures, SaveSettings save) : Page
{
    private BankPictures Pictures => pictures;
    private AccountsView _view = new([], [], []);
    private IReadOnlyList<Standing> _sum = [];
    private bool _write, _later;
    private DateOnly _today;
    private BanksView? _banks;
    private string? _look;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        _later = c.Query("after") is { Length: > 0 };
        _look = Looks.Of(c);
        var result = await c.Run(read, new AccountsQuery(c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        _sum = _view.Sum;
        // a depot has no cash balance: its card shows the value of its positions, and a depot that counts adds it to the sum
        if ((_view.DepotsInSum.Count > 0 || _view.Accounts.Any(a => a.Kind == "depot")) && await c.Run(depots, new DepotsQuery()) is { Ok: true } d)
        {
            var values = d.Value.Where(x => x.Value.Amount is not null).ToDictionary(x => x.AccountId, x => new DepotNote(PlanText.Num(x.Value.Amount!), x.Value.Currency, x.LastReport, x.Value.Complete));
            _view = _view with { Accounts = [.. _view.Accounts.Select(a => a.Kind == "depot" && values.TryGetValue(a.Id, out var v) ? a with { Depot = v } : a)] };
            _sum = Standing.Sum([.. _view.Sum, .. _view.DepotsInSum.Where(values.ContainsKey).Select(id => new Standing(values[id].Currency, values[id].Amount, 0m, 0))]);
        }
        if (!_later && await c.Run(banks, new None()) is { Ok: true } b) _banks = b.Value;
    }

    /// <summary>The check mark of a card (<c>count</c>), or hide and show an account.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var here = Looks.With("/accounts", Looks.Of(c));
        // cards or list: kept for the person
        if (form.Get("do") == "view")
        {
            var kept = await c.Run(save, new SaveSettingsInput([SettingChange.Text(AccountsLayout.Key, form.Get("view"))]));
            return kept.Ok ? PageResult.Redirect(form.Get("view") == AccountsLayout.Cards ? "/accounts" : here) : PageResult.Fail(kept.Error!);
        }
        if (!Guid.TryParse(form.Get("id"), out var id)) return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        switch (form.Get("do"))
        {
            case "count":
                var set = await c.Run(setInSum, new AccountInSum(id, TickButton.Wanted(form)));
                return set.Ok ? PageResult.Redirect(here) : PageResult.Fail(set.Error!);
            case "hide" or "show":
                var hide = form.Get("do") == "hide";
                var done = await c.Run(setActive, new AccountActive(id, !hide));
                return done.Ok ? PageResult.Redirect(here, hide ? "account.hidden" : "account.shown") : PageResult.Fail(done.Error!);
            default:
                return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.accounts").HeadUnseen().Layout("stack accounts");
        if (_look is { } look) page.Add(new LookBar("/accounts", look));
        if (_view.Accounts.Count == 0 && _view.Shared.Count == 0 && !_later && Banks().Count == 0)
        {
            page.Add(new EmptyState(Ic.List, "accounts.empty.title", "accounts.empty.text", _write ? "/accounts/new" : null, "accounts.new"));
            if (_write) page.Add(new ActionBar(null, null, new LinkButton("/settings/import", "accounts.import", ButtonKind.Quiet) { IconName = Sym.Upload }));
            return;
        }
        page.Add(new Body(this));
        // the groups are rare: a line of the phone's "⋮" (the draft has no dots on a computer; there "Bank oder Konto" leads to them)
        if (_write) page.HeadMenu(MenuItem.Link("counting.title", AccountCountingPage.Href, Ic.Sliders), MenuItem.Link("accounts.groups", "/accounts/groups/new", Ic.Folder, dialog: true));
        if (_write)
            // read every bank, add a bank or an account, which account counts where, read a file
            page.Add(new ActionBar(null, null, [.. FetchAll().Count > 0 ? new IComponent[] { new Button("accounts.fetch_all", ButtonKind.Primary) { IconName = Ic.Refresh, FormId = "fetch-all" } } : [],
                new LinkButton("/accounts/add", "accounts.add", FetchAll().Count > 0 ? ButtonKind.Quiet : ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true },
                new LinkButton(AccountCountingPage.Href, "counting.title", ButtonKind.Quiet) { IconName = Ic.Sliders },
                new LinkButton("/settings/import", "accounts.import", ButtonKind.Quiet) { IconName = Sym.Upload }]));
    }

    /// <summary>The connections "Alle abrufen" reads: every one that needs nothing from the person first (a TAN, a new consent).</summary>
    private List<BankConnection> FetchAll() => _banks is null ? [] : [.. _banks.Connections.Where(b => BankConcern.Of(b, clock.GetUtcNow())?.Action is not ("tan" or "renew" or "relogin"))];

    /// <summary>Where a bank is connected, by the rule of Einstellungen › Bankzugang: Enable Banking when the person has its application, else the page to enter it.</summary>
    private string ConnectHref => _banks?.Profile.AppId is null ? "/settings/banks/profile" : "/settings/banks/connect";

    /// <summary>The banks of the person: every connection, then the banks whose accounts are kept without one (by hand or from a file), each once.</summary>
    private List<BankRow> Banks()
    {
        if (_banks is null) return [];
        List<BankRow> rows = [.. _banks.Connections.Select(b => new BankRow(b.Institution, b.Accounts.Count(a => a.AccountId is not null), b))];
        var known = rows.Select(r => r.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        rows.AddRange(_view.Accounts.Where(a => a.IsActive && a.Bank is null && a.Institution.Length > 0 && a.Kind is not ("cash" or "wallet") && !known.Contains(a.Institution))
            .GroupBy(a => a.Institution, StringComparer.CurrentCultureIgnoreCase).Select(g => new BankRow(g.First().Institution, g.Count(), null)));
        return rows;
    }

    private sealed class Body(AccountsPage p) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use(AccountCards.Css);
            var shown = p._view.Accounts.Where(a => a.IsActive).ToList();
            var banks = p.Banks();
            h.Open(Tag.Div); h.Class("accounts-page"u8);
            if (p._later) new LinkButton("/accounts", "accounts.first", ButtonKind.Quiet) { IconName = Ic.Left }.Write(ref h);
            else if (shown.Count > 0) p.Sum(ref h, shown);
            if (shown.Count > 0 && !p._later) p.ViewKeys(ref h);
            // a look of this branch shows the list whatever the person keeps
            if (shown.Count > 0 && p._look is "b" or "c") AccountLooks.Write(ref h, p._look, shown, p._write, p.Pictures, Looks.With("/accounts", p._look));
            else if (shown.Count > 0 && (p._view.AsList || p._look is not null)) new AccountList(shown, p._write, p.Pictures) { Action = Looks.With("/accounts", p._look) }.Write(ref h);
            else if (shown.Count > 0)
            {
                h.Open(Tag.Div); h.Class("ak-cards"u8); h.Class("n" + AccountCards.Columns(shown.Count).ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Class("w" + AccountCards.ColumnsBig(shown.Count).ToString(System.Globalization.CultureInfo.InvariantCulture)); if (shown.Count <= 8) h.Class("few"u8);
                foreach (var a in shown) new AccountCard(a, p._write, p._today, p.Pictures).Write(ref h);
                h.Close(Tag.Div);
            }
            if (banks.Count > 0) new BankConnections(banks, p._write, p.ConnectHref, p.Pictures).Write(ref h);
            if (p._write && p.FetchAll() is { Count: > 0 } all)
                new Form("/settings/banks/refresh", [new HiddenField("back", "/accounts"), .. all.Select(b => new HiddenField("id", b.Id.ToString()))]) { Id = "fetch-all", Layout = "" }.Write(ref h);
            var hidden = p._view.Accounts.Where(a => !a.IsActive).ToList();
            if (hidden.Count > 0 || p._view.Shared.Count > 0 || p._view.Next is not null)
            {
                h.Open(Tag.Div); h.Class("accounts-rest"u8); h.Class("stack"u8);
                if (p._view.Shared.Count > 0) new SharedCard(p._view.Shared).Write(ref h);
                if (hidden.Count > 0) new HiddenAccounts(hidden, p.Pictures).Write(ref h);
                if (p._view.Next is { } next) new LinkButton("/accounts?after=" + Uri.EscapeDataString(next), "accounts.next_page", ButtonKind.Quiet) { Wide = true, Rel = "next" }.Write(ref h);
                h.Close(Tag.Div);
            }
            h.Close(Tag.Div);
        }
    }

    /// <summary>"Karten | Liste": the base's two keys, each posts the choice.</summary>
    private void ViewKeys(ref Html h)
    {
        var list = _view.AsList || _look is not null;
        new Form(Looks.With("/accounts", _look), new HiddenField("do", "view"), new SegmentPost("view", "accounts.view", null,
            [new SegmentKey(AccountsLayout.Cards, h.Plain("accounts.view.cards"), "card", !list), new SegmentKey(AccountsLayout.List, h.Plain("accounts.view.list"), Ic.List, list)])) { Layout = "" }.Write(ref h);
    }

    /// <summary>The sum of the accounts that count, large, and what is available and noted under it; one such pair for each currency.</summary>
    private void Sum(ref Html h, IReadOnlyList<AccountDto> shown)
    {
        // a currency with nothing in it says nothing beside one with something
        var held = _sum.Where(s => s.Booked != 0m || s.NotedCount > 0).ToList();
        var sums = held.Count > 0 ? held : _sum.Count > 0 ? _sum.Take(1).ToList() : [new Standing(shown[0].Currency, 0m, 0m, 0)];
        h.Open(Tag.Div); h.Class("accounts-sum"u8); h.Set(Swap.PartAttr, "sum");
        foreach (var s in sums)
        {
            h.Open(Tag.Div);
            h.Open(Tag.B); h.Text(AccountCards.Sum(ref h, s.Booked, s.Currency)); h.Close(Tag.B);
            var line = h.Plain("accounts.free").Replace("{sum}", AccountCards.Sum(ref h, s.Free, s.Currency), StringComparison.Ordinal);
            if (s.NotedCount > 0) line += " · " + h.Plain("accounts.noted").Replace("{sum}", AccountCards.Noted(ref h, s), StringComparison.Ordinal);
            h.Open(Tag.P); h.Text(PlanText.Together(line));
            h.Close(Tag.P);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
    }
}
