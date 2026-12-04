using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Contracts;
using Finance.Services;
using Finance.Shares;

namespace Finance.Pages;

/// <summary>
/// Planung › Verträge (PAGES.md): payments that come back. The fixed costs per currency on top, what detection proposes ("Anlegen" or "Nein"), the price changes waiting for an answer, and the list of contracts as rows with the marks that matter
/// (notice deadline, a payment that is missing, cancelled, not a fixed cost, ended). The filter is in the address (<c>state</c>, <c>q</c>), so a reload and a link show the same list. One call, one trip; the proposals are computed from the
/// last 450 days of bookings in the same trip, never stored.
/// </summary>
[Page("/contracts", FinanzenHost.Perm.Read)]
public sealed class ContractsPage(ReadContracts read, AcceptProposal accept, DismissProposal dismiss, ResolvePriceChange resolve, TimeProvider time) : Page
{
    private ContractsView _view = new([], [], [], [], []);
    private string? _state, _q;
    private DateOnly _today;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _state = c.Query("state") is { Length: > 0 } s && ContractStore.States.Contains(s) ? s : null;
        _q = c.Query("q") is { Length: > 0 } q ? q.Trim() : null;
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        _write = c.Allows(FinanzenHost.Perm.Write);
        var result = await c.Run(read, new ContractsQuery(_state));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        switch (form.Get("do"))
        {
            case "accept" when PlanText.TryNum(form.Get("amount"), out var amount):
            {
                var made = await c.Run(accept, new ProposalRequest(form.Get("providerKey"), form.Get("currency"), form.Get("direction"), form.Get("cycle"), int.TryParse(form.Get("interval"), out var n) ? n : null, amount));
                return made.Ok ? PageResult.Redirect("/contracts/" + made.Value, "contract.added") : made.Error!.Code == "contract.proposal_gone" ? PageResult.Redirect("/contracts", "err.contract.proposal_gone") : PageResult.Fail(made.Error!);
            }
            case "dismiss":
            {
                var done = await c.Run(dismiss, new ProposalRequest(form.Get("providerKey"), form.Get("currency"), null, null, null, PlanText.TryNum(form.Get("amount"), out var size) ? size : null));
                return done.Ok ? PageResult.Redirect("/contracts", "contract.proposal_dismissed") : PageResult.Fail(done.Error!);
            }
            case "price_confirm" or "price_ignore" when Guid.TryParse(form.Get("id"), out var id):
            {
                var done = await c.Run(resolve, new PriceChangeAnswer(id, form.Get("do") == "price_confirm"));
                return done.Ok ? PageResult.Redirect("/contracts", form.Get("do") == "price_confirm" ? "contract.price_confirmed" : "contract.price_ignored") : PageResult.Fail(done.Error!);
            }
            default:
                return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("plan.contracts").WithoutHead().Add(new HiddenHeading("plan.contracts"));
        page.Add(new PlanCapsule("contracts"));
        page.Add(new Toolbar("contracts.search", "/contracts") { SearchValue = _q ?? "", SearchPlaceholderKey = "contracts.search", Keep = _state is null ? [] : [("state", _state)] });
        page.Add(new Chips("contracts.filter",
            new Chip(Chips.Pick("/contracts", "state", _state == "active" ? null : "active"), "contracts.state.active", _state == "active"),
            new Chip(Chips.Pick("/contracts", "state", _state == "ended" ? null : "ended"), "contracts.state.ended", _state == "ended"),
            new Chip(Chips.Pick("/contracts", "state", _state == "income" ? null : "income"), "contracts.state.income", _state == "income")));
        if (_view.Summary.Count > 0) page.Add(Strip());
        if (_write && _view.Proposals.Count > 0) page.Add(new FoldCard("contract.proposals", new ProposalList(_view.Proposals)) { Open = true, SubKey = null, Lead = null });
        if (_write && _view.PriceChanges.Count > 0) page.Add(new FoldCard("contract.price_changes", new PriceChangeList(_view.PriceChanges)) { Open = true });
        var items = _q is null ? _view.Items : [.. _view.Items.Where(c => c.Name.Contains(_q, StringComparison.CurrentCultureIgnoreCase))];
        if (items.Count == 0 && _view.Shared.Count == 0)
            page.Add(_q is null && _state is null ? new EmptyState(Ic.Clock, "contracts.empty.title", "contracts.empty.text", _write ? "/contracts/new" : null, "contract.new") : new EmptyState(Ic.Search, "contracts.none_here"));
        else page.Add(new ContractList(items, _today));
        if (_view.Shared.Count > 0) page.Add(new SharedContracts(_view.Shared));
        if (_write)
            page.Add(new ActionBar(null, null, [.. _view.Items.Count > 1 ? new IComponent[] { new LinkButton("/contracts/merge", "contract.merge", ButtonKind.Tonal) } : [], new LinkButton("/contracts/new", "contract.new_short", ButtonKind.Primary) { IconName = Ic.Plus }]));
    }

    private NumberStrip Strip()
    {
        // the fixed costs per currency, never added across currencies (a missing rate is no 1:1); two currencies fit the four boxes of the strip
        var boxes = new List<NumberBox>();
        foreach (var s in _view.Summary.Take(2))
        {
            boxes.Add(new NumberBox("clock", s.PerMonth + " " + MoneyText.Sign(s.Currency), "contract.per_month"));
            boxes.Add(new NumberBox("clock", s.PerYear + " " + MoneyText.Sign(s.Currency), "contract.per_year"));
        }
        return new NumberStrip("contract.numbers", [.. boxes]);
    }
}

/// <summary>The contracts as rows of one card: the round mark, the name, the rhythm and the next payment with the marks that need a look, and the amount of one payment (a payment that comes in with a plus).</summary>
internal sealed class ContractList(IReadOnlyList<ContractRow> items, DateOnly today) : IComponent
{
    public void Write(ref Html h)
    {
        if (items.Count == 0) return;
        h.Open(Tag.Section); h.Class("group-card"u8);
        h.Open(Tag.Ul); h.Class("acc-rows"u8);
        foreach (var c in items) Row(ref h, c);
        h.Close(Tag.Ul);
        h.Close(Tag.Section);
    }

    private void Row(ref Html h, ContractRow c)
    {
        h.Open(Tag.Li); h.Class("acc-row"u8); if (c.Ended) h.Class("off"u8);
        h.Open(Tag.A); h.Class("acc-main"u8); h.SetUrl(Attr.Href, "/contracts/", c.Id);
        PlanText.Mark(ref h, c.Name, c.Id, "clock");
        h.Open(Tag.Span); h.Class("acc-text"u8);
        h.Open(Tag.Span); h.Class("acc-name"u8); h.Text(c.Name); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("acc-sub"u8);
        var first = true;
        PlanText.Dot(ref h, ref first); PlanText.Cycle(ref h, c.Cycle, c.Interval);
        if (c.NextDay is { } next) { PlanText.Dot(ref h, ref first); h.T("contract.next", "day", PlanText.Day(next)); }
        if (c.CancelBy is { } by && by.DayNumber - today.DayNumber <= 60) { PlanText.Dot(ref h, ref first); h.T("contract.cancel_by", "day", PlanText.Day(by)); }
        if (c.MissingSince is not null) { PlanText.Dot(ref h, ref first); h.T("contract.missing"); }
        if (c.CancelState == "confirmed") { PlanText.Dot(ref h, ref first); h.T("contract.cancelled"); }
        if (!c.CountsAsFixedCost) { PlanText.Dot(ref h, ref first); h.T("contract.not_fixed"); }
        if (c.Ended) { PlanText.Dot(ref h, ref first); h.T("contract.ended"); }
        h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("acc-balance"u8);
        MoneyText.Write(ref h, PlanText.Signed(c.Direction, c.Amount), c.Currency, plusSign: true);
        h.Close(Tag.Span);
        h.Close(Tag.A);
        h.Close(Tag.Li);
    }
}

/// <summary>What detection found: a tile each with the name, the rhythm, the amount, the number of payments and a word for how sure it is (never a percentage), and "Anlegen" or "Nein".</summary>
internal sealed class ProposalList(IReadOnlyList<ProposalDto> items) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("acc-rows"u8);
        foreach (var p in items)
        {
            h.Open(Tag.Li); h.Class("acc-row"u8); h.Class("with-actions"u8);
            h.Open(Tag.Div); h.Class("acc-main"u8);
            PlanText.Mark(ref h, p.Name, Guid.Empty, "clock");
            h.Open(Tag.Span); h.Class("acc-text"u8);
            h.Open(Tag.Span); h.Class("acc-name"u8); h.Text(p.Name); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("acc-sub"u8);
            PlanText.Cycle(ref h, p.Cycle, p.Interval); h.Text(" · "); h.Plural("contract.proposal_payments", p.Payments); h.Text(" · "); h.T(p.Sure ? "contract.sure" : "contract.likely");
            h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("acc-balance"u8);
            MoneyText.Write(ref h, PlanText.Signed(p.Direction, p.Amount), p.Currency, plusSign: true);
            h.Close(Tag.Span);
            h.Close(Tag.Div);
            (string, string)[] fields = [("providerKey", p.ProviderKey), ("currency", p.Currency), ("direction", p.Direction), ("cycle", p.Cycle), ("interval", p.Interval.ToString(CultureInfo.InvariantCulture)), ("amount", p.Amount)];
            h.Open(Tag.Div); h.Class("row-actions"u8);
            PostButton.Write(ref h, "/contracts", "contract.proposal_yes", ButtonKind.Tonal, null, false, [("do", "accept"), .. fields]);
            PostButton.Write(ref h, "/contracts", "contract.proposal_no", ButtonKind.Quiet, null, false, [("do", "dismiss"), ("providerKey", p.ProviderKey), ("currency", p.Currency), ("amount", p.Amount)]);
            h.Close(Tag.Div);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}

/// <summary>"Streaming Beispiel: 9,99 € → 11,99 € (+20 %)" with "Übernehmen" and "Ignorieren".</summary>
internal sealed class PriceChangeList(IReadOnlyList<PriceChangeRow> items) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("acc-rows"u8);
        foreach (var p in items)
        {
            h.Open(Tag.Li); h.Class("acc-row"u8); h.Class("with-actions"u8);
            h.Open(Tag.A); h.Class("acc-main"u8); h.SetUrl(Attr.Href, "/contracts/", p.ContractId);
            PlanText.Mark(ref h, p.ContractName, p.ContractId, "clock");
            h.Open(Tag.Span); h.Class("acc-text"u8);
            h.Open(Tag.Span); h.Class("acc-name"u8); h.Text(p.ContractName); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("acc-sub"u8);
            h.T("contract.price_change", ("from", p.OldAmount + " " + MoneyText.Sign(p.Currency)), ("to", p.NewAmount + " " + MoneyText.Sign(p.Currency)), ("percent", (p.Percent > 0 ? "+" : "") + p.Percent.ToString("0.#", CultureInfo.InvariantCulture)));
            h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Close(Tag.A);
            h.Open(Tag.Div); h.Class("row-actions"u8);
            PostButton.Write(ref h, "/contracts", "contract.price_yes", ButtonKind.Tonal, null, false, [("do", "price_confirm"), ("id", p.Id.ToString())]);
            PostButton.Write(ref h, "/contracts", "contract.price_no", ButtonKind.Quiet, null, false, [("do", "price_ignore"), ("id", p.Id.ToString())]);
            h.Close(Tag.Div);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}

/// <summary>"Geteilt mit mir": a full contract of somebody else as a row (read only), a partial one with its name and the words that say why there is no figure.</summary>
internal sealed class SharedContracts(IReadOnlyList<SharedContractDto> items) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("group-card"u8);
        h.Open(Tag.Div); h.Class("group-head"u8); h.Class("quiet"u8);
        h.Open(Tag.Span); h.Class("group-name"u8); h.T("accounts.shared"); h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Open(Tag.Ul); h.Class("acc-rows"u8);
        foreach (var c in items)
        {
            h.Open(Tag.Li); h.Class("acc-row"u8);
            h.Open(Tag.Div); h.Class("acc-main"u8);
            PlanText.Mark(ref h, c.Name, c.Id, "clock");
            h.Open(Tag.Span); h.Class("acc-text"u8);
            h.Open(Tag.Span); h.Class("acc-name"u8); h.Text(c.Name); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("acc-sub"u8);
            h.T("accounts.shared_by", "name", c.Owner); h.Text(" · ");
            if (c.Visibility == "full") PlanText.Cycle(ref h, c.Cycle, c.Interval); else h.T("share.partial_plan");
            h.Close(Tag.Span);
            h.Close(Tag.Span);
            if (c.Visibility == "full" && c.Amount is { } amount && c.Currency is { } currency)
            {
                h.Open(Tag.Span); h.Class("acc-balance"u8); MoneyText.Write(ref h, PlanText.Signed(c.Direction ?? "expense", amount), currency, plusSign: true); h.Close(Tag.Span);
            }
            h.Close(Tag.Div);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Section);
    }
}
