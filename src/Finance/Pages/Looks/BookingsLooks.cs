using System.Globalization;
using Base.Ui;
using Finance.Banks;
using Finance.Bookings;
using Finance.Forecast;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The head of the list of bookings in three looks (this branch only): A slim, a search with a round filter key and the accounts as keys; B "what I have", a card that folds to one line while the list scrolls; C "month",
/// a bar of the month with what came and went. Each head is written as the base's list bar (a row with the search, a line under it), so it stays on top and the day's head stands under it (base, decision 1155); in a part of the page of an account it scrolls with the page. No script: what opens is a <c>details</c>, what goes elsewhere a link.
/// </summary>
internal sealed class BookingsHead(string look, string path, BookingsQuery query, BookingHeadView head, BookingsView view, AccountReach? reach, DateOnly today, BankPictures pictures) : IComponent
{
    /// <summary>The month shown: the one the days are narrowed to (from its first to its last day), else this one.</summary>
    public static DateOnly Month(BookingsQuery q, DateOnly today) =>
        q.From is { Day: 1 } from && q.To == from.AddMonths(1).AddDays(-1) ? from : new DateOnly(today.Year, today.Month, 1);

    /// <summary>The accounts the list is of; null: all.</summary>
    public static Guid[]? Chosen(BookingsQuery q) => q.AccountId is { } one ? [one] : q.AccountIds is { Length: > 0 } several ? several : null;

    public void Write(ref Html h)
    {
        h.Use(BookingsHeadCss);
        if (look == "a") A(ref h); else if (look == "b") B(ref h); else C(ref h);
    }

    private const string BookingsHeadCss = "p/BookingsLooks.css";

    private bool OnDetails => path.EndsWith("/details", StringComparison.Ordinal);

    // The head is the base's list bar where it stays on top: the bar, its row (with the search) and the line under it. In a part of the page of an account it is no bar, so the base leaves it alone.
    private void Head(ref Html h, string own)
    {
        h.Open(Tag.Div); if (!OnDetails) h.Class("list-bar"u8); h.Class("fin-head"u8); h.Class(own);
    }

    private void Row(ref Html h)
    {
        if (!OnDetails) { h.Open(Tag.Div); h.Class("list-bar-row"u8); }
        h.Open(Tag.Div); h.Class("fin-row"u8);
    }

    private void EndRow(ref Html h)
    {
        h.Close(Tag.Div);
        if (!OnDetails) h.Close(Tag.Div);
    }

    private string With(string address) => Looks.With(address, look);

    private Guid? One => Chosen(query) is [var one] ? one : null;

    private string NameShown(in Html h) => One is { } id && head.Accounts.FirstOrDefault(a => a.Id == id) is { } a ? a.Face.Name
        : Chosen(query) is { Length: > 1 } several ? h.Plain("looks.head_accounts").Replace("{n}", several.Length.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) : h.Plain("looks.head_all");

    private string Balance(in Html h) => head.Today is { } t ? PlanText.Money(h, t, head.Currency) : "";

    // the address of the list of some account (null: all), on the same kind of page, with what else narrows it
    private string OfAccount(Guid? id)
    {
        var q = query with { AccountId = null, AccountIds = null, After = null, Before = null };
        if (id is null) return With(BookingsAddress.Href("/bookings", q));
        if (OnDetails) return With(BookingsAddress.Href("/accounts/" + id + "/details", q));
        return With(path.StartsWith("/accounts/", StringComparison.Ordinal) ? BookingsAddress.Href("/accounts/" + id, q) : BookingsAddress.Href(path, q with { AccountId = id }, account: true));
    }

    private void Search(ref Html h)
    {
        var action = OnDetails ? path[..^"/details".Length] : path;      // a search is the list's own page
        new Form(action, new Piece((ref Html w) =>
        {
            foreach (var (name, value) in BookingsAddress.Pairs(query).Where(p => p.Name != "q" && !(p.Name == "accountId" && action.StartsWith("/accounts/", StringComparison.Ordinal))))
                new HiddenField(name, value).Write(ref w);
            new HiddenField(Looks.Field, look).Write(ref w);
            Icon.Write(ref w, Ic.Search);
            w.Open(Tag.Input); w.Class("input"u8); w.Set(Attr.Type, "search"); w.Set(Attr.NameOf, "q"); w.Set(Attr.Value, query.Q ?? ""); w.AttrT(Attr.Placeholder, "bookings.search"); w.AttrT(Attr.AriaLabel, "bookings.search");
        })) { Get = true, Layout = OnDetails ? "fin-search search" : "fin-search search list-bar-search" }.Write(ref h);
    }

    private int Narrowing() => BookingsAddress.Pairs(query).Count(p => p.Name is not ("accountId" or "accountIds" or "q" or "from" or "to"));

    private string FilterHref() => With(BookingsAddress.Href("/bookings/filter", query, account: true, also: ("at", OnDetails ? path[..^"/details".Length] : path)));

    private void FilterKey(ref Html h, bool worded = false)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("fin-round"u8); if (worded) h.Class("worded"u8); h.Set(Attr.Href, FilterHref()); h.Flag(Attr.DataDialog); h.AttrT(Attr.AriaLabel, "filter.title");
        Icon.WriteSmall(ref h, Sym.Filter);
        if (worded) { h.Open(Tag.Span); h.T("filter.title"); h.Close(Tag.Span); }
        if (Narrowing() is > 0 and var n) { h.Open(Tag.Span); h.Class("list-bar-count"u8); h.Number(n); h.Close(Tag.Span); }
        h.Close(Tag.A);
    }

    private static void Open(ref Html h, string labelKey, string icon)
    {
        h.Open(Tag.Details); h.Class("fin-find"u8);
        h.Open(Tag.Summary); h.Class("btn"u8); h.Class("fin-round"u8); h.AttrT(Attr.AriaLabel, labelKey); Icon.WriteSmall(ref h, icon); h.Close(Tag.Summary);
        h.Open(Tag.Div); h.Class("fin-drop"u8);
    }

    private static void Shut(ref Html h) { h.Close(Tag.Div); h.Close(Tag.Details); }

    // ---- A ----
    private void A(ref Html h)
    {
        Head(ref h, "fin-a");
        Row(ref h); Search(ref h); FilterKey(ref h); EndRow(ref h);
        h.Open(Tag.Nav); if (!OnDetails) h.Class("list-bar-chips"u8); h.Class("fin-keys"u8); h.AttrT(Attr.AriaLabel, "booking.account");
        Key(ref h, null, Chosen(query) is null);
        // the one looked at stands right after "all", so it is seen without swiping
        foreach (var a in head.Accounts.OrderByDescending(a => Chosen(query)?.Contains(a.Id) == true)) Key(ref h, a, Chosen(query)?.Contains(a.Id) == true);
        h.Close(Tag.Nav);
        h.Close(Tag.Div);
        if (reach is not null && One is { } one) new ReachLine(one, reach).Write(ref h);
    }

    private void Key(ref Html h, HeadAccount? account, bool on)
    {
        h.Open(Tag.A); h.Class("chip"u8); if (on) h.Class("on"u8); h.Set(Attr.Href, OfAccount(account?.Id)); if (on) h.Set(Attr.AriaCurrent, "true");
        if (account is null) { h.Open(Tag.Span); h.T("looks.head_all"); h.Close(Tag.Span); }
        else
        {
            // two accounts of one name say their bank and digits, as everywhere
            var face = account.Face with { Twin = head.Accounts.Count(x => x.Face.Name == account.Face.Name) > 1 };
            new AccountMark(face, pictures) { Inline = true }.Write(ref h); h.Open(Tag.Span); h.Text(AccountMark.NameOf(face)); h.Close(Tag.Span);
        }
        h.Close(Tag.A);
    }

    // ---- B ----
    private void B(ref Html h)
    {
        Head(ref h, "fin-b");
        Row(ref h);
        h.Open(Tag.B); h.Class("fin-name"u8); h.Text(NameShown(h)); h.Close(Tag.B);
        h.Open(Tag.Span); h.Class("fin-small"u8); h.Text(Balance(h)); h.Close(Tag.Span);
        Open(ref h, "bookings.search", Ic.Search); Search(ref h); Shut(ref h);
        FilterKey(ref h);
        EndRow(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("fin-card"u8);
        h.Open(Tag.Span); h.Class("fin-label"u8); h.T("fmt.today"); h.Close(Tag.Span);
        h.Open(Tag.Strong); h.Class("fin-big"u8); if (head.Today is null) h.T("accounts.no_balance"); else h.Text(Balance(h)); h.Close(Tag.Strong);
        if (reach is not null && One is { } one) new ReachLine(one, reach).Write(ref h);
        Course(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>The course of the month: the balance at the end of each day up to today, expected ones after it, and a mark on today. Nothing when there are not two figures.</summary>
    private void Course(ref Html h)
    {
        var month = Month(query, today);
        var days = head.Days.Where(d => d.Amount is not null).Select(d => (d.Day, Amount: d.Amount!.Value, Ahead: false))
            .Concat((view.ExpectedEnds ?? []).Where(d => d.Amount is not null && d.Day > today && d.Day < month.AddMonths(1)).Select(d => (d.Day, Amount: d.Amount!.Value, Ahead: true)))
            .OrderBy(d => d.Day).ToList();
        if (days.Count < 2) return;
        var (low, high) = (days.Min(d => d.Amount), days.Max(d => d.Amount));
        var length = DateTime.DaysInMonth(month.Year, month.Month);
        string X(DateOnly d) => ((d.Day - 1) * 300m / (length - 1)).ToString("0.#", CultureInfo.InvariantCulture);
        string Y(decimal v) => (high == low ? 24m : 44m - (v - low) * 40m / (high - low)).ToString("0.#", CultureInfo.InvariantCulture);
        string Line(bool ahead) => "M" + string.Join(" L", days.Where((d, i) => d.Ahead == ahead || ahead && i + 1 < days.Count && days[i + 1].Ahead).Select(d => X(d.Day) + " " + Y(d.Amount)));
        h.Open(Tag.Svg); h.Class("fin-course"u8); h.Set(Attr.Viewbox, "0 0 300 48"); h.Set(Attr.Role, "img"); h.AttrT(Attr.AriaLabel, "looks.head_course");
        if (today >= month && today < month.AddMonths(1)) { h.Open(Tag.Path); h.Class("now"u8); h.Set(Attr.D, "M" + X(today) + " 0V48"); h.Close(Tag.Path); }
        if (days.Any(d => !d.Ahead)) { h.Open(Tag.Path); h.Set(Attr.D, Line(false)); h.Close(Tag.Path); }
        if (days.Any(d => d.Ahead)) { h.Open(Tag.Path); h.Class("ahead"u8); h.Set(Attr.D, Line(true)); h.Close(Tag.Path); }
        h.Close(Tag.Svg);
    }

    // ---- C ----
    private void C(ref Html h)
    {
        var month = Month(query, today);
        var now = new DateOnly(today.Year, today.Month, 1);
        Head(ref h, "fin-c");
        Row(ref h);
        Step(ref h, month.AddMonths(-1), Ic.Left, "looks.head_earlier");
        h.Open(Tag.Details); h.Class("fin-months"u8);
        h.Open(Tag.Summary); h.Text(MonthName(h, month)); Icon.WriteSmall(ref h, Ic.Down); h.Close(Tag.Summary);
        h.Open(Tag.Div); h.Class("fin-drop"u8);
        for (var m = now.AddMonths(3); m >= now.AddMonths(-12); m = m.AddMonths(-1)) { h.Open(Tag.A); h.Class("chip"u8); if (m == month) h.Class("on"u8); h.Set(Attr.Href, MonthHref(m)); h.Text(MonthName(h, m)); h.Close(Tag.A); }
        h.Close(Tag.Div); h.Close(Tag.Details);
        Step(ref h, month.AddMonths(1), Ic.Right, "looks.head_later");
        Open(ref h, "looks.head_find", Sym.Filter); Search(ref h); FilterKey(ref h, worded: true); Shut(ref h);
        EndRow(ref h);
        h.Open(Tag.Div); if (!OnDetails) h.Class("list-bar-chips"u8); h.Class("fin-sums"u8);
        // the account looked at, with the way back to all
        if (Chosen(query) is not null) { h.Open(Tag.A); h.Class("fin-who"u8); h.Set(Attr.Href, OfAccount(null)); h.Open(Tag.Span); h.Text(NameShown(h)); h.Close(Tag.Span); Icon.WriteSmall(ref h, Ic.X); h.Open(Tag.Span); h.Class("sr-only"u8); h.T("looks.head_all"); h.Close(Tag.Span); h.Close(Tag.A); }
        if (month <= now) { MoneyText.Write(ref h, head.In, head.Currency, plusSign: true); MoneyText.Write(ref h, head.Out, head.Currency, plusSign: true); }
        // the balance at the end of the month: measured when it is over, expected while it runs, none for one still to come
        var last = month.AddMonths(1).AddDays(-1);
        var (end, expected) = month < now ? (head.Days.LastOrDefault(d => d.Day == last)?.Amount, false)
            : month == now ? (view.ExpectedEnds?.LastOrDefault(d => d.Day <= last)?.Amount ?? head.Today, true) : (null, false);
        if (end is { } balance) { h.Open(Tag.B); h.T(expected ? "looks.head_end_about" : "looks.head_end", "amount", PlanText.Money(h, balance, head.Currency)); h.Close(Tag.B); }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        if (reach is not null && One is { } one) new ReachLine(one, reach).Write(ref h);
    }

    private string MonthHref(DateOnly month)
    {
        var now = new DateOnly(today.Year, today.Month, 1);
        var q = query with { From = month == now ? null : month, To = month == now ? null : month.AddMonths(1).AddDays(-1), After = null, Before = null };
        return With(BookingsAddress.Href(path, q, account: !path.StartsWith("/accounts/", StringComparison.Ordinal)));
    }

    private void Step(ref Html h, DateOnly month, string icon, string labelKey)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("fin-round"u8); h.Set(Attr.Href, MonthHref(month)); h.AttrT(Attr.AriaLabel, labelKey); Icon.WriteSmall(ref h, icon); h.Close(Tag.A);
    }

    private static string MonthName(in Html h, DateOnly month) => h.Plain("looks.month_" + month.Month.ToString(CultureInfo.InvariantCulture)) + " " + month.Year.ToString(CultureInfo.InvariantCulture);
}
