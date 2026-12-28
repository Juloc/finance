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
/// The form of a planned payment (PAGES.md), in one of two versions: <see cref="PlannedFormOne"/> has the main fields at once in groups, <see cref="PlannedFormTwo"/> is a sentence with the fields in it. Both send the same
/// names, so <see cref="Read"/> knows no version. The switch between them is for an administrator only. To give up a version, delete its class and take the other one in <see cref="Body"/>.
/// </summary>
internal sealed class PlannedForm(FormState state, PlannedStart start, BookingChoices choices, DateOnly today, int version, bool switchable, string action) : IComponent
{
    public const string FormId = "dialog-form", Version = "version", Css = "p/PlannedForm.css";
    private const int Months = 24;

    public FormState State => state;
    public PlannedStart Start => start;

    public void Write(ref Html h)
    {
        h.Use(Css);
        if (switchable)
        {
            h.Open(Tag.Div); h.Class("pz-switch"u8);
            // keys and not the base's SegmentPost: that one asks for the required fields before it changes the version
            foreach (var n in new[] { 1, 2 })
                new Button("planned.version", version == n ? ButtonKind.Tonal : ButtonKind.Quiet) { Words = [("n", n.ToString(CultureInfo.InvariantCulture))], Name = Version, Value = n.ToString(CultureInfo.InvariantCulture), FormId = FormId, NoValidate = true, Size = ButtonSize.Small, IconName = version == n ? Ic.Check : null }.Write(ref h);
            h.Close(Tag.Div);
        }
        new Form(action, Body(), More()) { Id = FormId }.Write(ref h);
    }

    private IComponent Body() => version == 2 ? new PlannedFormTwo(this) : new PlannedFormOne(this);

    private static string Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    public FormControl Amount() => new FormControl("amount", "planned.amount", state, ControlKind.Text, 30, start.Amount).Required().Hints("off", "decimal");

    public FormControl Name() => new FormControl("name", "planned.name", state, maxLength: PlannedInput.MaxName, start: start.Name).Required().Hints("off");

    public FormControl Day() => new FormControl("day", "planned.day", state, ControlKind.Date, start: Iso(start.Day ?? today.AddMonths(1))).Range(Iso(start.Day is { } d && d < today ? d : today), Iso(today.AddYears(10)));

    /// <summary>The month as a choice: this one and the next two years, and the payment's own when it lies outside of them.</summary>
    public IComponent Month(bool bare = false) => new Piece((ref Html h) =>
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        var months = Enumerable.Range(0, Months + 1).Select(first.AddMonths).ToList();
        if (start.Month is { } own && !months.Contains(own)) { months.Add(own); months.Sort(); }
        var list = new List<Choice>(months.Count);
        foreach (var m in months) list.Add(new Choice(Iso(m), "", Text: BudgetPieces.Month(h, m) + " " + m.Year.ToString(CultureInfo.InvariantCulture)));
        new FormSelect("month", "planned.month", state, [.. list], Iso(start.Month ?? first.AddMonths(1))) { Dropdown = true, HideLabel = bare }.Write(ref h);
    });

    public string When => start.Month is not null ? "month" : "day";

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
        return new FoldCard("form.more", new PlannedGrid(
            new FormSelect("accountId", "contract.account", state, [.. accounts], start.AccountId?.ToString() ?? "") { Dropdown = true },
            new FormSelect("categoryId", "contract.category", state, [.. categories], start.CategoryId?.ToString() ?? "") { Search = true },
            new FormSelect("contractId", "planned.contract", state, [.. contracts], start.ContractId?.ToString() ?? "") { Dropdown = true },
            new FormControl("currency", "contract.currency", state, maxLength: 3, start: start.Currency).Required().Raw("characters"),
            new PlannedWide(new FormControl("note", "contract.note", state, ControlKind.Multiline, PlannedInput.MaxNote, start.Note)))) { SubKey = "planned.more_sub", Open = folded.Any(f => state.Error(f) is not null) };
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

    /// <summary>What stands in the fields now, for the same form in the other version.</summary>
    public static FormState Typed(FormData f) => FormState.Failed(
        new[] { FormState.FormField, "direction", "name", "amount", "currency", "about", "when", "day", "month", "accountId", "categoryId", "contractId", "note" }.ToDictionary(n => n, n => f.Get(n)), new Dictionary<string, string>(), focus: false);
}

/// <summary>Fields in two columns on a computer, one below the other on a phone.</summary>
internal sealed class PlannedGrid(params IComponent[] fields) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("pz-grid"u8);
        foreach (var f in fields) f.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>A field over both columns of <see cref="PlannedGrid"/>.</summary>
internal sealed class PlannedWide(IComponent field) : IComponent
{
    public void Write(ref Html h) { h.Open(Tag.Div); h.Class("pz-wide"u8); field.Write(ref h); h.Close(Tag.Div); }
}

/// <summary>Version 1: all main fields at once. At the left what it is and how much, at the right when.</summary>
internal sealed class PlannedFormOne(PlannedForm f) : IComponent
{
    // the conditions are registered as the page is built, before the choice that marks them is written (ShownWhen)
    private readonly IComponent _when = new El(Tag.Div,
        new FormSegmented("when", "planned.when", f.State, [new Choice("day", "planned.on_day"), new Choice("month", "planned.in_month")], f.When),
        new ShownWhen(f.State, "when", ["day"], f.Day()), new ShownWhen(f.State, "when", ["month"], f.Month())).Class("stack");

    public void Write(ref Html h) => new PlannedGrid(
        new PlannedWide(new FormSegmented("direction", "planned.direction", f.State, [new Choice("expense", "planned.goes_out", "arrow-up"), new Choice("income", "planned.comes_in", "arrow-down")], f.Start.Direction)),
        new El(Tag.Div, f.Name().Placeholder("planned.name_example").Autofocus(), f.Amount().Placeholder("contract.amount_example", ("sign", MoneyText.Sign(f.Start.Currency))), new FormSwitch("about", "planned.about_switch", f.State, f.Start.About)).Class("stack"),
        _when).Write(ref h);
}

/// <summary>Version 2: a sentence with the fields in it, "Im Monat [März 2027] [kommen] [ungefähr] [300,00] € von [Name]".</summary>
internal sealed class PlannedFormTwo(PlannedForm f) : IComponent
{
    private readonly IComponent _day = new ShownWhen(f.State, "when", ["day"], f.Day().LabelHidden()), _month = new ShownWhen(f.State, "when", ["month"], f.Month(bare: true)),
        _to = new ShownWhen(f.State, "direction", ["expense"], new T("planned.say.to")), _from = new ShownWhen(f.State, "direction", ["income"], new T("planned.say.from"));

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("pz-say"u8);
        new FormSelect("when", "planned.when", f.State, [new Choice("day", "planned.say.on_day"), new Choice("month", "planned.say.in_month")], f.When) { Dropdown = true, HideLabel = true }.Write(ref h);
        h.Open(Tag.Div); h.Class("pz-when"u8); _day.Write(ref h); _month.Write(ref h); h.Close(Tag.Div);
        new FormSelect("direction", "planned.direction", f.State, [new Choice("expense", "planned.say.goes"), new Choice("income", "planned.say.comes")], f.Start.Direction) { Dropdown = true, HideLabel = true }.Write(ref h);
        new FormSelect("about", "planned.about", f.State, [new Choice("", "planned.say.exact"), new Choice("1", "planned.say.about")], f.Start.About ? "1" : "") { Dropdown = true, HideLabel = true }.Write(ref h);
        h.Open(Tag.Div); h.Class("pz-amount"u8); f.Amount().LabelHidden().Write(ref h); h.Close(Tag.Div);
        h.Open(Tag.Span); h.Text(MoneyText.Sign(f.Start.Currency)); h.Close(Tag.Span);
        _to.Write(ref h); _from.Write(ref h);
        h.Open(Tag.Div); h.Class("pz-name"u8); f.Name().LabelHidden("planned.name_example").Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}
