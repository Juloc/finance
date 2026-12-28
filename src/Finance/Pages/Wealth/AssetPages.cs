using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Service;
using Base.Ui;
using Finance.Services;
using Finance.Wealth;

namespace Finance.Pages;

/// <summary>The form of an asset and its translation to the request of the service. What only one kind has (<see cref="AssetFacts"/>) is a field each, named <c>fact_&lt;key&gt;</c>; the kind is chosen first and then fixed.</summary>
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
            new FormControl("currency", "asset.currency", state, maxLength: 3, start: currency).Required().Raw("characters"),
            new FormControl("sharePercent", "asset.share", state, ControlKind.Text, 8, a?.SharePercent ?? "100").Hints("off", "decimal").Hint("asset.share_hint"),
        ];
        foreach (var (key, type) in AssetFacts.Of(kind))
        {
            var start = a is not null && a.Facts.TryGetProperty(key, out var f) ? (f.ValueKind == JsonValueKind.Number ? f.GetDecimal().ToString(CultureInfo.InvariantCulture).Replace('.', ',') : f.GetString() ?? "") : "";
            fields.Add(new FormControl("fact_" + key, WealthText.FactKey(key), state, type switch { FactType.Number => ControlKind.Text, FactType.Day => ControlKind.Date, _ => ControlKind.Text }, 100, start));
        }
        fields.Add(new FormControl("acquiredOn", "asset.acquired_on", state, ControlKind.Date, start: Day(a?.AcquiredOn)));
        fields.Add(new FormControl("purchasePrice", "asset.purchase_price", state, ControlKind.Text, 30, a?.PurchasePrice is { } p ? FormAmount.Show(PlanText.Num(p), currency) : "").Amount(MoneyText.Sign(currency)));
        if (a is null)
        {
            fields.Add(new FormControl("amount", "asset.first_value", state, ControlKind.Text, 30, "").Amount(MoneyText.Sign(currency)).Hint("asset.first_value_hint"));
            fields.Add(new FormControl("valuedOn", "asset.valued_on", state, ControlKind.Date, start: "").Hint("asset.valued_on_hint"));
            fields.Add(new FormSelect("method", "asset.method", state, [.. AssetStore.Methods.Select(m => new Choice(m, "asset.method." + m))], "manual"));
        }
        fields.Add(new FormSwitch("inNetWorth", "asset.in_net_worth", state, a?.InNetWorth ?? true));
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
            if (type == FactType.Number) { if (PlainNumber.Quantity(text, out var notNumber) is { } n && !notNumber) facts[key] = n; else bad ??= "fact_" + key; }
            else facts[key] = text;
        }
        var share = f.Get("sharePercent").Trim();
        bool badShare = false;
        decimal? sharePercent = share.Length == 0 ? 100m : PlainNumber.Rate(share, out badShare);
        if (share.Length > 0 && (badShare || sharePercent is null)) bad ??= "sharePercent";
        var request = new AssetRequest(f.Get("name"), kind, currency, sharePercent, f.Get("inNetWorth") is "on" or "true" or "1", PlanText.ReadDay(f.Get("acquiredOn")), Money("purchasePrice"),
            JsonSerializer.SerializeToElement(facts), f.Get("note"), first ? Money("amount") : null, first ? PlanText.ReadDay(f.Get("valuedOn")) : null, first ? f.Get("method") : null);
        wrongField = bad;
        return request;
    }
}

/// <summary>A new thing of value. The kind comes first (its facts are different); the form for it follows on the same address.</summary>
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
            page.Title("asset.new").AddDialog(new DialogCard("asset.new", "/wealth", [new Card("asset.kind", new Chips("asset.kind", [.. AssetFacts.Kinds.Select(k => new Chip("/wealth/assets/new?kind=" + k, "asset.kind." + k))]))], [],
                [new LinkButton("/wealth", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }], 'm'));
            return;
        }
        const string id = "dialog-form";
        page.Title("asset.new").AddDialog(new DialogCard("asset.new", "/wealth", [new Form("/wealth/assets/new?kind=" + _kind, new FormGrid(AssetForm.Fields(Form, _kind, null))) { Id = id }], [],
            [new LinkButton("/wealth/assets/new", "common.back", ButtonKind.Quiet) { IconName = Ic.Left }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>One asset as a dialog page: its value and equity, the form, the values it has had and the loans against it.</summary>
[Page("/wealth/assets/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class AssetPage(ReadAsset read, UpdateAsset update) : Page
{
    private AssetRow _asset = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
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
        var a = _asset;
        var back = "/wealth/assets/" + a.Id;
        List<IComponent> body = [new AssetFigures(a)];
        body.Add(new Form(back, AssetForm.Fields(Form, a.Kind, a)) { Id = id });
        if (a.Valuations is { Count: > 0 } values)
            body.Add(new FoldCard("asset.history", new RowList(values.Select(v => new ListRow(new Lead(Sym.Coins), new Piece((ref Html w) => w.Text(PlanText.Money(w, PlanText.Num(v.Amount), a.Currency))),
                new Piece((ref Html w) => { w.T("asset.valued_at", "day", PlanText.Day(v.ValuedOn)); w.Text(" · "); w.T("asset.method." + v.Method); }),
                _write ? [new LinkButton($"{back}/valuations/{v.Id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }] : [])))) { SubText = values.Count.ToString(CultureInfo.InvariantCulture) });
        if (_write)
        {
            body.Add(new LinkRow("asset.new_value", null, back + "/value"));
            body.Add(new LinkRow("asset.loans", a.Debts.Count == 0 ? null : string.Join(", ", a.Debts.Select(d => d.Name)), back + "/debts", "asset.loans_none"));
        }
        page.Title("nav.wealth").AddDialog(new DialogCard("nav.wealth", "/wealth", [.. body],
            _write ? [new LinkButton(back + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }] : [],
            [new LinkButton("/wealth", "common.close", ButtonKind.Quiet) { IconName = Ic.X }, .. _write ? [new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }] : Array.Empty<IComponent>()], 'l'));
    }

    /// <summary>The value that counts, its day, and the equity when there are loans on it.</summary>
    private sealed class AssetFigures(AssetRow a) : IComponent
    {
        public void Write(ref Html h)
        {
            if (a.Value is not { } v) { new Muted("asset.no_value").Write(ref h); return; }
            List<TrioItem> items = [new(new Piece((ref Html w) => w.Text(PlanText.Money(w, PlanText.Num(v.Counted), a.Currency))), new T("asset.value")),
                new(new Text(PlanText.Day(v.ValuedOn)), new Piece((ref Html w) => { w.T("asset.method." + v.Method); if (v.Stale) { w.Text(" · "); w.T("asset.stale"); } }))];
            if (a.Equity is { } equity) items.Add(new(new Piece((ref Html w) => w.Text(PlanText.Money(w, PlanText.Num(equity), a.Currency))), new T("asset.equity_label")));
            new NumberTrio([.. items]).Write(ref h);
        }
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
        var done = await c.Run(add, new ValuationChange(id, new(amount, PlanText.ReadDay(form.Get("valuedOn")), form.Get("method"), form.Get("note"))));
        if (done.Ok) return PageResult.Redirect("/wealth/assets/" + id, "asset.value_saved");
        return PageResult.From(wrong ? FormAmount.Wrong(done.Error!, "amount") : done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/wealth/assets/" + _asset.Id;
        page.Title("asset.new_value").AddDialog(new DialogCard("asset.new_value", back, [new Form(back + "/value", new FormGrid(
                new FormControl("amount", "asset.value", Form, ControlKind.Text, 30, "").Required().Autofocus().Amount(MoneyText.Sign(_asset.Currency)),
                new FormControl("valuedOn", "asset.valued_on", Form, ControlKind.Date, start: "").Required().Hint("asset.valued_on_hint"),
                new FormSelect("method", "asset.method", Form, [.. AssetStore.Methods.Select(m => new Choice(m, "asset.method." + m))], "manual"),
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
