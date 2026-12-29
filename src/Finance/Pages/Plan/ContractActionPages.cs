using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Contracts;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Two more answers to a proposal besides "Anlegen" and "Nein", each a small dialog: "Gekündigt" (the contract is added as one that has ended, on a day that starts as the day of the last payment) and "Gehört zu …" (the proposal is an
/// existing contract that changed: pick it, same direction and similar name first; it takes the new amount and account). The proposal is named by the same fields the list posts; it is found again when the dialog is answered.
/// </summary>
[Page("/contracts/proposal", FinanzenHost.Perm.Write)]
public sealed class ContractProposalPage(ReadContracts read, AcceptProposalEnded ended, AttachProposal attach) : Page
{
    private ContractsView _view = new([], [], [], [], []);
    private ProposalDto? _proposal;
    private string _do = "ended";

    private static readonly string[] Fields = ["providerKey", "currency", "direction", "cycle", "interval", "amount"];

    public override async ValueTask Load(PageContext c)
    {
        _do = c.Query("do") == "same" ? "same" : "ended";
        var r = await c.Run(read, new ContractsQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        PlanText.TryNum(c.Query("amount"), out var amount);
        _proposal = _view.Proposals.FirstOrDefault(p => p.ProviderKey == c.Query("providerKey") && p.Currency == c.Query("currency") && p.Direction == c.Query("direction") && p.Cycle == c.Query("cycle")
            && p.Interval.ToString(CultureInfo.InvariantCulture) == c.Query("interval") && PlanText.Num(p.Amount) == amount);
        if (_proposal is null) c.Fail(Error.Conflict("contract.proposal_gone", "This proposal is not there any more."));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!PlanText.TryNum(form.Get("amount"), out var amount)) return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        var proposal = new ProposalRequest(form.Get("providerKey"), form.Get("currency"), form.Get("direction"), form.Get("cycle"), int.TryParse(form.Get("interval"), out var n) ? n : null, amount);
        if (form.Get("do") == "same")
        {
            var attached = await c.Run(attach, new ProposalAttach(proposal, Guid.TryParse(form.Get("contractId"), out var id) ? id : null));
            if (attached.Ok) return PageResult.Redirect("/contracts/" + attached.Value, "contract.attached");
            return attached.Error!.Code == "contract.proposal_gone" ? PageResult.Redirect("/contracts", "err.contract.proposal_gone") : PageResult.From(attached.Error!);
        }
        var day = form.Get("endsOn").Length > 0 ? PlanText.ReadDay(form.Get("endsOn")) : null;
        if (form.Get("endsOn").Length > 0 && day is null) return PageResult.From(Error.Invalid("invalid", "Some fields are not valid.") with { Fields = new Dictionary<string, string> { ["endsOn"] = Validator.NotValid } });
        var made = await c.Run(ended, new ProposalEnded(proposal, day));
        if (made.Ok) return PageResult.Redirect("/contracts?state=ended", "contract.added_ended");
        return made.Error!.Code == "contract.proposal_gone" ? PageResult.Redirect("/contracts", "err.contract.proposal_gone") : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var p = _proposal!;
        var hidden = new List<IComponent> { new HiddenField("do", _do) };
        hidden.AddRange(Fields.Zip<string, string, IComponent>([p.ProviderKey, p.Currency, p.Direction, p.Cycle, p.Interval.ToString(CultureInfo.InvariantCulture), p.Amount], (name, value) => new HiddenField(name, value)));
        var titleKey = _do == "same" ? "contract.proposal_same" : "contract.proposal_ended";
        List<IComponent> body = [new Notice("", new Piece((ref Html w) => w.Text(p.Name)))];
        if (_do == "same")
        {
            var ranked = ContractChoice.Rank(_view.Items, p.ProviderKey, p.Direction, p.Currency);
            if (ranked.Count == 0) body.Add(new Notice("warn", new T("contract.proposal_same_none")));
            else
            {
                body.Add(new Notice("", new T("contract.proposal_same_text")));
                var options = ranked.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name + " · " + MoneyText.Sign(x.Currency) + " " + x.Amount)).ToArray();
                hidden.Add(new FormSelect("contractId", "contract.proposal_same_pick", Form, options, options[0].Value) { Search = options.Length > 10 });
            }
        }
        else
            hidden.Add(new FormControl("endsOn", "contract.ends_on", Form, ControlKind.Date, start: p.LastDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Hint("contract.proposal_ended_hint"));
        body.Add(new Form("/contracts/proposal", [.. hidden]) { Id = id });
        var canSave = _do != "same" || _view.Items.Any(x => x.Currency == p.Currency);
        page.Title(titleKey).AddDialog(new DialogCard(titleKey, "/contracts", [.. body], [],
            [new LinkButton("/contracts", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, .. canSave ? [new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }] : Array.Empty<IComponent>()], 's'));
    }
}

/// <summary>
/// "Geändert ab …" on a contract: a new amount and/or another account from a day (today to start with). A new amount is kept in the contract's history as a price change. A day to come is noted until then; <c>?ahead=</c> opens such a change again,
/// to edit it or take it out.
/// </summary>
[Page("/contracts/{id:guid}/change", FinanzenHost.Perm.Write)]
public sealed class ContractChangePage(ReadContract read, ReadBookingChoices choices, ChangeContractFrom change, RemoveContractChange remove, TimeProvider time, Finance.Banks.BankPictures pictures) : Page
{
    private ContractRow _row = null!;
    private BookingChoices _choices = new([], [], [], []);
    private ChangeAheadRow? _ahead;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value.Contract;
        if (c.QueryGuid("ahead") is { } ahead && (_ahead = _row.Ahead.FirstOrDefault(a => a.Id == ahead)) is null) { c.Fail(Error.NotFound()); return; }
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var ahead = c.QueryGuid("ahead");
        if (form.Get("do") == "remove" && ahead is { } gone)
        {
            var removed = await c.Run(remove, new ById(gone));
            return removed.Ok ? PageResult.Redirect("/contracts/" + id, "contract.ahead_removed") : PageResult.Fail(removed.Error!);
        }
        var current = await c.Run(read, new ById(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        var currency = current.Value.Contract.Currency;
        var amount = form.Get("amount").Trim().Length == 0 ? null : FormAmount.Read(form.Get("amount"), currency, out var wrong);
        if (form.Get("amount").Trim().Length > 0 && amount is null) return PageResult.From(FormAmount.Wrong(Error.Invalid("invalid", "Some fields are not valid."), "amount"));
        var from = form.Get("from").Length > 0 ? PlanText.ReadDay(form.Get("from")) : null;
        if (form.Get("from").Length > 0 && from is null) return PageResult.From(Error.Invalid("invalid", "Some fields are not valid.") with { Fields = new Dictionary<string, string> { ["from"] = Validator.NotValid } });
        var done = await c.Run(change, new ContractChangeFrom(id, amount, Guid.TryParse(form.Get("accountId"), out var account) ? account : null, from, ahead));
        return done.Ok ? PageResult.Redirect("/contracts/" + id, from > DateOnly.FromDateTime(time.GetLocalNow().DateTime) ? "contract.ahead_noted" : "contract.changed") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var back = "/contracts/" + _row.Id;
        // an edited one starts with what holds from its day: its own amount and account, or what it leaves as it is by then
        var (amount, usual) = ChangesAhead.On(PlanText.Num(_row.Amount), _row.AccountId, _row.Ahead.Select(a => new ChangeAhead(a.Id, _row.Id, a.Day, a.Amount is { } to ? PlanText.Num(to) : null, a.AccountId)), _ahead?.Day ?? today);
        page.Title("contract.change_from").AddDialog(new DialogCard("contract.change_from", back,
            [new El(Tag.Div, new Muted("contract.change_text"),
             new Form(back + "/change" + (_ahead is null ? "" : "?ahead=" + _ahead.Id.ToString("D")),
                new AmountField("amount", "contract.amount", Form, _row.Currency, FormAmount.Show(amount, _row.Currency)),
                Picks.Account("accountId", "contract.account", Form, _choices.Accounts, usual, "contract.change_keep_account", pictures: pictures),
                new FormControl("from", "contract.change_from_day", Form, ControlKind.Date, start: (_ahead?.Day ?? today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))) { Id = id }).Class("stack")],
            _ahead is null ? [] : [new Button("contract.ahead_remove", ButtonKind.QuietDanger) { IconName = Ic.Trash, FormId = id, Name = "do", Value = "remove" }],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 's'));
    }
}

/// <summary>
/// One proposal on a page of its own (<c>/contracts/proposal/view</c>, named by the same fields the list posts): the name, the rhythm, the amount and how sure it is, the next expected day, the payments it is made of, and the four answers
/// as buttons. "Anlegen" and "Nein" answer here and return to the list; "Gekündigt" and "Gehört zu …" open their dialogs. Nothing takes focus, so no keyboard opens on a phone.
/// </summary>
[Page("/contracts/proposal/view", FinanzenHost.Perm.Write)]
public sealed class ContractProposalViewPage(ReadContracts read, ReadProposalPayments payments, AcceptProposal accept, DismissProposal dismiss, Finance.Banks.BankPictures pictures, ReadBookingChoices choices) : Page
{
    private ProposalDto? _proposal;
    private IReadOnlyList<ProposalPayment> _payments = [];
    private IReadOnlyList<Finance.Services.ChoiceName> _accounts = [];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ContractsQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        PlanText.TryNum(c.Query("amount"), out var amount);
        _proposal = r.Value.Proposals.FirstOrDefault(p => p.ProviderKey == c.Query("providerKey") && p.Currency == c.Query("currency") && p.Direction == c.Query("direction") && p.Cycle == c.Query("cycle")
            && p.Interval.ToString(CultureInfo.InvariantCulture) == c.Query("interval") && PlanText.Num(p.Amount) == amount);
        if (_proposal is null) { c.Fail(Error.Conflict("contract.proposal_gone", "This proposal is not there any more.")); return; }
        var list = await c.Run(payments, new ProposalRequest(_proposal.ProviderKey, _proposal.Currency, _proposal.Direction, _proposal.Cycle, _proposal.Interval, PlanText.Num(_proposal.Amount)));
        if (list.Ok) _payments = list.Value;
        if (await c.Run(choices, new ChoiceQuery()) is { Ok: true } known) _accounts = known.Value.Accounts;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!PlanText.TryNum(form.Get("amount"), out var amount)) return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        if (form.Get("do") == "dismiss")
        {
            var done = await c.Run(dismiss, new ProposalRequest(form.Get("providerKey"), form.Get("currency"), null, null, null, amount));
            return done.Ok ? PageResult.Redirect("/contracts", "contract.proposal_dismissed") : done.Error!.Code == "contract.proposal_gone" ? PageResult.Redirect("/contracts", "err.contract.proposal_gone") : PageResult.Fail(done.Error!);
        }
        var made = await c.Run(accept, new ProposalRequest(form.Get("providerKey"), form.Get("currency"), form.Get("direction"), form.Get("cycle"), int.TryParse(form.Get("interval"), out var n) ? n : null, amount));
        if (made.Ok) return PageResult.Redirect("/contracts", "contract.added");
        return made.Error!.Code == "contract.proposal_gone" ? PageResult.Redirect("/contracts", "err.contract.proposal_gone") : PageResult.Fail(made.Error!);
    }

    public override void Define(PageBody page)
    {
        var p = _proposal!;
        var fields = ProposalList.Fields(p);
        var query = ProposalList.Query(p);
        var facts = new RowList(
        [
            new ListRow(null, new T("contract.view_cycle"), null, new Piece((ref Html w) => PlanText.Cycle(ref w, p.Cycle, p.Interval))),
            new ListRow(null, new T("contract.view_amount"), null, new Piece((ref Html w) => MoneyText.Write(ref w, PlanText.Signed(p.Direction, p.Amount), p.Currency, plusSign: true))),
            new ListRow(null, new T("contract.view_confidence"), null, new T(p.Sure ? "contract.sure" : "contract.likely")),
            new ListRow(null, new T("contract.view_next"), null, new Piece((ref Html w) => w.Text(PlanText.Day(p.NextDay)))),
        ]) { Variant = ListVariant.Tray };
        var past = _payments.Count == 0
            ? new Muted("contract.view_no_payments")
            : (IComponent)new RowList(_payments.Select(b => new ListRow(null,
                new Piece((ref Html w) => w.Text(PlanText.Day(b.Day ?? DateOnly.MinValue))),
                new Piece((ref Html w) => { if (_accounts.FirstOrDefault(x => x.Id == b.AccountId) is { } from) AccountMark.Of(from, pictures).Write(ref w); else w.Text(b.Account); var text = CounterpartyName.Display(b.Counterparty.Length > 0 ? b.Counterparty : b.Purpose); if (text.Length > 0) { w.Text(" · "); w.Text(text.Length > 40 ? text[..40] + "…" : text); } }),
                new Piece((ref Html w) => MoneyText.Write(ref w, b.Amount, b.Currency, plusSign: true))))) { Variant = ListVariant.Tray };
        var answers = new Piece((ref Html w) =>
        {
            w.Open(Tag.Div); w.Class("row-actions"u8);
            PostButton.Write(ref w, "/contracts/proposal/view", "contract.proposal_yes", ButtonKind.Primary, null, false, [("do", "accept"), .. fields]);
            new LinkButton("/contracts/proposal?do=same&" + query, "contract.proposal_same", ButtonKind.Tonal) { IconName = Ic.List }.Write(ref w);
            new LinkButton("/contracts/proposal?do=ended&" + query, "contract.proposal_ended", ButtonKind.Tonal) { IconName = Ic.XCircle }.Write(ref w);
            PostButton.Write(ref w, "/contracts/proposal/view", "contract.proposal_no", ButtonKind.Quiet, null, false, [("do", "dismiss"), ("providerKey", p.ProviderKey), ("currency", p.Currency), ("amount", p.Amount)]);
            w.Close(Tag.Div);
        });
        page.Title("contract.view_title").AddDialog(new DialogCard("contract.view_title", "/contracts",
            [new Notice("", new Piece((ref Html w) => w.Text(p.Name))), facts, answers, new BlockTitle(new T("contract.view_payments")), past], [],
            [new LinkButton("/contracts", "common.close", ButtonKind.Quiet) { IconName = Ic.X }], 'l'));
    }
}
