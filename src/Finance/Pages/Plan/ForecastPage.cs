using System.Globalization;
using System.Text;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Forecast;
using Finance.Services;

namespace Finance.Pages;

/// <summary>A text of the page as a string, for a word that goes into another sentence.</summary>
internal static class ForecastText
{
    public static string Text(in Html h, string key) => h.Texts.TryGet(key, out var bytes) ? Encoding.UTF8.GetString(bytes) : key;
}

/// <summary>A sentence with an amount in it ("Am 14.12. fällt der Kontostand voraussichtlich unter 0, um 120,00 €"): the amount is written in the language of the request, which the page's definition cannot know.</summary>
internal sealed class SayMoney(string key, (string Name, string Value)[] words, string moneyName, decimal amount, string currency) : IComponent
{
    public void Write(ref Html h) => h.T(key, [.. words, (moneyName, PlanText.Money(h, amount, currency))]);
}

/// <summary>
/// Planung › Prognose (PAGES.md, ARCHITECTURE 16.3): the balance of the accounts that are free to use, day by day, from the booked figure and what is expected: a line (what the budgets will have used), a band up to the upper edge (only contracts and income),
/// dashed once the days are less sure. Under it the lowest figure and the end, a warning when the plan goes below zero, what moves the day that is chosen, and what was left out and why. The horizon, the accounts, the scenario and the day are in the address
/// (one path segment), nothing of a scenario is saved. It is a heavy page by the owner's choice (decision 7): everything is computed for the request and shown at once, never cached; it declares the budget below.
/// </summary>
public abstract class ForecastPageBase(ReadForecast read, TimeProvider time) : Page
{
    private ForecastAddress _address = new();
    private ForecastView _view = null!;
    private DateOnly _today;

    protected abstract string? Segment(PageContext c);

    public override async ValueTask Load(PageContext c)
    {
        _address = ForecastAddress.Read(Segment(c));
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var r = await c.Run(read, _address.Ask(_today));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    /// <summary>Without script a day is chosen with a form: it leads to the same forecast with the day in its address.</summary>
    public override ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var state = ForecastAddress.Read(form.Get("state"));
        var day = PlanText.ReadDay(form.Get("day"));
        return ValueTask.FromResult(PageResult.Redirect((state with { Day = day }).Href()));
    }

    public override void Define(PageBody page)
    {
        page.Title("plan.forecast").WithoutHead().Add(new HiddenHeading("plan.forecast"));
        page.Add(new PlanCapsule("forecast"));
        var answer = _view.Answer!;
        if (answer.Start.Count == 0 && _address.Accounts is null)
        {
            page.Add(new Card(null, new EmptyState(Ic.Clock, "forecast.empty.title", "forecast.empty.text", "/accounts", "nav.accounts", Ic.Right)));
            return;
        }
        page.Add(new Controls(_address));
        page.Add(new ScenarioChips(_address, _view));
        page.Add(new Headline(answer, _address.Days));
        page.Add(new PlanChart(answer.Points, ForecastSeries.SolidDays, answer.From, _view.Day, answer.Currency, "forecast.title", answer.Behaviour is { Basis: not "none" }));
        page.Add(new Notes(answer, _view, _address));
        var last = answer.Points.Count > 0 ? PlanText.Num(answer.Points[^1].Plan) : PlanText.Num(answer.StartTotal);
        // the figures are written in the language of the request, like every other figure of the page (PW-6)
        page.Add(new Piece((ref Html w) =>
        {
            var numbers = new NumberStrip("forecast.numbers",
                new NumberBox("down", PlanText.Money(w, PlanText.Num(answer.Lowest.Plan), answer.Currency) + " · " + PlanText.Day(answer.Lowest.Day), "forecast.lowest"),
                new NumberBox("clock", PlanText.Money(w, last, answer.Currency), "forecast.end"));
            w.Open(Tag.Div); w.Class("plan-numbers"u8); numbers.Write(ref w); w.Close(Tag.Div);
        }));
        if (answer.FirstNegative is { } negative)
            page.Add(new Notice("warn", new SayMoney("forecast.negative", [("day", PlanText.Day(negative.Day))], "amount", -PlanText.Num(negative.Plan), answer.Currency), new El(Tag.Div, new LinkButton(new ForecastAddress(_address.Days, _address.Accounts, _address.Skip, _address.Extra, negative.Day).Href(), "forecast.what_moves", ButtonKind.Tonal) { IconName = Ic.Search }).Class("cluster")));
        page.Add(new Moves(_view, _address));
        page.Add(new ActionBar(null, null, new LinkButton("/forecast/choose/whatif?q=" + Uri.EscapeDataString(_address.Segment()), "forecast.what_if", ButtonKind.Primary) { IconName = Ic.Plus }));
    }

    /// <summary>
    /// The answer in one sentence: today's figure, the figure at the end of the horizon with the band of typical months, and the lowest point with its day (the amounts are written in the language of the request).
    /// </summary>
    private sealed class Headline(ForecastAnswer answer, int days) : IComponent
    {
        public void Write(ref Html h)
        {
            if (answer.Points.Count == 0) return;
            var end = answer.Points[^1];
            var banded = answer.Behaviour is { Basis: not "none" } && (end.Low != end.Plan || end.High != end.Plan);
            var key = "forecast.in." + days.ToString(CultureInfo.InvariantCulture);
            var when = h.Texts.TryGet(key, out _) ? ForecastText.Text(h, key) : ForecastText.Text(h, "forecast.in.days").Replace("{n}", days.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            var words = new List<(string, string)> { ("start", PlanText.Money(h, PlanText.Num(answer.StartTotal), answer.Currency)), ("when", when), ("end", PlanText.Money(h, PlanText.Num(end.Plan), answer.Currency)), ("lowest", PlanText.Money(h, PlanText.Num(answer.Lowest.Plan), answer.Currency)), ("day", PlanText.Day(answer.Lowest.Day)) };
            if (banded) { words.Add(("low", PlanText.Money(h, PlanText.Num(end.Low), answer.Currency))); words.Add(("high", PlanText.Money(h, PlanText.Num(end.High), answer.Currency))); }
            // one calm sentence; the end figure stands out. The lowest point is named only when it lies below both today and the end.
            h.Open(Tag.P); h.Class("plan-headline"u8);
            h.T("forecast.lead_before", ("start", words[0].Item2), ("when", when)); h.Text(" ");
            h.Open(Tag.B); h.Text(words[2].Item2); h.Close(Tag.B);
            if (banded) { h.Text(" "); h.T("forecast.lead_band", ("low", words[5].Item2), ("high", words[6].Item2)); } else h.Text(".");
            if (PlanText.Num(answer.Lowest.Plan) < PlanText.Num(answer.StartTotal) && PlanText.Num(answer.Lowest.Plan) < PlanText.Num(end.Plan)) { h.Text(" "); h.T("forecast.lead_low", ("lowest", words[3].Item2), ("day", words[4].Item2)); }
            h.Close(Tag.P);
        }
    }

    /// <summary>A space between a sentence and its link inside a notice.</summary>
    private sealed class Gap : IComponent
    {
        public void Write(ref Html h) => h.Text(" ");
    }

    /// <summary>The horizon as chips, the accounts as one more, and the quiet "+ 1 Jahr" that goes on up to ten years.</summary>
    private sealed class Controls(ForecastAddress a) : IComponent
    {
        public void Write(ref Html h)
        {
            string To(int days) => (a with { Days = days, Day = null }).Href();
            h.Open(Tag.Div); h.Class("plan-controls"u8);
            new Chips("forecast.horizon", new Chip(To(30), "forecast.h30", a.Days == 30), new Chip(To(90), "forecast.h90", a.Days == 90), new Chip(To(183), "forecast.h183", a.Days == 183), new Chip(To(365), "forecast.h365", a.Days == 365), new Chip(To(730), "forecast.h730", a.Days == 730),
                new Chip("/forecast/choose/accounts?q=" + Uri.EscapeDataString(a.Segment()), "forecast.accounts", a.Accounts is not null, null, Ic.Sliders)).Write(ref h);
            if (a.Days >= 365 && a.Days < ForecastAddress.MaxDays) new LinkButton(To(Math.Min(ForecastAddress.MaxDays, a.Days + 365)), "forecast.plus_year", ButtonKind.Quiet) { IconName = Ic.Plus }.Write(ref h);
            h.Close(Tag.Div);
        }
    }
}

// the plan is read in two trips (what the person has, then the rows the budgets count) and a third for a currency other than EUR, a fourth when the scenario names contracts (they are checked first): 5 with the shell; 150 ms and 150 kB for ten years
[Page("/forecast/{q?}", FinanzenHost.Perm.Read)]
[Budget(Calls = 2, Trips = 5, Kb = 150, Ms = 150)]
public sealed class ForecastPage(ReadForecast read, TimeProvider time) : ForecastPageBase(read, time)
{
    protected override string? Segment(PageContext c) => c.Route("q");
}

/// <summary>The scenario in use as chips that can be taken off in place: "Ohne Netflix ✕", "Einmalig −800 € am 3.2. ✕". Each link is the same forecast without it.</summary>
internal sealed class ScenarioChips(ForecastAddress a, ForecastView view) : IComponent
{
    public void Write(ref Html h)
    {
        if (a.Skip is not { Length: > 0 } && a.Extra is not { Count: > 0 }) return;
        h.Open(Tag.Div); h.Class("list-bar-chips"u8); h.Class("chips-apart"u8); h.Set(Attr.Role, "list"); h.AttrT(Attr.AriaLabel, "toolbar.active");
        foreach (var id in a.Skip ?? [])
            Chip(ref h, "forecast.without", ("name", view.Contracts.FirstOrDefault(c => c.Id == id)?.Name ?? "?"), (a with { Skip = a.Skip!.Where(x => x != id).ToArray() is { Length: > 0 } rest ? rest : null, Day = null }).Href());
        foreach (var (day, amount) in a.Extra ?? [])
            Chip(ref h, "forecast.once", ("amount", PlanText.Money(h, PlanText.TryNum(amount, out var v) ? v : 0, view.Answer!.Currency)), ("day", PlanText.Day(day)),
                (a with { Extra = a.Extra!.Where(x => !(x.Day == day && x.Amount == amount)).ToList() is { Count: > 0 } left ? left : null, Day = null }).Href());
        h.Close(Tag.Div);
    }

    private static void Chip(ref Html h, string key, (string, string) first, string remove) => Chip(ref h, key, first, ("", ""), remove);

    private static void Chip(ref Html h, string key, (string Name, string Value) first, (string Name, string Value) second, string remove)
    {
        h.Open(Tag.Span); h.Class("chip"u8); h.Class("on"u8); h.Class("list-bar-chip"u8); h.Set(Attr.Role, "listitem");
        h.Open(Tag.Span); if (second.Name.Length == 0) h.T(key, first.Name, first.Value); else h.T(key, first, second); h.Close(Tag.Span);
        h.Open(Tag.A); h.Class("chip-x"u8); h.Set(Attr.Href, remove); Icon.Write(ref h, Ic.X); h.Open(Tag.Span); h.Class("sr-only"u8); h.T("plan.remove"); h.Close(Tag.Span); h.Close(Tag.A);
        h.Close(Tag.Span);
    }
}

/// <summary>What the figure rests on, quietly: that it is expected, what was left out and why (an account without a figure, a salary that is late, a currency without a rate).</summary>
internal sealed class Notes(ForecastAnswer answer, ForecastView view, ForecastAddress address) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("plan-notes"u8);
        h.Open(Tag.P); h.Class("muted"u8); h.T("forecast.expected_note"); h.Close(Tag.P);
        if (answer.Behaviour is { Basis: not "none" } b)
        {
            h.Open(Tag.P); h.Class("muted"u8);
            h.T("forecast.behaviour_note", ("spend", PlanText.Money(h, PlanText.Num(b.SpendPerMonth), answer.Currency)), ("income", PlanText.Money(h, PlanText.Num(b.IncomePerMonth), answer.Currency)), ("basis", ForecastText.Text(h, "forecast.basis." + b.Basis)));
            h.Close(Tag.P);
        }
        if (address.Days > ForecastSeries.SolidDays) { h.Open(Tag.P); h.Class("muted"u8); h.T("forecast.dashed", "days", ForecastSeries.SolidDays.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.P); }
        if (answer.Missing.Count > 0) { h.Open(Tag.P); h.Class("muted"u8); h.T("forecast.missing", "what", string.Join(", ", answer.Missing)); h.Close(Tag.P); }
        string Name(AssumptionDto a) => a.Name ?? view.Accounts.FirstOrDefault(x => x.Id.ToString() == a.Ref)?.Name ?? view.Contracts.FirstOrDefault(x => x.Id.ToString() == a.Ref)?.Name ?? a.Ref ?? "";
        // the accounts that know only an available balance are said once, in one line, each name once
        var available = answer.Assumptions.Where(a => a.Code == "account_available_only").Select(Name).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (available.Count > 0) { h.Open(Tag.P); h.Class("muted"u8); h.T("forecast.available_only", "names", string.Join(", ", available)); h.Close(Tag.P); }
        foreach (var a in answer.Assumptions.Where(a => a.Code != "account_available_only").DistinctBy(a => (a.Code, Name(a))))
        {
            h.Open(Tag.P); h.Class("muted"u8); h.T("forecast.assume." + a.Code, "name", Name(a)); h.Close(Tag.P);
        }
        h.Close(Tag.Div);
    }
}

/// <summary>"Bewegungen": what moves the day that is chosen (or the first day with a move), each row with the mark of where it comes from and a link to it, and a form that chooses another day (without script, too).</summary>
internal sealed class Moves(ForecastView view, ForecastAddress address) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("stack"u8);
        h.Open(Tag.H2); h.Class("card-title"u8); h.T("forecast.moves"); if (view.Day is { } day) { h.Text(" · "); h.Text(PlanText.Day(day)); } h.Close(Tag.H2);
        if (view.Moves.Count == 0) { h.Open(Tag.P); h.Class("muted"u8); h.T("forecast.no_moves"); h.Close(Tag.P); }
        else
        {
            new RowList(view.Moves.Select(m => new ListRow(
                new Piece((ref Html w) => PlanText.Mark(ref w, m.Label.Length > 0 ? CounterpartyName.Shown(null, m.Label) : "+", m.RefId, m.Source == "budget" ? "chart" : "clock")),
                new Piece((ref Html w) =>
                {
                    if (m.Source == ForecastSeries.BehaviourSource) w.T(PlanText.Num(m.Amount) < 0 ? "forecast.source.behaviour_spend" : "forecast.source.behaviour_income");
                    else if (m.Label.Length > 0) w.Text(m.Label);
                    else w.T("forecast.source.extra");
                }),
                new Piece((ref Html w) =>
                {
                    if (m.Source == ForecastSeries.BehaviourSource) w.T("forecast.behaviour_share", "amount", PlanText.Money(w, Math.Abs(PlanText.Num(m.Amount)), m.Currency));
                    else w.T("forecast.source." + m.Source);
                    if (m.Spread && m.Source != ForecastSeries.BehaviourSource) { w.Text(" · "); w.T("forecast.budget_share", ("name", m.Label), ("amount", PlanText.Money(w, Math.Abs(PlanText.Num(m.Amount)), m.Currency))); }
                    if (m.Late) { w.Text(" · "); w.T("booking.late"); }
                    if (!m.InPlan) { w.Text(" · "); w.T("forecast.only_upper"); }
                }),
                new Piece((ref Html w) => MoneyText.Write(ref w, PlanText.Num(m.Amount), m.Currency, plusSign: true)))
            { Href = m.Source switch { "contract" => "/contracts/" + m.RefId.ToString("D"), "budget" => "/budgets/" + m.RefId.ToString("D"), "pending" => "/bookings/" + m.RefId.ToString("D"), _ => null } })).Write(ref h);
        }
        new Form("/forecast", new HiddenField("state", address.Segment()), new FormControl("day", "forecast.day", Base.Ui.FormState.Empty, ControlKind.Date, start: view.Day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""), new Button("forecast.show_day", ButtonKind.Tonal)) { Layout = "plan-day" }.Write(ref h);
        h.Close(Tag.Section);
    }
}
