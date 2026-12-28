using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Finance.Accounts;
using Finance.Services;

namespace Finance.Pages;

/// <summary>"Was zählt wo" (PAGES.md): every account with a mark for each figure it can count in, saved at once. What the figures are stands above, folded.</summary>
[Page(Href, FinanzenHost.Perm.Write)]
public sealed class AccountCountingPage(ReadCounting read, SetAccountCounts set) : Page
{
    public const string Href = "/accounts/counting";
    private IReadOnlyList<Account> _accounts = [];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _accounts = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("id"), out var id)) return PageResult.Fail(Error.Invalid("invalid", "Unknown account."));
        var done = await c.Run(set, new AccountCounts(id, form.Get("figure"), TickButton.Wanted(form)));
        return done.Ok ? PageResult.Redirect(Href) : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("counting.title").Back("/accounts").Layout("stack");
        if (_accounts.Count == 0) { page.Add(new EmptyState(Ic.List, "accounts.empty.title", "accounts.empty.text", "/accounts/new", "accounts.new")); return; }
        page.Add(new FoldCard("counting.what", new RowList([.. AccountCounting.Figures.Select(f => new ListRow(new Lead(Sign(f)), new T("counting." + f), new T("counting." + f + "_text"), []))])) { SubKey = "counting.what_sub" });
        page.Add(new Piece(List));
    }

    private static string Sign(string figure) => figure switch
    {
        AccountCounting.Free => "wallet", AccountCounting.Forecast => Ic.Clock, AccountCounting.Spending => "chart", AccountCounting.Worth => Sym.Piggy, _ => Ic.List,
    };

    // a line per account with a round mark for each figure: under the heads on a computer, each with its word on a phone
    private void List(ref Html h)
    {
        h.Use("p/AccountCountingPage.css");
        var named = AccountStore.Named(_accounts);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("cn-list"u8);
        h.Open(Tag.Div); h.Class("cn-row"u8); h.Class("cn-head"u8); h.Set(Attr.AriaHidden, "true");
        h.Open(Tag.Span); h.T("counting.account"); h.Close(Tag.Span);
        foreach (var f in AccountCounting.Figures) { h.Open(Tag.Span); h.T("counting." + f); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        foreach (var a in _accounts)
        {
            var part = "cn-" + a.Id.ToString("N");
            h.Open(Tag.Div); h.Class("cn-row"u8); h.Set(Swap.PartAttr, part);
            h.Open(Tag.Div); h.Class("cn-name"u8);
            new Lead(AccountRows.KindIcon(a.Kind)).Write(ref h);
            h.Open(Tag.Span); h.Open(Tag.B); h.Text(named(a)); h.Close(Tag.B);
            h.Open(Tag.Small); h.T("kind." + a.Kind); if (a.Institution.Length > 0) { h.Text(" · "); h.Text(a.Institution); } h.Close(Tag.Small); h.Close(Tag.Span);
            new LinkButton("/accounts/" + a.Id + "/edit?back=" + Href, "counting.kind", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true, Dialog = true }.Write(ref h);
            h.Close(Tag.Div);
            foreach (var f in AccountCounting.Figures)
            {
                h.Open(Tag.Div); h.Class("cn-cell"u8);
                if (AccountCounting.Can(a, f)) TickButton.Write(ref h, Href, AccountCounting.Counts(a, f), "counting.mark_" + f, null, [("name", named(a))], [("id", a.Id.ToString("D")), ("figure", f)], [part], part + f);
                else { h.Open(Tag.Span); h.Class("cn-none"u8); h.Text("–"); h.Close(Tag.Span); }
                h.Open(Tag.Small); h.Set(Attr.AriaHidden, "true"); h.T("counting." + f); h.Close(Tag.Small);
                h.Close(Tag.Div);
            }
            h.Close(Tag.Div);
        }
        h.Close(Tag.Section);
    }
}
