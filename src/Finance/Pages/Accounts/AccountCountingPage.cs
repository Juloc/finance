using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Finance.Accounts;
using Finance.Services;

namespace Finance.Pages;

/// <summary>"Was zählt wo" (PAGES.md): which account counts in which figure, in three looks (<see cref="Looks"/>). A saves one figure at a time, B and C one account at a time, as soon as a box is ticked.</summary>
[Page(Href, FinanzenHost.Perm.Write, MaxBody = 512 * 1024), Budget(Calls = 2, Trips = 4)]
public sealed class AccountCountingPage(ReadCounting read, SetAccountCounts set, ReadLooks looks) : Page
{
    public const string Href = "/accounts/counting";
    internal const string FigureField = "figure", ShownField = "shown", AccountField = "account";
    private IReadOnlyList<Account> _accounts = [];
    private char _look = Looks.First;
    private bool _admin;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _accounts = r.Value;
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        if (_admin && await c.Run(looks, new None()) is { Ok: true } l) _look = l.Value[Looks.Counting];
    }

    // what the page showed (one figure and its accounts, or one account and its figures) and what is ticked of it
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        static Guid[] Ids(FormData f, string name) => [.. f.GetAll(name).Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)];
        var on = Ids(form, AccountField).ToHashSet();
        AccountCount[] sent = Guid.TryParse(form.Get("id"), out var one)
            ? [.. form.GetAll(ShownField).Select(f => new AccountCount(one, f, form.GetAll(FigureField).Contains(f)))]
            : [.. Ids(form, ShownField).Select(id => new AccountCount(id, form.Get(FigureField), on.Contains(id)))];
        var done = await c.Run(set, new AccountCounts(sent));
        return done.Ok ? PageResult.Redirect(Href, "common.saved") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("counting.title").Back("/accounts").Layout("stack");
        if (_accounts.Count == 0) { page.Add(new EmptyState(Ic.List, "accounts.empty.title", "accounts.empty.text", "/accounts/new", "accounts.new")); return; }
        if (_admin) page.Add(new LookSwitch(Looks.Counting, _look, Href));
        page.Add(_look switch { 'b' => new CountingTable(_accounts), 'c' => new CountingChips(_accounts), _ => new CountingFigures(_accounts, Form) });
    }
}

internal static class CountingWords
{
    public const string Css = "p/AccountCountingPage.css";

    public static (string Icon, int Cat) Look(string figure) => figure switch
    {
        AccountCounting.Free => ("wallet", 5), AccountCounting.Forecast => (Ic.Clock, 0), AccountCounting.Spending => ("chart", 3), AccountCounting.Worth => ("coins", 6), _ => ("bank", 4),
    };

    public static Avatar Mark(in Html h, string figure) => new(h.Plain("counting." + figure)) { IconName = Look(figure).Icon, Cat = Look(figure).Cat, Square = true };

    /// <summary>What each figure is, in one line each.</summary>
    public static void Legend(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("card"u8); h.Class("cn-legend"u8);
        foreach (var f in AccountCounting.Figures)
        {
            h.Open(Tag.Li);
            Mark(h, f).Write(ref h);
            h.Open(Tag.Span); h.Open(Tag.B); h.T("counting." + f); h.Close(Tag.B); h.Open(Tag.Small); h.T("counting." + f + "_text"); h.Close(Tag.Small); h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }

    public static void Bank(ref Html h, string bank)
    {
        new Avatar(bank) { IconName = AccountGroups.Icon, Cat = AccountGroups.Colour(bank), Square = true }.Write(ref h);
        h.Open(Tag.H2); if (bank.Length > 0) h.Text(bank); else h.T("counting.no_bank"); h.Close(Tag.H2);
    }

    /// <summary>The form of one account: every figure it can count in, ticked or not, saved at each change.</summary>
    public static void AccountForm(ref Html h, Account a, Func<Account, string> named, IComponent inner) =>
        new Form(AccountCountingPage.Href, [new HiddenField("id", a.Id.ToString("D")), .. AccountCounting.Figures.Where(f => AccountCounting.Fits(a, f)).Select(f => new HiddenField(AccountCountingPage.ShownField, f)), inner])
            { Id = "cn-" + a.Id.ToString("N"), Autosave = true, Layout = "" }.Write(ref h);

    /// <summary>The box of one figure in the form of its account; its label is around it.</summary>
    public static void Box(ref Html h, Account a, string figure, string name)
    {
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, AccountCountingPage.FigureField); h.Set(Attr.Value, figure);
        h.AttrT(Attr.AriaLabel, "counting.mark_" + figure, [("name", name)]);
        if (AccountCounting.Chosen(a, figure)) h.Flag(Attr.Checked);
    }
}

/// <summary>A: a card for each figure, "5 von 9 Konten", that folds open to its accounts bank by bank.</summary>
internal sealed class CountingFigures(IReadOnlyList<Account> all, FormState state) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(CountingWords.Css);
        var named = AccountStore.Named(all);
        h.Open(Tag.Div); h.Class("cn-figures"u8);
        foreach (var f in AccountCounting.Figures)
        {
            var fit = all.Where(a => AccountCounting.Fits(a, f)).ToArray();
            var id = "cn-" + f;
            h.Open(Tag.Details); h.Class("card"u8); h.Class("cn-figure"u8);
            h.Open(Tag.Summary);
            CountingWords.Mark(h, f).Write(ref h);
            h.Open(Tag.Span); h.Open(Tag.B); h.T("counting." + f); h.Close(Tag.B); h.Open(Tag.Small); h.T("counting." + f + "_text"); h.Close(Tag.Small); h.Close(Tag.Span);
            h.Open(Tag.Strong); h.Text(h.Plain("counting.of").Replace("{on}", fit.Count(a => AccountCounting.Chosen(a, f)).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{all}", fit.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)); h.Close(Tag.Strong);
            Icon.WriteSmall(ref h, Ic.Down);
            h.Close(Tag.Summary);
            if (fit.Length == 0) new Muted("counting.none").Write(ref h);
            else new Form(AccountCountingPage.Href, [new HiddenField(AccountCountingPage.FigureField, f), .. fit.Select(a => new HiddenField(AccountCountingPage.ShownField, a.Id.ToString("D"))),
                new Piece((ref Html w) =>
                {
                    var kinds = new Dictionary<string, string>();
                    foreach (var a in fit) kinds.TryAdd(a.Kind, w.Plain("kind." + a.Kind));
                    new CheckTree("", AccountCountingPage.AccountField, "counting.accounts", state, AccountGroups.Of(w, fit, a => a.Institution, (a, alone) =>
                        new(a.Id.ToString("D"), null, AccountCounting.Chosen(a, f), named(a), kinds[a.Kind] + (alone && a.Institution.Length > 0 ? " · " + a.Institution : ""), Icon: AccountRows.KindIcon(a.Kind)) { Cat = AccountRows.Colour(a.Id) })) { Limited = true }.Write(ref w);
                }),
                new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check }]) { Id = id }.Write(ref h);
            h.Close(Tag.Details);
        }
        h.Close(Tag.Div);
    }
}

/// <summary>B: a small table for each bank, the figures as its columns, right beside the names.</summary>
internal sealed class CountingTable(IReadOnlyList<Account> all) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(CountingWords.Css);
        var named = AccountStore.Named(all);
        CountingWords.Legend(ref h);
        h.Open(Tag.Div); h.Class("cn-banks"u8);
        foreach (var (bank, rows) in AccountGroups.ByBank(all, a => a.Institution))
        {
            h.Open(Tag.Section); h.Class("card"u8); h.Class("cn-bank"u8);
            h.Open(Tag.Div); h.Class("cn-line"u8); h.Class("cn-head"u8);
            h.Open(Tag.Div); h.Class("cn-name"u8); CountingWords.Bank(ref h, bank); h.Close(Tag.Div);
            foreach (var f in AccountCounting.Figures) { h.Open(Tag.Span); h.Class("cat-" + CountingWords.Look(f).Cat); h.Set(Attr.AriaHidden, "true"); Icon.WriteSmall(ref h, CountingWords.Look(f).Icon); h.Open(Tag.Small); h.T("counting." + f); h.Close(Tag.Small); h.Close(Tag.Span); }
            h.Close(Tag.Div);
            foreach (var a in rows)
                CountingWords.AccountForm(ref h, a, named, new Piece((ref Html w) =>
                {
                    w.Open(Tag.Div); w.Class("cn-line"u8);
                    w.Open(Tag.Div); w.Class("cn-name"u8); w.Open(Tag.Span); w.Open(Tag.B); w.Text(named(a)); w.Close(Tag.B); w.Open(Tag.Small); w.T("kind." + a.Kind); w.Close(Tag.Small); w.Close(Tag.Span); w.Close(Tag.Div);
                    foreach (var f in AccountCounting.Figures)
                        if (AccountCounting.Fits(a, f)) { w.Open(Tag.Label); w.Class("check"u8); w.Class("cn-" + f); CountingWords.Box(ref w, a, f, named(a)); w.Close(Tag.Label); }
                        else { w.Open(Tag.Span); w.Class("cn-no"u8); w.Text("–"); w.Close(Tag.Span); }
                    w.Close(Tag.Div);
                }));
            h.Close(Tag.Section);
        }
        h.Close(Tag.Div);
    }
}

/// <summary>C: a card for each account; what it counts in stands on it in words, on or off.</summary>
internal sealed class CountingChips(IReadOnlyList<Account> all) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(CountingWords.Css);
        var named = AccountStore.Named(all);
        CountingWords.Legend(ref h);
        h.Open(Tag.Div); h.Class("cn-cards"u8);
        foreach (var (bank, rows) in AccountGroups.ByBank(all, a => a.Institution))
            foreach (var a in rows)
            {
                h.Open(Tag.Div); h.Class("card"u8); h.Class("cn-card"u8);
                CountingWords.AccountForm(ref h, a, named, new Piece((ref Html w) =>
                {
                    w.Open(Tag.Div); w.Class("cn-name"u8); AccountRows.Mark(a.Id, a.Name, AccountRows.KindIcon(a.Kind)).Write(ref w);
                    w.Open(Tag.Span); w.Open(Tag.B); w.Text(named(a)); w.Close(Tag.B); w.Open(Tag.Small); w.T("kind." + a.Kind); if (bank.Length > 0) { w.Text(" · "); w.Text(bank); } w.Close(Tag.Small); w.Close(Tag.Span); w.Close(Tag.Div);
                    w.Open(Tag.Div); w.Class("cn-chips"u8);
                    foreach (var f in AccountCounting.Figures)
                    {
                        if (!AccountCounting.Fits(a, f)) continue;
                        w.Open(Tag.Label); w.Class("cn-chip"u8); w.Class("cn-" + f); w.Class("cat-" + CountingWords.Look(f).Cat);
                        CountingWords.Box(ref w, a, f, named(a));
                        Icon.WriteSmall(ref w, CountingWords.Look(f).Icon); w.Open(Tag.Span); w.T("counting." + f); w.Close(Tag.Span);
                        w.Close(Tag.Label);
                    }
                    w.Close(Tag.Div);
                }));
                h.Close(Tag.Div);
            }
        h.Close(Tag.Div);
    }
}
