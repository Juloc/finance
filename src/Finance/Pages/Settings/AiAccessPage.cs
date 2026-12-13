using Base.Service;
using Base.Ui;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Einstellungen › KI: the person's switch "KI darf meine Finanzen lesen" (off until they turn it on). It decides whether the AI app may call the tools of Finanzen for this person (Service/AiService.cs); the person's own pages never depend on it.
/// (The address /settings/ai is the base's own page for the AI through the hub.)
/// </summary>
[Page("/settings/ai-access", Permissions.Session, MaxBody = 4096)]
public sealed class AiAccessPage(ReadAiAccess read, SaveAiAccess save) : Page
{
    private bool _on;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _on = r.Value.Enabled;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(save, new AiAccess(form.Get("enabled") == "1"));
        return done.Ok ? PageResult.Redirect("/settings/ai-access", "aiaccess.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("aiaccess.title").Back("/settings").Layout("narrow stack");
        page.Add(new Card("aiaccess.title",
            new Muted("aiaccess.intro"),
            new Form("/settings/ai-access",
                new FormSwitch("enabled", "aiaccess.enable", Form, _on, "aiaccess.enable_hint"),
                new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions"))));
    }
}
