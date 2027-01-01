using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;
using Finance.Transfers;

namespace Finance.Pages;

/// <summary>
/// A booking in several lines (a receipt of groceries and a gift): each line an amount, a category and a note; the lines add up to the booking's amount, and the page says what is left. Without lines the split is gone.
/// The fields are named as the service names them (<c>lines.N.amount</c>), so a wrong one is shown at its own field. A person with a share chooses among the owner's categories and carries the version they saw.
/// </summary>
[Page("/bookings/{id:guid}/split", FinanzenHost.Perm.Write)]
public sealed class BookingSplitPage(ReadBooking read, ReadBookingChoices choices, SetBookingLines set) : Page
{
    private BookingView _view = null!;
    private BookingChoices _choices = new([], [], [], []);
    private int _lines;

    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new ById(id));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        var all = await c.Run(choices, new ChoiceQuery(id));
        if (all.Ok) _choices = all.Value;
        _lines = Math.Min(SplitStore.MaxLines, Math.Max(_view.Lines.Count + 1, 3));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var currency = form.Get("currency");
        var lines = new List<LineRequest>();
        var rowOf = new List<int>();
        var wrong = new List<int>();
        for (var i = 0; i < SplitStore.MaxLines; i++)
        {
            var text = form.Get($"lines.{i}.amount").Trim();
            if (text.Length == 0 && form.Get($"lines.{i}.note").Length == 0) continue;
            var amount = FormAmount.Read(text, currency, out var bad);
            if (bad) wrong.Add(lines.Count);
            lines.Add(new LineRequest(amount, Guid.TryParse(form.Get($"lines.{i}.category"), out var cat) ? cat : null, form.Get($"lines.{i}.note")));
            rowOf.Add(i);
        }
        var done = await c.Run(set, new LinesChange(id, [.. lines], DateTimeOffset.TryParse(form.Get("version"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var v) ? v : null));
        if (done.Ok) return PageResult.Redirect("/bookings/" + id + "/edit", lines.Count == 0 ? "booking.split_removed" : "booking.split_saved");
        if (done.Error!.Code == "booking.changed") return PageResult.Redirect("/bookings/" + id + "/edit", "booking.changed_hint");
        // the service counts the lines it was given; the form has them at the places they were typed
        var error = done.Error!;
        if (error.Fields is { Count: > 0 } named)
        {
            foreach (var line in wrong) named = new Dictionary<string, string>(named) { [$"lines.{line}.amount"] = Validator.NotValid };
            error = error with { Fields = named.ToDictionary(x => Remap(x.Key, rowOf), x => x.Value) };
        }
        // the lines do not make the amount, or there is only one: said at the form, with what was typed
        return error.Code.StartsWith("split.", StringComparison.Ordinal) ? PageResult.Again(error) : PageResult.From(error);
    }

    private static string Remap(string field, List<int> rowOf)
    {
        var parts = field.Split('.');
        return parts is ["lines", var n, var name] && int.TryParse(n, out var i) && i < rowOf.Count ? $"lines.{rowOf[i]}.{name}" : field;
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var b = _view.Booking;
        var fields = new List<IComponent> { new HiddenField("version", b.UpdatedAt?.ToString("o", CultureInfo.InvariantCulture) ?? ""), new HiddenField("currency", b.Currency), new Muted(new Piece((ref Html h) => h.T("booking.split_total", "amount", PlanText.Money(h, PlanText.Num(b.Amount), b.Currency)))) };
        for (var i = 0; i < _lines; i++)
        {
            var line = i < _view.Lines.Count ? _view.Lines[i] : null;
            fields.Add(new FormGrid(
                new AmountField($"lines.{i}.amount", "booking.split_amount", Form, b.Currency, line is null ? "" : FormAmount.Show(ImportNumber.Parse(line.Amount, ImportNumber.ThreeDigitTail.Decimal), b.Currency)),
                Picks.Category($"lines.{i}.category", "booking.category", Form, _choices.Categories, line?.CategoryId, "picker.none", _choices.Recent),
                new FormControl($"lines.{i}.note", "booking.split_note", Form, maxLength: SplitStore.MaxNote, start: line?.Note ?? "")) { Line = true });
        }
        var back = "/bookings/" + b.Id + "/edit";
        page.Title("booking.split_label").AddDialog(new DialogCard("booking.split_label", back, [new Form($"/bookings/{b.Id}/split", [.. fields]) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }], 'l'));
    }
}

/// <summary>
/// The transfer of one booking: a move of money between two accounts of the person's, which counts as no spending and no income. Here the person says it is one, to which of their accounts, or that it goes to an account that is
/// not kept here, or that it is none. A booking already linked to its other leg is unlinked first.
/// </summary>
[Page("/bookings/{id:guid}/transfer", FinanzenHost.Perm.Write)]
public sealed class BookingTransferPage(ReadBooking read, ReadBookingChoices choices, MarkTransfer mark, ReadTransferMatches matches, LinkTransfer link, ReadTransferOffers questions, AnswerTransferQuestion answer) : Page
{
    private BookingView _view = null!;
    private BookingChoices _choices = new([], [], [], []);
    private TransferMatches _matches = new([], null);
    private bool _all;
    // how many bookings the question "Ja" was pressed on stands for (0: none is open for this booking)
    private int _asked;
    private string _card = "";

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _all = c.QueryFlag("all") == true;
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
        if (_all && await c.Run(questions, new TransferQuery()) is { Ok: true } open)
        {
            var group = open.Value.Groups.FirstOrDefault(g => g.Items.Any(x => x.First.Id == _view.Booking.Id));
            (_asked, _card) = (group?.Items.Count ?? 0, group?.Card ?? "");
        }
        if (_view.TransferPartner is not null) return;
        var found = await c.Run(matches, new ById(_view.Booking.Id));
        if (found.Ok) _matches = found.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        if (Guid.TryParse(form.Get("with"), out var other))
        {
            var pair = await c.Run(link, new PairInput(id, other));
            return pair.Ok ? PageResult.Redirect("/bookings/" + id + "/edit", "booking.linked") : PageResult.Fail(pair.Error!);
        }
        var choice = form.Get("to");
        // an answer to "Ja" has no choice made yet: saving without one says so and changes nothing
        if (string.IsNullOrEmpty(choice) && c.QueryFlag("all") == true) return PageResult.Redirect($"/bookings/{id}/transfer?all=1", "booking.transfer_choose");
        if (long.TryParse(form.Get("n"), out var shown) && shown > 0)
        {
            var said = await c.Run(answer, new GroupAnswer(id, choice != "none", shown, form.Get("card"), Guid.TryParse(choice, out var to) ? to : null, null));
            return said.Ok ? PageResult.Redirect(BookingsTransfersPage.Address, "offers.answered", action: new HintAction($"{BookingsTransfersPage.Address}?undo=answer&of={said.Value.Answer:D}", "common.undo", Post: true))
                : said.Error!.Code == "transfer.question_changed" ? PageResult.Redirect(BookingsTransfersPage.Address, "err.transfer.question_changed") : PageResult.Fail(said.Error);
        }
        var done = choice == "none" ? await c.Run(mark, new TransferChange(id, false, null)) : await c.Run(mark, new TransferChange(id, true, Guid.TryParse(choice, out var target) ? target : null) );
        return done.Ok ? PageResult.Redirect("/bookings/" + id + "/edit", choice == "none" ? "booking.unlinked" : "booking.linked") : PageResult.Redirect("/bookings/" + id + "/edit", "booking.transfer_refused");
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var b = _view.Booking;
        var back = "/bookings/" + b.Id + "/edit";
        var accounts = _choices.Accounts.Where(a => a.Id != b.AccountId).ToList();
        var start = _view.TransferPartner is { } partner ? partner.AccountId.ToString() : b.IsTransfer || _all ? "" : "none";
        IComponent offered = _view.TransferPartner is not null ? new Piece((ref Html h) => { })
            : _matches.Matches.Count == 0 ? new Piece((ref Html h) => { h.Open(Tag.P); h.Class("hint"u8); h.T(_matches.Why ?? "booking.transfer.none_amount"); h.Close(Tag.P); })
            : new RowList([.. _matches.Matches.Select(m => new ListRow(new Avatar { Square = true, IconName = Sym.Arrows, Cat = 0 }, new Text(m.Account + (m.Booking.Counterparty.Length > 0 ? " · " + m.Booking.Counterparty : "")),
                new Piece((ref Html h) => { h.Text(PlanText.Money(h, PlanText.Num(m.Booking.Amount), m.Booking.Currency) + " · " + (m.Booking.Day is { } d ? PlanText.Day(d) : "") + " · "); h.T(m.Days == 0 ? "booking.transfer.same_day" : m.Days == 1 ? "booking.transfer.days_one" : "booking.transfer.days", "n", m.Days.ToString()); }))
                { Extra = [TidyShell.Key($"/bookings/{b.Id}/transfer", "offers.link", Ic.Check, ButtonKind.Tonal, ("with", m.Booking.Id.ToString("D")))] })]);
        page.Title("booking.transfer_label").AddDialog(new DialogCard("booking.transfer_label", back,
            [offered, .. _asked > 1 ? new IComponent[] { new Say("offers.for_all", ("n", _asked.ToString(CultureInfo.InvariantCulture))) } : [], new Form($"/bookings/{b.Id}/transfer" + (_all ? "?all=1" : ""), new Piece((ref Html h) => new PickField("to", "booking.transfer.to_label", Form, [.. _all ? new PickRow[] { new("", h.Plain("booking.transfer.choose")) { Icon = "bank" }, new("elsewhere", h.Plain("booking.transfer.elsewhere")) { Icon = "bank" } } : [], new PickRow("none", h.Plain("booking.transfer.none")) { Icon = Ic.X }, .. Picks.Accounts(in h, accounts, Guid.TryParse(start, out var on) ? new HashSet<Guid> { on } : null)]) { Start = start, NoneKey = _all ? "booking.transfer.choose" : "booking.transfer.elsewhere", NoneIcon = "bank" }.Write(ref h)), new HiddenField("n", _asked.ToString(CultureInfo.InvariantCulture)), new HiddenField("card", _card)) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }], 's'));
    }
}

/// <summary>The refund of one booking: for money that came in, which spending it pays back (the best guesses first, "Nicht diese Ausgabe" takes one out of the offers); for a refund that is linked, how to let go of it.</summary>
[Page("/bookings/{id:guid}/refund", FinanzenHost.Perm.Write)]
public sealed class BookingRefundPage(ReadBooking read, ReadRefundCandidates candidates, SetRefundOf link, DismissRefundCandidate dismiss) : Page
{
    private BookingView _view = null!;
    private IReadOnlyList<RefundCandidate> _offers = [];

    /// <summary>The best guesses only: the scoring keeps up to 500, a page of them would be a wall.</summary>
    private const int Offered = 20;

    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new ById(id));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        if (_view.Booking.RefundOfId is null)
        {
            var offers = await c.Run(candidates, new ById(id));
            if (offers.Ok) _offers = offers.Value.Take(Offered).ToList();
        }
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var original = Guid.TryParse(form.Get("original"), out var o) ? o : (Guid?)null;
        switch (form.Get("do"))
        {
            case "dismiss":
            {
                var done = await c.Run(dismiss, new RefundChange(id, original));
                return done.Ok ? PageResult.Redirect($"/bookings/{id}/refund", null) : PageResult.Fail(done.Error!);
            }
            default:
            {
                var done = await c.Run(link, new RefundChange(id, form.Get("do") == "unlink" ? null : original));
                return done.Ok ? PageResult.Redirect("/bookings/" + id + "/edit", form.Get("do") == "unlink" ? "booking.unlinked" : "booking.refund_linked") : PageResult.Redirect("/bookings/" + id + "/edit", "booking.refund_refused");
            }
        }
    }

    public override void Define(PageBody page)
    {
        var b = _view.Booking;
        var back = "/bookings/" + b.Id + "/edit";
        List<IComponent> body = [];
        if (b.RefundOfId is not null)
        {
            body.Add(new Say("booking.refund_of_line", ("name", _view.RefundOf?.Counterparty ?? "")));
            body.Add(new PostButton($"/bookings/{b.Id}/refund", "booking.refund_unlink") { Fields = [("do", "unlink")], Mini = false });
        }
        else if (_offers.Count == 0) body.Add(new Notice("", new T("booking.refund_none_found")));
        else
        {
            body.Add(new T("booking.refund_offer"));
            body.Add(new CandidateList(_offers, b.Id));
        }
        page.Title("booking.refund_label").AddDialog(new DialogCard("booking.refund_label", back, [.. body], [], [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }], 'l'));
    }

    private sealed class CandidateList(IReadOnlyList<RefundCandidate> offers, Guid booking) : IComponent
    {
        public void Write(ref Html h)
        {
            new RowList(offers.Select(o => new ListRow(null,
                new Piece((ref Html w) =>
                {
                    w.Text(o.Counterparty.Length > 0 ? o.Counterparty : "–"); w.Text(" · "); w.Text(o.Day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)); w.Text(" · "); MoneyText.Write(ref w, PlanText.TryNum(o.Amount, out var amount) ? amount : 0m, o.Currency);
                    w.Text(" · "); w.T("booking.strength." + o.Strength);
                }), null,
                new Piece((ref Html w) =>
                {
                    w.Open(Tag.Span); w.Class("row-end"u8);
                    PostButton.Write(ref w, "/bookings/" + booking + "/refund", "booking.refund_pick", ButtonKind.Tonal, null, false, [("do", "link"), ("original", o.Id.ToString())]);
                    PostButton.Write(ref w, "/bookings/" + booking + "/refund", "booking.refund_no", ButtonKind.Quiet, null, false, [("do", "dismiss"), ("original", o.Id.ToString())]);
                    w.Close(Tag.Span);
                })))) { Variant = ListVariant.Tray }.Write(ref h);
        }
    }
}
