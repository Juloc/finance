using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Contracts;
using Finance.Expected;
using Finance.Services;
using Finance.Shares;

namespace Finance.Pages;

/// <summary>
/// Planung › Verträge (PAGES.md, the accepted draft "Verträge A"): what needs the person, the list of contracts in the order he picks and the fixed costs month by month. The filters, the order and "all hints" are in the address
/// (<see cref="ContractsAddress"/>). One call, one trip; the proposals are computed from the last 450 days of bookings in the same trip, never stored. A hint's answers post here; each that can be taken back offers "Zurück".
/// </summary>
[Page("/contracts", FinanzenHost.Perm.Read)]
public sealed class ContractsPage(ReadContracts read, ReadContract one, AcceptProposal accept, DismissProposal dismiss, ResolvePriceChange resolve, AnswerHint answer, UndoHint unanswer, UpdateContract update, UndoPriceAnswer unprice, TimeProvider time, Finance.Banks.BankPictures pictures) : Page
{
    private ContractsView _view = new([], [], [], [], []);
    private ContractsQuery _query = new();
    private bool _allNeeds;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _query = ContractsAddress.Read(c);
        _allNeeds = ContractsAddress.AllNeeds(c);
        _write = c.Allows(FinanzenHost.Perm.Write);
        var result = await c.Run(read, _query with { Group = _query.Group ?? ContractGroups.Due });
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var here = ContractsAddress.Href(ContractsAddress.Read(c), ContractsAddress.AllNeeds(c));
        if (c.Query("undo") is { } what) return await ContractUndo.Run(c, what, here, read, one, unanswer, update, unprice);
        Guid.TryParse(form.Get("id"), out var id);
        switch (form.Get("do"))
        {
            case "accept" when PlanText.TryNum(form.Get("amount"), out var amount):
            {
                var made = await c.Run(accept, new ProposalRequest(form.Get("providerKey"), form.Get("currency"), form.Get("direction"), form.Get("cycle"), int.TryParse(form.Get("interval"), out var n) ? n : null, amount));
                return made.Ok ? PageResult.Redirect("/contracts", "contract.added") : made.Error!.Code == "contract.proposal_gone" ? PageResult.Redirect("/contracts", "err.contract.proposal_gone") : PageResult.Fail(made.Error!);
            }
            case "dismiss":
            {
                var done = await c.Run(dismiss, new ProposalRequest(form.Get("providerKey"), form.Get("currency"), null, null, null, PlanText.TryNum(form.Get("amount"), out var size) ? size : null));
                return done.Ok ? PageResult.Redirect("/contracts", "contract.proposal_dismissed") : PageResult.Fail(done.Error!);
            }
            case "price_confirm" or "price_ignore" when id != Guid.Empty:
            {
                var done = await c.Run(resolve, new PriceChangeAnswer(id, form.Get("do") == "price_confirm"));
                return done.Ok ? PageResult.Redirect(here, form.Get("do") == "price_confirm" ? "contract.price_confirmed" : "contract.price_ignored", action: ContractUndo.Action(here, "undo=price&id=" + id.ToString("D"))) : PageResult.Fail(done.Error!);
            }
            case "answer":
            {
                var key = form.Get("key");
                var done = await c.Run(answer, new HintAnswer(key, "ignored"));
                if (!done.Ok) return PageResult.Fail(done.Error!);
                return PageResult.Redirect(here, Finance.Contracts.ContractHints.Proposal(key) is not null ? "contract.proposal_dismissed" : "contracts.answered",
                    action: ContractUndo.Action(here, "undo=answer&h=" + ContractsScreen.Token(key)));
            }
            default:
                return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        }
    }

    public override void Define(PageBody page)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        page.Title("plan.contracts").HeadUnseen();
        page.Add(new PlanCapsule("contracts"));
        page.Add(new ContractsScreen(_view, _query, _allNeeds, _write, today, pictures));
        page.Add(TransferLink.Row);
        if (_write)
            page.Add(new ActionBar(null, null, [new LinkButton("/contracts/new", "contract.new_short", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true },
                new LinkButton("/planned/new", "planned.plan", ButtonKind.Quiet) { IconName = Ic.Calendar, Dialog = true },
                new LinkButton(TransferWords.New, "transfer.plan", ButtonKind.Quiet) { IconName = Ic.Repeat, Dialog = true },
                .. _view.Page.All.Count > 1 || _view.Page.All.Count > 0 && _view.Proposals.Count > 0 ? new IComponent[] { new LinkButton("/contracts/merge", "contract.merge", ButtonKind.Quiet) { IconName = Ic.Link } } : []]));
    }
}

/// <summary>"Zurück" of an answer: the message after the answer carries a key that posts the way back. Only dates and ids travel in the address, never a name; a hint is named by the hash of its key.</summary>
internal static class ContractUndo
{
    public static HintAction Action(string here, string undo) => new(here + (here.Contains('?') ? "&" : "?") + undo, "contracts.back", Post: true);

    private static string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    /// <summary>What a contract was before it was noted as cancelled, or before it was to run on after all.</summary>
    public static string Cancel(ContractRow before) => "undo=cancel&id=" + before.Id.ToString("D") + "&s=" + before.CancelState + "&e=" + Day(before.EndsOn) + "&cs=" + Day(before.CancelSentOn) + "&cc=" + Day(before.CancelConfirmedOn);

    public static async ValueTask<PageResult> Run(PageContext c, string what, string back, ReadContracts read, ReadContract one, UndoHint unanswer, UpdateContract update, UndoPriceAnswer? unprice = null, UndoContractChange? unmerge = null)
    {
        if (what == "merge" && unmerge is not null && Guid.TryParse(c.Query("id"), out var merge))
        {
            var done = await c.Run(unmerge, new ById(merge));
            if (done.Ok) return PageResult.Redirect(back, "contracts.undone");
            return done.Error!.Code is "contract.undo_not_latest" or "contract.undo_done" ? PageResult.Redirect(back, "err." + done.Error!.Code) : PageResult.Fail(done.Error!);
        }
        if (what == "price" && unprice is not null && Guid.TryParse(c.Query("id"), out var change))
        {
            var done = await c.Run(unprice, new ById(change));
            if (done.Ok) return PageResult.Redirect(back, "contracts.undone");
            return done.Error!.Code == "contract.price_undo_late" ? PageResult.Redirect(back, "err.contract.price_undo_late") : PageResult.Fail(done.Error!);
        }
        if (what == "answer")
        {
            var view = await c.Run(read, new ContractsQuery());
            if (!view.Ok) return PageResult.Fail(view.Error!);
            var token = c.Query("h");
            var hint = view.Value.Answered.FirstOrDefault(x => ContractsScreen.Token(x.Key) == token);
            if (hint is null) return PageResult.Redirect(back, "contracts.undone_gone");
            var done = await c.Run(unanswer, new HintDismiss(hint.Key));
            return done.Ok ? PageResult.Redirect(back, "contracts.undone") : PageResult.Fail(done.Error!);
        }
        if (!Guid.TryParse(c.Query("id"), out var id) || what != "cancel") return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        var current = await c.Run(one, new ById(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        var request = ContractForm.Of(current.Value.Contract, true) with
        {
            CancelState = c.Query("s") ?? "none", EndsOn = PlanText.ReadDay(c.Query("e")), CancelSentOn = PlanText.ReadDay(c.Query("cs")), CancelConfirmedOn = PlanText.ReadDay(c.Query("cc")),
        };
        var saved = await c.Run(update, new ContractChange(id, request));
        return saved.Ok ? PageResult.Redirect(back, "contracts.undone") : PageResult.From(saved.Error!);
    }
}

/// <summary>
/// "Gekündigt": the one window that ends a contract, now, later or in the past. The last day is filled in (by the notice period, else the day before the next payment; with <c>?last=1</c> the day of the last payment) and free; then the day it was
/// cancelled and a note. Until its last day the contract runs and counts. <c>?to=</c> is the page of Verträge the window was opened from.
/// </summary>
[Page("/contracts/{id:guid}/cancel", FinanzenHost.Perm.Write)]
public sealed class ContractCancelPage(ReadContract read, ReadContracts all, UndoHint unanswer, CancelContract cancel, UpdateContract update, TimeProvider time) : Page
{
    private ContractDetail _detail = null!;
    private bool _last;
    private string _to = "";

    public static string Href(Guid contract, string? to = null, bool last = false)
    {
        var own = "/contracts/" + contract.ToString("D");
        List<string> more = [];
        if (last) more.Add("last=1");
        if (to is not null && to != own) more.Add("to=" + Uri.EscapeDataString(to));
        return own + "/cancel" + (more.Count == 0 ? "" : "?" + string.Join('&', more));
    }

    /// <summary>Where the window leads back to: the list of the contracts, narrowed as it was, or the contract.</summary>
    private static string Back(PageContext c, Guid id) =>
        c.Query("to") is { } to && (to == "/contracts" || to.StartsWith("/contracts?", StringComparison.Ordinal)) ? to : "/contracts/" + id.ToString("D");

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _detail = r.Value;
        _last = c.Query("last") == "1";
        _to = Back(c, _detail.Contract.Id);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var back = Back(c, id);
        if (c.Query("undo") is { } what) return await ContractUndo.Run(c, what, back, all, read, unanswer, update);
        DateOnly? Day(string name) => form.Get(name) is { Length: > 0 } text ? PlanText.ReadDay(text) : null;
        var (ends, on) = (Day("endsOn"), Day("cancelledOn"));
        var wrong = new[] { ("endsOn", ends), ("cancelledOn", on) }.Where(f => f.Item2 is null && form.Get(f.Item1).Length > 0).ToDictionary(f => f.Item1, _ => Validator.NotValid);
        if (wrong.Count > 0) return PageResult.From(Error.Invalid("invalid", "Some fields are not valid.") with { Fields = wrong });
        var before = await c.Run(read, new ById(id));
        if (!before.Ok) return PageResult.Fail(before.Error!);
        var done = await c.Run(cancel, new ContractCancel(id, ends, on, form.Get("note")));
        return done.Ok ? PageResult.Redirect(back, "contracts.cancel_noted", action: ContractUndo.Action(Href(id, back), ContractUndo.Cancel(before.Value.Contract))) : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var row = _detail.Contract;
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        static string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        var end = (_last ? row.LastPaid : null) ?? _detail.SuggestedEnd ?? row.EndsOn;
        page.Title("contracts.cancel.note").AddDialog(new DialogCard("contracts.cancel.note", _to,
            [new El(Tag.Div, new Muted(new Piece((ref Html h) => { h.Use(ContractWords.Css); h.T(_last ? "contracts.cancel.text_last" : "contracts.cancel.text", "name", _detail.Contract.Name); })),
             new Form(Href(row.Id, _to, _last),
                new El(Tag.Div, new FormControl("endsOn", "contracts.ends_head", Form, ControlKind.Date, start: Day(end)).Required(),
                    new FormControl("cancelledOn", "contract.confirmed_on", Form, ControlKind.Date, start: Day(row.CancelConfirmedOn ?? today))).Class("vtf"),
                new FormControl("note", "contract.note", Form, ControlKind.Multiline, ContractInput.MaxNote, row.Note)) { Id = id }).Class("stack")], [],
            [new LinkButton(_to, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
    }
}

/// <summary>The payments of one month of the fixed costs, as a dialog over Verträge (a tap on one of the two months above the chart), with a key to the month before and after.</summary>
[Page("/contracts/month", FinanzenHost.Perm.Read)]
public sealed class ContractMonthPage(ReadContracts read, TimeProvider time) : Page
{
    private ContractsView _view = new([], [], [], [], []);
    private FixedCostMonth _month = null!;
    private string _currency = "EUR";
    private DateOnly? _before, _after;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ContractsQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        var costs = _view.FixedCosts.FirstOrDefault(f => f.Currency == c.Query("c")) ?? _view.FixedCosts.FirstOrDefault();
        // the twelve months the chart shows
        var months = costs?.Ahead.Take(FixedCostPlan.Months - 1).Prepend(costs.ThisMonth).ToList() ?? [];
        var at = months.FindIndex(m => m.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture) == c.Query("m"));
        if (at < 0) { c.Fail(Error.NotFound()); return; }
        _month = months[at];
        _before = at > 0 ? months[at - 1].Month : null;
        _after = at < months.Count - 1 ? months[at + 1].Month : null;
        _currency = costs!.Currency;
    }

    public override void Define(PageBody page)
    {
        var rows = _view.Page.All.ToDictionary(x => x.Id);
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var current = _month.Month.Year == today.Year && _month.Month.Month == today.Month;
        var body = new Piece((ref Html h) =>
        {
            h.Use(ContractWords.Css);
            h.Open(Tag.P); h.Class("vt-sum"u8);
            h.Open(Tag.Span); h.T(_month.Items.Count == 1 ? "contracts.month.one" : "contracts.month.many", "n", _month.Items.Count.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.Span);
            h.Open(Tag.B); h.Text(ContractWords.Money(h, PlanText.Num(_month.Amount), _currency)); h.Close(Tag.B);
            h.Close(Tag.P);
            h.Open(Tag.Ul); h.Class("vt-tray"u8);
            foreach (var item in _month.Items)
            {
                if (!rows.TryGetValue(item.Contract, out var row)) continue;
                h.Open(Tag.Li);
                h.Open(Tag.A); h.Class("vt-row"u8); h.Class("vc-pay"u8); h.SetUrl(Attr.Href, "/contracts/", row.Id);
                ContractWords.Sign(ref h, row, _view.Page.Categories);
                h.Open(Tag.Span); h.Class("vt-g"u8);
                h.Open(Tag.Span); h.Class("vt-rn"u8); h.Text(row.Name); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("vt-rm"u8); h.Text(BudgetPieces.Day(h, item.Day));
                if (current) { h.Text(" · "); h.T(item.Paid ? "contracts.month.paid" : "contracts.month.open"); }
                if (row.Cycle != "monthly" || row.Interval > 1) h.Text(" · " + ContractWords.Rhythm(h, row.Cycle, row.Interval));
                h.Close(Tag.Span);
                h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("vt-num"u8); h.Open(Tag.B); h.Text(ContractWords.Money(h, item.Amount, _currency)); h.Close(Tag.B); h.Close(Tag.Span);
                h.Close(Tag.A);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        });
        var title = "booking.month." + _month.Month.Month.ToString(CultureInfo.InvariantCulture);
        var keys = new List<IComponent>(2);
        if (_before is { } before) keys.Add(MonthKey(before, "contracts.month.back", Ic.Left));
        if (_after is { } after) keys.Add(MonthKey(after, "contracts.month.next", Ic.Right));
        page.Title(title).AddDialog(new DialogCard(title, "/contracts", [body], [.. keys], [new LinkButton("/contracts", "common.close", ButtonKind.Quiet) { IconName = Ic.X }], 'm'));
    }

    private LinkButton MonthKey(DateOnly month, string label, string icon) =>
        new("/contracts/month?m=" + month.ToString("yyyy-MM", CultureInfo.InvariantCulture) + "&c=" + _currency, label, ButtonKind.Quiet) { IconName = icon, IconOnly = true, Dialog = true };
}

/// <summary>The fields that name a proposal in a request: the list posts them, the dialogs and the proposal's own page carry them in the address.</summary>
internal static class ProposalList
{
    internal static (string, string)[] Fields(ProposalDto p) =>
        [("providerKey", p.ProviderKey), ("currency", p.Currency), ("direction", p.Direction), ("cycle", p.Cycle), ("interval", p.Interval.ToString(CultureInfo.InvariantCulture)), ("amount", p.Amount)];

    internal static string Query(ProposalDto p) => string.Join('&', Fields(p).Select(f => Uri.EscapeDataString(f.Item1) + "=" + Uri.EscapeDataString(f.Item2)));
}

/// <summary>"Geteilt mit mir": a full contract of somebody else as a row (read only), a partial one with its name and the words that say why there is no figure.</summary>
internal sealed class SharedContracts(IReadOnlyList<SharedContractDto> items) : IComponent
{
    public void Write(ref Html h) => new FoldCard("accounts.shared", new RowList(items.Select(c => new ListRow(
        new Piece((ref Html w) => PlanText.Mark(ref w, c.Name, c.Id, "clock")), new Text(c.Name),
        new Piece((ref Html w) =>
        {
            w.T("accounts.shared_by", "name", c.Owner); w.Text(" · ");
            if (c.Visibility == "full") PlanText.Cycle(ref w, c.Cycle, c.Interval); else w.T("share.partial_plan");
        }),
        c.Visibility == "full" && c.Amount is { } amount && c.Currency is { } currency ? [new Piece((ref Html w) => MoneyText.Write(ref w, PlanText.Signed(c.Direction ?? "expense", amount), currency, plusSign: true))] : []))) { Variant = ListVariant.Tray }) { SubText = items.Count.ToString(CultureInfo.InvariantCulture), Open = true }.Write(ref h);
}
