using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Overview;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// One booking (<c>/bookings/{id}</c>, a tap on an amount shows, it does not edit), as the accepted draft has it: a large head with the facts and the note (written on the page and saved), what the person spends with the same
/// provider or contract (figures and the months), and beside it the budget it counts toward, the latest bookings there and where the row came from. The whole overview of those bookings is a page of its own
/// (<see cref="BookingOverviewPage"/>). Editing and the rest are keys of the bar and of its "⋮". A person who has a share of the account sees the facts the share allows and nothing that reads the owner's other rows.
/// </summary>
// the booking (1 trip), its choices (1), the overview (2: who is "the same", then the rows and sums) and what stands around it (the names 1, the account and the balance 1, the budget 4) with the shell
[Page("/bookings/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Calls = 4, Trips = 10)]
public sealed class BookingPage(ReadBooking read, ReadBookingChoices choices, ReadOverview overview, ReadBookingAround around, SetBookingNote setNote, RateBooking rate, Finance.Banks.BankPictures pictures, PersonDay days) : Page
{
    private BookingView _view = null!;
    private BookingChoices _names = new([], [], [], []);
    private OverviewView? _overview;
    private BookingAround? _around;
    private bool _write;
    private DateOnly _today;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _today = days.Today;
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(read, new ById(id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var named = await c.Run(choices, new ChoiceQuery(id));
        if (named.Ok) _names = named.Value;
        if (_view.Shared is not null) return;
        var b = _view.Booking;
        if (await c.Run(overview, new OverviewQuery(new BookingsQuery(), id)) is { Ok: true } seen) _overview = seen.Value;
        if (await c.Run(around, new BookingAroundQuery(id, b.AccountId, b.Day, b.Currency, b.Status == "booked")) is { Ok: true } near) _around = near.Value;
    }

    /// <summary>The note written on the page, and the answer to "Hat es sich gelohnt?": a press on the chosen one takes it away.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var here = "/bookings/" + id;
        if (WorthWords.Was(c.Query("was")) is { Said: true } was)
        {
            var back = await c.Run(rate, new WorthAnswer(id, was.Rating));
            return back.Ok ? PageResult.Redirect(here, "worth.undone") : PageResult.Fail(back.Error!);
        }
        if (form.Get("rating") is { Length: > 0 } pressed)
        {
            var given = new WorthAnswer(id, pressed == form.Get("chosen") ? null : pressed);
            var done = await c.Run(rate, given);
            return done.Ok ? WorthWords.Saved(here, here + "?undo=1", given, done.Value.Before) : PageResult.Fail(done.Error!);
        }
        var version = DateTimeOffset.TryParse(form.Get("version"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var v) ? v : (DateTimeOffset?)null;
        var saved = await c.Run(setNote, new NoteChange(id, form.Get("note"), version));
        return saved.Ok ? PageResult.Redirect("/bookings/" + id, "booking.updated") : saved.Error!.Code == "booking.changed" ? PageResult.Redirect("/bookings/" + id, "booking.changed_hint") : PageResult.From(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        var item = _view;
        var b = item.Booking;
        var guest = item.Shared is not null;
        var editor = !guest ? _write : item.Shared == "editor";
        var here = "/bookings/" + b.Id;

        // the bar of a phone and the tab say who it was, as the draft has it
        if (b.Counterparty.Length > 0) page.TitleOf(BookingRows.Name(b)); else page.Title("booking.title");
        page.Back("/bookings").HeadUnseen();
        page.Add(new BookingScreen(item, _names, _overview, _around, _today, editor) { Pictures = pictures });
        if (!editor) return;
        List<IComponent> actions = [new LinkButton(here + "/edit", "booking.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true },
            new LinkButton(here + "/split", "booking.split_label", ButtonKind.Quiet) { IconName = Ic.Scissors, Dialog = true }];
        if (!guest)
        {
            actions.Add(new LinkButton(here + "/transfer", "booking.link", ButtonKind.Quiet) { IconName = Ic.Link, Dialog = true });
            actions.Add(new LinkButton(here + "/category", "booking.category", ButtonKind.Quiet) { IconName = Ic.Bookmark, Dialog = true, InMenu = true });
            actions.Add(new LinkButton(here + "/collections", "booking.collections", ButtonKind.Quiet) { IconName = Ic.Folder, Dialog = true, InMenu = true });
            if (b.Status != "pending" || item.Contract is not null || b.ContractSource is not null)
                actions.Add(new LinkButton(here + "/contract", "booking.contract_label", ButtonKind.Quiet) { IconName = Ic.Calendar, Dialog = true, InMenu = true });
            if (b.Value > 0 || b.RefundOfId is not null) actions.Add(new LinkButton(here + "/refund", "booking.refund_label", ButtonKind.Quiet) { IconName = Ic.Refresh, Dialog = true, InMenu = true });
            if (_overview is not null) actions.Add(new LinkButton(here + "/overview", "overview.title", ButtonKind.Quiet) { IconName = Ic.List, InMenu = true });
            if (b.IsManual || (b.Status == "pending" && b.EndedAt is not null)) actions.Add(new LinkButton(here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true });
        }
        else actions.Add(new LinkButton(here + "/category", "booking.category", ButtonKind.Quiet) { IconName = Ic.Bookmark, Dialog = true });
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }
}

/// <summary>Every booking of the provider or contract of one booking with its figures, chart, comparison and shares (<see cref="AmountOverview"/>).</summary>
// the booking (1 trip) and the overview (2) with the shell
[Page("/bookings/{id:guid}/overview", FinanzenHost.Perm.Read)]
[Budget(Calls = 2, Trips = 3)]
public sealed class BookingOverviewPage(ReadBooking read, ReadOverview overview, Finance.Banks.BankPictures pictures, PersonDay days) : Page
{
    private BookingDto _booking = null!;
    private OverviewView? _overview;
    private bool _all;
    private DateOnly _today;

    public override async ValueTask Load(PageContext c)
    {
        _today = days.Today;
        _all = c.QueryFlag("all") == true;
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(read, new ById(id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _booking = result.Value.Booking;
        // the set is read from the person's own rows: a booking of a shared account has no overview
        if (result.Value.Shared is not null) { c.Redirect("/bookings/" + id); return; }
        var seen = await c.Run(overview, new OverviewQuery(new BookingsQuery(), id, c.Query("after"), _all));
        if (!seen.Ok) { c.Fail(seen.Error!); return; }
        _overview = seen.Value;
    }

    public override void Define(PageBody page)
    {
        var b = _booking;
        var seen = _overview!;
        IComponent title = seen.ByContract ? new Say("overview.of_contract", ("name", seen.ContractName ?? "")) : new Say("overview.of_provider", ("name", b.Counterparty.Length > 0 ? BookingRows.Name(b) : b.Purpose));
        page.Title("overview.title").Back("/bookings/" + b.Id);
        page.Add(new El(Tag.H2, title).Class("ct"));
        page.Add(new AmountOverview(seen, "/bookings/" + b.Id + "/overview", [], _all, _today, true) { Pictures = pictures });
    }
}

/// <summary>
/// The form of one booking as a dialog page (DIALOG-01, <c>/bookings/{id}/edit</c>; <c>/bookings/{id}</c> is its overview and "Bearbeiten" leads here): what it is (the amount, who, what for, which day, which account), its note and whether it is ignored, and a line for each thing that has a page of its own: the
/// category, the split, the collections, the transfer, the refund; the contract it pays and the budgets it counts toward are facts. A person who has a share of the account sees only what the share allows (the category and the split
/// for a person who may change, the note), never the owner's merchants, collections, contracts or transfers. Deleting asks first.
/// </summary>
// the booking (1 trip), its choices (1) and the budgets it counts toward (2: the budgets, then the rows they count) with the shell
[Page("/bookings/{id:guid}/edit", FinanzenHost.Perm.Read)]
[Budget(Calls = 4, Trips = 5)]
public sealed class BookingEditPage(ReadBooking read, ReadBookingChoices choices, ReadBookingBudgets budgets, UpdateBooking update, SetBookingNote setNote, SetBookingCategory category, Finance.Banks.BankPictures pictures) : Page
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
                return done.Ok ? PageResult.Redirect("/bookings/" + id + "/edit", "booking.confirmed") : PageResult.Fail(done.Error!);
            }
            default:
            {
                var shared = form.Get("shared") == "1";
                var note = form.Get("note");
                if (shared)
                {
                    var saved = await c.Run(setNote, new NoteChange(id, note, DateTimeOffset.TryParse(form.Get("version"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var v) ? v : null));
                    return saved.Ok ? PageResult.Redirect("/bookings/" + id, "booking.updated") : saved.Error!.Code == "booking.changed" ? PageResult.Redirect("/bookings/" + id + "/edit", "booking.changed_hint") : PageResult.From(saved.Error!);
                }
                // the amount only when the field was posted (a booking by hand of the person's own); the server refuses one for a booking of the bank
                decimal? amount = null;
                if (form.GetAll("amount").Count > 0)
                {
                    var current = await c.Run(read, new ById(id));
                    if (!current.Ok) return PageResult.Fail(current.Error!);
                    amount = FormAmount.Read(form.Get("amount"), current.Value.Booking.Currency, out var wrong);
                    if (wrong || amount is null) return PageResult.From(FormAmount.Refused("amount"));
                }
                var done = await c.Run(update, new BookingChange(id, note, form.Get("isIgnored") is "on" or "1" or "true", amount));
                if (done.Ok) return PageResult.Redirect("/bookings/" + id, "booking.updated");
                // what keeps the amount of a booking by hand (its split, a refund's sign) is said at the field, in the dialog the person sees again
                if (done.Error!.Code is "booking.amount_split" or "booking.amount_refund")
                    return PageResult.From(done.Error with { Fields = new Dictionary<string, string> { ["amount"] = done.Error.Code } });
                return PageResult.From(done.Error);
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
        // a booking by hand of the person's own: the amount in the head is itself the field (base HeadField), its hint and error stand under the head; a bank's amount stays read-only
        var field = !guest && _write && b.IsManual
            ? new HeadField("amount", "booking.amount", Form, FormAmount.Show(b.Value, b.Currency)) { FormId = id, HintKey = "booking.amount_hint", Suffix = MoneyText.Sign(b.Currency), Inputmode = "decimal", Autocomplete = "off", Required = true, MaxLength = 30 }
            : null;
        // a line for each thing that has a page of its own, below the fields
        List<IComponent> after = [new LinkRow("booking.category", cat, editor ? $"/bookings/{b.Id}/category" : null)];
        if (editor && !guest && b.CategoryId is not null && Finance.Categories.Categorizer.IsAutomatic(b.CategorySource) && cat is not null)
            after.Add(new Notice("", CategoryWhy.Say(b.CategorySource!, cat, b.CategoryDecidedOn)));
        if (editor && !guest && Finance.Categories.Categorizer.IsAutomatic(b.CategorySource))
            after.Add(new Button("booking.confirm_category", ButtonKind.Tonal) { IconName = Ic.Check, Name = "do", Value = "confirm", NoValidate = true });
        if (editor) after.Add(new LinkRow("booking.split_label", null, $"/bookings/{b.Id}/split", b.HasLines ? "booking.split" : "booking.split_start"));
        if (!guest)
        {
            var collections = _names.Collections.Where(x => b.CollectionIds.Contains(x.Id)).Select(x => x.Name).ToList();
            after.Add(new LinkRow("booking.collections", string.Join(", ", collections), $"/bookings/{b.Id}/collections"));
            var partner = _view.TransferPartner is { } p ? _names.Accounts.FirstOrDefault(a => a.Id == p.AccountId) : null;
            after.Add(new LinkRow("booking.transfer_label", null, $"/bookings/{b.Id}/transfer", b.IsTransfer ? "booking.transfer.elsewhere" : "booking.transfer.none")
            { Value = partner is null ? null : AccountMark.Of(partner, pictures) });
            if (amount > 0 || b.RefundOfId is not null) after.Add(new LinkRow("booking.refund_label", _view.RefundOf is { } r ? r.Counterparty : null, $"/bookings/{b.Id}/refund", "booking.refund_none"));
            if (_view.Refunds.Count > 0) after.Add(new Piece((ref Html h) =>
            {
                var words = new List<string>();
                foreach (var x in _view.Refunds) words.Add(x.Counterparty + " " + PlanText.Money(h, PlanText.Num(x.Amount), x.Currency));
                new LinkRow("booking.refunded_by", string.Join(", ", words), null).Write(ref h);
            }));
            if (b.Status != "pending" || _view.Contract is not null || b.ContractSource is not null)
                after.Add(new LinkRow("booking.contract_label", _view.Contract?.Name, _write ? $"/bookings/{b.Id}/contract" : _view.Contract is { } linked ? $"/contracts/{linked.Id}" : null, b.ContractSource == "none" ? "booking.contract_none" : "booking.contract_auto_none"));
            if (_view.Planned is { } planned) after.Add(new LinkRow("planned.title", planned.Name, PlannedWords.Href(planned.Id)));
            foreach (var hit in _budgets) after.Add(new LinkRow("booking.counts_toward", hit.Name + ", " + PlanText.Period(hit.PeriodStart, hit.PeriodEnd), $"/budgets/{hit.Id}"));
        }
        if (b.Status == "pending" && b.EndedAt is not null) after.Add(new Notice("warn", new T("booking.gone_hint")));
        IEnumerable<IComponent> Fields(BookingView _)
        {
            yield return new Facts(b, (_names.Accounts.Concat(_names.Shared ?? [])).FirstOrDefault(a => a.Id == b.AccountId) is { } own ? AccountMark.Of(own, pictures) : null, amount, _view.Split, field?.Input);
            if (field is not null) yield return field.Note;
            yield return new FormControl("note", "booking.note", Form, ControlKind.Multiline, BookingLimits.Note, b.Note).Hints("off");
            if (!guest) yield return new FormSwitch("isIgnored", "booking.ignore", Form, b.IsIgnored, "booking.ignore_hint");
            foreach (var row in after) yield return row;
        }
        var remove = !guest && _write && (b.IsManual || (b.Status == "pending" && b.EndedAt is not null));
        // somebody who may only read has no save: the same fields, the way back alone
        if (!editor)
        {
            page.Title("booking.title").AddDialog(new DialogCard("booking.title", "/bookings/" + b.Id,
                [new Form("/bookings/" + b.Id + "/edit", [.. Fields(_view), new HiddenField("shared", guest ? "1" : "0"), new HiddenField("version", b.UpdatedAt?.ToString("o", CultureInfo.InvariantCulture) ?? "")]) { Id = id, Layout = "stack" }],
                [], [new LinkButton("/bookings/" + b.Id, "common.close", ButtonKind.Quiet) { IconName = Ic.X }], 'l'));
            return;
        }
        page.Title("booking.title").AddDialog(new FormDialog<BookingView>("booking.title", "/bookings/" + b.Id + "/edit", "/bookings/" + b.Id, _view, Fields)
        {
            Size = FormSize.Large, FormId = id,
            Hidden = [("shared", guest ? "1" : "0"), ("version", b.UpdatedAt?.ToString("o", CultureInfo.InvariantCulture) ?? "")],
            Start = remove ? [new LinkButton($"/bookings/{b.Id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }] : [],
        });
    }

    /// <summary>The facts at the top of the dialog: the amount in large type, who, what for, which day and account.</summary>
    internal sealed class Facts(BookingDto b, IComponent? account, decimal amount, Finance.Loans.PaymentSplit? split = null, IComponent? amountField = null) : IComponent
    {
        public void Write(ref Html h) => new RowList(new ListRow(
            new Piece((ref Html w) => BookingRows.Lead(ref w, b)),
            new Piece((ref Html w) => Name(ref w, b)),
            new Piece((ref Html w) => Sub(ref w, b, account)),
            new Piece((ref Html w) => { if (amountField is not null) { amountField.Write(ref w); if (split is not null) Split(ref w, b, split); } else Amount(ref w, b, amount, split); }))).Write(ref h);

        /// <summary>The first line of a booking's head: who, or "no name".</summary>
        public static void Name(ref Html w, BookingDto b) { if (b.Counterparty.Length > 0) w.Text(BookingRows.Name(b)); else w.T("booking.no_name"); }

        /// <summary>The line under the name: how it was paid, what for, which day and account.</summary>
        public static void Sub(ref Html w, BookingDto b, IComponent? account)
        {
            if (b.Names?.ViaProvider == true) { w.T("booking.via_provider"); w.Text(" · "); }
            if (b.Counterparty.Length > 0 && BookingRows.Name(b) != b.Counterparty) { w.T("booking.bank_text", ("text", b.Counterparty)); w.Text(" · "); }
            if (b.PurposeShown.Length > 0) { w.Text(b.PurposeShown); w.Text(" · "); }
            string Shown(DateOnly d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            if (b.ShownDay is { } label) w.Text(Shown(label));
            else if (b.BookingDay is { } paid)
            {
                // the day of the payment, and the day the bank booked it when that is another
                w.T("booking.paid_on", ("day", Shown(paid)));
                if (b.ValueDay is { } booked && booked != paid) { w.Text(" · "); w.T("booking.booked_on", ("day", Shown(booked))); }
            }
            else if (b.ValueDay is { } onlyBooked) w.T("booking.booked_on", ("day", Shown(onlyBooked)));
            else w.T("bookings.no_day");
            // what the person shows instead of the bank's day or purpose: the bank's own stays under it
            if (b.ShownDay is not null || b.ShownPurpose is not null)
            { w.Text(" · "); w.T("booking.bank_original", ("text", (b.Purpose.Length > 0 ? b.Purpose + " · " : "") + (b.Day is { } own ? own.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "–"))); }
            if (account is not null) { w.Text(" · "); account.Write(ref w); }
        }

        /// <summary>The amount at the right of the head; a loan payment is its interest and its principal (ARCHITECTURE 15.12), shown whatever the switch for the sums says.</summary>
        public static void Amount(ref Html w, BookingDto b, decimal amount, Finance.Loans.PaymentSplit? split)
        {
            new Base.Ui.Money(MoneyText.Shown(ref w, amount, b.Currency), MoneyText.Tone(amount)) { Sub = split is null ? null : SplitText(b, split) }.Write(ref w);
        }

        /// <summary>A loan payment's interest and principal, under the amount or under its field (the money's second line).</summary>
        public static void Split(ref Html w, BookingDto b, Finance.Loans.PaymentSplit split) => new Base.Ui.Money("") { Sub = SplitText(b, split) }.Write(ref w);

        private static IComponent SplitText(BookingDto b, Finance.Loans.PaymentSplit split) => new Piece((ref Html w) =>
            w.Text(PlanText.Together(w.Plain("booking.loan_split").Replace("{interest}", MoneyText.Shown(ref w, split.Interest, b.Currency), StringComparison.Ordinal).Replace("{principal}", MoneyText.Shown(ref w, split.Principal, b.Currency), StringComparison.Ordinal))));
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
        return done.Ok ? PageResult.Redirect("/bookings", "booking.deleted") : done.Error!.Code == "booking.not_manual" ? PageResult.Redirect("/bookings/" + id + "/edit", "err.booking.not_manual") : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("booking.delete_title").AddDialog(new Confirm("booking.delete_title", _booking!.Status == "pending" && _booking.EndedAt is not null ? "booking.delete_gone_text" : "booking.delete_text", null, null, "common.delete", $"/bookings/{_booking.Id}/delete", $"/bookings/{_booking.Id}/edit") { IconName = Ic.Trash });
}
