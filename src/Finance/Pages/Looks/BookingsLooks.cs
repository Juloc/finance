using System.Globalization;
using Base.Ui;
using Finance.Accounts;
using Finance.Banks;
using Finance.Bookings;
using Finance.Forecast;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What the three heads of the list of bookings (this branch only) know and say: A the accounts as keys, B "account and money", C the month.</summary>
internal sealed record HeadData(string Look, string Path, BookingsQuery Query, BookingHeadView Head, BookingsView View, AccountReach? Reach, DateOnly Today, BankPictures Pictures)
{
    public const string Css = "p/BookingsLooks.css", Js = "p/BookingsLooks.js", FindSheet = "fin-find", AccountSheet = "fin-accounts";

    /// <summary>The month shown: the one the days are narrowed to (from its first to its last day), else this one.</summary>
    public static DateOnly MonthOf(BookingsQuery q, DateOnly today) =>
        q.From is { Day: 1 } from && q.To == from.AddMonths(1).AddDays(-1) ? from : new DateOnly(today.Year, today.Month, 1);

    /// <summary>The accounts the list is of; null: all.</summary>
    public static Guid[]? Chosen(BookingsQuery q) => q.AccountId is { } one ? [one] : q.AccountIds is { Length: > 0 } several ? several : null;

    public Guid? One => Chosen(Query) is [var one] ? one : null;

    public HeadAccount? Account => One is { } id ? Head.Accounts.FirstOrDefault(a => a.Id == id) : null;

    /// <summary>The account's face; two accounts of one name say their bank and digits, as everywhere.</summary>
    public AccountFace Face(HeadAccount a) => a.Face with { Twin = Head.Accounts.Count(x => x.Face.Name == a.Face.Name) > 1 };

    public string With(string address) => Looks.With(address, Look);

    public static string Words(in Html h, string key, params ReadOnlySpan<(string Name, string Value)> values)
    {
        var text = h.Plain(key);
        foreach (var (name, value) in values) text = text.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return text.EndsWith("..", StringComparison.Ordinal) ? text[..^1] : text;
    }

    /// <summary>Whose list it is: the account, "3 Konten" or "Alle Konten".</summary>
    public string Name(in Html h) => Account is { } a ? AccountMark.NameOf(Face(a))
        : Chosen(Query) is { Length: > 1 } several ? Words(h, "looks.head_accounts", ("n", several.Length.ToString(CultureInfo.InvariantCulture))) : h.Plain("looks.head_every");

    /// <summary>Whole euros: a head says the size of a sum, the rows say its cents.</summary>
    public string Whole(in Html h, decimal amount) => PlanText.Number(h.Texts.Language == "de", Math.Round(amount, MidpointRounding.AwayFromZero), "#,##0") + "\u00a0" + MoneyText.Sign(Head.Currency);

    // the address of the list of one account (null: all), with what else narrows it
    public string OfAccount(Guid? id)
    {
        var q = Query with { AccountId = null, AccountIds = null, After = null, Before = null };
        if (id is null) return With(BookingsAddress.Href("/bookings", q));
        return With(Path.StartsWith("/accounts/", StringComparison.Ordinal) ? BookingsAddress.Href("/accounts/" + id, q) : BookingsAddress.Href(Path, q with { AccountId = id }, account: true));
    }

    public int Narrowing() => BookingsAddress.Pairs(Query).Count(p => p.Name is not ("accountId" or "accountIds" or "q" or "from" or "to"));

    public string FilterHref() => With(BookingsAddress.Href("/bookings/filter", Query, account: true, also: ("at", Path)));

    /// <summary>The list without its search.</summary>
    public string Unsearched() => With(BookingsAddress.Href(Path, Query with { Q = null, After = null, Before = null }, account: !Path.StartsWith("/accounts/", StringComparison.Ordinal)));

    /// <summary>The search of the list: a plain form that asks the list's own page.</summary>
    public void Search(ref Html h)
    {
        var data = this;
        new Form(Path, new Piece((ref Html w) =>
        {
            foreach (var (name, value) in BookingsAddress.Pairs(data.Query).Where(p => p.Name != "q" && !(p.Name == "accountId" && data.Path.StartsWith("/accounts/", StringComparison.Ordinal))))
                new HiddenField(name, value).Write(ref w);
            new HiddenField(Looks.Field, data.Look).Write(ref w);
            Icon.Write(ref w, Ic.Search);
            w.Open(Tag.Input); w.Class("input"u8); w.Set(Attr.Type, "search"); w.Set(Attr.NameOf, "q"); w.Set(Attr.Value, data.Query.Q ?? ""); w.AttrT(Attr.Placeholder, "bookings.search"); w.AttrT(Attr.AriaLabel, "bookings.search");
        })) { Get = true, Layout = "fin-search search list-bar-search" }.Write(ref h);
    }
}

/// <summary>
/// The head of the list in one of its looks: one row in the base's list bar, so it stays on top and the day's head stands right under it (base, decision 1155). While something is searched the row is the search field with ✕.
/// What opens is a <c>details</c> or a sheet of the base, so it works without script; the small script only puts the cursor into an opened search.
/// </summary>
internal sealed class BookingsHead(HeadData d) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(HeadData.Css); h.Use(HeadData.Js);
        h.Open(Tag.Div); h.Class("list-bar"u8); h.Class("fin-head"u8); h.Class("fin-" + d.Look);
        h.Open(Tag.Div); h.Class("list-bar-row"u8);
        h.Open(Tag.Div); h.Class("fin-row"u8);
        if (d.Query.Q is not null) Searching(ref h);
        else if (d.Look == "a") A(ref h);
        else
        {
            h.Open(Tag.Div); h.Class("fin-plate"u8);
            if (d.Look == "b") B(ref h); else C(ref h);
            h.Close(Tag.Div);
            Find(ref h, "fin-wide");
            FilterKey(ref h, "fin-wide");
        }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private void Searching(ref Html h)
    {
        h.Open(Tag.Div); h.Class("fin-searching"u8);
        d.Search(ref h);
        h.Open(Tag.A); h.Class("btn"u8); h.Class("fin-round"u8); h.Set(Attr.Href, d.Unsearched()); h.AttrT(Attr.AriaLabel, "common.close"); Icon.WriteSmall(ref h, Ic.X); h.Close(Tag.A);
        h.Close(Tag.Div);
        FilterKey(ref h, "fin-always");
    }

    /// <summary>The round key "Suche" that turns the row into the search field; pressed again (then ✕) it shuts.</summary>
    private void Find(ref Html h, string where)
    {
        h.Open(Tag.Details); h.Class("fin-find"u8); h.Class(where);
        h.Open(Tag.Summary); h.Class("btn"u8); h.Class("fin-round"u8); h.AttrT(Attr.AriaLabel, "looks.head_search"); h.AttrT(Attr.Title, "looks.head_search");
        h.Open(Tag.Span); h.Class("fin-shut"u8); Icon.WriteSmall(ref h, Ic.Search); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("fin-opened"u8); Icon.WriteSmall(ref h, Ic.X); h.Close(Tag.Span);
        h.Close(Tag.Summary);
        h.Open(Tag.Div); h.Class("fin-cover"u8); d.Search(ref h); h.Close(Tag.Div);
        h.Close(Tag.Details);
    }

    private void FilterKey(ref Html h, string where)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("fin-round"u8); h.Class(where); h.Set(Attr.Href, d.FilterHref()); h.Flag(Attr.DataDialog); h.AttrT(Attr.AriaLabel, "filter.title"); h.AttrT(Attr.Title, "filter.title");
        Icon.WriteSmall(ref h, Sym.Filter);
        if (d.Narrowing() is > 0 and var n) { h.Open(Tag.Span); h.Class("list-bar-count"u8); h.Number(n); h.Close(Tag.Span); }
        h.Close(Tag.A);
    }

    // ---- A: Suche, the accounts as keys (they scroll sideways under a soft edge), the filter ----
    private void A(ref Html h)
    {
        Find(ref h, "fin-always");
        h.Open(Tag.Nav); h.Class("fin-keys"u8); h.AttrT(Attr.AriaLabel, "booking.account");
        var chosen = HeadData.Chosen(d.Query);
        Key(ref h, null, chosen is null);
        // the one looked at stands right after "all", so it is seen without swiping
        foreach (var a in d.Head.Accounts.OrderByDescending(a => chosen?.Contains(a.Id) == true)) Key(ref h, a, chosen?.Contains(a.Id) == true);
        h.Close(Tag.Nav);
        FilterKey(ref h, "fin-always");
    }

    private void Key(ref Html h, HeadAccount? account, bool on)
    {
        h.Open(Tag.A); h.Class("btn"u8); if (on) h.Class("go"u8); h.Class("fin-key"u8); h.Set(Attr.Href, d.OfAccount(account?.Id)); if (on) h.Set(Attr.AriaCurrent, "true");
        if (account is null) { h.Open(Tag.Span); h.T("looks.head_all"); h.Close(Tag.Span); }
        else
        {
            var face = d.Face(account);
            new AccountMark(face, d.Pictures) { Inline = true }.Write(ref h); h.Open(Tag.Span); h.Text(AccountMark.NameOf(face)); h.Close(Tag.Span);
        }
        h.Close(Tag.A);
    }

    // ---- B: the bank's sign, the account's name (a press chooses another), under it whether it is enough, the balance of today ----
    private void B(ref Html h)
    {
        h.Open(Tag.A); h.Class("fin-pick"u8); h.Set(Attr.Href, BottomSheet.Opener(HeadData.AccountSheet));
        Sign(ref h);
        h.Open(Tag.Span); h.Class("fin-two"u8);
        h.Open(Tag.Span); h.Class("fin-title"u8); h.Open(Tag.B); h.Text(d.Name(h)); h.Close(Tag.B); Icon.WriteSmall(ref h, Ic.Down); h.Close(Tag.Span);
        Small(ref h);
        h.Close(Tag.Span);
        h.Close(Tag.A);
        h.Open(Tag.Strong); h.Class("fin-big"u8); h.AttrT(Attr.Title, "fmt.today");
        if (d.Head.Today is { } today) h.Text(PlanText.Money(h, today, d.Head.Currency)); else h.T("accounts.no_balance");
        h.Close(Tag.Strong);
    }

    private void Sign(ref Html h)
    {
        if (d.Account is { } a) new AccountMark(d.Face(a), d.Pictures).Write(ref h);
        else new Avatar(h.Plain("looks.head_every")) { IconName = "bank", Square = true, Size = AvatarSize.Row }.Write(ref h);
    }

    private void Small(ref Html h)
    {
        var (words, bad) = ("", false);
        if (d.One is not null && d.Reach is { } r)
        {
            var (day, amount) = !r.Enough ? (r.Day, r.Amount) : r.AfterDay is { } after ? (after, r.AfterAmount) : (default, 0m);
            bad = !r.Enough || r.AfterDay is not null;
            words = bad ? HeadData.Words(h, "looks.head_short", ("day", ForecastText.Day(h, day, false).Replace(' ', '\u00a0')), ("amount", d.Whole(h, Math.Abs(amount))))
                : r.Payday is not null ? h.Plain("looks.head_until_pay") : HeadData.Words(h, "looks.head_until", ("until", ForecastText.Day(h, r.Until, false)));
        }
        else
        {
            var n = HeadData.Chosen(d.Query)?.Length ?? d.Head.Accounts.Count;
            words = d.One is not null ? d.Account?.Face.Bank ?? "" : n == 0 ? h.Plain("looks.head_none")
                : HeadData.Words(h, n == 1 ? "looks.head_one" : "looks.head_accounts", ("n", n.ToString(CultureInfo.InvariantCulture)));
        }
        h.Open(Tag.Span); h.Class("fin-small"u8); if (bad) h.Class("bad"u8); h.Text(words); h.Close(Tag.Span);
    }

    // ---- C: the month, and under it what came, what went and what is there at its end ----
    private void C(ref Html h)
    {
        var month = HeadData.MonthOf(d.Query, d.Today);
        var now = new DateOnly(d.Today.Year, d.Today.Month, 1);
        // on a computer the chosen account stands here; a phone has it as the title of its top bar
        if (d.Account is { } a) { h.Open(Tag.Span); h.Class("fin-who"u8); new AccountMark(d.Face(a), d.Pictures) { Inline = true }.Write(ref h); h.Open(Tag.B); h.Text(AccountMark.NameOf(d.Face(a))); h.Close(Tag.B); h.Close(Tag.Span); }
        h.Open(Tag.Div); h.Class("fin-step"u8);
        Step(ref h, month.AddMonths(-1), Ic.Left, "looks.head_earlier");
        h.Open(Tag.Details); h.Class("fin-months"u8);
        h.Open(Tag.Summary); h.Open(Tag.Span); h.Text(MonthName(h, month)); h.Close(Tag.Span); Icon.WriteSmall(ref h, Ic.Down); h.Close(Tag.Summary);
        h.Open(Tag.Div); h.Class("fin-drop"u8);
        for (var m = now.AddMonths(3); m >= now.AddMonths(-12); m = m.AddMonths(-1)) { h.Open(Tag.A); h.Class("chip"u8); if (m == month) { h.Class("on"u8); h.Set(Attr.AriaCurrent, "true"); } h.Set(Attr.Href, MonthHref(m)); h.Text(MonthName(h, m)); h.Close(Tag.A); }
        h.Close(Tag.Div); h.Close(Tag.Details);
        Step(ref h, month.AddMonths(1), Ic.Right, "looks.head_later");
        h.Close(Tag.Div);
        // the balance at the end of the month: measured when it is over, expected while it runs, none for one still to come
        var last = month.AddMonths(1).AddDays(-1);
        var (end, expected) = month < now ? (d.Head.Days.LastOrDefault(x => x.Day == last)?.Amount, false)
            : month == now ? (d.View.ExpectedEnds?.LastOrDefault(x => x.Day <= last)?.Amount ?? (d.Narrowing() == 0 ? d.Head.Today : null), true) : (null, false);   // a narrowed list expects nothing: then none
        h.Open(Tag.Dl); h.Class("fin-sums"u8);
        Figure(ref h, "looks.head_in", month <= now ? d.Whole(h, d.Head.In) : null, "in");
        Figure(ref h, "looks.head_out", month <= now ? d.Whole(h, Math.Abs(d.Head.Out)) : null, null);
        Figure(ref h, "looks.head_month_end", end is { } balance ? d.Whole(h, balance) : null, expected ? "about" : null);
        h.Close(Tag.Dl);
    }

    private static void Figure(ref Html h, string labelKey, string? figure, string? kind)
    {
        h.Open(Tag.Div);
        h.Open(Tag.Dt); h.T(labelKey); h.Close(Tag.Dt);
        h.Open(Tag.Dd); if (figure is not null && kind is not null) h.Class(kind); if (kind == "about") h.AttrT(Attr.Title, "looks.head_expected");
        h.Text(figure ?? "–");
        if (figure is not null && kind == "about") { h.Open(Tag.Span); h.Class("sr-only"u8); h.Text(" "); h.T("looks.head_expected"); h.Close(Tag.Span); }
        h.Close(Tag.Dd);
        h.Close(Tag.Div);
    }

    private string MonthHref(DateOnly month)
    {
        var now = new DateOnly(d.Today.Year, d.Today.Month, 1);
        var q = d.Query with { From = month == now ? null : month, To = month == now ? null : month.AddMonths(1).AddDays(-1), After = null, Before = null };
        return d.With(BookingsAddress.Href(d.Path, q, account: !d.Path.StartsWith("/accounts/", StringComparison.Ordinal)));
    }

    private void Step(ref Html h, DateOnly month, string icon, string labelKey)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("ghost"u8); h.Class("fin-round"u8); h.Set(Attr.Href, MonthHref(month)); h.AttrT(Attr.AriaLabel, labelKey); Icon.WriteSmall(ref h, icon); h.Close(Tag.A);
    }

    private static string MonthName(in Html h, DateOnly month) => h.Plain("looks.month_" + month.Month.ToString(CultureInfo.InvariantCulture)) + " " + month.Year.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// What B and C put into the top bar of a phone (the base's slot, in the place of the page's name): the name of the page, and the keys for the search and the filter where import and choosing stood.
/// </summary>
internal sealed class HeadTop(HeadData d) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(HeadData.Css);
        h.Open(Tag.Div); h.Class("slot-phone"u8); h.Class("fin-top"u8);
        h.Open(Tag.Span); h.Class("fin-pagename"u8); h.Set(Attr.AriaHidden, "true");
        if (d.Look == "c" && d.Account is { } a) { new AccountMark(d.Face(a), d.Pictures) { Inline = true }.Write(ref h); h.Open(Tag.Span); h.Text(AccountMark.NameOf(d.Face(a))); h.Close(Tag.Span); }
        else { h.Open(Tag.Span); h.T("bookings.label"); h.Close(Tag.Span); }
        h.Close(Tag.Span);
        h.Open(Tag.A); h.Class("btn"u8); h.Class("ghost"u8); h.Class("icon-only"u8); h.Set(Attr.Href, BottomSheet.Opener(HeadData.FindSheet)); h.AttrT(Attr.AriaLabel, "looks.head_search"); Icon.Write(ref h, Ic.Search); h.Close(Tag.A);
        h.Open(Tag.A); h.Class("btn"u8); h.Class("ghost"u8); h.Class("icon-only"u8); h.Set(Attr.Href, d.FilterHref()); h.Flag(Attr.DataDialog); h.AttrT(Attr.AriaLabel, "filter.title");
        Icon.Write(ref h, Sym.Filter);
        if (d.Narrowing() is > 0 and var n) { h.Open(Tag.Span); h.Class("list-bar-count"u8); h.Number(n); h.Close(Tag.Span); }
        h.Close(Tag.A);
        h.Close(Tag.Div);
    }
}

/// <summary>The sheets of B and C, outside the staying bar: the search a phone's key opens, and B's choice of accounts (the base's list to choose from, with its own search from eight on).</summary>
internal static class HeadSheets
{
    public static IEnumerable<IComponent> Of(HeadData d)
    {
        yield return new BottomSheet(HeadData.FindSheet, "bookings.search", new Piece(d.Search));
        if (d.Look == "b") yield return new BottomSheet(HeadData.AccountSheet, "booking.account", new Piece((ref Html h) => Accounts(ref h, d)));
    }

    private static void Accounts(ref Html h, HeadData d)
    {
        var rows = d.Head.Accounts.Select(a =>
        {
            var face = d.Face(a);
            return new PickRow(a.Id.ToString(), a.Face.Name) { Sign = new AccountMark(face, d.Pictures), Sub = face.Twin ? AccountMark.Which(face) : null };
        }).ToList();
        new Form("/bookings", new Piece((ref Html w) =>
        {
            foreach (var (name, value) in BookingsAddress.Pairs(d.Query).Where(p => p.Name is not ("accountId" or "accountIds"))) new HiddenField(name, value).Write(ref w);
            new HiddenField(Looks.Field, d.Look).Write(ref w);
            new PickList("accountId", rows) { NoneKey = "looks.head_every", NoneIcon = "bank", Value = d.One?.ToString() }.Write(ref w);
            // without script a choice is sent by this key
            w.Open(Tag.Button); w.Class("btn"u8); w.Class("go"u8); w.Class("fin-send"u8); w.Set(Attr.Type, "submit"); w.T("looks.head_show"); w.Close(Tag.Button);
        })) { Get = true }.Write(ref h);
    }
}
