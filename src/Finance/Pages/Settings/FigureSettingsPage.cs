using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Pages;
using Base.Web.Settings;
using Finance.Loans;
using Finance.Services;

namespace Finance.Pages;

/// <summary>Einstellungen › Auswertung (PAGES.md): how the sums count; today the one switch "Kreditraten aufteilen" (a loan payment as its interest, spending, and its principal, saving; <see cref="LoanSettings"/>). One trip.</summary>
[Page("/settings/figures", FinanzenHost.Perm.Read, MaxBody = 4096)]
public sealed class FigureSettingsPage(ReadFigureSettings read, SaveSettings save) : Page
{
    private bool _split;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _split = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var saved = await c.Run(save, new SaveSettingsInput([SettingChange.Flag(LoanSettings.Split, form.Get(LoanSettings.Split) == "1")]));
        return saved.Ok ? PageResult.Redirect("/settings/figures", "figures.saved") : PageResult.From(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("figures.title").Sub("figures.sub").Back("/settings").Layout("narrow stack");
        page.Add(new Card("figures.loans.title", new Form("/settings/figures",
            new FormSwitch(LoanSettings.Split, "figures.loans.label", Form, _split, "figures.loans.hint"),
            new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("cluster").Class("end")) { Id = "loans" }));
    }
}
