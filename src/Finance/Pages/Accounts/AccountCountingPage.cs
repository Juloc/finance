using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Finance.Accounts;
using Finance.Services;

namespace Finance.Pages;

/// <summary>"Was zählt wo" (PAGES.md): which account counts in which figure, a small table for each bank with the figures as its columns. An account is saved as soon as a box is ticked.</summary>
[Page(Href, FinanzenHost.Perm.Write, MaxBody = 512 * 1024), Budget(Calls = 1, Trips = 3)]
public sealed class AccountCountingPage(ReadCounting read, SetAccountCounts set) : Page
{
    public const string Href = "/accounts/counting";
    internal const string FigureField = "figure", ShownField = "shown", AccountField = "account";
    private IReadOnlyList<Account> _accounts = [];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _accounts = r.Value;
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
        page.Add(new CountingTable(_accounts));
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

/// <summary>A small table for each bank, the figures as its columns, right beside the names.</summary>
internal sealed class CountingTable(IReadOnlyList<Account> all) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(CountingWords.Css);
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
    }

    private static void Bank(ref Html h, string bank, List<Account> rows, Func<Account, string> named)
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
}
