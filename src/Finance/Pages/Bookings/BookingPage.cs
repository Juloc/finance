using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// One booking as a dialog page (DIALOG-01, <c>/bookings/{id}</c>): what it is (the amount, who, what for, which day, which account), its note and whether it is ignored, and a line for each thing that has a page of its own: the
/// category, the split, the collections, the transfer, the refund; the contract it pays and the budgets it counts toward are facts. A person who has a share of the account sees only what the share allows (the category and the split
/// for a person who may change, the note), never the owner's merchants, collections, contracts or transfers. Deleting asks first.
/// </summary>
// the booking (1 trip), its choices (1) and the budgets it counts toward (2: the budgets, then the rows they count) with the shell
[Page("/bookings/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Calls = 4, Trips = 5)]
public sealed class BookingPage(ReadBooking read, ReadBookingChoices choices, ReadBookingBudgets budgets, UpdateBooking update, SetBookingNote setNote, SetBookingCategory category) : Page
{
    private BookingView _view = null!;
    private BookingChoices _names = new([], [], [], []);
    private IReadOnlyList<Budgets.BudgetHit> _budgets = [];
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(read, new ById(id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var named = await c.Run(choices, new ChoiceQuery(id));
        if (named.Ok) _names = named.Value;
        if (_view.Shared is null && await c.Run(budgets, new ById(id)) is { Ok: true } counted) _budgets = counted.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        switch (form.Get("do"))
        {
            case "confirm":
            {
                // what the app guessed becomes the person's own: the category stays, the source changes
                var current = await c.Run(read, new ById(id));
                if (!current.Ok) return PageResult.Fail(current.Error!);
                var done = await c.Run(category, new CategoryChange(id, current.Value.Booking.CategoryId, false, null));
                return done.Ok ? PageResult.Redirect("/bookings/" + id, "booking.confirmed") : PageResult.Fail(done.Error!);
            }
            default:
            {
                var shared = form.Get("shared") == "1";
                var note = form.Get("note");
                if (shared)
                {
                    var saved = await c.Run(setNote, new NoteChange(id, note, DateTimeOffset.TryParse(form.Get("version"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var v) ? v : null));
                    return saved.Ok ? PageResult.Redirect("/bookings/" + id, "booking.updated") : saved.Error!.Code == "booking.changed" ? PageResult.Redirect("/bookings/" + id, "booking.changed_hint") : PageResult.From(saved.Error!);
                }
                var done = await c.Run(update, new BookingChange(id, note, form.Get("isIgnored") is "on" or "1" or "true"));
                return done.Ok ? PageResult.Redirect("/bookings/" + id, "booking.updated") : PageResult.From(done.Error!);
            }
        }
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var b = _view.Booking;
        var guest = _view.Shared is not null;
        var editor = !guest ? _write : _view.Shared == "editor";
        var cat = _names.Categories.FirstOrDefault(x => x.Id == b.CategoryId)?.Name;
        var amount = b.Value;
        List<IComponent> body =
        [
            new Facts(b, (_names.Accounts.Concat(_names.Shared ?? [])).FirstOrDefault(a => a.Id == b.AccountId)?.Name, amount),
            new Form("/bookings/" + b.Id,
                [new HiddenField("shared", guest ? "1" : "0"), new HiddenField("version", b.UpdatedAt?.ToString("o", CultureInfo.InvariantCulture) ?? ""),
                 new FormControl("note", "booking.note", Form, ControlKind.Multiline, BookingLimits.Note, b.Note).Hints("off"),
                 .. guest ? Array.Empty<IComponent>() : [new FormSwitch("isIgnored", "booking.ignore", Form, b.IsIgnored, "booking.ignore_hint")]]) { Id = id },
            new LinkRow("booking.category", cat, editor ? $"/bookings/{b.Id}/category" : null),
        ];
        if (b.CategorySource is "rule" or "learned" or "catalog" && editor && !guest)
            body.Add(new Form("/bookings/" + b.Id, new HiddenField("do", "confirm"), new Button("booking.confirm_category", ButtonKind.Tonal) { IconName = Ic.Check }) { Layout = "" });
        if (editor) body.Add(new LinkRow("booking.split_label", null, $"/bookings/{b.Id}/split", b.HasLines ? "booking.split" : "booking.split_start"));
        if (!guest)
        {
            var collections = _names.Collections.Where(x => b.CollectionIds.Contains(x.Id)).Select(x => x.Name).ToList();
            body.Add(new LinkRow("booking.collections", string.Join(", ", collections), $"/bookings/{b.Id}/collections"));
            body.Add(new LinkRow("booking.transfer_label", _view.TransferPartner is { } p ? (_names.Accounts.FirstOrDefault(a => a.Id == p.AccountId)?.Name ?? "") : null, $"/bookings/{b.Id}/transfer", b.IsTransfer ? "booking.transfer.elsewhere" : "booking.transfer.none"));
            if (amount > 0 || b.RefundOfId is not null) body.Add(new LinkRow("booking.refund_label", _view.RefundOf is { } r ? r.Counterparty : null, $"/bookings/{b.Id}/refund", "booking.refund_none"));
            if (_view.Refunds.Count > 0) body.Add(new LinkRow("booking.refunded_by", string.Join(", ", _view.Refunds.Select(x => x.Counterparty + " " + x.Amount + " " + MoneyText.Sign(x.Currency))), null));
            if (b.Status != "pending" || _view.Contract is not null || b.ContractSource is not null)
                body.Add(new LinkRow("booking.contract_label", _view.Contract?.Name, _write ? $"/bookings/{b.Id}/contract" : _view.Contract is { } linked ? $"/contracts/{linked.Id}" : null, b.ContractSource == "none" ? "booking.contract_none" : "booking.contract_auto_none"));
            foreach (var hit in _budgets) body.Add(new LinkRow("booking.counts_toward", hit.Name + ", " + PlanText.Period(hit.PeriodStart, hit.PeriodEnd), $"/budgets/{hit.Id}"));
        }
        if (b.Status == "pending" && b.EndedAt is not null) body.Add(new Notice("warn", new T("booking.gone_hint")));
        var remove = !guest && _write && (b.IsManual || (b.Status == "pending" && b.EndedAt is not null));
        page.Title("booking.title").AddDialog(new DialogCard("booking.title", "/bookings", [.. body],
            remove ? [new LinkButton($"/bookings/{b.Id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }] : [],
            [new LinkButton("/bookings", "common.close", ButtonKind.Quiet), .. editor ? [new Button("common.save", ButtonKind.Primary) { FormId = id }] : Array.Empty<IComponent>()], 'l'));
    }

    /// <summary>The facts at the top of the dialog: the amount in large type, who, what for, which day and account.</summary>
    private sealed class Facts(BookingDto b, string? account, decimal amount) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("bk-facts"u8);
            BookingRows.Lead(ref h, b);
            h.Open(Tag.Div); h.Class("bk-facts-text"u8);
            h.Open(Tag.Strong); if (b.Counterparty.Length > 0) h.Text(b.Counterparty); else h.T("booking.no_name"); h.Close(Tag.Strong);
            if (b.Purpose.Length > 0) { h.Open(Tag.Span); h.Class("muted"u8); h.Text(b.Purpose); h.Close(Tag.Span); }
            h.Open(Tag.Span); h.Class("muted"u8);
            if (b.Day is { } day) h.Text(day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)); else h.T("bookings.no_day");
            if (account is not null) { h.Text(" · "); h.Text(account); }
            h.Close(Tag.Span);
            h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("bk-facts-amount"u8); MoneyText.Write(ref h, amount, b.Currency); h.Close(Tag.Div);
            h.Close(Tag.Div);
        }
    }
}

/// <summary>The question before a booking made by hand (or a pending row the bank no longer reports) is deleted.</summary>
[Page("/bookings/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BookingDeletePage(ReadBooking read, DeleteBooking delete) : Page
{
    private BookingDto? _booking;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _booking = r.Value.Booking;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(delete, new ById(id));
        return done.Ok ? PageResult.Redirect("/bookings", "booking.deleted") : done.Error!.Code == "booking.not_manual" ? PageResult.Redirect("/bookings/" + id, "err.booking.not_manual") : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("booking.delete_title").AddDialog(new Confirm("booking.delete_title", _booking!.Status == "pending" && _booking.EndedAt is not null ? "booking.delete_gone_text" : "booking.delete_text", null, null, "common.delete", $"/bookings/{_booking.Id}/delete", $"/bookings/{_booking.Id}"));
}
