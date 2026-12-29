using System.Globalization;
using System.Text;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Expected;
using Finance.Forecast;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The words of the forecast that go into another sentence, a label or an attribute, and the look of each kind.</summary>
internal static class ForecastText
{
    public static string Text(in Html h, string key) => h.Texts.TryGet(key, out var bytes) ? Encoding.UTF8.GetString(bytes) : key;

    /// <summary>"14. Feb." and with the year "14. Feb. 2027"; in English "14 Feb".</summary>
    public static string Day(in Html h, DateOnly day, bool year = false) =>
        day.Day.ToString(CultureInfo.InvariantCulture) + (h.Texts.Language == "de" ? ". " : " ") + h.Plain("fmt.month." + day.Month) + (year ? " " + day.Year.ToString(CultureInfo.InvariantCulture) : "");

    public static string Weekday(in Html h, DateOnly day) => h.Plain("fmt.weekday." + (day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek)).TrimEnd('.') + ",";

    public static string Signed(in Html h, decimal amount, string currency) => (amount > 0 ? "+" : amount < 0 ? "−" : "") + PlanText.Whole(h, Math.Abs(amount), currency);

    /// <summary>A figure as it stands on a key: whole amounts without decimals.</summary>
    public static string Figure(in Html h, decimal amount, string currency) => amount == decimal.Truncate(amount) ? PlanText.Whole(h, amount, currency) : PlanText.Money(h, amount, currency);

    public static string Symbol(string kind) => kind switch
    {
        ForecastPlay.Noted => Ic.Clock, ForecastPlay.Salary => Sym.Briefcase, ForecastPlay.Contracts => Ic.Repeat, ForecastPlay.Budgets => "gauge", ForecastPlay.Rest => Ic.Calculator, ForecastPlay.Saving => Sym.Piggy,
        ForecastPlay.Once => Ic.Calendar, ForecastPlay.Transfers => Ic.Repeat, _ => Sym.Tag,
    };

    public static int Colour(string kind) => kind switch
    {
        ForecastPlay.Noted => 6, ForecastPlay.Salary => 4, ForecastPlay.Contracts => 0, ForecastPlay.Budgets => 3, ForecastPlay.Rest => 9, ForecastPlay.Saving => 6, ForecastPlay.Once => 5, ForecastPlay.Transfers => 1, _ => 7,
    };
}

/// <summary>
/// Planung › Prognose (PAGES.md, ARCHITECTURE 16.3): the picture is the page. Above it the spans and three figures (today, the lowest day to come, the end), in it the past filled and what is to come lighter with a dashed line, beside it "Eingerechnet": what
/// the forecast is made of, kind by kind, each with its sum and a switch, and every line of a kind with a switch and a figure to change. All of it is played through in the address and nothing is saved; the switches post and the two parts are swapped in
/// place, without script the page loads again. The server works out every figure; it is a heavy page by the owner's choice (decision 7) and declares the budget below.
/// </summary>
// the plan is read in two trips (what the person has, then the rows the budgets count, the past days and the rates) and a third for a currency other than EUR: 5 with the shell; 150 ms and 150 kB for a person with years of data (decision 7)
[Page("/forecast/{q?}", FinanzenHost.Perm.Read)]
[Budget(Calls = 2, Trips = 5, Kb = 150, Ms = 150)]
public sealed class ForecastPage(ReadForecastSheet read, PlanPayment plan, Finance.Banks.BankPictures pictures) : Page
{
    private const string Shown = "shown", Switch = "on-";
    private ForecastSheet _sheet = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        // an address of before 2026-12-23 had the state in its path: it leads to the same forecast
        if (c.Route("q") is { Length: > 0 } old) { c.Redirect(ForecastAddress.Read(Uri.UnescapeDataString(old)).Href()); return; }
        var r = await c.Run(read, new ForecastQuestion(c.Query("q")));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _sheet = r.Value;
        _write = c.Allows(FinanzenHost.Perm.Write);
    }

    /// <summary>A switch, a choice of the picture or "Alles zurück": it leads to the forecast whose address says so. Nothing is stored, but for "Merken": the payment played through becomes a planned one and leaves the address.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var a = ForecastAddress.Read(form.Get("q"));
        var shown = form.GetAll(Shown).Where(ForecastPlay.IsId).ToHashSet(StringComparer.Ordinal);
        a = ForecastPlay.Switched(a, shown, [.. shown.Where(id => form.Get(Switch + id) == "1")]) with { Open = "" };
        var set = (form.Get("set") ?? "").Split(':', 2);
        if (set[0] is "keep" && int.TryParse(set[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var at) && a.Extra is { } all && at < all.Count)
        {
            var (day, figure) = (all[at].Day, PlanText.TryNum(all[at].Amount, out var amount) ? amount : 0m);
            var name = all[at].Name.Length > 0 ? all[at].Name : form.Get("once-name");
            var made = await c.Run(plan, new Finance.Planned.PlannedRequest(figure > 0 ? "income" : "expense", name, Math.Abs(figure), form.Get("once-currency"), Day: day));
            if (!made.Ok) return PageResult.From(made.Error!);
            var rest = all.Where((_, i) => i != at).ToList();
            return PageResult.Redirect((a with { Extra = rest.Count > 0 ? rest : null, Open = ForecastPlay.Once }).Href(), "planned.added", action: new HintAction(PlannedWords.Href(made.Value), "planned.show"));
        }
        a = set[0] switch
        {
            "signs" => a with { Signs = set[^1] is "largest" or "none" ? set[^1] : "" },
            "hide" when set[^1] is "past" or "band" => a with { Hide = (a.Hides(set[1]) ? a.Hide!.Where(x => x != set[1]) : (a.Hide ?? []).Append(set[1])).ToList() is { Count: > 0 } hide ? hide : null },
            "drop" when int.TryParse(set[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) => a with { Extra = a.Extra?.Where((_, i) => i != n).ToList() is { Count: > 0 } left ? left : null },
            "back" => a.Back(),
            _ => a,
        };
        return PageResult.Redirect(a.Href());
    }

    public override void Define(PageBody page)
    {
        page.Title("plan.forecast").HeadUnseen().Add(new PlanCapsule("forecast"));
        var a = _sheet.Address;
        if (_sheet.Empty && a.Accounts is null)
        {
            page.Add(new Card(null, new EmptyState(Ic.Clock, "forecast.empty.title", "forecast.empty.text", "/accounts", "nav.accounts", Ic.Right)));
            return;
        }
        if (_sheet.Ahead is { } one) page.Add(new ForecastAccountHead(one, _sheet.Today, pictures.AddressOf(one.Bank)));
        page.Add(new Form("/forecast", new ForecastPicturePart(_sheet), new ForecastPlayPart(_sheet, _write)) { Id = "forecast", Layout = "forecast", Autosave = true, SwapParts = ["picture", "play"] });
        page.Add(TransferLink.Row);
        List<IComponent> keys = [new LinkButton(Choose("once", a), "forecast.once_payment", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true },
            new LinkButton(Choose("accounts", a), "forecast.choose_accounts", ButtonKind.Quiet) { IconName = "bank", Dialog = true },
            new LinkButton(TransferWords.New, "transfer.plan", ButtonKind.Quiet) { IconName = Ic.Repeat, Dialog = true }];
        // an account that is short: the first key plans the money to it
        if (_sheet.Ahead is { Short: { } missing })
        {
            keys.RemoveAt(2);
            keys[0] = new LinkButton(Choose("once", a), "forecast.once_payment", ButtonKind.Quiet) { IconName = Ic.Plus, Dialog = true };
            keys.Insert(0, new LinkButton(TransferWords.New + "?to=" + missing.AccountId.ToString("D"), "transfer.plan", ButtonKind.Primary) { IconName = Ic.Repeat, Dialog = true });
        }
        // the one key back from the forecast of one account
        if (_sheet.Ahead is not null) keys.Insert(_sheet.Ahead.Short is null ? 1 : 2, new LinkButton((a with { Accounts = null, Open = "" }).Href(), "forecast.all_accounts", ButtonKind.Quiet) { IconName = Ic.Undo });
        page.Add(new ActionBar(null, null, [.. keys]));
    }

    public static string Choose(string what, ForecastAddress a, string more = "") => "/forecast/choose/" + what + (a.Segment() is { Length: > 0 } q ? "?q=" + Uri.EscapeDataString(q) + (more.Length > 0 ? "&" + more : "") : more.Length > 0 ? "?" + more : "");

    internal static void WriteSwitch(ref Html h, string id, string name, bool on)
    {
        h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, Shown); h.Set(Attr.Value, id); h.Close(Tag.Input);
        new FormSwitch(Switch + id, "forecast.count", Base.Ui.FormState.Empty, on) { HideLabel = true, Words = [("name", name)] }.Write(ref h);
    }
}

/// <summary>The spans, the three figures, the picture and what can be shown in it.</summary>
internal sealed class ForecastPicturePart(ForecastSheet s) : IComponent
{
    public void Write(ref Html h)
    {
        var a = s.Address;
        h.Open(Tag.Section); h.Class("fc-picture"u8); h.Set(Swap.PartAttr, "picture");
        h.Open(Tag.Div); h.Class("fc-head"u8);
        new OnlyWide(Spans("forecast.h")).Write(ref h);
        h.Open(Tag.Div); h.Class("fc-spans"u8); new OnlyPhone(Spans("forecast.s")).Write(ref h); h.Close(Tag.Div);
        Figures(ref h);
        h.Close(Tag.Div);
        new ForecastChart(s).Write(ref h);
        h.Open(Tag.Div); h.Class("fc-legend"u8);
        var signs = a.Signs.Length == 0 ? "special" : a.Signs;
        h.Open(Tag.Div); h.Class("fc-marks"u8);
        h.Open(Tag.Span); h.Class("fc-word"u8); h.Set(Attr.AriaHidden, "true"); h.T("forecast.signs_word"); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("fc-signs"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "forecast.signs");
        foreach (var (value, key) in new[] { ("special", "special"), ("largest", "largest"), ("none", "none") }) Choice(ref h, "signs:" + value, "forecast.signs." + key, signs == value);
        h.Close(Tag.Div);
        if (signs != "none")
        {
            h.Open(Tag.Span);
            if (signs == "largest") h.T("forecast.rule.largest"); else h.T("forecast.rule.special", "sum", PlanText.Whole(h, ForecastDrawing.SpecialFrom, s.Currency));
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        if (s.Picture.Monthly || s.Band) Choice(ref h, "hide:band", s.Picture.Monthly ? "forecast.range_months" : "forecast.range", !a.Hides("band"), "fc-key-range");
        Choice(ref h, "hide:past", "forecast.past", !a.Hides("past"), "fc-key-past");
        h.Open(Tag.Span); h.Open(Tag.I); h.Class("fc-key-next"u8); h.Close(Tag.I); h.T(s.Picture.Monthly ? "forecast.next_months" : "forecast.next"); h.Close(Tag.Span);
        if (s.Before is not null) { h.Open(Tag.Span); h.Open(Tag.I); h.Class("fc-key-before"u8); h.Close(Tag.I); h.T("forecast.before"); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        if (s.Ahead is { } one) new ForecastAccountLines(one, s.Today).Write(ref h);
        h.Close(Tag.Section);
    }

    /// <summary>The spans as links, so each has an address; the words are short on a phone, where all of them stand in one row.</summary>
    private Capsule Spans(string words)
    {
        var a = s.Address;
        var links = new List<NavLink>();
        string To(ForecastAddress to) => (to with { From = null, To = null, Open = "" }).Href();
        if (s.Salary is not null || a.UntilSalary) links.Add(new(To(a with { UntilSalary = true }), words + "_salary", a.UntilSalary && a.From is null));
        var plain = !a.UntilSalary && a.To is null && a.From is null;
        foreach (var days in new[] { 90, 183, 365, 730 }) links.Add(new(To(a with { UntilSalary = false, Days = days }), words + days.ToString(CultureInfo.InvariantCulture), plain && a.Days == days));
        links.Add(new(ForecastPage.Choose("span", a), words + "_own", !links.Exists(l => l.Current), Ic.Calendar));
        return new Capsule("forecast.horizon", [.. links]);
    }

    private void Figures(ref Html h)
    {
        var p = s.Picture;
        var lowest = p.Days[p.LowestDay];
        h.Open(Tag.Div); h.Class("fc-figures"u8);
        Figure(ref h, h.Plain("fmt.today"), s.Start, p.PointOf(p.Today), null);
        Figure(ref h, h.Plain("forecast.lowest").Replace("{day}", p.LowestDay == p.Today ? h.Plain("forecast.tip.today") : ForecastText.Day(h, lowest.Day)), lowest.Value, p.LowestPoint, null);
        Figure(ref h, ForecastText.Day(h, s.To, true), s.End, p.Points.Count - 1, s.EndBefore is { } was && decimal.Round(s.End) != decimal.Round(was) ? s.End - was : null);
        h.Close(Tag.Div);
    }

    private void Figure(ref Html h, string words, decimal value, int point, decimal? change)
    {
        h.Open(Tag.Div); h.Set(Attr.Data("point"), point.ToString(CultureInfo.InvariantCulture)); if (value < 0) h.Class("fc-below"u8);
        h.Open(Tag.Small); h.Text(words); h.Close(Tag.Small);
        h.Open(Tag.B); h.Text(PlanText.Whole(h, value, s.Currency)); h.Close(Tag.B);
        if (change is { } c) { h.Open(Tag.Span); h.Class(c > 0 ? "fc-more"u8 : "fc-less"u8); h.Text(ForecastText.Signed(h, c, s.Currency)); h.Close(Tag.Span); }
        h.Close(Tag.Div);
    }

    private static void Choice(ref Html h, string set, string key, bool on, string? sign = null)
    {
        h.Open(Tag.Button); h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, "set"); h.Set(Attr.Value, set); h.Set(Attr.AriaPressed, on ? "true" : "false");
        if (sign is not null) { h.Open(Tag.I); h.Class(sign); h.Close(Tag.I); }
        h.T(key); h.Close(Tag.Button);
    }
}

/// <summary>"Eingerechnet": from today's figure to the one at the end, one row for each kind of money; a row opens in place (a fold of the browser, no script).</summary>
internal sealed class ForecastPlayPart(ForecastSheet s, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        var a = s.Address;
        h.Open(Tag.Section); h.Class("fc-play"u8); h.Set(Swap.PartAttr, "play");
        h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, "q"); h.Set(Attr.Value, a.Segment()); h.Close(Tag.Input);
        h.Open(Tag.Div); h.Class("fc-title"u8);
        h.Open(Tag.H2); h.T("forecast.counted"); h.Close(Tag.H2);
        if (a.Changed) new Button("forecast.back", ButtonKind.Neutral) { IconName = Ic.Undo, Name = "set", Value = "back", Size = ButtonSize.Small }.Write(ref h);
        h.Close(Tag.Div);
        if (a.Changed) { h.Open(Tag.P); h.Class("fc-note"u8); h.T("forecast.played"); h.Close(Tag.P); }
        h.Open(Tag.Ul); h.Class("fc-tray"u8);
        Edge(ref h, h.Plain("fmt.today"), s.Start);
        foreach (var g in s.Groups) Group(ref h, g);
        Edge(ref h, ForecastText.Day(h, s.To, true), s.End);
        h.Close(Tag.Ul);
        Left(ref h);
        h.Close(Tag.Section);
    }

    private void Edge(ref Html h, string words, decimal value)
    {
        h.Open(Tag.Li); h.Class("fc-edge"u8); h.Open(Tag.Span); h.Text(words); h.Close(Tag.Span); h.Open(Tag.B); h.Text(PlanText.Whole(h, value, s.Currency)); h.Close(Tag.B); h.Close(Tag.Li);
    }

    private void Group(ref Html h, PlayGroup g)
    {
        var a = s.Address;
        var name = ForecastText.Text(h, "forecast.kind." + g.Kind);
        var empty = g.Items.Count == 0;
        h.Open(Tag.Li); h.Class("fc-kind"u8); if (!g.On && !empty) h.Class("fc-out"u8);
        if (empty)
        {
            // only the one-off payments can be none: the row says what they are and its key adds the first
            h.Open(Tag.Div); h.Class("fc-row"u8); Head(ref h, g, name); h.Close(Tag.Div);
            h.Open(Tag.Span); h.Class("fc-add"u8);
            new LinkButton(ForecastPage.Choose("once", a), "forecast.once_payment", ButtonKind.Neutral) { IconName = Ic.Plus, IconOnly = true, Dialog = true }.Write(ref h);
            h.Close(Tag.Span);
            h.Close(Tag.Li);
            return;
        }
        h.Open(Tag.Details); h.Set(Attr.Data("kind"), g.Kind); if (a.Open == g.Kind) h.Flag(Attr.Of("open"));
        h.Open(Tag.Summary); h.Class("fc-row"u8); Head(ref h, g, name); Icon.WriteSmall(ref h, Ic.Down); h.Close(Tag.Summary);
        h.Open(Tag.Ul);
        for (var i = 0; i < g.Items.Count; i++) Item(ref h, g, g.Items[i]);
        if (g.Kind == ForecastPlay.Once)
        {
            // what "Merken" stores of a payment that has no name of its own, and its currency: the address knows neither
            new HiddenField("once-name", h.Plain("forecast.once_payment")).Write(ref h); new HiddenField("once-currency", s.Currency).Write(ref h);
            h.Open(Tag.Li); new LinkButton(ForecastPage.Choose("once", a), "forecast.once_payment", ButtonKind.Neutral) { IconName = Ic.Plus, Dialog = true }.Write(ref h); h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Details);
        ForecastPage.WriteSwitch(ref h, g.Kind, name, g.On);
        h.Close(Tag.Li);
    }

    private void Head(ref Html h, PlayGroup g, string name)
    {
        new Avatar(name) { IconName = ForecastText.Symbol(g.Kind), Cat = ForecastText.Colour(g.Kind), Square = true }.Write(ref h);
        h.Open(Tag.Span); h.Class("fc-name"u8);
        h.Open(Tag.B); h.Text(name); h.Close(Tag.B);
        h.Open(Tag.Small); Second(ref h, g); h.Close(Tag.Small);
        h.Close(Tag.Span);
        h.Open(Tag.B); h.Class("fc-sum"u8); if (g.Whole != 0) h.Text(ForecastText.Signed(h, g.Whole, s.Currency)); h.Close(Tag.B);
    }

    /// <summary>
    /// The line under the name of a kind: how many payments are noted, the day of a salary, else what the kind comes to in a month (with "2 von 3" in front when some are off). A phone has room for how many only, so both stand there and
    /// the stylesheet shows one.
    /// </summary>
    private void Second(ref Html h, PlayGroup g)
    {
        var all = g.Items.Count;
        var on = g.Items.Count(i => i.On);
        var (n, of) = (on.ToString(CultureInfo.InvariantCulture), all.ToString(CultureInfo.InvariantCulture));
        if (all == 0) h.T("forecast.once_none");
        else if (g.Kind == ForecastPlay.Saving && !g.On) h.T("forecast.saving_stays");
        else if (g.Kind == ForecastPlay.Noted) { if (on == all) h.Plural("forecast.pays", on); else h.T("forecast.pays_of", ("n", n), ("all", of)); }
        else if (g.Day is { } day) h.T("forecast.monthly_on", "day", day.ToString(CultureInfo.InvariantCulture));
        else if (g.Monthly is { } sum)
        {
            h.Open(Tag.Span); h.Class("fc-wide"u8);
            if (on == all) h.T("forecast.per_month", "sum", PlanText.Whole(h, sum, s.Currency)); else h.T("forecast.per_month_of", ("n", n), ("all", of), ("sum", PlanText.Whole(h, sum, s.Currency)));
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("fc-narrow"u8);
            if (on == all) h.Plural("forecast.count." + g.Kind, on); else h.T("forecast.items_of", ("n", n), ("all", of));
            h.Close(Tag.Span);
        }
        else if (on == all) h.Plural("forecast.items", on);
        else h.T("forecast.items_of", ("n", n), ("all", of));
    }

    private void Item(ref Html h, PlayGroup g, PlayItem x)
    {
        var name = x.Name.Length > 0 ? x.Name : ForecastText.Text(h, x.Id is ForecastPlay.Spend or ForecastPlay.Income ? "forecast.item." + x.Id : "forecast.once_payment");
        var figure = (g.Kind is ForecastPlay.Noted or ForecastPlay.Once or ForecastPlay.Transfers && x.Income ? "+" : "") + ForecastText.Figure(h, x.Figure, x.Currency);
        h.Open(Tag.Li); if (!x.On || !g.On) h.Class("fc-out"u8); if (g.Kind == ForecastPlay.Once && !x.Planned && write) h.Class("fc-extra"u8);
        h.Open(Tag.Span); h.Class("fc-name"u8);
        h.Open(Tag.B); if (x.Planned || x.Card) { h.Open(Tag.A); h.Set(Attr.Href, x.Card ? CardWords.Href(Guid.Parse(x.Id)) : "/planned/" + x.Id); h.Text(name); h.Close(Tag.A); } else h.Text(name); h.Close(Tag.B);
        h.Open(Tag.Small); Says(ref h, g, x); h.Close(Tag.Small);
        h.Close(Tag.Span);
        if (g.Kind is ForecastPlay.Noted or ForecastPlay.Once or ForecastPlay.Transfers) { h.Open(Tag.B); h.Class("fc-sum"u8); h.Text(figure); h.Close(Tag.B); }
        else
        {
            h.Use("c/DialogHost.js");
            h.Open(Tag.A); h.Class("fc-figure"u8); if (x.Changed) h.Class("fc-changed"u8);
            h.Set(Attr.Href, ForecastPage.Choose("figure", s.Address, "id=" + x.Id)); h.Flag(Attr.DataDialog);
            h.Text(figure); Icon.WriteSmall(ref h, Ic.Edit); h.Open(Tag.Span); h.Class("sr-only"u8); h.T("forecast.other_figure"); h.Close(Tag.Span);
            h.Close(Tag.A);
        }
        if (g.Kind == ForecastPlay.Once && !x.Planned)
        {
            var n = Enumerable.Range(0, ForecastService.MaxExtra).First(n => ForecastPlay.OnceId(n).ToString("D") == x.Id).ToString(CultureInfo.InvariantCulture);
            if (write) { h.Open(Tag.Span); h.Class("fc-keep"u8); new Button("forecast.keep", ButtonKind.Neutral) { IconName = Ic.Bookmark, Size = ButtonSize.Small, Name = "set", Value = "keep:" + n }.Write(ref h); h.Close(Tag.Span); }
            new Button("forecast.drop", ButtonKind.Quiet) { IconName = Ic.X, IconOnly = true, Name = "set", Value = "drop:" + n, Words = [("name", name)] }.Write(ref h);
        }
        ForecastPage.WriteSwitch(ref h, x.Id, name, x.On);
        h.Close(Tag.Li);
    }

    /// <summary>The one line under a name: when it comes, or what is different now.</summary>
    private void Says(ref Html h, PlayGroup g, PlayItem x)
    {
        if (x.Planned) { h.T("booking.planned_mark"); h.Text(" · "); }
        if (x.Card) { h.T("booking.card_mark"); h.Text(" · "); }
        if (g.Kind == ForecastPlay.Transfers) { h.T("booking.transfer_mark"); h.Text(" · "); }
        if (!x.On) h.T("forecast.not_counted");
        else if (x.Changed) h.T("forecast.else", "sum", ForecastText.Figure(h, x.Was, x.Currency));
        else if (x.Late) h.T("forecast.late");
        else if (x.Cycle is { } cycle)
        {
            if (cycle == "monthly" && x.Interval == 1) h.T("forecast.monthly_on", "day", x.Day.Day.ToString(CultureInfo.InvariantCulture)); else { PlanText.Cycle(ref h, cycle, x.Interval); h.Text(", "); h.Text(ForecastText.Day(h, x.Day)); }
        }
        else if (x.Left is { } left)
        {
            h.T(left < 0 ? "forecast.budget_over" : "forecast.budget_left", "sum", PlanText.Whole(h, Math.Abs(left), x.Currency));
            if (x.Share is { } share) { h.Text(" · "); h.T("forecast.share", "pct", share.ToString(CultureInfo.InvariantCulture)); }
        }
        else if (x.Until is { } until) h.T("forecast.goal_until", "day", ForecastText.Day(h, until, true));
        else if (g.Kind == ForecastPlay.Rest) h.T("cycle.monthly");
        else if (x.Day <= s.Today) h.T("forecast.soon"); else h.Text(ForecastText.Day(h, x.Day, x.Day.Year != s.Today.Year));
    }

    /// <summary>What is not in the figures and why, quietly: an account without a balance, a currency without a rate, a salary that is late, bookings the bank has dropped, too little history.</summary>
    private void Left(ref Html h)
    {
        var lines = new List<IComponent>();
        if (s.Missing.Count > 0) lines.Add(new Say("forecast.missing", ("what", string.Join(", ", s.Missing))));
        foreach (var x in s.Assumptions.Where(x => x.Code is "account_no_balance" or "late_income_not_trusted" or "pending_dropped" or "behaviour_none" or "behaviour_rate").DistinctBy(x => (x.Code, x.Ref)))
            lines.Add(new Say("forecast.assume." + x.Code, ("name", x.Name ?? s.Accounts.FirstOrDefault(y => y.Id.ToString() == x.Ref)?.Name ?? s.Groups.SelectMany(g => g.Items).FirstOrDefault(i => i.Id == x.Ref)?.Name ?? x.Ref ?? "")));
        if (lines.Count == 0) return;
        h.Open(Tag.Div); h.Class("fc-left"u8);
        foreach (var line in lines) { h.Open(Tag.P); line.Write(ref h); h.Close(Tag.P); }
        h.Close(Tag.Div);
    }
}
