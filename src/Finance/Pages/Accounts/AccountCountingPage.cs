using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Finance.Accounts;
using Finance.Banks;
using Finance.Services;

namespace Finance.Pages;

/// <summary>"Was zählt wo" (PAGES.md): which account counts in which figure, a small table for each bank with the figures as its columns; under them the things of value and the loans, which only the wealth can count. A row is saved as soon as a box
/// is ticked.</summary>
[Page(Href, FinanzenHost.Perm.Write, MaxBody = 512 * 1024), Budget(Calls = 1, Trips = 3)]
public sealed class AccountCountingPage(ReadCounting read, SetAccountCounts set, SetThingCounts setThing, BankPictures pictures) : Page
{
    public const string Href = "/accounts/counting";
    internal const string FigureField = "figure", ShownField = "shown", AccountField = "account", ThingField = "thing";
    private CountingView _view = new([], [], []);
    private string? _from;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _from = RequestChecks.LocalOrNull(c.Query("back"));
    }

    // what the page showed (one figure and its accounts, or one account and its figures) and what is ticked of it
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        static Guid[] Ids(FormData f, string name) => [.. f.GetAll(name).Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)];
        var from = RequestChecks.LocalOrNull(c.Query("back"));
        var here = from is null ? Href : Href + "?back=" + Uri.EscapeDataString(from);
        if (form.Get(ThingField) is { Length: > 0 } kind)
        {
            var counted = await c.Run(setThing, new ThingCount(kind, Guid.TryParse(form.Get("id"), out var thing) ? thing : Guid.Empty, form.GetAll(FigureField).Contains(AccountCounting.Worth)));
            return counted.Ok ? PageResult.Redirect(here, "common.saved") : PageResult.Fail(counted.Error!);
        }
        var on = Ids(form, AccountField).ToHashSet();
        AccountCount[] sent = Guid.TryParse(form.Get("id"), out var one)
            ? [.. form.GetAll(ShownField).Select(f => new AccountCount(one, f, form.GetAll(FigureField).Contains(f)))]
            : [.. Ids(form, ShownField).Select(id => new AccountCount(id, form.Get(FigureField), on.Contains(id)))];
        var done = await c.Run(set, new AccountCounts(sent));
        return done.Ok ? PageResult.Redirect(here, "common.saved") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("counting.title").Back(_from ?? "/accounts").Layout("stack");
        if (_view is { Accounts.Count: 0, Assets.Count: 0, Loans.Count: 0 }) { page.Add(new EmptyState(Ic.List, "accounts.empty.title", "accounts.empty.text", "/accounts/new", "accounts.new")); return; }
        page.Add(new CountingTable(_view, pictures, _from is null ? Href : Href + "?back=" + Uri.EscapeDataString(_from)));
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

    public static void Bank(ref Html h, string bank, BankPictures pictures)
    {
        if (bank.Length > 0) AccountMark.Bank(bank, pictures).Write(ref h);
        else new Avatar(bank) { IconName = AccountGroups.Icon, Cat = AccountGroups.Colour(bank), Square = true }.Write(ref h);
        Heading(ref h, bank.Length > 0 ? bank : h.Plain("counting.no_bank"));
    }

    public static void Heading(ref Html h, string title) { h.Open(Tag.H2); h.Text(title); h.Close(Tag.H2); }

    /// <summary>The room of the columns that no row of a table can count in: empty, so that the columns that do apply stand at the right, under those of the other tables.</summary>
    public static void Without(ref Html h, IReadOnlyList<string> shown)
    {
        for (var i = shown.Count; i < AccountCounting.Figures.Length; i++) { h.Open(Tag.Span); h.Set(Attr.AriaHidden, "true"); h.Close(Tag.Span); }
    }

    /// <summary>The head of a table: its name at the left, the figures that apply to it as the heads of its columns.</summary>
    public static void Head(ref Html h, IComponent name, IReadOnlyList<string> shown)
    {
        h.Open(Tag.Div); h.Class("cn-line"u8); h.Class("cn-head"u8);
        h.Open(Tag.Div); h.Class("cn-name"u8); name.Write(ref h); h.Close(Tag.Div);
        Without(ref h, shown);
        foreach (var f in shown) { h.Open(Tag.Span); h.Class("cat-" + Look(f).Cat); h.Set(Attr.AriaHidden, "true"); Icon.WriteSmall(ref h, Look(f).Icon); h.Open(Tag.Small); h.T("counting." + f); h.Close(Tag.Small); h.Close(Tag.Span); }
        h.Close(Tag.Div);
    }

    /// <summary>A column in which a row cannot count.</summary>
    public static void No(ref Html h) { h.Open(Tag.Span); h.Class("cn-no"u8); h.Text("–"); h.Close(Tag.Span); }

    /// <summary>The form of one account: every figure it can count in, ticked or not, saved at each change.</summary>
    public static void AccountForm(ref Html h, Account a, string action, IComponent inner) =>
        new Form(action, [new HiddenField("id", a.Id.ToString("D")), .. AccountCounting.Figures.Where(f => AccountCounting.Fits(a, f)).Select(f => new HiddenField(AccountCountingPage.ShownField, f)), inner])
            { Id = "cn-" + a.Id.ToString("N"), Autosave = true, Layout = "" }.Write(ref h);

    /// <summary>The box of one figure in the form of its account; its label is around it.</summary>
    public static void Box(ref Html h, bool on, string figure, string name)
    {
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, AccountCountingPage.FigureField); h.Set(Attr.Value, figure);
        h.AttrT(Attr.AriaLabel, "counting.mark_" + figure, [("name", name)]);
        if (on) h.Flag(Attr.Checked);
    }
}

/// <summary>A small table for each bank, the figures that apply to it as its columns, right beside the names; under them the things of value and the loans.</summary>
internal sealed class CountingTable(CountingView view, BankPictures pictures, string action) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(CountingWords.Css);
        var all = view.Accounts;
        var named = AccountStore.Named(all);
        CountingWords.Legend(ref h);
        h.Open(Tag.Div); h.Class("cn-banks"u8);
        // each table keeps its own height: the largest first, each into the column that is shorter so far, so that both end at about the same place
        var (sides, high) = (new[] { new List<(string Bank, List<Account> Rows)>(), [] }, new int[2]);
        foreach (var (bank, rows) in AccountGroups.ByBank(all, a => a.Institution).Select(b => (b.Item1, Rows: b.Item2.ToList())).OrderByDescending(b => b.Rows.Count))
        {
            var side = high[1] < high[0] ? 1 : 0;
            sides[side].Add((bank, rows));
            high[side] += rows.Count + 2;     // the head of a table and the room under it are as high as two rows
        }
        foreach (var side in sides)
        {
            h.Open(Tag.Div);
            foreach (var (bank, rows) in side) Bank(ref h, bank, rows, named);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
        if (view.Assets.Count + view.Loans.Count == 0) return;
        h.Open(Tag.Div); h.Class("cn-banks"u8);
        h.Open(Tag.Div); if (view.Assets.Count > 0) Things(ref h, SetThingCounts.Asset, "wealth.group.assets", Sym.HouseLoan, 5, view.Assets); h.Close(Tag.Div);
        h.Open(Tag.Div); if (view.Loans.Count > 0) Things(ref h, SetThingCounts.Loan, "counting.loans", Sym.Debt, 0, view.Loans); h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private void Bank(ref Html h, string bank, List<Account> rows, Func<Account, string> named)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("cn-bank"u8);
        string[] shown = [.. AccountCounting.Figures.Where(f => rows.Any(a => AccountCounting.Fits(a, f)))];
        CountingWords.Head(ref h, new Piece((ref Html w) => CountingWords.Bank(ref w, bank, pictures)), shown);
        foreach (var a in rows)
            CountingWords.AccountForm(ref h, a, action, new Piece((ref Html w) =>
            {
                w.Open(Tag.Div); w.Class("cn-line"u8);
                w.Open(Tag.Div); w.Class("cn-name"u8); w.Open(Tag.Span); w.Open(Tag.B); w.Text(named(a)); w.Close(Tag.B); w.Open(Tag.Small); w.T("kind." + a.Kind); w.Close(Tag.Small); w.Close(Tag.Span); w.Close(Tag.Div);
                CountingWords.Without(ref w, shown);
                foreach (var f in shown)
                    if (AccountCounting.Fits(a, f)) { w.Open(Tag.Label); w.Class("check"u8); w.Class("cn-" + f); CountingWords.Box(ref w, AccountCounting.Chosen(a, f), f, named(a)); w.Close(Tag.Label); }
                    else CountingWords.No(ref w);
                w.Close(Tag.Div);
            }));
        h.Close(Tag.Section);
    }

    // a thing of value or a loan can only count in the wealth; a loan on a loan account is that account's row
    private void Things(ref Html h, string kind, string titleKey, string icon, int cat, IReadOnlyList<CountingThing> things)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("cn-bank"u8);
        string[] shown = [AccountCounting.Worth];     // the only figure a thing can count in
        CountingWords.Head(ref h, new Piece((ref Html w) =>
        {
            new Avatar(w.Plain(titleKey)) { IconName = icon, Cat = cat, Square = true }.Write(ref w);
            CountingWords.Heading(ref w, w.Plain(titleKey));
        }), shown);
        foreach (var t in things)
        {
            var line = new Piece((ref Html w) =>
            {
                w.Open(Tag.Div); w.Class("cn-line"u8);
                w.Open(Tag.Div); w.Class("cn-name"u8); w.Open(Tag.Span); w.Open(Tag.B); w.Text(t.Name); w.Close(Tag.B); w.Open(Tag.Small);
                if (t.Account is { } account) w.T("counting.as_account", "name", account); else w.T((kind == SetThingCounts.Asset ? "asset.kind." : "loan.kind.") + t.Kind);
                w.Close(Tag.Small); w.Close(Tag.Span); w.Close(Tag.Div);
                CountingWords.Without(ref w, shown);
                if (t.Account is null) { w.Open(Tag.Label); w.Class("check"u8); w.Class("cn-worth"u8); CountingWords.Box(ref w, t.Counts, AccountCounting.Worth, t.Name); w.Close(Tag.Label); }
                else CountingWords.No(ref w);
                w.Close(Tag.Div);
            });
            if (t.Account is not null) line.Write(ref h);
            else new Form(action, [new HiddenField(AccountCountingPage.ThingField, kind), new HiddenField("id", t.Id.ToString("D")), line]) { Id = "cn-" + t.Id.ToString("N"), Autosave = true, Layout = "" }.Write(ref h);
        }
        h.Close(Tag.Section);
    }
}
