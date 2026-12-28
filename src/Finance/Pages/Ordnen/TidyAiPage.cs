using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Einstellungen › KI › Zuordnen (PAGES.md): which AI answers, which accounts it may see when it proposes categories, what is sent and what never, and whether it looks once a week by itself. Whether the AI may be used at all, how often, and
/// with which model stands on the base's own pages of the same area. On top the state as three tiles; on a wide window
/// the accounts stand beside the rest and take the height there is.
/// </summary>
[Page(Address, FinanzenHost.Perm.Read, MaxBody = 64 * 1024)]
public sealed class TidyAiPage(ReadTidyAiSettings read, SaveTidyAiSettings save, BaseAppOptions options, Permissions permissions) : Page
{
    public const string Address = "/settings/tidy-ai";
    internal const string See = "see", Shown = "shown", Weekly = "weekly", FormId = "tidy-ai";

    private TidyAiSettings _now = null!;
    private bool _mayChange, _write;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _now = r.Value;
        _write = c.Allows(FinanzenHost.Perm.Write);
        _mayChange = permissions.Has(c.Caller!.Role, BasePermissions.Settings);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // only accounts the form showed are decided by it: one that was added meanwhile stays visible or hidden as it is
        var r = await c.Run(read, new None());
        if (!r.Ok) return PageResult.Fail(r.Error!);
        var (shown, ticked) = (form.GetAll(Shown).ToHashSet(StringComparer.Ordinal), form.GetAll(See).ToHashSet(StringComparer.Ordinal));
        Guid[] seen = [.. r.Value.Accounts.Where(a => shown.Contains(a.Id.ToString("D")) ? ticked.Contains(a.Id.ToString("D")) : a.Seen).Select(a => a.Id)];
        var done = await c.Run(save, new TidyAiChange(seen, form.Get(Weekly) == "1"));
        return done.Ok ? PageResult.Redirect(Address, "figures.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("ai.title").Back("/settings").Layout("stack");
        page.Add(AiTabs.Bar(options, Address));
        IEnumerable<IComponent> shown = _now.Accounts.Select(a => new HiddenField(Shown, a.Id.ToString("D")));
        page.Add(new Form(Address, [.. shown, new TidyAiParts(_now, Form, _mayChange)]) { Id = FormId, Layout = "" });
        if (_write) page.Add(new ActionBar(null, null, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }) { Pill = true });
    }
}

/// <summary>The parts of the page.</summary>
internal sealed class TidyAiParts(TidyAiSettings now, FormState state, bool mayChange) : IComponent
{
    private const string Css = "p/TidyAiPage.css";
    private static readonly string[] Sent = ["payee", "purpose", "amount", "categories", "merchants"], Never = ["iban", "card", "mail", "balance"];

    private bool Ready => now.Access is { Source: not AiSource.None, On: true };

    public void Write(ref Html h)
    {
        h.Use(Css);
        new FigureTiles(new FigureTile(Ic.Spark, 6, h.Plain("tidyai.access"), h.Plain(now.Access.Source == AiSource.None ? "tidyai.state_none" : Ready ? "tidyai.state_on" : "tidyai.state_off"), Model(h)),
            new FigureTile(AccountGroups.Icon, 0, h.Plain("tidyai.accounts_short"), Seen(h)),
            new FigureTile(Ic.Clock, 5, h.Plain("tidyai.weekly_title"), h.Plain(now.Weekly ? "tidyai.state_on" : "tidyai.state_off"))).Write(ref h);
        h.Open(Tag.Div); h.Class("ai-columns"u8);
        Card(ref h, "tidyai.accounts", (ref Html w) => { Hint(ref w); Accounts(ref w); });
        h.Open(Tag.Div); h.Class("ai-side"u8);
        Card(ref h, "tidyai.access", (ref Html w) => { Source(ref w); Keys(ref w); });
        Card(ref h, "tidyai.weekly_title", Week);
        Card(ref h, "tidyai.sent_title", Data);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private delegate void Part(ref Html h);

    private static void Card(ref Html h, string title, Part inner)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("ai-card"u8);
        h.Open(Tag.H2); h.T(title); h.Close(Tag.H2);
        inner(ref h);
        h.Close(Tag.Section);
    }

    private string Seen(in Html h) => h.Plain("tidyai.of").Replace("{on}", TidyShell.Number(now.Accounts.Count(a => a.Seen)), StringComparison.Ordinal).Replace("{all}", TidyShell.Number(now.Accounts.Count), StringComparison.Ordinal);

    private string? Model(in Html h) => now.Access.Source == AiSource.None ? null : now.Access.Model ?? h.Plain("tidyai.model_default");

    /// <summary>Where the AI comes from and which model answers.</summary>
    private void Source(ref Html h)
    {
        var ai = now.Access;
        h.Open(Tag.Div); h.Class("ai-source"u8);
        new Lead(ai.Source == AiSource.None ? Ic.Alert : Ic.Spark).Write(ref h);
        h.Open(Tag.Div);
        h.Open(Tag.B); h.T(ai.Source switch { AiSource.Hub => "tidyai.from_hub", AiSource.Own => "tidyai.from_own", AiSource.Server => "tidyai.from_server", _ => "tidyai.from_none" }); h.Close(Tag.B);
        if (ai.Source == AiSource.None) { h.Open(Tag.Span); h.T(mayChange ? "tidyai.none_you" : "tidyai.none_admin"); h.Close(Tag.Span); }
        else
        {
            if (ai.Host is { Length: > 0 } host) { h.Open(Tag.Span); h.Text(host); h.Close(Tag.Span); }
            h.Open(Tag.Span); if (ai.Model is { } model) h.T("tidyai.model", "model", model); else h.T("tidyai.model_default"); h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        if (ai.Source != AiSource.None) new Badge(ai.On ? "tidyai.state_on" : "tidyai.state_off", ai.On ? BadgeKind.Ok : BadgeKind.Neutral).Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>The switch is the person's, the source and the model are the administrator's (Verwaltung › Verbindungen).</summary>
    private void Keys(ref Html h)
    {
        var none = now.Access.Source == AiSource.None;
        if (!mayChange && (none || now.Access.On)) return;
        h.Open(Tag.Div); h.Class("ai-keys"u8);
        if (!none && !now.Access.On) new LinkButton(AiCard.Address + "?next=" + Uri.EscapeDataString(TidyAiPage.Address), "tidyai.turn_on", ButtonKind.Tonal) { IconName = Ic.Check }.Write(ref h);
        if (mayChange) new LinkButton("/settings/connections", none ? "tidyai.connect" : "common.change", ButtonKind.Tonal) { IconName = none ? Ic.Link : Ic.Edit }.Write(ref h);
        h.Close(Tag.Div);
    }

    private void Hint(ref Html h) => new Muted(now.Accounts.Count == 0 ? "tidyai.no_accounts" : "tidyai.accounts_hint").Write(ref h);

    private static CheckRow Row(TidyAccount a, string kind, bool alone) =>
        new(a.Id.ToString("D"), null, a.Seen, a.Name, kind + (alone && a.Bank.Length > 0 ? " · " + a.Bank : ""), Icon: AccountRows.KindIcon(a.Kind)) { Cat = AccountRows.Colour(a.Id) };

    private void Accounts(ref Html h)
    {
        if (now.Accounts.Count == 0) return;
        var kinds = new Dictionary<string, string>();
        foreach (var a in now.Accounts) kinds.TryAdd(a.Kind, h.Plain("kind." + a.Kind));
        new CheckTree("", TidyAiPage.See, "tidyai.accounts", state, AccountGroups.Of(h, now.Accounts, a => a.Bank, (a, alone) => Row(a, kinds[a.Kind], alone))) { Limited = true }.Write(ref h);
    }

    private void Week(ref Html h) => new FormSwitch(TidyAiPage.Weekly, "tidyai.weekly", state, now.Weekly, "tidyai.weekly_hint").Write(ref h);

    /// <summary>What is sent and what never, a word each.</summary>
    private static void Data(ref Html h)
    {
        h.Open(Tag.Div); h.Class("ai-data"u8);
        List(ref h, "tidyai.sent", Sent, Ic.Check, "yes");
        List(ref h, "tidyai.not_sent", Never, Ic.X, "no");
        h.Close(Tag.Div);
    }

    private static void List(ref Html h, string title, string[] what, string icon, string cls)
    {
        h.Open(Tag.Div);
        h.Open(Tag.H3); h.T(title); h.Close(Tag.H3);
        h.Open(Tag.Ul); h.Class(cls);
        foreach (var w in what) { h.Open(Tag.Li); Icon.WriteSmall(ref h, icon); h.Open(Tag.Span); h.T("tidyai.data_" + w); h.Close(Tag.Span); h.Close(Tag.Li); }
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
    }
}
