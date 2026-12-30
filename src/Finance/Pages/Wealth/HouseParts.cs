using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;
using Finance.Wealth;

namespace Finance.Pages;

/// <summary>A small card of the figures under the rows of a property's part (the look of "Eckdaten").</summary>
internal sealed class HouseSum(IEnumerable<(string Key, IComponent? Value)> facts) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("vc-price"u8);
        new ResultFacts(facts).Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>The parts only a property has (ARCHITECTURE 15.13): what it costs, what of it is the person's own, what it brings. A sum leads to the overview of exactly its bookings where there is such an address.</summary>
internal static class HouseParts
{
    // a contract counts with all its bookings, on whatever account; a loan's payment as the analysis counts it (its interest)
    private static string Overview(HouseFigures f, Guid contract, bool loan = false) =>
        BookingsAddress.Href("/overview", new BookingsQuery(From: f.From, To: f.To, ContractId: contract, Counted: loan));

    private static IComponent Money(decimal amount, string currency, string? href = null) => new Piece((ref Html h) =>
    {
        if (href is not null) { h.Open(Tag.A); h.Set(Attr.Href, href); }
        h.Text(PlanText.Money(h, amount, currency));
        if (href is not null) h.Close(Tag.A);
    });

    private static IComponent Percent(decimal value) => new Piece((ref Html h) => h.Text(PlanText.Number(h.Texts.Language == "de", value, "0.##").Replace('-', '−') + " %"));

    private static Muted Since(DateOnly day) => new(new Piece((ref Html h) =>
        h.T("house.since", ("month", h.Plain("analysis.month" + day.Month.ToString(CultureInfo.InvariantCulture))), ("year", day.Year.ToString(CultureInfo.InvariantCulture)))));

    private static Muted Named(string key, string name) => new(new Piece((ref Html h) => h.T(key, "name", name)));

    private static ResultRow Row(HouseFigures f, HouseLine line, string currency, IComponent title, IComponent sign, string href) => new(sign, title,
        new Piece((ref Html h) =>
        {
            if (line.Amount is null) { h.T(line.OtherCurrency ? "house.other_currency" : "house.nothing"); return; }
            if (line.Since is { } since) Since(since).Write(ref h); else h.T("house.year");
            if (line.Refunded) { h.Text(" · "); h.T("house.refunded"); }
            if (line.OtherCurrency) { h.Text(" · "); h.T("house.other_currency"); }
        }),
        line.Amount is { } a ? Money(a, currency) : new Text("–"), href);

    private static ResultRow Contract(HouseFigures f, HouseLine line, string currency) =>
        Row(f, line, currency, new Text(line.Name), new Avatar(line.Name) { IconName = Sym.Receipt, Cat = 5, Size = AvatarSize.Tray }, "/contracts/" + line.Id.ToString("D"));

    public static IComponent Costs(AssetRow a, HouseFigures f, HouseData data)
    {
        var currency = a.Currency;
        List<ResultRow> rows = [.. f.Costs.Select(l => Contract(f, l, currency))];
        rows.AddRange(f.Interest.Select(i => Row(f, i.Line, currency, new Piece((ref Html h) => h.T("house.interest_of", "name", i.Name)),
            new Avatar(i.Name) { IconName = Sym.Debt, Cat = 0, Size = AvatarSize.Tray }, Overview(f, i.ContractId, true))));
        List<IComponent> body = [];
        if (rows.Count > 0) body.Add(new ResultRows(rows));
        // one contract in a sum has an address for exactly its bookings; several have none
        var one = f.Costs.Count == 1 && f.Interest.Count == 0 && !f.Costs[0].Refunded ? Overview(f, f.Costs[0].Id) : null;
        var paid = f.Interest.Count == 1 ? Overview(f, f.Interest[0].ContractId, true) : null;
        if (f.CostSum is { } sum)
            body.Add(new HouseSum([("house.sum_year", Money(sum, currency, one)), ("house.sum_month", Money(f.CostMonth!.Value, currency)),
                ("house.principal", f.Interest.Any(i => i.Line.Amount is not null) ? Money(f.Principal, currency, paid) : null)]));
        if (f.Costs.Count == 0) body.Add(new Muted("house.link_costs"));
        foreach (var gap in f.Gaps) body.Add(Named(gap.Key, gap.Name));
        foreach (var name in data.LoanContracts) body.Add(Named("house.loan_contract", name));
        if (a.SharePercent != "100" && rows.Count > 0) body.Add(new Muted("house.as_booked"));
        return new ResultPart("house.costs", [.. body]) { Bare = true, Right = new Text(PlanText.Period(f.From, f.To)) };
    }

    public static IComponent Own(AssetRow a, HouseFigures f)
    {
        var currency = a.Currency;
        List<IComponent> body = [];
        // one year is no course
        if (f.Years.Count > 1)
        {
            var years = f.Years;
            body.Add(new Piece((ref Html h) =>
            {
                var german = h.Texts.Language == "de";
                var points = new Base.Ui.ChartPoint[years.Count];
                for (var i = 0; i < points.Length; i++)
                {
                    var y = years[i];
                    var year = y.Year.ToString(CultureInfo.InvariantCulture);
                    points[i] = new(year, [(double)Math.Max(0, y.Own), (double)Math.Min(y.Debt, y.Value)],
                        year + " · " + h.Plain("house.own") + " " + PlanText.Number(german, y.Percent, "0.#").Replace('-', '−') + " % · " + PlanText.Whole(h, y.Own, currency) + " · " + h.Plain("house.debt") + " " + PlanText.Whole(h, y.Debt, currency));
                }
                new Chart("house-years", [ChartSeries.Keyed("house.own") with { Cat = 5 }, ChartSeries.Keyed("house.debt") with { Cat = 0 }], points)
                {
                    Kind = ChartKind.BarsStacked, Form = PartForm.B, Height = 190, Format = v => PlanText.Number(german, (decimal)v, "#,##0"),
                }.Write(ref h);
            }));
        }
        if (f.Value is { } value && f.Debt is { } debt)
            body.Add(new HouseSum([("house.own_today", Money(value - debt, currency)), ("house.own_percent", f.OwnPercent is { } p ? Percent(p) : null), ("house.debt_today", Money(debt, currency))]));
        if (f.Value is null) body.Add(new Muted("house.need_value"));
        else if (f.Debt is null) body.Add(new Muted("house.need_debt"));
        if (a.Debts.Count == 0) body.Add(new Muted("house.no_loan"));
        if (f.Value is not null && f.Years.Count < 2) body.Add(new Muted("house.no_years"));
        return new ResultPart("house.yours", [.. body]) { Bare = true };
    }

    public static IComponent Earnings(AssetRow a, HouseFigures f)
    {
        var currency = a.Currency;
        List<IComponent> body = [];
        if (f.Income.Count > 0) body.Add(new ResultRows(f.Income.Select(l => Contract(f, l, currency))));
        if (f.IncomeSum is { } sum)
            body.Add(new HouseSum([("house.income_year", Money(sum, currency, f.Income.Count == 1 && !f.Income[0].Refunded ? Overview(f, f.Income[0].Id) : null)), ("house.income_month", Money(f.IncomeMonth!.Value, currency)),
                ("house.left_month", Money(f.LeftMonth!.Value, currency)), ("house.gross", f.Gross is { } g ? Percent(g) : null), ("house.net", f.Net is { } n ? Percent(n) : null)]));
        if (f.IncomeSum is not null) body.Add(new Muted("house.left_hint"));
        if (f.Income.Count == 0) body.Add(new Muted("house.link_income"));
        if (f.Rented)
        {
            if (f.CostOfBuying is null) body.Add(new Muted("house.need_cost"));
            else if (f.Income.Count > 0 && f.Gross is null) body.Add(new Muted("house.need_year"));
            else if (f.Gross is not null && f.Net is null) body.Add(new Muted(f.Costs.Count == 0 ? "house.need_costs" : "house.need_year"));
        }
        return new ResultPart("house.earnings", [.. body]) { Bare = true, Right = new Text(PlanText.Period(f.From, f.To)) };
    }
}

/// <summary>The contracts that are this property's: tick its running costs and what it brings in. The contract a loan is paid by is not offered, its payments come from the loan.</summary>
[Page("/wealth/assets/{id:guid}/contracts", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset are stopgap wrappers over stores with their own connections
public sealed class AssetContractsPage(ReadAsset read, ReadHouseChoices choices, SetAssetContracts set) : Page
{
    private AssetRow _asset = null!;
    private IReadOnlyList<HouseChoice> _choices = [];

    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new ById(id));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        if (r.Value.Kind != "real_estate") { c.Fail(Base.Core.Error.NotFound("asset.not_a_property", "Only a property has contracts.")); return; }
        var list = await c.Run(choices, new ById(id));
        if (!list.Ok) { c.Fail(list.Error!); return; }
        (_asset, _choices) = (r.Value, list.Value);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        // what was ticked, whatever it names: the service refuses a contract that is not the person's or a loan's
        var ticked = form.GetAll("costs").Concat(form.GetAll("income")).Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).ToArray();
        var done = await c.Run(set, new ContractsChange(id, ticked));
        return done.Ok ? PageResult.Redirect("/wealth/assets/" + id, "asset.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/wealth/assets/" + _asset.Id;
        List<IComponent> lists = [];
        foreach (var (name, key, direction) in new[] { ("costs", "house.choose_costs", "expense"), ("income", "house.choose_income", "income") })
        {
            var rows = _choices.Where(x => x.Direction == direction).Select(x => new CheckRow(x.Id.ToString("D"), null, x.Linked, x.Name)).ToArray();
            if (rows.Length > 0) lists.Add(new CheckList(name, key, Form, rows));
        }
        page.Title("asset.contracts").AddDialog(new DialogCard("asset.contracts", back, [new Notice("", new T("house.contracts_hint")),
                lists.Count == 0 ? new EmptyState(Sym.Receipt, "house.contracts_none") : new Form(back + "/contracts", [.. lists]) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, .. lists.Count == 0 ? Array.Empty<IComponent>() : [new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }]], 'm'));
    }
}
