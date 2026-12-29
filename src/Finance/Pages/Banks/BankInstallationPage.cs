using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Finance.Banks;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Einstellungen › Bankzugang › Banken der Installation (PAGES.md), for an administrator: the way to the provider and back, how often a bank is read, and FinTS, a card for each with its own Save, side by side where there is room.
/// The rules of <see cref="BankSettings"/> decide what is stored; a card changes only what stands in it.
/// </summary>
[Page(Address, FinanzenHost.Perm.Admin, MaxBody = 16 * 1024)]
public sealed class BankInstallationPage(ReadInstallationSettings read, SaveInstallationSettings save, SettingRules rules) : Page
{
    public const string Address = "/settings/banks/installation";

    private static readonly (string Id, string TitleKey, SettingField[] Fields)[] Groups =
    [
        ("way", "banks.set.way",
        [
            SettingField.Text(BankSettings.RedirectUrl, "banks.set.redirect", BankUrls.MaxLength, hintKey: "banks.set.redirect_hint"),
            SettingField.Text(BankSettings.BaseUrl, "banks.set.base_url", BankUrls.MaxLength, hintKey: "banks.set.base_url_hint"),
        ]),
        ("pace", "banks.set.pace",
        [
            SettingField.Number(BankSettings.MinIntervalMinutes, "banks.set.interval", 360, 10080, 360, "banks.set.interval_hint"),
            SettingField.Number(BankSettings.RateLimitRestMinutes, "banks.set.rest", 360, 10080, 360, "banks.set.rest_hint"),
            SettingField.Number(BankSettings.OverlapDays, "banks.set.overlap", 0, 90, 7, "banks.set.overlap_hint"),
        ]),
        ("fints", "banks.set.fints",
        [
            SettingField.Text(BankSettings.FintsProductId, "banks.set.fints_product", 64, hintKey: "banks.set.fints_product_hint"),
            SettingField.Number(BankSettings.FintsHistoryDays, "banks.set.fints_days", 1, 90, 90, "banks.set.fints_days_hint"),
        ]),
    ];

    private IReadOnlyDictionary<string, string> _stored = new Dictionary<string, string>();

    public override async ValueTask Load(PageContext c)
    {
        var settings = await c.Run(read, new None());
        if (!settings.Ok) { c.Fail(settings.Error!); return; }
        _stored = settings.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var sent = form.Get(FormState.FormField);
        if (Array.Find(Groups, g => g.Id == sent).Fields is not { } fields) return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        var (input, wrong) = SettingsGroup.Read(form, fields, rules, SettingScope.Instance);
        if (wrong is not null) return PageResult.Again(wrong);
        var done = await c.Run(save, input!);
        return done.Ok ? PageResult.Redirect(Address, "banks.set.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("banks.set.title").Back("/settings/banks").Layout("stack");
        page.Add(new CardColumns([.. Groups.Select(g => new CardColumn(new SettingsGroup(g.TitleKey, g.Fields, _stored, Form, Address) { Id = g.Id }))]));
    }
}
