using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Einstellungen › KI › Ordnen (PAGES.md): what the AI gets to see when it proposes categories, account by account, and whether it looks once a week by itself. Whether the AI may be used at all, how often, and with which model stands on
/// the base's own pages of the same area.
/// </summary>
[Page(Address, FinanzenHost.Perm.Read, MaxBody = 64 * 1024)]
public sealed class TidyAiPage(ReadTidyAiSettings read, SaveTidyAiSettings save, BaseAppOptions options) : Page
{
    public const string Address = "/settings/tidy-ai";
    private const string See = "see_", Weekly = "weekly";

    private TidyAiSettings _now = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _now = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // only accounts the form showed are decided by it: one that was added meanwhile stays visible or hidden as it is
        var r = await c.Run(read, new None());
        if (!r.Ok) return PageResult.Fail(r.Error!);
        var shown = form.GetAll("shown").ToHashSet(StringComparer.Ordinal);
        Guid[] seen = [.. r.Value.Accounts.Where(a => shown.Contains(a.Id.ToString("D")) ? form.Get(See + a.Id.ToString("D")) == "1" : a.Seen).Select(a => a.Id)];
        var done = await c.Run(save, new TidyAiChange(seen, form.Get(Weekly) == "1"));
        return done.Ok ? PageResult.Redirect(Address, "figures.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("ai.title").Back("/settings").Layout("narrow stack");
        page.Add(new Piece((ref Html h) => h.Use(TidyWords.Css)));
        page.Add(AiTabs.Bar(options, Address));
        var accounts = _now.Accounts.SelectMany(a => new IComponent[]
        {
            new HiddenField("shown", a.Id.ToString("D")),
            new FormSwitch(See + a.Id.ToString("D"), "tidyai.account", Form, a.Seen) { Words = [("name", a.Name)] },
        });
        page.Add(new Form(Address,
            new Card("tidyai.sent_title", new Muted("tidyai.sent"), new Muted("tidyai.not_sent")),
            new Card("tidyai.accounts", _now.Accounts.Count == 0 ? new Muted("tidyai.no_accounts") : new Muted("tidyai.accounts_hint"), new El(Tag.Div, [.. accounts]).Class("tu-seen")),
            new Card("tidyai.weekly_title", new FormSwitch(Weekly, "tidyai.weekly", Form, _now.Weekly, "tidyai.weekly_hint")),
            new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("cluster").Class("end")) { Layout = "stack" });
    }
}
