using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>A booking by hand, on a manual account of the person's own or on a manual account that was shared with them for change. The day may not be in the future (what is to come is expected by contracts and budgets), and an expense has a minus.</summary>
[Page("/bookings/new", FinanzenHost.Perm.Write)]
public sealed class BookingNewPage(ReadAccounts read, CreateBooking create, TimeProvider time) : Page
{
    private List<(Guid Id, string Name)> _accounts = [];

    private static List<(Guid Id, string Name, string Currency)> Manual(AccountsView v) =>
        [.. v.Accounts.Where(a => a.Source == "manual" && a.IsActive).Select(a => (a.Id, a.Name, a.Currency)), .. v.Shared.Where(a => a.Mode == "editor" && a.Source == "manual" && a.IsActive).Select(a => (a.Id, a.Owner + " · " + a.Name, a.Currency))];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _accounts = [.. Manual(r.Value).Select(a => (a.Id, a.Name))];
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) return PageResult.Fail(r.Error!);
        var account = Guid.TryParse(form.Get("accountId"), out var id) ? Manual(r.Value).FirstOrDefault(a => a.Id == id) : default;
        decimal? amount = ImportNumber.TryParse(form.Get("amount"), ImportNumber.ThreeDigitTail.Grouping);
        DateOnly? day = DateOnly.TryParseExact(form.Get("day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        var made = await c.Run(create, new BookingRequest(account.Id == Guid.Empty ? null : account.Id, day, amount, account.Currency ?? "EUR", form.Get("counterparty"), form.Get("purpose"), form.Get("note")));
        return made.Ok ? PageResult.Redirect("/bookings", "booking.added") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime).ToString("yyyy-MM-dd");
        if (_accounts.Count == 0) { page.Title("booking.new").AddDialog(new DialogCard("booking.new", "/bookings", [new Notice("", new T("booking.no_manual_account"))], [], [new LinkButton("/accounts/new", "accounts.new", ButtonKind.Primary)], 's')); return; }
        var start = _accounts.FirstOrDefault().Id.ToString();
        page.Title("booking.new").AddDialog(new DialogCard("booking.new", "/bookings", [new Form("/bookings/new",
            new FormSelect("accountId", "booking.account", Form, [.. _accounts.Select(a => new Choice(a.Id.ToString(), "", Text: a.Name))], start),
            new FormControl("day", "booking.day", Form, ControlKind.Date, start: today).Required().Range(null, today),
            new FormControl("amount", "booking.amount", Form, ControlKind.Text, 30).Required().Hint("booking.amount_hint").Hints("off", "decimal"),
            new FormControl("counterparty", "booking.counterparty", Form, maxLength: BookingLimits.Counterparty).Hints("off"),
            new FormControl("purpose", "booking.purpose", Form, ControlKind.Multiline, BookingLimits.Purpose),
            new FormControl("note", "booking.note", Form, ControlKind.Multiline, BookingLimits.Note)) { Id = id }], [],
            [new LinkButton("/bookings", "common.cancel", ButtonKind.Quiet), new Button("common.save", ButtonKind.Primary) { FormId = id }]));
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

    public override async ValueTask Load(PageContext c)
    {
        _query = BookingsAddress.Read(c, null);
        var all = await c.Run(choices, new None());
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
        List<IComponent> fields =
        [
            new FormSelect("accountId", "booking.account", Form, [.. accounts], q.AccountId?.ToString() ?? "") { Search = accounts.Count > 10 },
            new FormSelect("direction", "filter.direction", Form, [new Choice("", "filter.any_direction"), new Choice("in", "filter.in"), new Choice("out", "filter.out")], q.Direction ?? ""),
            new FormControl("from", "filter.from", Form, ControlKind.Date, start: q.From?.ToString("yyyy-MM-dd") ?? ""),
            new FormControl("to", "filter.to", Form, ControlKind.Date, start: q.To?.ToString("yyyy-MM-dd") ?? ""),
            new FormSelect("categoryIds", "filter.category", Form, [.. categories], q.CategoryIds is { Length: 1 } one ? one[0].ToString() : "") { Search = true },
            new FormSelect("collectionId", "filter.collection", Form, [.. collections], q.CollectionId?.ToString() ?? "") { Search = collections.Count > 10 },
        ];
        if (_choices.Contracts.Count > 0) fields.Add(new FormSelect("contractId", "filter.contract", Form, [.. contracts], q.ContractId?.ToString() ?? "") { Search = contracts.Count > 10 });
        fields.Add(new FormSwitch("noFuture", "filter.no_future", Form, q.NoFuture, "filter.no_future_hint"));
        fields.Add(new FormSwitch("unconfirmed", "filter.review", Form, q.Unconfirmed, "filter.review_hint"));
        fields.Add(new FormSwitch("transfers", "filter.transfers", Form, q.Transfers));
        // what the form has no field for, and the words searched, stay
        foreach (var (name, value) in BookingsAddress.Pairs(q).Where(p => p.Name is "q" or "merchantId" or "counted" or "uncategorised" or "accountIds" or "notSavings")) fields.Add(new HiddenField(name, value));
        page.Title("filter.title").AddDialog(new DialogCard("filter.title", "/bookings", [new Form("/bookings", [.. fields]) { Id = id, Get = true }],
            [new LinkButton("/bookings", "filter.reset", ButtonKind.Quiet)],
            [new LinkButton("/bookings", "common.cancel", ButtonKind.Quiet), new Button("filter.apply", ButtonKind.Primary) { FormId = id }]));
    }
}

/// <summary>What is done to the chosen rows of Buchungen: the ones that need nothing more are done here; the ones that need a choice lead to a page for it (a category, a collection, a note), and deleting asks first.</summary>
[Page("/bookings/bulk", FinanzenHost.Perm.Write, PostOnly = true)]
public sealed class BookingsBulkPage(BulkBookings bulk) : Page
{
    /// <summary>The chosen rows travel in the address of the page that asks for the rest: a few dozen at most (the page of the list holds sixty).</summary>
    private const int InAddress = 60;
    private List<string> _ids = [];
    private string _back = "/bookings";

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var back = BulkCategoryPage.Back(c.Query("back"));
        var ids = form.GetAll("ids").Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0) return PageResult.Redirect(back, "bulk.none");
        var action = form.Get("do");
        var joined = string.Join(',', ids);
        string To(string page) => $"/bookings/bulk/{page}?ids={Uri.EscapeDataString(joined)}&back={Uri.EscapeDataString(back)}";
        switch (action)
        {
            case "category" or "collection" or "note":
                return ids.Length > InAddress ? PageResult.Redirect(back, "bulk.too_many") : PageResult.Redirect(To(action));
            case "delete":
                _ids = [.. ids.Select(x => x.ToString())];
                _back = back;
                return PageResult.Render();
            default:
            {
                if (action == "delete_now") action = "delete";
                var done = await c.Run(bulk, new BulkChange(ids, action, null, null, null));
                return done.Ok ? PageResult.Redirect(back, "bulk.done") : PageResult.Redirect(back, null);
            }
        }
    }

    public override void Define(PageBody page) =>
        page.Title("bulk.delete_title").AddDialog(new Confirm("bulk.delete_title", "bulk.delete_text", "n", _ids.Count.ToString(CultureInfo.InvariantCulture), "common.delete", "/bookings/bulk?back=" + Uri.EscapeDataString(_back), _back)
        {
            Fields = [("do", "delete_now"), .. _ids.Select(x => ("ids", x))],
        });
}
