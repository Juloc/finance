using Base.Service;
using Base.Ui;
using Base.Web.Pages;

namespace Finance.Pages;

/// <summary>
/// Einstellungen (PAGES.md): the list of the settings areas (decision 422): Finanzen's own (banks, import, sharing, taxes, data) and the base's (account, look, AI, administration), as the other apps of the family have it.
/// A wide screen has the same areas in its side menu. A person's settings are theirs whatever the role (<see cref="Permissions.Session"/>).
/// </summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("narrow stack");
        page.Add(new SettingsAreas());
    }
}
