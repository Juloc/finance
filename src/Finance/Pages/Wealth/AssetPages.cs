using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Service;
using Base.Ui;
using Finance.Services;
using Finance.Wealth;

namespace Finance.Pages;

/// <summary>The form of an asset and its translation to the request of the service. The way a value is known is the field <c>valuedHow</c>: a field named "method" would hide the method of its form from the scripts. What only one kind has (<see cref="AssetFacts"/>) is a field each, named <c>fact_&lt;key&gt;</c>; the kind is chosen first and then fixed.</summary>
internal static class AssetForm
{
    public static IComponent[] Fields(FormState state, string kind, AssetRow? a)
    {
        string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        var currency = a?.Currency ?? "EUR";
        List<IComponent> fields =
        [
            new HiddenField("kind", kind),
            new FormControl("name", "asset.name", state, maxLength: 100, start: a?.Name ?? "").Required().Autofocus(),
            AmountField.Currency("currency", "asset.currency", state, [], currency),
            new FormControl("sharePercent", "asset.share", state, ControlKind.Text, 8, a?.SharePercent ?? "100").Hints("off", "decimal").Hint("asset.share_hint"),
        ];
        string Start(string key) => a is not null && a.Facts.TryGetProperty(key, out var f) ? (f.ValueKind == JsonValueKind.Number ? f.GetDecimal().ToString(CultureInfo.InvariantCulture).Replace('.', ',') : f.GetString() ?? "") : "";
        foreach (var (key, type) in AssetFacts.Of(kind))
        {
            if (key == "purchaseCosts") continue;      // an amount: it stands after the price
            var start = Start(key);
            if (key == "usage")
            {
                // what was written before the choice stays a choice of its own, so saving never loses it
                var old = start.Length > 0 && !AssetFacts.Usages.Contains(start);
                fields.Add(new FormSelect("fact_usage", WealthText.FactKey(key), state,
                    [new Choice("", "asset.usage.none"), .. AssetFacts.Usages.Select(u => new Choice(u, "asset.usage." + u)), .. old ? [new Choice(start, "asset.usage.none", Text: start)] : Array.Empty<Choice>()], start) { Dropdown = true });
                continue;
            }
            fields.Add(new FormControl("fact_" + key, WealthText.FactKey(key), state, type switch { FactType.Number => ControlKind.Text, FactType.Day => ControlKind.Date, _ => ControlKind.Text }, 100, start));
        }
        fields.Add(new FormControl("acquiredOn", "asset.acquired_on", state, ControlKind.Date, start: Day(a?.AcquiredOn)));
        fields.Add(new AmountField("purchasePrice", "asset.purchase_price", state, currency, a?.PurchasePrice is { } p ? FormAmount.Show(PlanText.Num(p), currency) : ""));
        if (AssetFacts.Of(kind).Any(f => f.Key == "purchaseCosts"))
        {
            var costs = a is not null && a.Facts.TryGetProperty("purchaseCosts", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetDecimal().ToString(CultureInfo.InvariantCulture) : null;
            fields.Add(new AmountField("fact_purchaseCosts", WealthText.FactKey("purchaseCosts"), state, currency, costs is null ? "" : FormAmount.Show(PlanText.Num(costs), currency)) { HintKey = "asset.purchase_costs_hint" });
        }
        if (a is null)
        {
            fields.Add(new AmountField("amount", "asset.first_value", state, currency) { HintKey = "asset.first_value_hint" });
            fields.Add(new FormControl("valuedOn", "asset.valued_on", state, ControlKind.Date, start: "").Hint("asset.valued_on_hint"));
            fields.Add(new FormSelect("valuedHow", "asset.method", state, [.. AssetStore.Methods.Select(m => new Choice(m, "asset.method." + m))], "manual") { Dropdown = true });
        }
        fields.Add(new FormControl("note", "asset.note", state, ControlKind.Text, 500, a?.Note ?? ""));
        return [.. fields];
    }

    public static AssetRequest Read(FormData f, bool first, out string? wrongField)
    {
        var currency = f.Get("currency").Trim().ToUpperInvariant();
        string? bad = null;
        decimal? Money(string name)
        {
            var read = FormAmount.Read(f.Get(name), currency, out var wrong);
            if (wrong) bad ??= name;
            return read;
        }
        var kind = f.Get("kind");
        var facts = new JsonObject();
        foreach (var (key, type) in AssetFacts.Of(kind))
        {
            var text = f.Get("fact_" + key).Trim();
            if (text.Length == 0) continue;
            if (key == "purchaseCosts") { if (Money("fact_" + key) is { } amount) facts[key] = amount; }
            else if (type == FactType.Number) { if (PlainNumber.Quantity(text, out var notNumber) is { } n && !notNumber) facts[key] = n; else bad ??= "fact_" + key; }
            else facts[key] = text;
        }
        var share = f.Get("sharePercent").Trim();
        bool badShare = false;
        decimal? sharePercent = share.Length == 0 ? 100m : PlainNumber.Rate(share, out badShare);
        if (share.Length > 0 && (badShare || sharePercent is null)) bad ??= "sharePercent";
        var request = new AssetRequest(f.Get("name"), kind, currency, sharePercent, null, PlanText.ReadDay(f.Get("acquiredOn")), Money("purchasePrice"),
            JsonSerializer.SerializeToElement(facts), f.Get("note"), first ? Money("amount") : null, first ? PlanText.ReadDay(f.Get("valuedOn")) : null, first ? f.Get("valuedHow") : null);
        wrongField = bad;
        return request;
    }
}

/// <summary>What is new on Vermögen: the kind of a thing of value, or a loan (its own form). For a thing the kind comes first (its facts are different); the form for it follows on the same address.</summary>
[Page("/wealth/assets/new", FinanzenHost.Perm.Write)]
public sealed class AssetNewPage(CreateAsset create) : Page
{
    private string? _kind;

    public override ValueTask Load(PageContext c)
    {
        _kind = c.Query("kind") is { } k && AssetFacts.Kinds.Contains(k) ? k : null;
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var request = AssetForm.Read(form, true, out var wrongField);
        if (wrongField is { } refused) return PageResult.From(FormAmount.Refused(refused));
        var made = await c.Run(create, request);
        if (made.Ok) return PageResult.Redirect("/wealth/assets/" + made.Value, "asset.added");
        return PageResult.From(made.Error!);
    }

    public override void Define(PageBody page)
    {
        if (_kind is null)
        {
            var kinds = AssetFacts.Kinds.Select(k => new ListRow(new Lead(WealthText.KindIcon(k)), new T("asset.kind." + k), null, []) { Href = "/wealth/assets/new?kind=" + k });
            var loan = new ListRow(new Lead(Sym.Debt), new T("asset.new_loan"), null, []) { Href = "/wealth/loans/new" };
            page.Title("wealth.add_title").AddDialog(new DialogCard("wealth.add_title", "/wealth", [new RowList([.. kinds, loan]) { Variant = ListVariant.Tray, Two = true }], [],
                [new LinkButton("/wealth", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }], 'm'));
            return;
        }
        const string id = "dialog-form";
        page.Title("asset.new").AddDialog(new DialogCard("asset.new", "/wealth", [new Form("/wealth/assets/new?kind=" + _kind, new FormGrid(AssetForm.Fields(Form, _kind, null))) { Id = id }], [],
            [new LinkButton("/wealth/assets/new", "common.back", ButtonKind.Quiet) { IconName = Ic.Left }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>
/// One asset, to read: the head (its value, what it gained since it was bought, the equity when there are loans on it), the line of its value, the values it has had, the loans against it and what was entered.
/// "Bearbeiten" opens the form as a window (<see cref="AssetEditPage"/>).
/// </summary>
[Page("/wealth/assets/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class AssetPage(ReadAsset read, ReadHouse house, SetThingCounts counts, TimeProvider time) : Page
{
    private AssetRow _asset = null!;
    private bool _write;
    private DateOnly _today;
    private HouseData? _house;
    private HouseFigures? _figures;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _asset = r.Value;
        if (_asset.Kind != "real_estate") return;
        var h = await c.Run(house, new ById(_asset.Id));
        if (!h.Ok) { c.Fail(h.Error!); return; }
        (_house, _figures) = (h.Value, HouseFigures.Of(_asset, h.Value, _today));
    }

    /// <summary>The switch "Zählt zum Vermögen", a row of its own: it saves at once.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(counts, new ThingCount(SetThingCounts.Asset, id, form.Get("active") == "1"));
        return done.Ok ? PageResult.Redirect("/wealth/assets/" + id, "common.saved") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var here = "/wealth/assets/" + _asset.Id;
        page.TitleOf(_asset.Name).Back("/wealth").HeadUnseen();
        page.Add(_figures is { } f
            ? new ResultScreen(Head(), [.. Course(), HouseParts.Own(_asset, f), .. Loans()], [HouseParts.Costs(_asset, f, _house!), .. Earnings(f)], [Counts(), Facts(), .. History(here)])
            : new ResultScreen(Head(), [.. Course(), .. Loans()], [.. History(here)], [Counts(), Facts()]));
        if (_write) page.Add(new ActionBar(null, null, [
            new LinkButton(here + "/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true },
            new LinkButton(here + "/value", "asset.add_value", ButtonKind.Quiet) { IconName = Ic.Plus, Dialog = true },
            new LinkButton(here + "/debts", "asset.loans", ButtonKind.Quiet) { IconName = Sym.Debt, Dialog = true },
            .. _figures is null ? Array.Empty<LinkButton>() : [new LinkButton(here + "/contracts", "asset.contracts", ButtonKind.Quiet) { IconName = Sym.Receipt, Dialog = true }],
            new LinkButton(here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }]) { Pill = true });
    }

    private Piece Whole(decimal value) => new((ref Html w) => w.Text(PlanText.Whole(w, value, _asset.Currency)));

    private ResultHead Head()
    {
        var a = _asset;
        List<ResultFigure> figures = [new("asset.value", a.Value is { } v ? Whole(PlanText.Num(v.Counted)) : new Text("–"), new Piece((ref Html w) =>
        {
            if (a.Value is not { } value) { w.T("asset.no_value_short"); return; }
            w.T("asset.valued_at", "day", PlanText.Day(value.ValuedOn));
            if (value.Stale) { w.Text(" · "); w.T("asset.stale"); }
        }))];
        // a property with its side costs entered is measured against price and side costs, and says so
        var withSide = _figures?.Gain is { WithSideCosts: true };
        var since = _figures?.Gain is { } g ? (g.Amount, g.Percent) : AssetCourse.SinceBought(a);
        if (since is { } gain)
            figures.Add(new("asset.since_bought", new Piece((ref Html w) => w.Text((gain.Amount > 0 ? "+" : "") + PlanText.Whole(w, gain.Amount, a.Currency))),
                new Piece((ref Html w) =>
                {
                    w.Text((gain.Percent > 0 ? "+" : gain.Percent < 0 ? "−" : "") + PlanText.Number(w.Texts.Language == "de", Math.Abs(gain.Percent), "0.#") + " %");
                    if (withSide) { w.Text(" · "); w.T("house.with_side_costs"); }
                })));
        var ownPercent = _figures?.OwnPercent;
        if (a.Equity is { } equity) figures.Add(new("asset.equity_label", Whole(PlanText.Num(equity)), ownPercent is { } own
            ? new Piece((ref Html w) => w.T("house.own_under", "n", PlanText.Number(w.Texts.Language == "de", own, "0.#").Replace('-', '−')))
            : new T("asset.equity_under")));
        return new ResultHead(new Avatar(a.Name) { IconName = WealthText.KindIcon(a.Kind), Cat = 5, Size = AvatarSize.PageHead }, a.Name, new T("asset.kind." + a.Kind), [.. figures]);
    }

    /// <summary>What a property brings, when it is rented or brings money in.</summary>
    private List<IComponent> Earnings(HouseFigures f) => f.Rented || f.Income.Count > 0 ? [HouseParts.Earnings(_asset, f)] : [];

    /// <summary>The line of the value; a single day is no line.</summary>
    private List<IComponent> Course()
    {
        var points = AssetCourse.Of(_asset, _today);
        if (points.Count < 2) return [];
        List<IComponent> body = [new PlanChart([.. points.Select(p => new ChartPoint(p.Day, (double)p.Amount, null, p.Computed))], int.MaxValue, points[0].Day, null, _asset.Currency, "asset.course", true,
            new("asset.chart_summary", ("pc-sw-line", "asset.chart_valued"), ("pc-sw-faint", "asset.chart_computed"))) { Cat = 5, NoLegend = true }];
        return [new ResultPart("asset.course", [.. body])];
    }

    /// <summary>The values it has had, the newest first, each of the person's share as the head has it.</summary>
    private List<IComponent> History(string here)
    {
        if (_asset.Valuations is not { Count: > 0 } values) return [new ResultPart("asset.history", new Muted("asset.no_value"))];
        var part = _asset.SharePercent != "100";
        return [new ResultPart("asset.history", new ResultRows(values.OrderByDescending(v => v.ValuedOn).ThenByDescending(v => v.RecordedAt).Select(v => new ResultRow(null, new Text(PlanText.Day(v.ValuedOn)),
            new Piece((ref Html w) =>
            {
                w.T("asset.method." + v.Method);
                if (part) { w.Text(" · "); w.T("asset.whole", "amount", PlanText.Whole(w, PlanText.Num(v.Amount), _asset.Currency).Replace(' ', '\u00a0')); }
                if (v.Note.Length > 0) { w.Text(" · "); w.Text(v.Note); }
            }), Whole(AssetCourse.Counted(PlanText.Num(v.Amount), _asset)))
            { Key = _write ? new LinkButton($"{here}/valuations/{v.Id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, IconOnly = true, Dialog = true } : null }))) { Bare = true }];
    }

    /// <summary>The loans against it, each leads to its own page.</summary>
    private List<IComponent> Loans() => _asset.Debts.Count == 0 ? [] :
        [new ResultPart("asset.loans", new ResultRows(_asset.Debts.Select(d => new ResultRow(new Avatar(d.Name) { IconName = Sym.Debt, Cat = 0, Size = AvatarSize.Tray }, new Text(d.Name),
            new Piece((ref Html w) => w.T("asset.debt_share", "n", PlanText.Number(w.Texts.Language == "de", d.AllocationPercent, "0.##"))),
            d.Debt is { } debt ? Whole(PlanText.Num(debt)) : null, "/wealth/loans/" + d.LoanId.ToString("D"))))) { Bare = true }];

    private CountsRow Counts() => new("/wealth/assets/" + _asset.Id.ToString("D"), _asset.InNetWorth, _write, "asset.in_net_worth");

    /// <summary>What was entered: a fact without a value is left out.</summary>
    private ResultPart Facts()
    {
        var a = _asset;
        static IComponent? Day(DateOnly? day) => day is { } d ? new Text(PlanText.Day(d)) : null;
        List<(string, IComponent?)> facts = [("asset.acquired_on", Day(a.AcquiredOn)), ("asset.purchase_price", a.PurchasePrice is { } price ? Whole(PlanText.Num(price)) : null)];
        foreach (var (key, type) in AssetFacts.Of(a.Kind))
            facts.Add((WealthText.FactKey(key), !a.Facts.TryGetProperty(key, out var f) ? null
                : key == "purchaseCosts" && f.ValueKind == JsonValueKind.Number ? Whole(f.GetDecimal())
                : key == "usage" && f.ValueKind == JsonValueKind.String && AssetFacts.Usages.Contains(f.GetString()) ? new T("asset.usage." + f.GetString())
                : f.ValueKind == JsonValueKind.Number ? new Piece((ref Html w) => w.Text(PlanText.Number(w.Texts.Language == "de", f.GetDecimal(), "0.###")))
                : type == FactType.Day ? Day(PlanText.ReadDay(f.GetString())) : new Text(f.GetString() ?? "")));
        if (_figures is { } house)
        {
            facts.Add((a.SharePercent != "100" ? "house.cost_share" : "house.cost", house.CostOfBuying is { } cost ? Whole(cost) : null));
            facts.Add(("house.per_m2", house.PerSquareMetre is { } m2 ? Whole(m2) : null));
        }
        if (a.SharePercent != "100") facts.Add(("asset.share", new Piece((ref Html w) => w.Text(PlanText.Number(w.Texts.Language == "de", PlanText.Num(a.SharePercent), "0.###") + " %"))));
        facts.Add(("asset.note", a.Note.Length > 0 ? new Text(a.Note) : null));
        List<IComponent> body = [new ResultFacts(facts)];
        if (_figures is { CostOfBuying: null }) body.Add(new Muted("house.need_cost"));
        if (_figures is { PerSquareMetre: null }) body.Add(new Muted("house.need_area"));
        return new ResultPart("contract.details", [.. body]);
    }
}

/// <summary>The form of one asset as a window (<c>/wealth/assets/{id}/edit</c>); <c>/wealth/assets/{id}</c> is what is read and "Bearbeiten" leads here.</summary>
[Page("/wealth/assets/{id:guid}/edit", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class AssetEditPage(ReadAsset read, UpdateAsset update) : Page
{
    private AssetRow _asset = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _asset = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var change = AssetForm.Read(form, false, out var wrongField);
        if (wrongField is { } refused) return PageResult.From(FormAmount.Refused(refused));
        var done = await c.Run(update, new AssetChange(id, change));
        if (done.Ok) return PageResult.Redirect("/wealth/assets/" + id, "asset.saved");
        return PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/wealth/assets/" + _asset.Id;
        page.Title("asset.edit").AddDialog(new DialogCard("asset.edit", back, [new Form(back + "/edit", new FormGrid(AssetForm.Fields(Form, _asset.Kind, _asset))) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>A new value of an asset: the amount and the day it is true for (the person's date, never today by itself).</summary>
[Page("/wealth/assets/{id:guid}/value", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class AssetValuePage(ReadAsset read, AddAssetValuation add) : Page
{
    private AssetRow _asset = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _asset = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var current = await c.Run(read, new ById(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        var amount = FormAmount.Read(form.Get("amount"), current.Value.Currency, out var wrong);
        var done = await c.Run(add, new ValuationChange(id, new(amount, PlanText.ReadDay(form.Get("valuedOn")), form.Get("valuedHow"), form.Get("note"))));
        if (done.Ok) return PageResult.Redirect("/wealth/assets/" + id, "asset.value_saved");
        return PageResult.From(wrong ? FormAmount.Wrong(done.Error!, "amount") : done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/wealth/assets/" + _asset.Id;
        page.Title("asset.new_value").AddDialog(new DialogCard("asset.new_value", back, [new Form(back + "/value", new FormGrid(
                new AmountField("amount", "asset.value", Form, _asset.Currency) { Required = true, Autofocus = true },
                new FormControl("valuedOn", "asset.valued_on", Form, ControlKind.Date, start: "").Required().Hint("asset.valued_on_hint"),
                new FormSelect("valuedHow", "asset.method", Form, [.. AssetStore.Methods.Select(m => new Choice(m, "asset.method." + m))], "manual") { Dropdown = true },
                new FormControl("note", "asset.note", Form, ControlKind.Text, 500, ""))) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("asset.add_value", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>The loans that are against an asset and how much of each: a share in percent per loan, empty for a loan that is not against it. The equity of the asset is shown from this, never subtracted twice from the net worth.</summary>
[Page("/wealth/assets/{id:guid}/debts", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class AssetDebtsPage(ReadAsset read, ReadLoans loans, SetAssetDebts set) : Page
{
    private AssetRow _asset = null!;
    private IReadOnlyList<Finance.Loans.LoanRow> _loans = [];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        var l = await c.Run(loans, new None());
        if (!r.Ok || !l.Ok) { c.Fail((r.Error ?? l.Error)!); return; }
        (_asset, _loans) = (r.Value, l.Value);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var current = await c.Run(read, new ById(id));
        var all = await c.Run(loans, new None());
        if (!current.Ok || !all.Ok) return PageResult.Fail((current.Error ?? all.Error)!);
        List<DebtRequest> debts = [];
        foreach (var loan in all.Value)
        {
            var text = form.Get("loan_" + loan.Id.ToString("N")).Trim();
            if (text.Length == 0) continue;
            var percent = PlainNumber.Rate(text, out var wrong);
            if (wrong || percent is null) return PageResult.From(FormAmount.Wrong(Base.Core.Error.Invalid("asset.debt_percent", "The share is not valid."), "loan_" + loan.Id.ToString("N")));
            var relation = current.Value.Debts.FirstOrDefault(d => d.LoanId == loan.Id)?.Relation ?? (loan.Kind == "mortgage" ? "mortgage" : "secured");
            debts.Add(new(loan.Id, percent, relation));
        }
        var done = await c.Run(set, new DebtsChange(id, [.. debts]));
        return done.Ok ? PageResult.Redirect("/wealth/assets/" + id, "asset.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/wealth/assets/" + _asset.Id;
        List<IComponent> fields = [];
        foreach (var loan in _loans)
        {
            var share = _asset.Debts.FirstOrDefault(d => d.LoanId == loan.Id)?.AllocationPercent;
            var name = loan.Name;
            fields.Add(new Piece((ref Html w) => { new Muted(new Piece((ref Html mw) => { mw.Open(Tag.Strong); mw.Text(name); mw.Close(Tag.Strong); })).Write(ref w); }));
            fields.Add(new FormControl("loan_" + loan.Id.ToString("N"), "asset.allocation_short", Form, ControlKind.Text, 8, share is { } s ? s.ToString("0.##", CultureInfo.InvariantCulture) : "").Hints("off", "decimal"));
        }
        page.Title("asset.loans").AddDialog(new DialogCard("asset.loans", back, [new Notice("", new T("asset.loans_hint")),
                .. _loans.Count == 0 ? [new EmptyState(Sym.Debt, "asset.loans_none")] : (IComponent[])[new Form(back + "/debts", [.. fields]) { Id = id }]], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, .. _loans.Count == 0 ? Array.Empty<IComponent>() : [new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }]], 'm'));
    }
}

/// <summary>Delete an asset with all its values (asks first).</summary>
[Page("/wealth/assets/{id:guid}/delete", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class AssetDeletePage(ReadAsset read, DeleteAsset delete) : Page
{
    private AssetRow _asset = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _asset = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/wealth", "asset.deleted") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("asset.delete_title").AddDialog(new Confirm("asset.delete_title", "asset.delete_text", "name", _asset.Name, "common.delete", $"/wealth/assets/{_asset.Id}/delete", $"/wealth/assets/{_asset.Id}") { IconName = Ic.Trash });
}

/// <summary>Delete one value of an asset (asks first); the value before it counts again.</summary>
[Page("/wealth/assets/{id:guid}/valuations/{vid:guid}/delete", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class AssetValuationDeletePage(ReadAsset read, DeleteAssetValuation delete) : Page
{
    private AssetRow _asset = null!;
    private ValuationRow? _value;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _asset = r.Value;
        _value = r.Value.Valuations?.FirstOrDefault(v => v.Id == c.RouteGuid("vid"));
        if (_value is null) c.Fail(Base.Core.Error.NotFound("asset.valuation_not_found", "The value was not found."));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(delete, new ValuationRef(id, c.RouteGuid("vid") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/wealth/assets/" + id, "asset.deleted_value") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("asset.delete_value_title").AddDialog(new Confirm("asset.delete_value_title", "asset.delete_value_text", "day", PlanText.Day(_value!.ValuedOn), "common.delete",
            $"/wealth/assets/{_asset.Id}/valuations/{_value.Id}/delete", $"/wealth/assets/{_asset.Id}") { IconName = Ic.Trash });
}
