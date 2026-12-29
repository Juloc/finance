using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Forecast;
using Finance.Services;

namespace Finance.Pages;

// The dialogs of Prognose. What is chosen goes into the address of the forecast and nothing is saved, so each form only asks (method get): with script it opens over the page and leads to the new forecast, without it is a page.

/// <summary>What the dialogs share: the state in a hidden field, whether the form was sent, and the two keys.</summary>
public abstract class ForecastDialogPage : Page
{
    protected const string FormId = "dialog-form";
    protected ForecastAddress Address { get; private set; } = new();
    protected FormState State { get; private set; } = Base.Ui.FormState.Empty;

    /// <summary>Reads the state; true when the form was sent.</summary>
    protected bool Begin(PageContext c)
    {
        Address = ForecastAddress.Read(c.Query("q"));
        return c.Query("go") == "1";
    }

    /// <summary>The form comes again with what was typed and what is wrong.</summary>
    protected void Wrong(PageContext c, Dictionary<string, string> errors, params string[] fields) => State = Base.Ui.FormState.Failed(fields.ToDictionary(f => f, f => c.Query(f) ?? ""), errors);

    protected static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    protected DialogCard Dialog(string titleKey, string path, string okKey, char size, params IComponent[] fields) => new(titleKey, Address.Href(),
        [new Form(path, [new HiddenField("q", Address.Segment()), new HiddenField("go", "1"), .. fields]) { Id = FormId, Get = true }], [],
        [new LinkButton(Address.Href(), "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button(okKey, ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }], size);
}

/// <summary>A span of one's own: from a day of the past to a day to come.</summary>
[Page("/forecast/choose/span", FinanzenHost.Perm.Read)]
public sealed class ForecastSpanPage(TimeProvider time, ForecastService forecast) : ForecastDialogPage
{
    private DateOnly _today;

    public override ValueTask Load(PageContext c)
    {
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        if (!Begin(c)) return ValueTask.CompletedTask;
        var (from, to) = (PlanText.ReadDay(c.Query("from")), PlanText.ReadDay(c.Query("to")));
        var errors = new Dictionary<string, string>();
        if (from is null) errors["from"] = Validator.Required; else if (from > _today || from < _today.AddYears(-2)) errors["from"] = Validator.OutOfRange;
        if (to is null) errors["to"] = Validator.Required; else if (to <= _today || to > forecast.Cap) errors["to"] = Validator.OutOfRange;
        if (errors.Count > 0) Wrong(c, errors, "from", "to"); else c.Redirect((Address with { UntilSalary = false, From = from, To = to, Open = "" }).Href());
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) => page.Title("forecast.horizon").AddDialog(Dialog("forecast.horizon", "/forecast/choose/span", "plan.apply", 's',
        new FormControl("from", "filtersheet.from", State, ControlKind.Date, start: Iso(Address.Start(_today))).Required().Range(Iso(_today.AddYears(-2)), Iso(_today)),
        new FormControl("to", "filtersheet.to", State, ControlKind.Date, start: Iso(Address.End(_today))).Required().Range(Iso(_today.AddDays(1)), Iso(forecast.Cap))));
}

/// <summary>The accounts the forecast begins with, to tick in the window: ticked ones are counted; none ticked is "the accounts that are free to use" again, and the window says so.</summary>
[Page("/forecast/choose/accounts", FinanzenHost.Perm.Read)]
public sealed class ForecastAccountsPage(ReadForecastChoices read, Finance.Banks.BankPictures pictures) : ForecastDialogPage
{
    private ForecastChoices _choices = new([], []);

    public override async ValueTask Load(PageContext c)
    {
        var sent = Begin(c);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choices = r.Value;
        if (!sent) return;
        var sentIds = c.QueryAll("acc").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ticked = _choices.Accounts.Where(a => sentIds.Contains(a.Id.ToString("D"))).Select(a => a.Id).ToArray();
        var usual = ticked.Length == 0 || ticked.ToHashSet().SetEquals(_choices.Accounts.Where(a => a.Liquid).Select(a => a.Id));
        c.Redirect((Address with { Accounts = usual ? null : ticked, Open = "" }).Href());
    }

    public override void Define(PageBody page)
    {
        var on = Address.Accounts is { } chosen ? chosen.ToHashSet() : _choices.Accounts.Where(a => a.Liquid).Select(a => a.Id).ToHashSet();
        page.Title("forecast.choose_accounts").AddDialog(Dialog("forecast.choose_accounts", "/forecast/choose/accounts", "plan.apply", 'm',
            new Muted("forecast.accounts_hint"),
            new Piece((ref Html h) => new CheckTree("acc", "budget.scope.accounts", Picks.Accounts(in h, _choices.Rows, on, pictures: pictures))
            { State = State, Selected = [.. on.Select(x => x.ToString("D"))], Titled = false }.Write(ref h))));
    }
}

/// <summary>"Einmalige Zahlung": something that is seen coming, on a day, going out unless it is marked as coming in; in the report currency.</summary>
[Page("/forecast/choose/once", FinanzenHost.Perm.Read)]
public sealed class ForecastOncePage(TimeProvider time, ForecastService forecast) : ForecastDialogPage
{
    private DateOnly _today;

    public override ValueTask Load(PageContext c)
    {
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        if (!Begin(c)) return ValueTask.CompletedTask;
        var day = PlanText.ReadDay(c.Query("day"));
        var amount = FormAmount.Read(c.Query("amount"), "EUR", out var wrong);
        var errors = new Dictionary<string, string>();
        if (day is null) errors["day"] = Validator.Required; else if (day <= _today || day > forecast.Cap) errors["day"] = Validator.OutOfRange;
        if (wrong) errors["amount"] = Validator.NotValid; else if (amount is null or 0) errors["amount"] = Validator.Required; else if (Math.Abs(amount.Value) > Money.Limit) errors["amount"] = Validator.OutOfRange;
        else if (Address.Extra is { Count: >= ForecastService.MaxExtra }) errors["amount"] = Validator.TooLong;
        if (errors.Count > 0) { Wrong(c, errors, "what", "amount", "day", "incoming"); return ValueTask.CompletedTask; }
        var signed = c.Query("incoming") == "1" ? Math.Abs(amount!.Value) : -Math.Abs(amount!.Value);
        var state = Address with { Extra = [.. Address.Extra ?? [], new OncePayment(day!.Value, MoneyJson.Text(signed), ForecastAddress.Name(c.Query("what")))], Open = ForecastPlay.Once, Off = Address.Off?.Where(x => x != ForecastPlay.Once).ToList() };
        // a payment behind the end of the picture would do nothing: the span goes on to its day
        c.Redirect((day > state.End(_today) && !state.UntilSalary ? state with { To = day } : state).Href());
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) => page.Title("forecast.once_payment").AddDialog(Dialog("forecast.once_payment", "/forecast/choose/once", "forecast.count_in", 's',
        new Muted("forecast.once_hint"),
        new FormControl("what", "forecast.what", State, ControlKind.Text, 40).Placeholder("forecast.what_example"),
        new AmountField("amount", "forecast.amount", State, "EUR") { Required = true },
        new FormControl("day", "forecast.when", State, ControlKind.Date, start: Iso(_today.AddMonths(1))).Required().Range(Iso(_today.AddDays(1)), Iso(forecast.Cap)),
        new FormSwitch("incoming", "forecast.incoming", State)));
}

/// <summary>"Andere Zahl": what a contract, a budget, a goal or a habit is counted with instead.</summary>
[Page("/forecast/choose/figure", FinanzenHost.Perm.Read)]
[Budget(Calls = 2, Trips = 5)]
public sealed class ForecastFigurePage(ReadForecastSheet read) : ForecastDialogPage
{
    private PlayItem _item = null!;
    private string _kind = "";

    public override async ValueTask Load(PageContext c)
    {
        var sent = Begin(c);
        var r = await c.Run(read, new ForecastQuestion(c.Query("q")));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        var group = r.Value.Groups.FirstOrDefault(g => g.Kind is not (ForecastPlay.Noted or ForecastPlay.Once) && g.Items.Any(i => i.Id == c.Query("id")));
        if (group is null) { c.Fail(Error.NotFound()); return; }
        (_kind, _item) = (group.Kind, group.Items.First(i => i.Id == c.Query("id")));
        if (!sent) return;
        var amount = FormAmount.Read(c.Query("amount"), _item.Currency, out var wrong);
        if (wrong || amount is null or < 0 || amount > Money.Limit) Wrong(c, new() { ["amount"] = amount is null && !wrong ? Validator.Required : wrong ? Validator.NotValid : Validator.OutOfRange }, "amount");
        else c.Redirect(With(amount.Value).Href());
    }

    /// <summary>The forecast with another figure for this line; the figure it has anyway takes the change back.</summary>
    private ForecastAddress With(decimal amount)
    {
        var others = (Address.Amounts ?? []).Where(x => x.Key != _item.Id).ToList();
        if (amount != _item.Was) others.Add(new(_item.Id, MoneyJson.Text(amount)));
        return Address with { Amounts = others.Count > 0 ? others : null, Open = _kind };
    }

    public override void Define(PageBody page)
    {
        var digits = Money.Digits(_item.Currency);
        var name = _item.Name.Length > 0 ? new Say("forecast.account_name", ("name", _item.Name)) : (IComponent)new T("forecast.item." + _item.Id);
        page.Title("forecast.other_figure").AddDialog(Dialog("forecast.other_figure", "/forecast/choose/figure", "plan.apply", 's',
            new HiddenField("id", _item.Id),
            new BlockTitle(name),
            new Piece((ref Html w) => { w.Open(Tag.P); w.T("forecast.figure_now", "sum", ForecastText.Figure(w, _item.Was, _item.Currency)); w.Close(Tag.P); }),
            new AmountField("amount", "forecast.amount", State, _item.Currency, FormAmount.Show(_item.Figure, _item.Currency)) { Required = true },
            new El(Tag.Div,
                new LinkButton(With(_item.Was).Href(), "forecast.as_now", ButtonKind.Neutral) { Size = ButtonSize.Small },
                new LinkButton(With(decimal.Round(_item.Was / 2, digits)).Href(), "forecast.half", ButtonKind.Neutral) { Size = ButtonSize.Small },
                new LinkButton(With(decimal.Round(_item.Was * 1.1m, digits)).Href(), "forecast.tenth_more", ButtonKind.Neutral) { Size = ButtonSize.Small }).Class("cluster")));
    }
}
