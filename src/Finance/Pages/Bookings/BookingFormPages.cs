using System.Globalization;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>A booking by hand, on a manual account of the person's own or on a manual account that was shared with them for change. The day may not be in the future (what is to come is expected by contracts and budgets), and an expense has a minus.</summary>
[Page("/bookings/new", FinanzenHost.Perm.Write)]
public sealed class BookingNewPage(ReadBookingChoices choices, CreateBooking create, PlanPayment plan, TimeProvider time) : Page
{
    private List<(Guid Id, string Name, string Currency)> _accounts = [];
    private string? _preset;
    private FormState? _typed;

    /// <summary>The accounts a booking by hand can go on: the person's own manual ones that are shown, and the manual ones shared with them for change.</summary>
    private static List<(Guid Id, string Name, string Currency)> Manual(BookingChoices v) =>
        [.. v.Accounts.Where(a => a.Extra == "manual").Select(a => (a.Id, a.Name, a.Currency ?? "EUR")),
            .. (v.Shared ?? []).Where(a => a.Extra == "editor:manual").Select(a => (a.Id, a.Name, a.Currency ?? "EUR"))];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(choices, new ChoiceQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _accounts = Manual(r.Value);
        _preset = c.Query("account");
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var r = await c.Run(choices, new ChoiceQuery());
        if (!r.Ok) return PageResult.Fail(r.Error!);
        var account = Guid.TryParse(form.Get("accountId"), out var id) ? Manual(r.Value).FirstOrDefault(a => a.Id == id) : default;
        var currency = account.Currency ?? "EUR";
        var amount = FormAmount.Read(form.Get("amount"), currency, out var wrong);
        DateOnly? day = DateOnly.TryParseExact(form.Get("day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        // a day that lies ahead is no booking yet: the app offers to keep it as a planned payment, with what was typed (14.13); one too far ahead for a plan is refused at its field as ever
        var now = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        if (day > now && day <= now.AddYears(PlanDates.Years))
        {
            _accounts = Manual(r.Value);
            if (form.Get("do") != "plan")
            {
                _typed = FormState.Failed(Fields.ToDictionary(n => n, n => form.Get(n)), new Dictionary<string, string>(), focus: false);
                return PageResult.Render();
            }
            var (who, purpose, note) = (form.Get("counterparty").Trim(), form.Get("purpose").Trim(), form.Get("note").Trim());
            var own = r.Value.Accounts.Any(a => a.Id == account.Id);
            var planned = await c.Run(plan, new Finance.Planned.PlannedRequest(amount > 0 ? "income" : "expense", who.Length > 0 ? who : purpose, amount is { } sum ? Math.Abs(sum) : null, currency, Day: day,
                AccountId: own ? account.Id : null, Note: string.Join("\n", new[] { who.Length > 0 ? purpose : "", note }.Where(x => x.Length > 0))));
            if (planned.Ok) return PageResult.Redirect("/bookings", "planned.added", action: new HintAction(PlannedWords.Href(planned.Value), "planned.show"));
            var error = wrong ? FormAmount.Wrong(planned.Error!, "amount") : planned.Error!;
            // the name of a planned payment is the counterparty of this form
            return PageResult.From(error.Fields?.TryGetValue("name", out var code) == true ? error with { Fields = new Dictionary<string, string>(error.Fields) { ["counterparty"] = code } } : error);
        }
        var made = await c.Run(create, new BookingRequest(account.Id == Guid.Empty ? null : account.Id, day, amount, currency, form.Get("counterparty"), form.Get("purpose"), form.Get("note")));
        if (made.Ok) return PageResult.Redirect("/bookings", "booking.added");
        // text that is no number is "not valid" at its field, not "missing"
        return PageResult.From(wrong ? FormAmount.Wrong(made.Error!, "amount") : made.Error!);
    }

    private static readonly string[] Fields = [FormState.FormField, "amount", "counterparty", "day", "accountId", "purpose", "note"];

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var now = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var today = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var form = _typed ?? Form;
        var ahead = PlanText.ReadDay(form.Value("day")) > now;
        if (_accounts.Count == 0) { page.Title("booking.new").AddDialog(new DialogCard("booking.new", "/bookings", [new Notice("", new T("booking.no_manual_account"))], [], [new LinkButton("/accounts/new", "accounts.new", ButtonKind.Primary)], 's')); return; }
        var start = _accounts.Where(a => a.Id.ToString() == _preset).Concat(_accounts).First().Id.ToString();
        page.Title("booking.new").AddDialog(new DialogCard("booking.new", "/bookings", [new Form("/bookings/new", [.. ahead ? new IComponent[] { new Notice("", new T("planned.offer")) } : [],
            // the few fields a booking needs stand open, the amount first; the rest is folded (and open when one of them was wrong)
            new FormControl("amount", "booking.amount", form, ControlKind.Text, 30).Required().Autofocus().Hint("booking.amount_hint").Hints("off", "decimal"),
            new FormControl("counterparty", "booking.counterparty", form, maxLength: BookingLimits.Counterparty).Hints("off"),
            new FieldPair(new FormControl("day", "booking.day", form, ControlKind.Date, start: today).Required().Range(null, now.AddYears(10).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new FormSelect("accountId", "booking.account", form, [.. _accounts.Select(a => new Choice(a.Id.ToString(), "", Text: a.Name))], start)),
            new FoldCard("form.more", new FormControl("purpose", "booking.purpose", form, ControlKind.Multiline, BookingLimits.Purpose),
                new FormControl("note", "booking.note", form, ControlKind.Multiline, BookingLimits.Note)) { SubKey = "booking.more_sub", Open = form.Error("purpose") is not null || form.Error("note") is not null }]) { Id = id }], [],
            [new LinkButton("/bookings", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, ahead ? new Button("planned.keep_as", ButtonKind.Primary) { FormId = id, IconName = Ic.Calendar, Name = "do", Value = "plan" } : new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }]));
    }
}
