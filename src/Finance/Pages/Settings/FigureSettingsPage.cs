using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Pages;
using Base.Web.Settings;
using Finance.Loans;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Einstellungen › Auswertung (PAGES.md): how the sums count. The one switch of its own, "Kreditraten aufteilen" (<see cref="LoanSettings"/>), saves at once and shows on a payment of the person's own loan what it does; under it the ways to
/// the other places that decide what counts. One trip.
/// </summary>
[Page(Address, FinanzenHost.Perm.Read, MaxBody = 4096)]
public sealed class FigureSettingsPage(ReadFigureSettings read, SaveSettings save) : Page
{
    public const string Address = "/settings/figures";
    private const string ExamplePart = "loan-example";
    private FigureSettings _s = new(true, null);
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _s = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var saved = await c.Run(save, new SaveSettingsInput([SettingChange.Flag(LoanSettings.Split, form.Get(LoanSettings.Split) == "1")]));
        return saved.Ok ? PageResult.Redirect(Address, "figures.saved") : PageResult.From(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("figures.title").Sub("figures.sub").Back("/settings").Layout("narrow stack");
        page.Add(new Card("figures.loans.title",
            new Form(Address, new FormSwitch(LoanSettings.Split, "figures.loans.label", Form, _s.Split, "figures.loans.hint")) { Id = "loans", Autosave = true, SwapParts = [ExamplePart] },
            new Piece(Example)));
        if (!_write) return;
        page.Add(PartRow.Rows(
        [
            new PartRow(PartRow.Tile("bank", 5), new T("figures.accounts"), new T("figures.accounts_sub"), new Text("")) { Href = AccountCountingPage.Href },
            new PartRow(PartRow.Tile("coins", 2), new T("figures.free"), new T("figures.free_sub"), new Text("")) { Href = FreeWords.Edit },
        ]));
    }

    /// <summary>The payment of a loan of the person's as it counts now; what a save swaps. Without such a loan the switch changes nothing, which is said.</summary>
    private void Example(ref Html h)
    {
        h.Open(Tag.Div); h.Class("stack"u8); h.Set(Swap.PartAttr, ExamplePart);
        if (_s.Example is not { } e) new Muted("figures.loans.none").Write(ref h);
        else
        {
            IComponent Amount(decimal value) => new Piece((ref Html w) => w.Text(PlanText.Money(w, value, e.Currency)));
            new Muted(new Say("figures.loans.example", ("name", e.Name))).Write(ref h);
            new ValuesBox(_s.Split
                ? [new(new T("figures.loans.spent_interest"), Amount(e.Split.Interest)), new(new T("figures.loans.saved_principal"), Amount(e.Split.Principal))]
                : [new(new T("figures.loans.spent_all"), Amount(e.Payment))]).Write(ref h);
        }
        h.Close(Tag.Div);
    }
}
