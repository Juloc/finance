using Finance.Banks;
using System.Globalization;
using System.Text.RegularExpressions;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What a filter reads as, in the dialog and on the chips over the list.</summary>
public static class FilterWords
{
    /// <summary>"Ab 100 €", "Bis 20 €", "20 € – 50 €".</summary>
    public static string Amount(in Html h, decimal? min, decimal? max, string currency) => (min, max) switch
    {
        ({ } from, { } to) => ForecastText.Figure(h, from, currency) + " – " + ForecastText.Figure(h, to, currency),
        ({ } from, null) => h.Plain("filter.at_least").Replace("{amount}", ForecastText.Figure(h, from, currency), StringComparison.Ordinal),
        (null, { } to) => h.Plain("filter.at_most").Replace("{amount}", ForecastText.Figure(h, to, currency), StringComparison.Ordinal),
        _ => h.Plain("filter.any_amount"),
    };

    /// <summary>"Dez. 2026", "Okt. – Dez. 2026", "3. Nov. – 5. Dez. 2026", or the one end that is set.</summary>
    public static string Span(in Html h, DateOnly? from, DateOnly? to, DateOnly today)
    {
        if (from is null && to is null) return h.Plain("filter.everything");
        if (to == today && from == today.AddDays(-6)) return h.Plain("filter.last7");
        if (to == today && from == today.AddDays(-29)) return h.Plain("filter.last30");
        if (from is not { } a) return h.Plain("filter.until").Replace("{day}", ForecastText.Day(h, to!.Value, true), StringComparison.Ordinal);
        if (to is not { } b) return h.Plain("filter.since").Replace("{day}", ForecastText.Day(h, a, true), StringComparison.Ordinal);
        var whole = a.Day == 1 && b == Last(b);
        string One(in Html w, DateOnly d, bool year) => whole ? w.Plain("fmt.month." + d.Month) + (year ? " " + d.Year.ToString(CultureInfo.InvariantCulture) : "") : ForecastText.Day(w, d, year);
        return whole && a.Year == b.Year && a.Month == b.Month || a == b ? One(h, b, true) : One(h, a, a.Year != b.Year) + " – " + One(h, b, true);
    }

    public static DateOnly Last(DateOnly d) => new(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));
}

/// <summary>
/// The filter of Buchungen. What is chosen is the address of the dialog itself: every choice is a link to the dialog with that choice made, so it works without script; <c>BookingsFilterDialog.js</c> fetches the same address and puts the answer in
/// place. The days and amounts typed are fields of a form that only asks, and its key leads to the list with the address of <see cref="BookingsAddress"/>. The filters without a choice here (a merchant, a collection, a contract, "like in the
/// analysis") travel along and are taken out with their chips over the list.
/// </summary>
// the numbers of every choice come from one pass over all of a person's bookings (measured: 220 ms with 85 000 of them, 5 ms with 300)
[Page("/bookings/filter", FinanzenHost.Perm.Read)]
[Budget(Ms = 250)]
public sealed class BookingsFilterDialog(ReadBookingFilter read, TimeProvider time, BankPictures pictures) : Page
{
    private const string Here = "/bookings/filter", FormId = "dialog-form";
    private BookingFilterView _view = null!;
    private BookingsQuery _q = new();
    private string? _look;
    private Guid[] _on = [];
    private string _at = "/bookings", _part = "";
    private DateOnly _today;
    private FormState _state = Base.Ui.FormState.Empty;

    private bool OnAccount => _at != "/bookings";

    /// <summary>The list the filter was opened from and returns to: Buchungen, or the list of one account (the address of an account's list stays an account's).</summary>
    private static string At(string? at) => at is not null && Regex.IsMatch(at, @"^/(bookings|accounts/[0-9a-fA-F-]{36})$") ? at : "/bookings";

    public override async ValueTask Load(PageContext c)
    {
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        _at = At(c.Query("at"));
        _look = Looks.Of(c);
        _part = c.Query("part") is "time" or "accounts" or "categories" or "amount" ? c.Query("part")! : "";
        var q = BookingsAddress.Read(c, OnAccount ? Guid.Parse(_at["/accounts/".Length..]) : null) with { After = null, Before = null };
        // a day field that still holds what it was filled with is not a choice
        if (c.Query("from0") is { Length: > 0 } filled && filled == c.Query("from")) q = q with { From = null };
        if (c.Query("to0") is { Length: > 0 } shown && shown == c.Query("to")) q = q with { To = null };
        // the fields say an amount as a person writes it ("12,50"), the address as it stores it ("12.50"): both are read here
        var (min, max) = (FormAmount.Read(c.Query("min"), "EUR", out var badMin), FormAmount.Read(c.Query("max"), "EUR", out var badMax));
        var errors = new Dictionary<string, string>();
        if (badMin || min is < 0 or > Finance.Money.Limit) { errors["min"] = Base.Core.Validator.NotValid; min = null; }
        if (badMax || max is < 0 or > Finance.Money.Limit) { errors["max"] = Base.Core.Validator.NotValid; max = null; }
        if (min > max) (min, max) = (max, min);
        if (q.From > q.To) q = q with { From = q.To, To = q.From };
        _on = q.AccountIds is { Length: > 0 } several && !OnAccount ? several : q.AccountId is { } one ? [one] : [];
        _q = (q with { Min = min, Max = max }) is var clean && !OnAccount ? On(clean, _on) : clean;
        if (errors.Count > 0) { _state = Base.Ui.FormState.Failed(new Dictionary<string, string> { ["from"] = c.Query("from") ?? "", ["to"] = c.Query("to") ?? "", ["min"] = c.Query("min") ?? "", ["max"] = c.Query("max") ?? "" }, errors); _part = "amount"; }
        else if (c.Query("go") == "1") { c.Redirect(Looks.With(BookingsAddress.Href(_at, _q, account: !OnAccount), _look)); return; }
        var result = await c.Run(read, _q);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    /// <summary>One account is the filter Buchungen names on its chip, several are the list of accounts.</summary>
    private static BookingsQuery On(BookingsQuery q, Guid[] ids) => q with { AccountId = ids.Length == 1 ? ids[0] : null, AccountIds = ids.Length > 1 ? ids : null };

    private string To(BookingsQuery q, string part) => Looks.With(BookingsAddress.Href(Here, q, account: true, also: ("at", _at)) + (part.Length > 0 ? "&part=" + part : ""), _look);

    public override void Define(PageBody page)
    {
        page.Title("filter.title").AddDialog(new DialogCard("filter.title", Looks.With(BookingsAddress.Href(_at, _q, account: !OnAccount), _look),
            [new Form(Here, new Piece(Body)) { Id = FormId, Get = true, Layout = "bf" }],
            [new LinkButton(To(new BookingsQuery(OnAccount ? _q.AccountId : null, _q.Q), _part), "filter.reset", ButtonKind.Quiet) { IconName = Ic.Undo }],
            [new Piece(ShowKey)], 'l') { FootLine = new Piece(Sum) });
    }

    /// <summary>The key of the foot: "608 Buchungen zeigen", on a phone "608 zeigen" (both are written, the stylesheet shows one).</summary>
    private void ShowKey(ref Html h)
    {
        h.Open(Tag.Button); h.Class("btn"u8); h.Class("go"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.FormId, FormId);
        Icon.WriteSmall(ref h, Ic.Check);
        if (_view.Count == 0) { h.Open(Tag.Span); h.T("filter.show_none"); h.Close(Tag.Span); }
        else
        {
            var n = Number(h, _view.Count);
            h.Open(Tag.Span); h.Class("bf-long"u8); h.T(_view.Count == 1 ? "filter.show_count.one" : "filter.show_count.other", "n", n); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("bf-short"u8); h.T("filter.show", "n", n); h.Close(Tag.Span);
        }
        h.Close(Tag.Button);
    }

    private static string Number(in Html h, long n) => PlanText.Number(h.Texts.Language == "de", n, "#,##0");

    /// <summary>The sum of what is shown: in the line over the keys of the foot.</summary>
    private void Sum(ref Html h)
    {
        h.Open(Tag.P); h.Class("bf-sum"u8);
        if (_view.Sums is { Count: > 0 } sums)
        {
            h.T("filter.sum");
            for (var i = 0; i < sums.Count && i < 2; i++) { h.Text(i == 0 ? " " : " · "); if (sums[i].Sum > 0) h.Text("+"); h.Text(ForecastText.Figure(h, sums[i].Sum, sums[i].Currency)); }
        }
        h.Close(Tag.P);
    }

    private void Body(ref Html h)
    {
        Open(ref h, Tag.Div, "bf-hold", "state");
        foreach (var (name, value) in BookingsAddress.Pairs(_q).Where(p => p.Name is not ("from" or "to" or "min" or "max"))) new HiddenField(name, value).Write(ref h);
        new HiddenField("at", _at).Write(ref h); if (_look is not null) new HiddenField(Looks.Field, _look).Write(ref h); new HiddenField("go", "1").Write(ref h);
        h.Close(Tag.Div);

        Open(ref h, Tag.Div, "bf-quick", "quick");
        new Chips("filter.quick",
        [
            // a look of an account's own list has no choice of accounts: the way back to all stands first
            .. OnAccount && _look is not null ? new[] { new Chip(Looks.With(BookingsAddress.Href("/bookings", _q with { AccountId = null }), _look), "looks.head_every", IconName: "bank") } : [],
            new Chip(To(_q with { Uncategorised = !_q.Uncategorised, CategoryIds = null }, _part), "filter.uncategorised", _q.Uncategorised, IconName: Ic.Help),
            new Chip(To(_q with { Min = Big ? null : 100, Max = null }, _part), "filter.big", Big, IconName: "trend-up"),
            new Chip(To(_q with { WithContract = !_q.WithContract }, _part), "filter.contracts", _q.WithContract, IconName: Ic.Clock),
            new Chip(To(_q with { NoTransfers = !_q.NoTransfers, Transfers = false }, _part), "filter.no_transfers", _q.NoTransfers, IconName: Sym.Arrows),
            new Chip(To(_q with { Unconfirmed = !_q.Unconfirmed }, _part), "filter.review", _q.Unconfirmed, IconName: Sym.Tag),
            new Chip(To(_q with { Transfers = !_q.Transfers, NoTransfers = false }, _part), "filter.transfers", _q.Transfers, IconName: Sym.Arrows),
            new Chip(To(_q with { NoFuture = !_q.NoFuture }, _part), "filter.no_future", _q.NoFuture, IconName: Ic.Clock)]).Write(ref h);
        h.Close(Tag.Div);

        h.Open(Tag.Div); h.Class("bf-rows"u8);
        Row(ref h, "time", "filter.period", Ic.Calendar, 0, FilterWords.Span(h, _q.From, _q.To, _today), _q.From is not null || _q.To is not null, Time);
        if (!OnAccount) Row(ref h, "accounts", "nav.accounts", "bank", 6, Names(h, _on, _view.Accounts), _on.Length > 0, Accounts);
        Row(ref h, "categories", "filter.categories", Sym.Tag, 3, _q.Uncategorised ? h.Plain("filter.uncategorised") : Names(h, _q.CategoryIds ?? [], _view.Categories), _q.Uncategorised || _q.CategoryIds is not null, Categories);
        var priced = _q.Min is not null || _q.Max is not null;
        var amount = string.Join(", ", new[] { _q.Direction is { } d ? h.Plain("filter." + d) : "", priced || _q.Direction is null ? FilterWords.Amount(h, _q.Min, _q.Max, _view.Currency) : "" }.Where(x => x.Length > 0));
        Row(ref h, "amount", "filter.amount", Sym.Coins, 4, amount, priced || _q.Direction is not null, Amount);
        h.Close(Tag.Div);
    }

    private bool Big => _q.Min == 100 && _q.Max is null;

    private static string Names(in Html h, Guid[] ids, IReadOnlyList<FilterChoice> all) =>
        ids.Length == 0 ? h.Plain("filter.all") : (all.FirstOrDefault(a => ids.Contains(a.Id))?.Name ?? "") + (ids.Length > 1 ? " +" + (ids.Length - 1).ToString(CultureInfo.InvariantCulture) : "");

    /// <summary>A part the script puts in place on its own (<c>data-piece</c>), so what is open, scrolled or being typed in stays.</summary>
    private static void Open(ref Html h, Tag tag, string look, string piece) { h.Open(tag); foreach (var one in look.Split(' ')) h.Class(one); h.Set(Attr.Data("piece"), piece); }

    private void Row(ref Html h, string part, string key, string icon, int colour, string value, bool set, WriteTo panel)
    {
        h.Open(Tag.Details); h.Class("bf-row"u8); h.Set(Attr.NameOf, "part"); h.Set(Attr.Data("part"), part); // the period stands open when nothing else is named, as in the draft
        if (_part == part || _part.Length == 0 && part == "time") h.Flag(Attr.Of("open"));
        h.Open(Tag.Summary);
        new Avatar { IconName = icon, Cat = colour, Square = true, Size = AvatarSize.Tray }.Write(ref h);
        h.Open(Tag.Span); h.T(key); h.Close(Tag.Span);
        Open(ref h, Tag.B, set ? "bf-set" : "bf-any", "is-" + part); h.Text(value); h.Close(Tag.B);
        Icon.WriteSmall(ref h, Ic.Down);
        h.Close(Tag.Summary);
        h.Open(Tag.Div); h.Class("bf-panel"u8);
        h.Open(Tag.H2); h.Class("ct"u8); h.T(key); h.Close(Tag.H2);
        panel(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Details);
    }

    private void Time(ref Html h)
    {
        var first = new DateOnly(_today.Year, _today.Month, 1);
        (string Key, DateOnly? From, DateOnly? To)[] quick =
        [
            ("filter.everything", null, null), ("filter.last7", _today.AddDays(-6), _today), ("filter.last30", _today.AddDays(-29), _today), ("filter.this_month", first, FilterWords.Last(first)),
            ("filter.last_month", first.AddMonths(-1), first.AddDays(-1)), ("filter.this_year", new(_today.Year, 1, 1), new(_today.Year, 12, 31)),
        ];
        Open(ref h, Tag.Div, "bf-line", "spans");
        new Chips("filter.period", [.. quick.Select(x => new Chip(To(_q with { From = x.From, To = x.To }, "time"), x.Key, _q.From == x.From && _q.To == x.To))]).Write(ref h);
        h.Close(Tag.Div);

        // one tap is a month, a tap on a second one makes a span of the two; the month alone, tapped again, is every day again
        var single = _q.From is { Day: 1 } start && _q.To == FilterWords.Last(start) ? _q.From : null;
        var most = Math.Max(1m, _view.Months.Max(m => m.Sum));
        Open(ref h, Tag.Div, "bf-months", "months"); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "filter.months");
        foreach (var (month, sum) in _view.Months.Reverse())      // the newest first in the page and at the right for the eye: a row that scrolls then begins at the newest month
        {
            var (from, to) = single is { } one && one != month ? (one < month ? one : month, FilterWords.Last(one < month ? month : one)) : (month, FilterWords.Last(month));
            var on = (_q.From is not null || _q.To is not null) && !(_q.From > FilterWords.Last(month)) && !(_q.To < month);
            var words = h.Plain("fmt.month." + month.Month) + " " + month.Year.ToString(CultureInfo.InvariantCulture) + ": " + PlanText.Whole(h, sum, _view.Currency);
            h.Open(Tag.A); if (on) h.Class("on"u8); h.Set(Attr.Href, single == month ? To(_q with { From = null, To = null }, "time") : To(_q with { From = from, To = to }, "time"));
            h.Set(Attr.Title, words); h.Set(Attr.AriaLabel, words); if (on) h.Set(Attr.AriaCurrent, "true");
            var height = (int)Math.Max(4m, Math.Round(sum / most * 70m));
            h.Open(Tag.Svg); h.Set(Attr.Width, "28"); h.Set(Attr.Height, height.ToString(CultureInfo.InvariantCulture)); h.Set(Attr.AriaHidden, "true");
            h.Open(Tag.Rect); h.Set(Attr.Width, "28"); h.Set(Attr.Height, "100%"); h.Set(Attr.Of("rx"), Math.Min(8, height / 2).ToString(CultureInfo.InvariantCulture)); h.Close(Tag.Rect);
            h.Close(Tag.Svg);
            h.Open(Tag.Span); var word = h.Plain("fmt.month." + month.Month).TrimEnd('.'); h.Text(word.Length > 3 ? word[..3] : word); h.Close(Tag.Span);
            if (month.Month == 1 || month == _view.Months[0].First) { h.Open(Tag.Small); h.Number(month.Year); h.Close(Tag.Small); }
            h.Close(Tag.A);
        }
        h.Close(Tag.Div);
        h.Open(Tag.P); h.Class("bf-hint"u8); h.T(single is null ? "filter.months_hint" : "filter.months_second"); h.Close(Tag.P);
        Open(ref h, Tag.Div, "bf-pair", "days");
        // an end that is not chosen shows the span there is, from the oldest booking to today; what it showed travels beside it, so an untouched field chooses nothing
        Day(ref h, "from", "filtersheet.from", _q.From, _view.Oldest);
        Day(ref h, "to", "filtersheet.to", _q.To, _today);
        h.Close(Tag.Div);
    }

    private void Day(ref Html h, string name, string key, DateOnly? chosen, DateOnly? shown)
    {
        var value = (chosen ?? shown)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        new FormControl(name, key, _state, ControlKind.Date, start: value).Placeholder("filter.any_amount").Write(ref h);
        if (chosen is null && value.Length > 0) new HiddenField(name + "0", value).Write(ref h);
    }

    private void Accounts(ref Html h)
    {
        Open(ref h, Tag.Div, "bf-tiles bf-wide", "accounts");
        foreach (var a in _view.Accounts)
        {
            var on = _on.Contains(a.Id);
            // the bank's sign, the name, the last digits under it (they leave the name of a twin, which carries them elsewhere)
            var name = a.Digits is { } last && a.Name.EndsWith(" …" + last, StringComparison.Ordinal) ? a.Name[..^(last.Length + 2)] : a.Name;
            // the last digits only where another account would look the same
            var twin = _view.Accounts.Any(x => x.Id != a.Id && x.Bank == a.Bank && Finance.Accounts.AccountFaces.Bare(x.Name, x.Digits) == name);
            Tile(ref h, To(On(_q, on ? [.. _on.Where(x => x != a.Id)] : [.. _on, a.Id]), "accounts"), name, twin && a.Digits is { } digits ? "…" + digits : null,
                new AccountMark(new(name, a.Bank, a.Mark, a.Digits), pictures) { Small = true }, a.Count, on);
        }
        h.Close(Tag.Div);
    }

    private void Categories(ref Html h)
    {
        var chosen = _q.CategoryIds ?? [];
        // narrows the tiles while typing (without script it would do nothing: the style sheet leaves it out there, so nothing appears late where there is one); it has no name, so it is no part of the filter
        h.Open(Tag.Div); h.Class("search"u8); h.Class("bf-find"u8);
        Icon.Write(ref h, Ic.Search);
        h.Open(Tag.Input); h.Class("input"u8); h.Set(Attr.Type, "search"); h.AttrT(Attr.Placeholder, "picker.search"); h.AttrT(Attr.AriaLabel, "picker.search"); h.Set(Attr.Autocomplete, "off");
        h.Close(Tag.Div);
        Open(ref h, Tag.Div, "bf-tiles", "categories");
        foreach (var c in _view.Categories)
        {
            var on = chosen.Contains(c.Id);
            Guid[] next = on ? [.. chosen.Where(x => x != c.Id)] : [.. chosen, c.Id];
            Tile(ref h, To(_q with { CategoryIds = next.Length > 0 ? next : null, Uncategorised = false }, "categories"), c.Name, c.Parent, Sign(IconSprite.Has(c.Mark) ? c.Mark : Sym.Tag, c.Colour ?? 0), c.Count, on);
        }
        Tile(ref h, To(_q with { CategoryIds = null, Uncategorised = !_q.Uncategorised }, "categories"), h.Plain("filter.uncategorised"), null, Sign(Ic.Help, 0), _view.Uncategorised, _q.Uncategorised);
        h.Close(Tag.Div);
    }

    private static Avatar Sign(string icon, int colour) => new() { IconName = icon, Cat = colour, Size = AvatarSize.Small };

    private static void Tile(ref Html h, string href, string name, string? over, IComponent sign, long count, bool on)
    {
        h.Open(Tag.A); h.Class("bf-tile"u8); if (on) h.Class("on"u8); h.Set(Attr.Href, href); if (on) h.Set(Attr.AriaCurrent, "true");
        sign.Write(ref h);
        h.Open(Tag.Span); h.Open(Tag.B); h.Text(name); h.Close(Tag.B); if (over is not null) { h.Gap(); h.Open(Tag.Small); h.Text(over); h.Close(Tag.Small); } h.Close(Tag.Span);
        h.Gap(); h.Open(Tag.I); h.Text(Number(h, count)); h.Close(Tag.I);
        h.Close(Tag.A);
    }

    private void Amount(ref Html h)
    {
        Open(ref h, Tag.Div, "bf-line", "direction");
        new Capsule("filter.direction", new NavLink(To(_q with { Direction = null }, "amount"), "filter.everything", _q.Direction is null), new NavLink(To(_q with { Direction = "out" }, "amount"), "filter.out", _q.Direction == "out"),
            new NavLink(To(_q with { Direction = "in" }, "amount"), "filter.in", _q.Direction == "in")).Write(ref h);
        h.Close(Tag.Div);
        Open(ref h, Tag.Div, "bf-line", "sizes");
        var chips = new List<Chip>();
        foreach (var (min, max) in new (decimal?, decimal?)[] { (null, 20), (20, 50), (50, 200), (200, null) })
        {
            var on = _q.Min == min && _q.Max == max;
            chips.Add(new Chip(To(_q with { Min = on ? null : min, Max = on ? null : max }, "amount"), null, on, FilterWords.Amount(h, min, max, _view.Currency)));
        }
        new Chips("filter.amount", [.. chips]).Write(ref h);
        h.Close(Tag.Div);
        Open(ref h, Tag.Div, "bf-pair", "amounts");
        new AmountField("min", "filter.amount_min", _state, _view.Currency, Field(h, _q.Min)) { EmptyKey = "filter.any_amount" }.Write(ref h);
        new AmountField("max", "filter.amount_max", _state, _view.Currency, Field(h, _q.Max)) { EmptyKey = "filter.any_amount" }.Write(ref h);
        h.Close(Tag.Div);
    }

    private static string Field(in Html h, decimal? amount) => amount is { } a ? PlanText.Number(h.Texts.Language == "de", a, a == decimal.Truncate(a) ? "0" : "0.00") : "";
}
