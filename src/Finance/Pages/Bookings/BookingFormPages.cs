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

/// <summary>
/// The filter of Buchungen as a dialog page: a form that only asks (GET), so what is chosen lands in the address of the list and a reload shows the same list. The filters this form has no field for (a merchant, "like in the analysis",
/// several accounts) travel as hidden fields, so opening the filter never loses them.
/// </summary>
[Page("/bookings/filter", FinanzenHost.Perm.Read)]
public sealed class BookingsFilterDialog(ReadBookingChoices choices) : Page
{
    private BookingChoices _choices = new([], [], [], []);
    private BookingsQuery _query = new();
    private string _at = "/bookings";

    /// <summary>The list the filter was opened from and returns to: Buchungen, or the list of one account (the address of an account's list stays an account's).</summary>
    private static string At(string? at) => at is not null && Regex.IsMatch(at, @"^/(bookings|accounts/[0-9a-fA-F-]{36})$") ? at : "/bookings";

    public override async ValueTask Load(PageContext c)
    {
        _query = BookingsAddress.Read(c, null);
        _at = At(c.Query("at"));
        var all = await c.Run(choices, new ChoiceQuery());
        if (!all.Ok) { c.Fail(all.Error!); return; }
        _choices = all.Value;
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var q = _query;
        var accounts = new List<Choice> { new("", "filter.all_accounts") };
        accounts.AddRange(_choices.Accounts.Select(a => new Choice(a.Id.ToString(), "", Text: a.Name)));
        var categories = new List<Choice> { new("", "filter.any_category") };
        var byId = _choices.Categories.ToDictionary(x => x.Id);
        categories.AddRange(_choices.Categories.Where(x => !x.Archived).Select(x => new Choice(x.Id.ToString(), "", Text: (x.ParentId is { } p && byId.TryGetValue(p, out var parent) ? parent.Name + " › " : "") + x.Name)));
        var collections = new List<Choice> { new("", "filter.any_collection") };
        collections.AddRange(_choices.Collections.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name)));
        var contracts = new List<Choice> { new("", "filter.any_contract") };
        contracts.AddRange(_choices.Contracts.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name)));
        // on the list of an account the account is not asked (the address says it); the categories more than one stay as they are, and each is taken out with its chip
        var onAccount = _at != "/bookings";
        var manyCategories = q.CategoryIds is { Length: > 1 };
        List<IComponent> fields = [];
        if (!onAccount) fields.Add(new FormSelect("accountId", "booking.account", Form, [.. accounts], q.AccountId?.ToString() ?? "") { Search = accounts.Count > 10 });
        fields.AddRange(
        [
            new FormSelect("direction", "filter.direction", Form, [new Choice("", "filter.any_direction"), new Choice("in", "filter.in"), new Choice("out", "filter.out")], q.Direction ?? ""),
            new FormControl("from", "filter.from", Form, ControlKind.Date, start: q.From?.ToString("yyyy-MM-dd") ?? ""),
            new FormControl("to", "filter.to", Form, ControlKind.Date, start: q.To?.ToString("yyyy-MM-dd") ?? ""),
        ]);
        if (manyCategories) fields.Add(new Notice("", new Say("filter.categories_many", ("n", q.CategoryIds!.Length.ToString(CultureInfo.InvariantCulture)))));
        else fields.Add(new FormSelect("categoryIds", "filter.category", Form, [.. categories], q.CategoryIds is { Length: 1 } one ? one[0].ToString() : "") { Search = true });
        fields.Add(new FormSelect("collectionId", "filter.collection", Form, [.. collections], q.CollectionId?.ToString() ?? "") { Search = collections.Count > 10 });
        if (_choices.Contracts.Count > 0) fields.Add(new FormSelect("contractId", "filter.contract", Form, [.. contracts], q.ContractId?.ToString() ?? "") { Search = contracts.Count > 10 });
        fields.Add(new FormSwitch("noFuture", "filter.no_future", Form, q.NoFuture, "filter.no_future_hint"));
        fields.Add(new FormSwitch("unconfirmed", "filter.review", Form, q.Unconfirmed, "filter.review_hint"));
        fields.Add(new FormSwitch("transfers", "filter.transfers", Form, q.Transfers));
        // what the form has no field for, and the words searched, stay
        foreach (var (name, value) in BookingsAddress.Pairs(q).Where(p => p.Name is "q" or "merchantId" or "counted" or "uncategorised" or "accountIds" or "notSavings" || (manyCategories && p.Name == "categoryIds"))) fields.Add(new HiddenField(name, value));
        var back = BookingsAddress.Href(_at, q, account: !onAccount);
        page.Title("filter.title").AddDialog(new DialogCard("filter.title", back, [new Form(_at, [.. fields]) { Id = id, Get = true }],
            [new LinkButton(BookingsAddress.Href(_at, new BookingsQuery { Q = q.Q }), "filter.reset", ButtonKind.Quiet) { IconName = Ic.Refresh }],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("filter.apply", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }]));
    }
}
