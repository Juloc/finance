using System.Globalization;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// A booking by hand: an expense, an income, or a transfer between two accounts of the person's own. It goes on a manual account of theirs or on one shared with them for change. The amount needs no sign, the kind says where it
/// goes. A day ahead is offered as a planned payment.
/// </summary>
[Page("/bookings/new", FinanzenHost.Perm.Write)]
[Budget(Kb = 160)]    // one category picker is about 96 kB (every category with its own keys, base PickList)
public sealed class BookingNewPage(ReadBookingChoices choices, CreateBooking create, CreateTransfer transfer, PlanPayment plan, Finance.Banks.BankPictures pictures, PersonDay days) : Page
{
    private BookingChoices _choices = new([], [], [], []);
    private string? _preset;
    private FormState? _typed;

    private static ChoiceName? Account(BookingChoices v, string id) => Guid.TryParse(id, out var g) ? BookingNewForm.Manual(v).Concat(BookingNewForm.Own(v)).FirstOrDefault(a => a.Id == g) : null;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(choices, new ChoiceQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choices = r.Value;
        _preset = c.Query("account");
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var r = await c.Run(choices, new ChoiceQuery());
        if (!r.Ok) return PageResult.Fail(r.Error!);
        var kind = form.Get("kind");
        var moves = kind == "transfer";
        var currency = Account(r.Value, form.Get(moves ? "fromId" : "accountId"))?.Currency ?? "EUR";
        var amount = FormAmount.Read(form.Get("amount"), currency, out var wrong);
        DateOnly? day = DateOnly.TryParseExact(form.Get("day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        static Guid? Id(string text) => Guid.TryParse(text, out var g) ? g : null;
        if (moves)
        {
            // between two currencies the form asks for both amounts; what stands in the second one counts for nothing else
            var there = Account(r.Value, form.Get("toId"))?.Currency ?? currency;
            var lost = false;
            decimal? arrived = there == currency ? null : FormAmount.Read(form.Get("arrived"), there, out lost);
            var moved = await c.Run(transfer, new TransferRequest(Id(form.Get("fromId")), Id(form.Get("toId")), day, amount, currency, form.Get("purpose"), form.Get("note"), arrived));
            if (!moved.Ok && lost) return PageResult.From(FormAmount.Wrong(moved.Error!, "arrived"));
            return moved.Ok ? PageResult.Redirect("/bookings", "booking.moved", action: new HintAction("/bookings/" + moved.Value.Id.ToString("D"), "planned.show")) : PageResult.From(wrong ? FormAmount.Wrong(moved.Error!, "amount") : moved.Error!);
        }
        // the kind says where the money goes: an expense typed with or without its minus is the same; an income with a minus is a slip
        if (kind == "expense" && amount is { } spent) amount = -Math.Abs(spent);
        else if (kind == "income" && amount < 0) (amount, wrong) = (null, true);
        var account = BookingNewForm.Manual(r.Value).FirstOrDefault(a => a.Id == Id(form.Get("accountId")));
        var category = Id(form.Get("categoryId"));
        // a day that lies ahead is no booking yet: the app offers to keep it as a planned payment, with what was typed (14.13); one too far ahead for a plan is refused at its field as ever
        var now = days.Today;
        if (day > now && day <= now.AddYears(PlanDates.Years))
        {
            _choices = r.Value;
            if (form.Get("do") != "plan")
            {
                _typed = FormState.Failed(BookingNewForm.Fields.ToDictionary(n => n, n => form.Get(n)), new Dictionary<string, string>(), focus: false);
                return PageResult.Render();
            }
            var (who, purpose, note) = (form.Get("counterparty").Trim(), form.Get("purpose").Trim(), form.Get("note").Trim());
            var own = account is not null && r.Value.Accounts.Any(a => a.Id == account.Id);
            var planned = await c.Run(plan, new Finance.Planned.PlannedRequest(amount > 0 ? "income" : "expense", who.Length > 0 ? who : purpose, amount is { } sum ? Math.Abs(sum) : null, currency, Day: day,
                AccountId: own ? account!.Id : null, CategoryId: category, Note: string.Join("\n", new[] { who.Length > 0 ? purpose : "", note }.Where(x => x.Length > 0))));
            if (planned.Ok) return PageResult.Redirect("/bookings", "planned.added", action: new HintAction(PlannedWords.Href(planned.Value), "planned.show"));
            var error = wrong ? FormAmount.Wrong(planned.Error!, "amount") : planned.Error!;
            // the name of a planned payment is the counterparty of this form
            return PageResult.From(error.Fields?.TryGetValue("name", out var code) == true ? error with { Fields = new Dictionary<string, string>(error.Fields) { ["counterparty"] = code } } : error);
        }
        var made = await c.Run(create, new BookingRequest(account?.Id, day, amount, currency, form.Get("counterparty"), form.Get("purpose"), form.Get("note"), category));
        if (made.Ok) return PageResult.Redirect("/bookings", "booking.added", action: new HintAction("/bookings/" + made.Value.Id.ToString("D"), "planned.show"));
        // text that is no number is "not valid" at its field, not "missing"
        return PageResult.From(wrong ? FormAmount.Wrong(made.Error!, "amount") : made.Error!);
    }

    public override void Define(PageBody page)
    {
        var now = days.Today;
        var form = _typed ?? Form;
        var ahead = form.Value("kind") != "transfer" && PlanText.ReadDay(form.Value("day")) > now;
        page.Title("booking.new");
        if (BookingNewForm.Manual(_choices).Count == 0) { page.AddDialog(new DialogCard("booking.new", "/bookings", [new Notice("", new T("booking.no_manual_account"))], [], [new LinkButton("/accounts/new?kind=cash&back=%2Fbookings", "booking.new_purse", ButtonKind.Primary) { IconName = Ic.Plus }], 's')); return; }
        page.AddDialog(new DialogCard("booking.new", "/bookings", [new BookingNewForm(form, _choices, _preset, now, ahead, pictures)], [],
            [new LinkButton("/bookings", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, ahead ? new Button("planned.keep_as", ButtonKind.Primary) { FormId = BookingNewForm.FormId, IconName = Ic.Calendar, Name = "do", Value = "plan" } : new Button("common.save", ButtonKind.Primary) { FormId = BookingNewForm.FormId, IconName = Ic.Check }], 'l'));
    }
}

/// <summary>The fields of a booking by hand: what it is, how much and when, then the ones of the kind that is chosen; purpose and note are folded.</summary>
internal sealed class BookingNewForm : IComponent
{
    public const string FormId = "dialog-form";
    public static readonly string[] Fields = [FormState.FormField, "kind", "amount", "arrived", "counterparty", "day", "accountId", "categoryId", "fromId", "toId", "purpose", "note"];
    private readonly Form _form;

    /// <summary>The accounts a booking by hand can go on: the person's own manual ones that are shown, and the manual ones shared with them for change.</summary>
    public static List<ChoiceName> Manual(BookingChoices v) => [.. v.Accounts.Where(a => a.Extra == "manual"), .. (v.Shared ?? []).Where(a => a.Extra == "editor:manual")];

    /// <summary>The person's own accounts that are shown: a transfer goes between them.</summary>
    public static List<ChoiceName> Own(BookingChoices v) => [.. v.Accounts.Where(a => !(a.Extra ?? "").EndsWith(":hidden", StringComparison.Ordinal))];

    public BookingNewForm(FormState form, BookingChoices choices, string? preset, DateOnly today, bool ahead, Finance.Banks.BankPictures pictures)
    {
        var (manual, own) = (Manual(choices), Own(choices));
        var start = manual.Where(a => a.Id.ToString() == preset).Concat(manual).First().Id;
        // a transfer needs two accounts of one's own, one of them filled by hand
        var moves = own.Count > 1 && own.Any(a => a.Extra == "manual");
        // the account says the currency: the sign at the amount follows the account that is chosen
        var from = own.Any(a => a.Id == start) ? start : own.FirstOrDefault(a => a.Extra == "manual")?.Id ?? start;
        var currencies = manual.Concat(own).DistinctBy(a => a.Id).ToDictionary(a => a.Id.ToString(), a => a.Currency ?? "EUR");
        var starts = new Dictionary<string, string> { ["accountId"] = start.ToString(), ["fromId"] = from.ToString() };
        var several = currencies.Values.Distinct().Count() > 1;
        var kinds = new List<Choice> { new("expense", "booking.kind.expense", Ic.ArrowUp), new("income", "booking.kind.income", Ic.ArrowDown) };
        if (moves) kinds.Add(new("transfer", "booking.kind.transfer", Sym.Arrows));

        var plain = new FormGrid(
            new FormControl("counterparty", "booking.counterparty", form, maxLength: BookingLimits.Counterparty).Hints("off"),
            Picks.Account("accountId", "booking.account", form, manual, start, hintKey: own.Any(a => a.Extra != "manual") ? "booking.account_hint" : null, pictures: pictures),
            new FormWide(Picks.Category("categoryId", "booking.category", form, choices.Categories, null, recent: choices.Recent)));
        IComponent spent = moves ? new ShownWhen(form, "kind", ["expense", "income"], plain) : plain;
        IComponent? moved = !moves ? null : new ShownWhen(form, "kind", ["transfer"], new FormGrid(
            Picks.Account("fromId", "booking.from", form, own, from, pictures: pictures),
            Picks.Account("toId", "booking.to", form, own, null, "tidyup.other_none", pictures: pictures),
            several ? new AmountField("arrived", "booking.arrived", form, "") { Of = ["toId"], Accounts = currencies, Starts = starts, Unlike = "fromId", HintKey = "booking.arrived_hint" } : new Piece((ref Html h) => { }),
            new FormWide(new Muted(new T("booking.transfer_hint")))));

        _form = new Form("/bookings/new", [.. ahead ? new IComponent[] { new Notice("", new T("planned.offer")) } : [],
            new FormGrid(
                new FormWide(new FormSegmented("kind", "booking.kind", form, [.. kinds], "expense")),
                new AmountField("amount", "booking.amount", form, currencies[start.ToString()]) { Of = several ? form.Value("kind") == "transfer" ? ["fromId", "accountId"] : ["accountId", "fromId"] : [], Accounts = currencies, Starts = starts, Required = true, Autofocus = true },
                new FormControl("day", "booking.day", form, ControlKind.Date, start: today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Required().Range(null, today.AddYears(10).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new FormWide(moved is null ? spent : new El(Tag.Div, spent, moved))),
            new FoldCard("form.more", new FormGrid(new FormControl("purpose", "booking.purpose", form, ControlKind.Multiline, BookingLimits.Purpose),
                new FormControl("note", "booking.note", form, ControlKind.Multiline, BookingLimits.Note))) { SubKey = "booking.more_sub", Open = form.Error("purpose") is not null || form.Error("note") is not null }]) { Id = FormId };
    }

    public void Write(ref Html h) => _form.Write(ref h);
}
