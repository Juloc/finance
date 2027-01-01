using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Planned;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What the form of a planned payment starts with: a stored payment, or what the place it was opened from knows (a contract, an account).</summary>
internal sealed record PlannedStart(string Direction = "expense", string Name = "", string Amount = "", string Currency = "EUR", bool About = false, DateOnly? Day = null, DateOnly? Month = null, Guid? AccountId = null,
    Guid? CategoryId = null, Guid? ContractId = null, string Note = "")
{
    public static PlannedStart Of(PlannedView p) => new(p.Direction, p.Name, FormAmount.Easy(PlanText.Num(p.Amount), p.Currency), p.Currency, p.About, p.Day, p.Month, p.AccountId, p.CategoryId, p.ContractId, p.Note);
}

/// <summary>
/// The form of a planned payment (PAGES.md): which way the money goes over the whole width; at the left what it is and how much, at the right when; under them the account, the category and the contract it belongs to.
/// </summary>
internal sealed class PlannedForm(FormState state, PlannedStart start, BookingChoices choices, DateOnly today, string action, Finance.Banks.BankPictures pictures) : IComponent
{
    public const string FormId = "dialog-form";
    private const int Months = 24;

    public FormState State => state;
    public PlannedStart Start => start;

    public void Write(ref Html h)
    {
        h.Use("p/BudgetForm.css");
        new Form(action, Body(), More()) { Id = FormId }.Write(ref h);
    }

    private IComponent Body()
    {
        // the conditions are registered as the page is built, before the choice that marks them is written (ShownWhen)
        var time = Time();
        return new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("bf"u8);
            Direction().Write(ref h);
            new El(Tag.Div, new El(Tag.Div, Name(), Amount(), About()).Class("bf-col"), new BudgetGround(null, time)).Class("bf-cols").Write(ref h);
            new El(Tag.Div,
                Picks.Account("accountId", "contract.account", state, choices.Accounts, start.AccountId, "contract.no_account", pictures: pictures),
                Picks.Category("categoryId", "contract.category", state, choices.Categories, start.CategoryId, recent: choices.Recent),
                new PickField("contractId", "planned.contract", state, Picks.Contracts(choices.Contracts, choices.Categories)) { Start = start.ContractId?.ToString() ?? "", NoneKey = "planned.no_contract", NoneIcon = Ic.Clock }).Class("bf-three").Write(ref h);
            h.Close(Tag.Div);
        });
    }

    private static string Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    private AmountField Amount() => new("amount", "planned.amount", state, start.Currency, start.Amount) { Required = true, Currencies = AmountField.Offer(choices.Accounts.Select(a => a.Currency), start.Currency) };

    private FormControl Name() => new FormControl("name", "planned.name", state, maxLength: PlannedInput.MaxName, start: start.Name).Required().Hints("off").Placeholder("planned.name_example").Autofocus();

    private FormControl Day() => new FormControl("day", "planned.day", state, ControlKind.Date, start: Iso(start.Day ?? today.AddMonths(1))).Range(Iso(start.Day is { } d && d < today ? d : today), Iso(today.AddYears(10)));

    /// <summary>The month as a choice: this one and the next two years, and the payment's own when it lies outside of them.</summary>
    private IComponent Month() => new Piece((ref Html h) =>
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        var months = Enumerable.Range(0, Months + 1).Select(first.AddMonths).ToList();
        if (start.Month is { } own && !months.Contains(own)) { months.Add(own); months.Sort(); }
        var list = new List<Choice>(months.Count);
        foreach (var m in months) list.Add(new Choice(Iso(m), "", Text: BudgetPieces.Month(h, m) + " " + m.Year.ToString(CultureInfo.InvariantCulture)));
        new FormSelect("month", "planned.month", state, [.. list], Iso(start.Month ?? first.AddMonths(1))) { Dropdown = true }.Write(ref h);
    });

    private FormSegmented Direction() => new("direction", "planned.direction", state, [new Choice("expense", "planned.goes_out", "arrow-up"), new Choice("income", "planned.comes_in", "arrow-down")], start.Direction);

    private FormSwitch About() => new("about", "planned.about_switch", state, start.About);

    /// <summary>The day, or only the month, with the choice between them.</summary>
    private IComponent Time() => new El(Tag.Div,
        new FormSegmented("when", "planned.when", state, [new Choice("day", "planned.on_day", Ic.Calendar), new Choice("month", "planned.in_month", Ic.Clock)], When),
        new ShownWhen(state, "when", ["day"], Day()), new ShownWhen(state, "when", ["month"], Month())).Class("bf-col");

    private string When => start.Month is not null ? "month" : "day";

    private FoldCard More() => new("form.more_fields", new FormGrid(new FormWide(new FormControl("note", "contract.note", state, ControlKind.Multiline, PlannedInput.MaxNote, start.Note)))) { SubKey = "planned.more_sub", Open = state.Error("note") is not null };

    /// <summary>What was posted. Text that is no amount is named by <paramref name="wrong"/>: the service sees "no amount", the page says "not valid".</summary>
    public static PlannedRequest Read(FormData f, out string? wrong)
    {
        var currency = f.Get("currency").Trim().ToUpperInvariant();
        var amount = FormAmount.Read(f.Get("amount"), currency, out var bad);
        wrong = bad ? "amount" : null;
        Guid? Id(string name) => Guid.TryParse(f.Get(name), out var g) ? g : null;
        var month = f.Get("when") == "month";
        // only the field that is shown counts: the other one is sent too, hidden
        return new(f.Get("direction"), f.Get("name"), amount, currency, f.Get("about") == "1", month ? null : PlanText.ReadDay(f.Get("day")), month ? PlanText.ReadDay(f.Get("month")) : null, Id("accountId"), Id("categoryId"),
            Id("contractId"), f.Get("note"));
    }
}
