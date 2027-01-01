using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Depot;
using Finance.Jobs;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The form of a trade and its translation to the request of the service. The security is chosen from the person's own or named by an ISIN (a new one is made); a type without a security leaves both out.</summary>
internal static class TradeForm
{
    // the server runs without culture data (globalization-invariant), so "de-DE" cannot be made (it answered 500): the German comma is set by hand
    private static readonly NumberFormatInfo CommaFormat = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "" };

    /// <summary>A number as the trade form shows it: the German comma, no grouping, without the culture data of the machine.</summary>
    internal static string Comma(decimal x, string format) => x.ToString(format, CommaFormat);

    /// <summary>What folds away; it opens by itself when a save refused something in it.</summary>
    private static readonly string[] Folded = ["fees", "taxes", "currency", "note"];

    public static IComponent[] Fields(FormState state, IReadOnlyList<SecurityDto> securities, string currency, TradeDto? t)
    {
        string Amount(string? x) => x is null ? "" : FormAmount.Show(PlanText.Num(x), currency);
        var choices = new List<Choice> { new("", "trade.new_security") };
        choices.AddRange(securities.Select(s => new Choice(s.Id.ToString("D"), "trade.security", null, SecurityName.Readable(s.Name))));
        return
        [
            new FormSelect("type", "trade.type", state, [.. TradeTypes.All.Select(x => new Choice(x, "trade.type." + x))], t?.Type ?? "buy") { Dropdown = true },
            new FormSelect("securityId", "trade.security", state, [.. choices], t?.SecurityId?.ToString("D") ?? "") { Dropdown = true },
            // only a security that is not there yet needs these two
            new FormWide(new ShownWhen(state, "securityId", [""], new FormGrid(
                new FormControl("isin", "trade.isin", state, ControlKind.Text, 12, "").Raw("characters").Hint("trade.isin_hint"),
                new FormControl("name", "trade.name", state, ControlKind.Text, 200, "")))),
            new FormControl("day", "trade.day", state, ControlKind.Date, start: t?.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "").Required(),
            new FormControl("quantity", "trade.quantity", state, ControlKind.Text, 30, t?.Quantity is { } q ? Comma(PlanText.Num(q), "0.########") : "").Hints("off", "decimal").Hint("trade.split_hint"),
            new AmountField("price", "trade.price", state, currency, t?.Price is { } p ? Comma(PlanText.Num(p), "0.######") : ""),
            new AmountField("amount", "trade.amount", state, currency, Amount(t?.Amount)) { HintKey = "trade.amount_hint" },
            new FoldCard("form.more_fields", new FormGrid(
                new AmountField("fees", "trade.fees", state, currency, t is null ? "" : Amount(t.Fees)),
                new AmountField("taxes", "trade.taxes", state, currency, t is null ? "" : Amount(t.Taxes)),
                AmountField.Currency("currency", "trade.currency", state, [], t?.Currency ?? currency),
                new FormControl("note", "trade.note", state, ControlKind.Text, 500, t?.Note ?? ""))) { SubKey = "trade.more_sub", Open = Folded.Any(f => state.Error(f) is not null) },
        ];
    }

    public static TradeRequest Read(FormData f, out string? wrongField)
    {
        var currency = f.Get("currency").Trim().ToUpperInvariant();
        string? bad = null;
        decimal? Number(string name, string unit)
        {
            if (f.Get(name).Trim().Length == 0) return null;
            var read = FormAmount.Read(f.Get(name), unit, out var wrong);
            if (wrong) bad ??= name;
            return read;
        }
        var id = Guid.TryParse(f.Get("securityId"), out var s) ? s : (Guid?)null;
        var request = new TradeRequest(id, f.Get("isin"), null, f.Get("name"), f.Get("type"), PlanText.ReadDay(f.Get("day")), Number("quantity", "XXX"), Number("price", "XXX"),
            Number("amount", currency), Number("fees", currency), Number("taxes", currency), currency, null, f.Get("note"));
        wrongField = bad;
        return request;
    }
}

/// <summary>A trade the person says happened (a dialog page, no money moves).</summary>
[Page("/wealth/depots/{id:guid}/trades/new", FinanzenHost.Perm.Write)]
[Budget(Trips = 12)]    // the depot's reads are stopgap wrappers over stores with their own connections (M7)
public sealed class TradeNewPage(ReadDepot depot, ReadSecurities securities, AddTrade add) : Page
{
    private DepotView _depot = null!;
    private IReadOnlyList<SecurityDto> _securities = [];

    public override async ValueTask Load(PageContext c)
    {
        var d = await c.Run(depot, new DepotQuery(c.RouteGuid("id") ?? Guid.Empty));
        var s = await c.Run(securities, new None());
        if (!d.Ok || !s.Ok) { c.Fail((d.Error ?? s.Error)!); return; }
        (_depot, _securities) = (d.Value, s.Value);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var request = TradeForm.Read(form, out var wrongField);
        var made = await c.Run(add, new TradeAdd(c.RouteGuid("id") ?? Guid.Empty, request));
        if (made.Ok) return PageResult.Redirect(DepotPage.Address(c.RouteGuid("id")), "trade.added");
        return PageResult.From(wrongField is { } field ? FormAmount.Wrong(made.Error!, field) : made.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        page.Title("trade.new").AddDialog(new DialogCard("trade.new", DepotPage.Address(_depot.AccountId), [new Form($"/wealth/depots/{_depot.AccountId:D}/trades/new", new FormGrid(TradeForm.Fields(Form, _securities, _depot.Currency, null))) { Id = id }], [],
            [new LinkButton(DepotPage.Address(_depot.AccountId), "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>Change a trade. A trade made from a booking stays a buy (the service says so).</summary>
[Page("/wealth/depots/{id:guid}/trades/{tid:guid}", FinanzenHost.Perm.Write)]
[Budget(Trips = 12)]
public sealed class TradeEditPage(ReadTrade read, ReadSecurities securities, UpdateTrade update) : Page
{
    private TradeDto _trade = null!;
    private IReadOnlyList<SecurityDto> _securities = [];

    public override async ValueTask Load(PageContext c)
    {
        var t = await c.Run(read, new TradeRef(c.RouteGuid("id") ?? Guid.Empty, c.RouteGuid("tid") ?? Guid.Empty));
        var s = await c.Run(securities, new None());
        if (!t.Ok || !s.Ok) { c.Fail((t.Error ?? s.Error)!); return; }
        (_trade, _securities) = (t.Value, s.Value);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var request = TradeForm.Read(form, out var wrongField);
        var done = await c.Run(update, new TradeUpdate(c.RouteGuid("id") ?? Guid.Empty, c.RouteGuid("tid") ?? Guid.Empty, request));
        if (done.Ok) return PageResult.Redirect(DepotPage.Address(c.RouteGuid("id")), "trade.saved");
        return PageResult.From(wrongField is { } field ? FormAmount.Wrong(done.Error!, field) : done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var address = $"/wealth/depots/{_trade.AccountId:D}/trades/{_trade.Id:D}";
        page.Title("trade.edit").AddDialog(new DialogCard("trade.edit", DepotPage.Address(_trade.AccountId), [new Form(address, new FormGrid(TradeForm.Fields(Form, _securities, _trade.Currency, _trade))) { Id = id }],
            [new LinkButton(address + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton(DepotPage.Address(_trade.AccountId), "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>Delete a trade (asks first). Taking out a buy that a later sale needs is refused with its reason.</summary>
[Page("/wealth/depots/{id:guid}/trades/{tid:guid}/delete", FinanzenHost.Perm.Write)]
[Budget(Trips = 12)]
public sealed class TradeDeletePage(ReadTrade read, DeleteTrade delete) : Page
{
    private TradeDto _trade = null!;

    public override async ValueTask Load(PageContext c)
    {
        var t = await c.Run(read, new TradeRef(c.RouteGuid("id") ?? Guid.Empty, c.RouteGuid("tid") ?? Guid.Empty));
        if (!t.Ok) { c.Fail(t.Error!); return; }
        _trade = t.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new TradeRef(c.RouteGuid("id") ?? Guid.Empty, c.RouteGuid("tid") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect(DepotPage.Address(c.RouteGuid("id")), "trade.deleted") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("trade.delete_title").AddDialog(new Confirm("trade.delete_title", "trade.delete_text", "day", PlanText.Day(_trade.Day), "common.delete",
            $"/wealth/depots/{_trade.AccountId:D}/trades/{_trade.Id:D}/delete", $"/wealth/depots/{_trade.AccountId:D}/trades/{_trade.Id:D}") { IconName = Ic.Trash });
}

/// <summary>The pieces of a purchase the booking suggests when the booking does not say them: the person enters them and the trade is made.</summary>
[Page("/wealth/depots/{id:guid}/proposals/{booking:guid}", FinanzenHost.Perm.Write)]
[Budget(Trips = 12)]
public sealed class ProposalQuantityPage(ReadProposals read, AcceptProposals accept) : Page
{
    private ProposalView _proposal = null!;
    private Guid _account;

    public override async ValueTask Load(PageContext c)
    {
        _account = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new ById(_account));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        if (r.Value.Items.FirstOrDefault(p => p.BookingId == c.RouteGuid("booking")) is not { } found) { c.Fail(Error.NotFound()); return; }
        _proposal = found;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var quantity = FormAmount.Read(form.Get("quantity"), "XXX", out var wrong);
        var done = await c.Run(accept, new ProposalsAccept(c.RouteGuid("id") ?? Guid.Empty, [new AcceptItem(c.RouteGuid("booking"), quantity)]));
        if (done.Ok) return PageResult.Redirect(DepotPage.Address(c.RouteGuid("id")), "depot.accepted");
        return PageResult.From(wrong ? FormAmount.Wrong(done.Error!, "quantity") : done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        page.Title("depot.accept").AddDialog(new DialogCard("depot.accept", DepotPage.Address(_account), [
                new Notice("", new Text(SecurityName.Readable(_proposal.SecurityName) + " · " + PlanText.Day(_proposal.Day) + " · " + _proposal.Text)),
                new Form($"/wealth/depots/{_account:D}/proposals/{_proposal.BookingId:D}", [new FormControl("quantity", "trade.quantity", Form, ControlKind.Text, 30, "").Required().Autofocus().Hints("off", "decimal")]) { Id = id }], [],
            [new LinkButton(DepotPage.Address(_account), "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("depot.accept", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
    }

}

/// <summary>"Kurse aktualisieren": starts the job of the registry that asks the price source and shows its live panel (every wait shows its progress, every end is visible). Without a job in the address it asks first.</summary>
[Page("/wealth/prices", FinanzenHost.Perm.Write)]
public sealed class PricesPage(ReadJob readJob, StartPriceRefresh start) : Page
{
    private Guid? _job;
    private JobView? _view;

    public override async ValueTask Load(PageContext c)
    {
        _job = c.QueryGuid("job");
        if (_job is { } id && await c.Run(readJob, new ById(id)) is { Ok: true } r) _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var started = await c.Run(start, new None());
        return started.Ok ? PageResult.Redirect("/wealth/prices?job=" + started.Value.ToString("D")) : PageResult.Fail(started.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("depot.refresh");
        if (_job is { } id) { page.Add(JobAddress.Region(id, _view, "/wealth", "/wealth/prices")); return; }
        const string form = "dialog-form";
        page.AddDialog(new DialogCard("depot.refresh", "/wealth", [new Notice("", new T("depot.refresh_text")), new Form("/wealth/prices", []) { Id = form }], [],
            [new LinkButton("/wealth", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("depot.refresh", ButtonKind.Primary) { IconName = Ic.Refresh, FormId = form }], 'm'));
    }
}
