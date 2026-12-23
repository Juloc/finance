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
public sealed class BookingNewPage(ReadBookingChoices choices, CreateBooking create, TimeProvider time) : Page
{
    private List<(Guid Id, string Name, string Currency)> _accounts = [];
    private string? _preset;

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
        var made = await c.Run(create, new BookingRequest(account.Id == Guid.Empty ? null : account.Id, day, amount, currency, form.Get("counterparty"), form.Get("purpose"), form.Get("note")));
        if (made.Ok) return PageResult.Redirect("/bookings", "booking.added");
        // text that is no number is "not valid" at its field, not "missing"
        return PageResult.From(wrong ? FormAmount.Wrong(made.Error!, "amount") : made.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime).ToString("yyyy-MM-dd");
        if (_accounts.Count == 0) { page.Title("booking.new").AddDialog(new DialogCard("booking.new", "/bookings", [new Notice("", new T("booking.no_manual_account"))], [], [new LinkButton("/accounts/new", "accounts.new", ButtonKind.Primary)], 's')); return; }
        var start = _accounts.Where(a => a.Id.ToString() == _preset).Concat(_accounts).First().Id.ToString();
        page.Title("booking.new").AddDialog(new DialogCard("booking.new", "/bookings", [new Form("/bookings/new",
            // the few fields a booking needs stand open, the amount first; the rest is folded (and open when one of them was wrong)
            new FormControl("amount", "booking.amount", Form, ControlKind.Text, 30).Required().Autofocus().Hint("booking.amount_hint").Hints("off", "decimal"),
            new FormControl("counterparty", "booking.counterparty", Form, maxLength: BookingLimits.Counterparty).Hints("off"),
            new FieldPair(new FormControl("day", "booking.day", Form, ControlKind.Date, start: today).Required().Range(null, today),
                new FormSelect("accountId", "booking.account", Form, [.. _accounts.Select(a => new Choice(a.Id.ToString(), "", Text: a.Name))], start)),
            new FoldCard("form.more", new FormControl("purpose", "booking.purpose", Form, ControlKind.Multiline, BookingLimits.Purpose),
                new FormControl("note", "booking.note", Form, ControlKind.Multiline, BookingLimits.Note)) { SubKey = "booking.more_sub", Open = Form.Error("purpose") is not null || Form.Error("note") is not null }) { Id = id }], [],
            [new LinkButton("/bookings", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }]));
    }
}
