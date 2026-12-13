using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Forecast;
using Finance.Services;

namespace Finance.Pages;

/// <summary>"Was wäre wenn": the two things a scenario can do, each a page of its own (DIALOG-01). Nothing of it is saved: what is chosen goes into the address of the forecast.</summary>
[Page("/forecast/choose/whatif", FinanzenHost.Perm.Read)]
public sealed class ForecastWhatIfPage : Page
{
    private string _q = "";

    public override ValueTask Load(PageContext c)
    {
        _q = ForecastAddress.Read(c.Query("q")).Segment();
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page)
    {
        var back = (ForecastAddress.Read(_q)).Href();
        var q = Uri.EscapeDataString(_q);
        page.Title("forecast.what_if").AddDialog(new DialogCard("forecast.what_if", back,
            [new Notice("", new T("forecast.what_if_hint")), new LinkRow("forecast.skip_contract", null, "/forecast/choose/contracts?q=" + q), new LinkRow("forecast.once_payment", null, "/forecast/choose/once?q=" + q)], [],
            [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }], 's'));
    }
}

/// <summary>The accounts the forecast counts: ticked ones are counted; none ticked is "the accounts that are free to use" again.</summary>
[Page("/forecast/choose/accounts", FinanzenHost.Perm.Read)]
public sealed class ForecastAccountsPage(ReadForecastChoices read) : Page
{
    private ForecastChoices _choices = new([], []);
    private ForecastAddress _address = new();

    public override async ValueTask Load(PageContext c)
    {
        _address = ForecastAddress.Read(c.Query("q"));
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choices = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var all = await c.Run(read, new None());
        if (!all.Ok) return PageResult.Fail(all.Error!);
        var state = ForecastAddress.Read(form.Get("q"));
        var ticked = CheckList.Read(form, "accounts", [.. all.Value.Accounts.Select(a => new CheckRow(a.Id.ToString(), null, false, a.Name))]).Select(Guid.Parse).ToArray();
        return PageResult.Redirect((state with { Accounts = ticked.Length == 0 ? null : ticked, Day = null }).Href());
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var on = _address.Accounts is { } chosen ? chosen.ToHashSet() : _choices.Accounts.Where(a => a.Liquid).Select(a => a.Id).ToHashSet();
        var back = _address.Href();
        page.Title("forecast.accounts").AddDialog(new DialogCard("forecast.accounts", back,
            [new Notice("", new T("forecast.accounts_hint")), new Form("/forecast/choose/accounts", new HiddenField("q", _address.Segment()), new CheckList("accounts", "forecast.accounts", Form, [.. _choices.Accounts.Select(a => new CheckRow(a.Id.ToString(), null, on.Contains(a.Id), a.Name))])) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("plan.apply", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
    }
}

/// <summary>The contracts a scenario leaves out, as if they did not exist.</summary>
[Page("/forecast/choose/contracts", FinanzenHost.Perm.Read)]
public sealed class ForecastContractsPage(ReadForecastChoices read) : Page
{
    private ForecastChoices _choices = new([], []);
    private ForecastAddress _address = new();

    public override async ValueTask Load(PageContext c)
    {
        _address = ForecastAddress.Read(c.Query("q"));
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choices = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var all = await c.Run(read, new None());
        if (!all.Ok) return PageResult.Fail(all.Error!);
        var state = ForecastAddress.Read(form.Get("q"));
        var ticked = CheckList.Read(form, "skip", [.. all.Value.Contracts.Select(a => new CheckRow(a.Id.ToString(), null, false, a.Name))]).Select(Guid.Parse).ToArray();
        return PageResult.Redirect((state with { Skip = ticked.Length == 0 ? null : ticked, Day = null }).Href());
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var on = _address.Skip?.ToHashSet() ?? [];
        var back = _address.Href();
        List<IComponent> body = _choices.Contracts.Count == 0
            ? [new Notice("", new T("forecast.no_contracts"))]
            : [new Form("/forecast/choose/contracts", new HiddenField("q", _address.Segment()), new CheckList("skip", "forecast.skip_contract", Form, [.. _choices.Contracts.Select(a => new CheckRow(a.Id.ToString(), null, on.Contains(a.Id), a.Name))])) { Id = id }];
        page.Title("forecast.skip_contract").AddDialog(new DialogCard("forecast.skip_contract", back, [.. body], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, .. _choices.Contracts.Count == 0 ? Array.Empty<IComponent>() : [new Button("plan.apply", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }]], 'm'));
    }
}

/// <summary>A one-off payment on a day that is still to come: in the report currency, an expense unless it is marked as incoming.</summary>
[Page("/forecast/choose/once", FinanzenHost.Perm.Read)]
public sealed class ForecastOncePage(TimeProvider time, ForecastService forecast) : Page
{
    private ForecastAddress _address = new();

    public override ValueTask Load(PageContext c)
    {
        // after a wrong field the base runs Load on the page that Post filled, and the address of that POST has no query: what Post read from the form stays (PW-4)
        if (c.Query("q") is { Length: > 0 } q) _address = ForecastAddress.Read(q);
        return ValueTask.CompletedTask;
    }

    public override ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var state = _address = ForecastAddress.Read(form.Get("q"));
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var day = PlanText.ReadDay(form.Get("day"));
        var amount = FormAmount.Read(form.Get("amount"), "EUR", out var wrong);
        var fields = new Dictionary<string, string>();
        if (day is null) fields["day"] = Validator.Required; else if (day < today || day > forecast.Cap) fields["day"] = Validator.OutOfRange;
        if (wrong) fields["amount"] = Validator.NotValid; else if (amount is null or 0) fields["amount"] = Validator.Required; else if (Math.Abs(amount.Value) > Money.Limit) fields["amount"] = Validator.OutOfRange;
        if (fields.Count > 0) return ValueTask.FromResult(PageResult.From(Error.Invalid("invalid", "Some fields are not valid.") with { Fields = fields }));
        var signed = form.Get("incoming") is "on" or "true" or "1" ? Math.Abs(amount!.Value) : -Math.Abs(amount!.Value);
        var extra = (state.Extra ?? []).Append((day!.Value, MoneyJson.Text(signed))).ToList();
        if (extra.Count > ForecastService.MaxExtra) return ValueTask.FromResult(PageResult.From(Error.Invalid("invalid", "Some fields are not valid.") with { Fields = new Dictionary<string, string> { ["amount"] = Validator.TooLong } }));
        return ValueTask.FromResult(PageResult.Redirect((state with { Extra = extra, Day = day }).Href()));
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var back = _address.Href();
        page.Title("forecast.once_payment").AddDialog(new DialogCard("forecast.once_payment", back,
            [new Form("/forecast/choose/once", new HiddenField("q", _address.Segment()),
                new FormControl("day", "forecast.day", Form, ControlKind.Date, start: today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Required().Range(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), forecast.Cap.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new FormControl("amount", "forecast.amount", Form, ControlKind.Text, 30).Required().Hints("off", "decimal"),
                new FormSwitch("incoming", "forecast.incoming", Form)) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("plan.apply", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
    }
}
