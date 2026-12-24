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
/// (notice deadline, a payment that is missing, cancelled, not a fixed cost, ended). The filters and the grouping are in the address (<see cref="ContractsAddress"/>), so a reload and a link show the same list; a group stands with its name and its sum. One call, one trip; the proposals are computed from the
/// last 450 days of bookings in the same trip, never stored.
/// </summary>
[Page("/contracts", FinanzenHost.Perm.Read)]
public sealed class ContractsPage(ReadContracts read, AcceptProposal accept, DismissProposal dismiss, ResolvePriceChange resolve, TimeProvider time) : Page
{
    private ContractsView _view = new([], [], [], [], []);
    private ContractsQuery _query = new();
    private DateOnly _today;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _query = ContractsAddress.Read(c);
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        _write = c.Allows(FinanzenHost.Perm.Write);
        var result = await c.Run(read, _query);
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
                return made.Ok ? PageResult.Redirect("/contracts", "contract.added") : made.Error!.Code == "contract.proposal_gone" ? PageResult.Redirect("/contracts", "err.contract.proposal_gone") : PageResult.Fail(made.Error!);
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
        page.Add(new Toolbar("contracts.search", "/contracts") { SearchValue = _query.Q ?? "", SearchPlaceholderKey = "contracts.search", Keep = [.. ContractsAddress.Pairs(_query).Where(x => x.Name != "q")] });
        Chip State(string state) => new(ContractsAddress.Href(_query with { State = _query.State == state ? null : state }), "contracts.state." + state, _query.State == state);
        page.Add(new Chips("contracts.filter", State("active"), State("ended"), State("income")));
        // without a state the running contracts are the list (by their next payment) and the ended ones sit in a closed fold below it; "Beendet" shows only them, as a plain list
        IReadOnlyList<ContractRow> items = [.. (_query.State is null ? _view.Items.Where(c => !c.Ended) : _view.Items).OrderBy(c => c.NextDay ?? DateOnly.MaxValue)];
        var ended = _query.State is null ? [.. _view.Items.Where(c => c.Ended)] : (IReadOnlyList<ContractRow>)[];
        // what needs the person: the proposals, the price changes and the deadlines of the next 60 days
        List<IComponent> needs = [];
        if (_write && _view.Proposals.Count > 0) needs.Add(new FoldCard("contract.proposals", new ProposalList(_view.Proposals)) { Open = true, SubKey = null, Lead = null });
        if (_write && _view.PriceChanges.Count > 0) needs.Add(new FoldCard("contract.price_changes", new PriceChangeList(_view.PriceChanges)) { Open = true });
        var due = _view.Items.Where(c => !c.Ended && c.CancelBy is { } by && by.DayNumber - _today.DayNumber <= 60).OrderBy(c => c.CancelBy).ToList();
        if (due.Count > 0) needs.Add(new ContractList(due, _today, "contract.deadlines"));
        List<IComponent> list = [];
        if (items.Count == 0 && ended.Count == 0 && _view.Shared.Count == 0)
            list.Add((_query with { Group = null }) == new ContractsQuery() ? new EmptyState(Ic.Clock, "contracts.empty.title", "contracts.empty.text", _write ? "/contracts/new" : null, "contract.new") : new EmptyState(Ic.Search, "contracts.none_here"));
        else
        {
            if (_view.Groups.Count > 0) list.AddRange(_view.Groups.Select(Group)); else list.Add(new ContractList(items, _today));
            if (ended.Count > 0)
                list.Add(new Piece((ref Html w) =>
                {
                    var title = w.Plain("contracts.ended_fold").Replace("{n}", ended.Count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                    new FoldCard("contracts.ended_fold", new ContractList(ended, _today)) { TitleText = title, Open = false }.Write(ref w);
                }));
        }
        if (_view.Shared.Count > 0) list.Add(new SharedContracts(_view.Shared));
        List<(int, IComponent)> panels = [];
        if (needs.Count > 0) panels.Add((1, new Column([.. needs])));
        panels.Add((needs.Count > 0 && _view.Summary.Count > 0 ? 1 : 2, new Column([.. list])));
        if (_view.Summary.Count > 0) panels.Add((1, new Card("contract.numbers", new Piece((ref Html w) => Strip(w).Write(ref w)))));
        page.Add(new PanelRow([.. panels]));
        if (_write)
            page.Add(new ActionBar(null, null, [.. _view.Items.Count > 1 ? new IComponent[] { new LinkButton("/contracts/merge", "contract.merge", ButtonKind.Tonal) { IconName = Ic.List } } : [], new LinkButton("/contracts/new", "contract.new_short", ButtonKind.Primary) { IconName = Ic.Plus }]));
    }

    /// <summary>One group of the list: its name (a band, a rhythm, a category or an account) and what its payments out and in come to.</summary>
    private IComponent Group(ContractGroup g)
    {
        var rows = _view.Items.ToDictionary(c => c.Id);
        return new Piece((ref Html h) =>
        {
            var title = g.Name ?? GroupName(h, _query.Group!, g.Key);
            var sums = new List<string>();
            foreach (var s in g.Sums) sums.Add(PlanText.Money(h, PlanText.Signed(s.Direction, _query.Group == ContractGroups.Due ? s.Amount : _query.Group == ContractGroups.Year ? s.PerYear : s.PerMonth), s.Currency));
            var text = string.Join(" · ", sums);
            new FoldCard("contracts.group", new ContractList([.. g.Ids.Select(id => rows[id])], _today))
                { TitleText = title, SubText = _query.Group == ContractGroups.Due ? text : h.Plain(_query.Group == ContractGroups.Year ? "contracts.group.a_year" : "contracts.group.a_month").Replace("{amount}", text, StringComparison.Ordinal), Open = true }.Write(ref h);
        });
    }

    private static string GroupName(in Html h, string kind, string key)
    {
        if (key == ContractGroups.None) return h.Plain("contracts.group." + kind + ".none");
        switch (kind)
        {
            case ContractGroups.Due: return h.Plain("contracts.group.due." + key);
            case ContractGroups.Cycle: { var p = key.Split(':'); return PlanText.CycleWords(h, p[0], int.Parse(p[1], CultureInfo.InvariantCulture)); }
            default:
            {
                // "0-10" is "unter 10", "250-" is "ab 250"
                var (from, to) = (key[..key.IndexOf('-')], key[(key.IndexOf('-') + 1)..]);
                return from == "0" ? h.Plain("contracts.group.below").Replace("{to}", to, StringComparison.Ordinal)
                    : to.Length == 0 ? h.Plain("contracts.group.from").Replace("{from}", from, StringComparison.Ordinal)
                    : h.Plain("contracts.group.between").Replace("{from}", from, StringComparison.Ordinal).Replace("{to}", to, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>Parts one under the other with the page's spaces.</summary>
    private sealed class Column(params IComponent[] items) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("stack"u8);
            foreach (var i in items) i.Write(ref h);
            h.Close(Tag.Div);
        }
    }

    private NumberStrip Strip(in Html h)
    {
        // the fixed costs per currency, never added across currencies (a missing rate is no 1:1); two currencies fit the four boxes of the strip
        var boxes = new List<NumberBox>();
        foreach (var s in _view.Summary.Take(2))
        {
            boxes.Add(new NumberBox("clock", PlanText.Money(h, PlanText.Num(s.PerMonth), s.Currency), "contract.per_month"));
            boxes.Add(new NumberBox("clock", PlanText.Money(h, PlanText.Num(s.PerYear), s.Currency), "contract.per_year"));
        }
        return new NumberStrip("contract.numbers", [.. boxes]);
    }
}

/// <summary>The contracts as rows of one card: the round mark, the name, the rhythm and the next payment with the marks that need a look, and the amount of one payment (a payment that comes in with a plus).</summary>
internal sealed class ContractList(IReadOnlyList<ContractRow> items, DateOnly today, string? titleKey = null) : IComponent
{
    public void Write(ref Html h)
    {
        if (items.Count == 0) return;
        new Card(titleKey, new RowList(items.Select(Row))) { Flush = titleKey is null }.Write(ref h);
    }

    private ListRow Row(ContractRow c) => new(
        new Piece((ref Html h) => PlanText.Mark(ref h, c.Name, c.Id, "clock")), new Text(c.Name),
        new Piece((ref Html h) =>
        {
            var first = true;
            PlanText.Dot(ref h, ref first); PlanText.Cycle(ref h, c.Cycle, c.Interval);
            if (c.NextDay is { } next) { PlanText.Dot(ref h, ref first); h.T("contract.next", "day", PlanText.Day(next)); }
            if (c.CancelBy is { } by && by.DayNumber - today.DayNumber <= 60) { PlanText.Dot(ref h, ref first); h.T("contract.cancel_by", "day", PlanText.Day(by)); }
            if (c.MissingSince is not null) { PlanText.Dot(ref h, ref first); h.T("contract.missing"); }
            if (c.CancelState == "confirmed") { PlanText.Dot(ref h, ref first); h.T("contract.cancelled"); }
            if (!c.CountsAsFixedCost) { PlanText.Dot(ref h, ref first); h.T("contract.not_fixed"); }
            if (c.Ended) { PlanText.Dot(ref h, ref first); h.T("contract.ended"); }
        }),
        [new Piece((ref Html h) => MoneyText.Write(ref h, PlanText.Signed(c.Direction, c.Amount), c.Currency, plusSign: true))]) { Href = "/contracts/" + c.Id.ToString("D") };      // "Ist ein Kredit" sits on the contract's page: a menu inside the row's link would be split by the browser
}

/// <summary>What detection found: a tile each with the name, the rhythm, the amount, the number of payments and a word for how sure it is (never a percentage), and "Anlegen" or "Nein".</summary>
internal sealed class ProposalList(IReadOnlyList<ProposalDto> items) : IComponent
{
    /// <summary>The fields that name a proposal in a request (the list posts them, the dialogs and the proposal's own page carry them in the address).</summary>
    internal static (string, string)[] Fields(ProposalDto p) =>
        [("providerKey", p.ProviderKey), ("currency", p.Currency), ("direction", p.Direction), ("cycle", p.Cycle), ("interval", p.Interval.ToString(CultureInfo.InvariantCulture)), ("amount", p.Amount)];

    internal static string Query(ProposalDto p) => string.Join('&', Fields(p).Select(f => Uri.EscapeDataString(f.Item1) + "=" + Uri.EscapeDataString(f.Item2)));

    public void Write(ref Html h) => new RowList(items.Select(p => new ListRow(
        // the name is the link to the proposal's page: the whole row cannot be one, it holds forms and a menu (a link around them splits the menu in the browser)
        new Piece((ref Html w) => PlanText.Mark(ref w, p.Name, Guid.Empty, "clock")), new Piece((ref Html w) => { w.Open(Tag.A); w.Set(Attr.Href, "/contracts/proposal/view?" + Query(p)); w.Text(p.Name); w.Close(Tag.A); }),
        new Piece((ref Html w) => { PlanText.Cycle(ref w, p.Cycle, p.Interval); w.Text(" · "); w.Plural("contract.proposal_payments", p.Payments); w.Text(" · "); w.T(p.Sure ? "contract.sure" : "contract.likely"); }),
        new Piece((ref Html w) => MoneyText.Write(ref w, PlanText.Signed(p.Direction, p.Amount), p.Currency, plusSign: true)),
        new Piece((ref Html w) =>
        {
            var fields = Fields(p);
            w.Open(Tag.Span); w.Class("row-end"u8);
            PostButton.Write(ref w, "/contracts", "contract.proposal_yes", ButtonKind.Tonal, null, false, [("do", "accept"), .. fields]);
            PostButton.Write(ref w, "/contracts", "contract.proposal_no", ButtonKind.Quiet, null, false, [("do", "dismiss"), ("providerKey", p.ProviderKey), ("currency", p.Currency), ("amount", p.Amount)]);
            // the less common answers sit behind the row's "⋮" at every width: four buttons would not fit a phone
            var query = Query(p);
            new Menu("contract.proposal_more",
                MenuItem.Link("contract.proposal_ended", "/contracts/proposal?do=ended&" + query, Ic.Pause, dialog: true),
                MenuItem.Link("contract.proposal_same", "/contracts/proposal?do=same&" + query, Ic.List, dialog: true)).Write(ref w);
            w.Close(Tag.Span);
        })))).Write(ref h);
}

/// <summary>"Streaming Beispiel: 9,99 € → 11,99 € (+20 %)" with "Übernehmen" and "Ignorieren".</summary>
internal sealed class PriceChangeList(IReadOnlyList<PriceChangeRow> items) : IComponent
{
    /// <summary>The fields that name a proposal in a request (the list posts them, the dialogs and the proposal's own page carry them in the address).</summary>
    internal static (string, string)[] Fields(ProposalDto p) =>
        [("providerKey", p.ProviderKey), ("currency", p.Currency), ("direction", p.Direction), ("cycle", p.Cycle), ("interval", p.Interval.ToString(CultureInfo.InvariantCulture)), ("amount", p.Amount)];

    internal static string Query(ProposalDto p) => string.Join('&', Fields(p).Select(f => Uri.EscapeDataString(f.Item1) + "=" + Uri.EscapeDataString(f.Item2)));

    public void Write(ref Html h) => new RowList(items.Select(p => new ListRow(
        new Piece((ref Html w) => PlanText.Mark(ref w, p.ContractName, p.ContractId, "clock")), new Link("/contracts/" + p.ContractId.ToString("D"), new Text(p.ContractName)),
        new Piece((ref Html w) => w.T("contract.price_change", ("from", PlanText.Money(w, PlanText.Num(p.OldAmount), p.Currency)), ("to", PlanText.Money(w, PlanText.Num(p.NewAmount), p.Currency)), ("change", PlanText.PriceChange(w, p.Percent)))),
        new Piece((ref Html w) =>
        {
            w.Open(Tag.Span); w.Class("row-end"u8);
            PostButton.Write(ref w, "/contracts", "contract.price_yes", ButtonKind.Tonal, null, false, [("do", "price_confirm"), ("id", p.Id.ToString())]);
            PostButton.Write(ref w, "/contracts", "contract.price_no", ButtonKind.Quiet, null, false, [("do", "price_ignore"), ("id", p.Id.ToString())]);
            w.Close(Tag.Span);
        })))).Write(ref h);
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
        c.Visibility == "full" && c.Amount is { } amount && c.Currency is { } currency ? [new Piece((ref Html w) => MoneyText.Write(ref w, PlanText.Signed(c.Direction ?? "expense", amount), currency, plusSign: true))] : [])))) { SubText = items.Count.ToString(CultureInfo.InvariantCulture), Open = true }.Write(ref h);
}
