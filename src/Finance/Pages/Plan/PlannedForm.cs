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
    public static PlannedStart Of(PlannedView p) => new(p.Direction, p.Name, FormAmount.Show(PlanText.Num(p.Amount), p.Currency), p.Currency, p.About, p.Day, p.Month, p.AccountId, p.CategoryId, p.ContractId, p.Note);
}

/// <summary>
/// The form of a planned payment (PAGES.md), in one of three looks (<see cref="Looks"/>): A <see cref="PlannedFormColumns"/>, B <see cref="PlannedFormAmount"/>, C <see cref="PlannedFormCards"/>. All send the same names, so
/// <see cref="Read"/> knows no look. When a look is chosen, delete the other two classes and take it in <see cref="Body"/>.
/// </summary>
internal sealed class PlannedForm(FormState state, PlannedStart start, BookingChoices choices, DateOnly today, char look, bool switchable, string action) : IComponent
{
    public const string FormId = "dialog-form";
    private const int Months = 24;

    public FormState State => state;
    public PlannedStart Start => start;

    public void Write(ref Html h)
    {
        h.Use("p/BudgetForm.css");
        if (switchable) new LookSwitch(Looks.PlannedForm, look, "") { FormId = FormId }.Write(ref h);
        new Form(action, Body(), More()) { Id = FormId }.Write(ref h);
    }

    private IComponent Body() => look switch { 'b' => new PlannedFormAmount(this), 'c' => new PlannedFormCards(this), _ => new PlannedFormColumns(this) };

    private static string Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    public FormControl Amount() => new FormControl("amount", "planned.amount", state, ControlKind.Text, 30, start.Amount).Required().Placeholder("budget.amount_example").Amount(MoneyText.Sign(start.Currency));

    public FormControl Name() => new FormControl("name", "planned.name", state, maxLength: PlannedInput.MaxName, start: start.Name).Required().Hints("off").Placeholder("planned.name_example");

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

    public FormSegmented Direction() => new("direction", "planned.direction", state, [new Choice("expense", "planned.goes_out", "arrow-up"), new Choice("income", "planned.comes_in", "arrow-down")], start.Direction);

    public FormSwitch About() => new("about", "planned.about_switch", state, start.About);

    /// <summary>The day, or only the month, with the choice between them.</summary>
    public IComponent Time() => new El(Tag.Div,
        new FormSegmented("when", "planned.when", state, [new Choice("day", "planned.on_day", Ic.Calendar), new Choice("month", "planned.in_month", Ic.Clock)], When),
        new ShownWhen(state, "when", ["day"], Day()), new ShownWhen(state, "when", ["month"], Month())).Class("bf-col");

    private string When => start.Month is not null ? "month" : "day";

    private FoldCard More()
    {
        static bool Hidden(ChoiceName a) => (a.Extra ?? "").EndsWith(":hidden", StringComparison.Ordinal);
        var accounts = new List<Choice> { new("", "contract.no_account") };
        accounts.AddRange(choices.Accounts.Where(a => !Hidden(a) || a.Id == start.AccountId).Select(a => new Choice(a.Id.ToString(), "", Text: a.Name)));
        var byId = choices.Categories.ToDictionary(x => x.Id);
        var categories = new List<Choice> { new("", "contract.no_category") };
        categories.AddRange(choices.Categories.Where(x => !x.Archived || x.Id == start.CategoryId).Select(x => new Choice(x.Id.ToString(), "", Text: (x.ParentId is { } p && byId.TryGetValue(p, out var parent) ? parent.Name + " › " : "") + x.Name)));
        var contracts = new List<Choice> { new("", "planned.no_contract") };
        contracts.AddRange(choices.Contracts.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name)));
        string[] folded = ["accountId", "categoryId", "contractId", "currency", "note"];
        return new FoldCard("form.more", new FormGrid(
            new FormSelect("accountId", "contract.account", state, [.. accounts], start.AccountId?.ToString() ?? "") { Dropdown = true },
            new FormSelect("categoryId", "contract.category", state, [.. categories], start.CategoryId?.ToString() ?? "") { Search = true },
            new FormSelect("contractId", "planned.contract", state, [.. contracts], start.ContractId?.ToString() ?? "") { Dropdown = true },
            new FormControl("currency", "contract.currency", state, maxLength: 3, start: start.Currency).Required().Raw("characters"),
            new FormWide(new FormControl("note", "contract.note", state, ControlKind.Multiline, PlannedInput.MaxNote, start.Note)))) { SubKey = "planned.more_sub", Open = folded.Any(f => state.Error(f) is not null) };
    }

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

    /// <summary>What stands in the fields now, for the same form in another look.</summary>
    public static FormState Typed(FormData f) => FormState.Failed(
        new[] { FormState.FormField, "direction", "name", "amount", "currency", "about", "when", "day", "month", "accountId", "categoryId", "contractId", "note" }.ToDictionary(n => n, n => f.Get(n)), new Dictionary<string, string>(), focus: false);
}

/// <summary>Look A: which way the money goes over the whole width; at the left what it is and how much, at the right when.</summary>
internal sealed class PlannedFormColumns(PlannedForm f) : IComponent
{
    // the conditions are registered as the page is built, before the choice that marks them is written (ShownWhen)
    private readonly IComponent _time = f.Time();

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("bf"u8);
        f.Direction().Write(ref h);
        new El(Tag.Div, new El(Tag.Div, f.Name().Autofocus(), f.Amount(), f.About()).Class("bf-col"), new BudgetGround("planned.when", _time)).Class("bf-cols").Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>Look B: the amount first with its direction beside it, then the name and the time.</summary>
internal sealed class PlannedFormAmount(PlannedForm f) : IComponent
{
    private readonly IComponent _time = f.Time();

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("bf"u8);
        new El(Tag.Div, f.Amount().Autofocus(), f.Direction()).Class("bf-cols").Write(ref h);
        new El(Tag.Div, new El(Tag.Div, f.Name(), f.About()).Class("bf-col"), _time).Class("bf-cols").Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>Look C: three cards side by side, what it is, how much, and when.</summary>
internal sealed class PlannedFormCards(PlannedForm f) : IComponent
{
    private readonly IComponent _time = f.Time();

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("bf"u8);
        h.Open(Tag.Div); h.Class("bf-three"u8);
        new BudgetGround("planned.part.what", f.Name().Autofocus(), f.Direction()).Write(ref h);
        new BudgetGround("planned.amount", f.Amount(), f.About()).Write(ref h);
        new BudgetGround("planned.when", _time).Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}
