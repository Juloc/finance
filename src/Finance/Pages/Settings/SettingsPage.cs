using Base.Service;
using Base.Ui;
using Base.Web.Pages;

namespace Finance.Pages;

/// <summary>
/// Einstellungen (PAGES.md): "Finanzen" holds the parts of the app that are settings (Import aus Datei, Daten; every later step of the move adds its row), "Allgemein" the person's own appearance (the card of the base) and the way to their account.
/// A person's settings are theirs whatever the role (<see cref="Permissions.Session"/>); each row leads to its own page.
/// </summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage : Page
{
    private Caller _caller = null!;

    public override ValueTask Load(PageContext c)
    {
        _caller = c.Caller!;
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("narrow stack");
        page.Add(new Card("settings.finance",
            new LinkRow("settings.banks", null, "/settings/banks", "settings.banks_sub"),
            new LinkRow("settings.import", null, "/settings/import", "settings.import_sub"),
            new LinkRow("settings.sharing", null, "/settings/sharing", "settings.sharing_sub"),
            new LinkRow("tax.settings.title", null, "/settings/tax", "settings.tax_sub"),
            new LinkRow("settings.data", null, "/settings/data", "settings.data_sub")));
        page.Add(AppearanceCard.For(_caller, Form, "/settings"));
        page.Add(new Card("settings.general", new LinkRow("account.title", null, "/account", "settings.account_sub")));
    }
}
