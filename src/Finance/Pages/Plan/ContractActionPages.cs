using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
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

/// <summary>"Geändert ab …" on a contract: a new amount and/or another account from a day (today to start with). A new amount is kept in the contract's history as a price change.</summary>
[Page("/contracts/{id:guid}/change", FinanzenHost.Perm.Write)]
public sealed class ContractChangePage(ReadContract read, ReadBookingChoices choices, ChangeContractFrom change, TimeProvider time) : Page
{
    private ContractRow _row = null!;
    private BookingChoices _choices = new([], [], [], []);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value.Contract;
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var current = await c.Run(read, new ById(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        var currency = current.Value.Contract.Currency;
        var amount = form.Get("amount").Trim().Length == 0 ? null : FormAmount.Read(form.Get("amount"), currency, out var wrong);
        if (form.Get("amount").Trim().Length > 0 && amount is null) return PageResult.From(FormAmount.Wrong(Error.Invalid("invalid", "Some fields are not valid."), "amount"));
        var from = form.Get("from").Length > 0 ? PlanText.ReadDay(form.Get("from")) : null;
        if (form.Get("from").Length > 0 && from is null) return PageResult.From(Error.Invalid("invalid", "Some fields are not valid.") with { Fields = new Dictionary<string, string> { ["from"] = Validator.NotValid } });
        var done = await c.Run(change, new ContractChangeFrom(id, amount, Guid.TryParse(form.Get("accountId"), out var account) ? account : null, from));
        return done.Ok ? PageResult.Redirect("/contracts/" + id, "contract.changed") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var accounts = new List<Choice> { new("", "contract.change_keep_account") };
        accounts.AddRange(_choices.Accounts.Where(a => !(a.Extra ?? "").EndsWith(":hidden", StringComparison.Ordinal)).Select(a => new Choice(a.Id.ToString(), "", Text: a.Name)));
        var back = "/contracts/" + _row.Id;
        page.Title("contract.change_from").AddDialog(new DialogCard("contract.change_from", back,
            [new Notice("", new T("contract.change_text")),
             new Form(back + "/change",
                new FormControl("amount", "contract.amount", Form, ControlKind.Text, 30, FormAmount.Show(PlanText.Num(_row.Amount), _row.Currency)).Hints("off", "decimal"),
                new FormSelect("accountId", "contract.account", Form, [.. accounts], _row.AccountId?.ToString() ?? "") { Search = accounts.Count > 10 },
                new FormControl("from", "contract.change_from_day", Form, ControlKind.Date, start: today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 's'));
    }
}
